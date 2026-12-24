using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

/// <summary>What still hangs on one person. Elsewhere: they have work in projects the person asking can't see, which is only said and not counted.</summary>
public sealed record Handover(int Tasks, string[] Leads, int Reports, string? ReportsMoveTo, int Approvals, int BackupFor, bool TimerRunning, bool Elsewhere);
public sealed record HandedOver(int Tasks, int Projects, int LeftOpen);

/// <summary>Someone leaves the workspace: nothing that is still open stays with them.</summary>
public sealed class Leaving(AppDbContext db, ApprovalRouter router, TimeProvider clock)
{
    private IQueryable<TaskItem> Open(Guid who) => db.Tasks.Where(t => t.AssigneeMemberId == who && t.Status != TaskStatus.Done);

    /// <summary>What removing this person would move. Changes nothing.</summary>
    public async Task<Handover> LookAsync(Member m, CancellationToken ct)
    {
        var tasks = await Open(m.Id).CountAsync(ct);
        var leads = await db.Projects.Where(p => p.LeadMemberId == m.Id && p.ArchivedAt == null).OrderBy(p => p.Name).Select(p => p.Name).ToArrayAsync(ct);
        return new(tasks, leads, await db.Members.CountAsync(x => x.ReportsToMemberId == m.Id && x.Status != MemberStatus.Removed, ct),
            await db.Members.Where(x => x.Id == m.ReportsToMemberId && x.Status != MemberStatus.Removed).Select(x => x.NameHidden && x.Status != MemberStatus.Active ? x.User!.Email : x.User!.Name).FirstOrDefaultAsync(ct),
            await db.LeaveRequests.CountAsync(l => l.Status == LeaveStatus.Pending && l.ApproverMemberId == m.Id, ct) + await db.Timesheets.CountAsync(s => s.Status == TimesheetStatus.Submitted && s.ReviewerMemberId == m.Id, ct),
            await db.Members.CountAsync(x => x.BackupApproverMemberId == m.Id && x.Status != MemberStatus.Removed, ct), await db.RunningTimers.AnyAsync(r => r.MemberId == m.Id, ct),
            await Open(m.Id).IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(ct) > tasks || await db.Projects.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(p => p.LeadMemberId == m.Id && p.ArchivedAt == null, ct) > leads.Length);
    }

    /// <summary>
    /// Ends the membership and passes the open work on. <paramref name="by"/> is whoever does it, empty for the clean-up job; work goes to
    /// the new person only in projects that person may bring them into. Everything else is left without an owner, never with someone who is gone.
    /// Saves as it goes: call it inside a transaction.
    /// </summary>
    public async Task<HandedOver> RemoveAsync(Workspace ws, Member m, CurrentMember? by, Guid? tasksTo, Guid? projectsTo, CancellationToken ct)
    {
        await TimeEndpoints.StopTimerAsync(db, ws, m.Id, clock, ct);
        int moved = 0, led = 0, open = 0;
        var mayEdit = by?.Can(Perm.EditProjects) == true;
        foreach (var p in await db.Projects.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(p => p.LeadMemberId == m.Id).ToListAsync(ct))
        {
            var hand = projectsTo is not null && mayEdit && !db.HiddenProjects.Contains(p.Id);
            p.LeadMemberId = hand ? projectsTo : null;
            if (hand) { await WorkEndpoints.JoinAsync(db, by!, p, projectsTo!.Value, ct); await JoinChatAsync(p.Id, projectsTo.Value, ct); if (p.ArchivedAt is null) led++; }
        }
        var joined = new Dictionary<Guid, bool>();
        foreach (var t in await Open(m.Id).IgnoreQueryFilters(AppDbContext.AlsoHidden).Include(t => t.Project).ToListAsync(ct))
        {
            var ok = tasksTo is not null && by is not null && !db.HiddenProjects.Contains(t.ProjectId);
            if (ok && !joined.TryGetValue(t.ProjectId, out ok)) joined[t.ProjectId] = ok = await WorkEndpoints.JoinAsync(db, by!, t.Project!, tasksTo!.Value, ct) is null;
            t.AssigneeMemberId = ok ? tasksTo : null;
            if (ok) moved++; else open++;
        }
        if (m.Status == MemberStatus.Active) m.NameHidden = false; // they were here, so their name is known here
        m.Status = MemberStatus.Removed; m.WhatsAppOptIn = false; m.BackupApproverMemberId = null;
        await DropPlacesAsync(m.Id, ct);
        var today = WorkCalendar.Today(ws, clock);
        // Time off that hasn't begun is off the table; days already taken stay in the books.
        foreach (var l in await db.LeaveRequests.Where(l => l.MemberId == m.Id && (l.Status == LeaveStatus.Pending || l.Status == LeaveStatus.Approved && l.StartDate > today)).ToListAsync(ct)) l.Status = LeaveStatus.Cancelled;
        foreach (var x in await db.Members.Where(x => x.ReportsToMemberId == m.Id).ToListAsync(ct)) x.ReportsToMemberId = m.ReportsToMemberId;
        foreach (var x in await db.Members.Where(x => x.BackupApproverMemberId == m.Id).ToListAsync(ct)) x.BackupApproverMemberId = null;
        foreach (var x in await db.Teams.Where(x => x.HeadMemberId == m.Id).ToListAsync(ct)) x.HeadMemberId = null;
        await db.SaveChangesAsync(ct);

        // What waited for their answer goes to whoever is next, as the org chart is now.
        foreach (var l in await db.LeaveRequests.Where(l => l.Status == LeaveStatus.Pending && l.ApproverMemberId == m.Id).ToListAsync(ct)) l.ApproverMemberId = await NextAsync(l.MemberId);
        foreach (var s in await db.Timesheets.Where(s => s.Status == TimesheetStatus.Submitted && s.ReviewerMemberId == m.Id).ToListAsync(ct)) s.ReviewerMemberId = await NextAsync(s.MemberId);
        // Their sign-ins, browsers and connected accounts end now, for this workspace.
        await db.RefreshTokens.Where(r => r.UserId == m.UserId && r.WorkspaceId == m.WorkspaceId && r.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, clock.GetUtcNow()), ct);
        await db.Set<PushDevice>().Where(d => d.MemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.MeetConnections.Where(c => c.MemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.Set<ReturnWatch>().Where(w => w.WatcherMemberId == m.Id || w.TargetMemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        return new(moved, led, open);

        async Task<Guid?> NextAsync(Guid who) => await db.Members.AsNoTracking().FirstOrDefaultAsync(x => x.Id == who, ct) is { } person ? (await router.ApproverForAsync(person, ws, ct)).Id : null;
    }

    /// <summary>Out of every project and chat. Coming back, someone starts with only what they are given then. What they wrote and worked stays. The caller saves.</summary>
    public async Task DropPlacesAsync(Guid member, CancellationToken ct)
    {
        db.ProjectMembers.RemoveRange(await db.ProjectMembers.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(x => x.MemberId == member).ToListAsync(ct));
        var chats = await db.ConversationMembers.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(x => x.MemberId == member).ToListAsync(ct);
        var ids = chats.Select(c => c.ConversationId).ToList();
        // The other person keeps a direct chat, and still sees whose it was.
        foreach (var c in await db.Conversations.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(c => c.Kind == ConversationKind.Direct && ids.Contains(c.Id)).ToListAsync(ct)) c.LeftMemberId = member;
        db.ConversationMembers.RemoveRange(chats);
    }

    private async Task JoinChatAsync(Guid project, Guid who, CancellationToken ct)
    {
        foreach (var chat in await db.Conversations.Where(c => c.ProjectId == project && c.Members.All(x => x.MemberId != who)).Select(c => c.Id).ToListAsync(ct))
            db.ConversationMembers.Add(new ConversationMember { ConversationId = chat, MemberId = who });
    }
}
