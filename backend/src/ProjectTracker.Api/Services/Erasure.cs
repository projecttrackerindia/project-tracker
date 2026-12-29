using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

/// <summary>One line of "what goes and what stays".</summary>
public sealed record ErasureCount(string What, int Count);
public sealed record ErasurePlan(ErasureCount[] Goes, ErasureCount[] Stays);
public sealed record WorkspaceCounts(int People, int Projects, int Tasks, int Messages, int Files, long FileBytes);

/// <summary>
/// The only code that deletes a person or a workspace for good. Rules: someone approved it, the waiting time is over, and the row that
/// says so is claimed first inside the same transaction, so taking it back and carrying it out can never both happen.
/// </summary>
public sealed class Erasure(AppDbContext db, TenantContext tenant, Leaving leaving, IBlobStore blobs, EmailOutbox outbox, EmailLinks links, TimeProvider clock)
{
    /// <summary>An owner should answer a request within this many days.</summary>
    public const int AnswerDays = 30;
    /// <summary>After the approval, before anything is erased.</summary>
    public const int GraceDays = 7;
    /// <summary>After closing a workspace, before it is deleted.</summary>
    public const int CloseDays = 30;
    public const string FormerName = "Former member", ClosedReason = "Closed by its owner", Nobody = "@erased.invalid";
    /// <summary>Amounts and dates of payments stay for our own books. They name nobody.</summary>
    private static readonly Type[] Kept = [typeof(Subscription), typeof(Payment)];

    // ---------- One person ----------
    /// <summary>Counts only. The same things that <see cref="ForgetAsync"/> changes.</summary>
    public async Task<ErasurePlan> PlanAsync(Member m, CancellationToken ct)
    {
        var me = m.Id;
        ErasureCount[] goes =
        [
            new("sign-ins", await db.SignInSessions.CountAsync(s => s.UserId == m.UserId && s.WorkspaceId == m.WorkspaceId && s.RevokedAt == null, ct)),
            new("notifications", await db.Notifications.CountAsync(n => n.RecipientMemberId == me, ct)),
            new("reasons for time off", await db.LeaveRequests.CountAsync(l => l.MemberId == me && l.ReasonCipher != null, ct)),
            new("leave allowance entries", await db.Set<LeaveLine>().CountAsync(l => l.MemberId == me, ct)),
            new("open tasks that lose their owner", await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(t => t.AssigneeMemberId == me && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled, ct)),
        ];
        ErasureCount[] stays =
        [
            new("finished tasks", await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(t => t.AssigneeMemberId == me && t.Status == TaskStatus.Done, ct)),
            new("time entries", await db.TimeEntries.CountAsync(e => e.MemberId == me, ct)),
            new("messages", await db.Messages.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(x => x.AuthorMemberId == me && x.DeletedAt == null, ct)),
            new("comments", await db.Comments.CountAsync(c => c.AuthorMemberId == me, ct)),
            new("files", await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(a => a.UploaderMemberId == me && a.MessageId != null, ct)),
        ];
        return new(goes, stays);
    }

    /// <summary>Is this person the only one who owns the workspace? Then they can't go before handing it over or closing it.</summary>
    public async Task<bool> OnlyOwnerAsync(Member m, CancellationToken ct) => m is { Role: MemberRole.Owner, Status: MemberStatus.Active }
        && !await db.Members.IgnoreQueryFilters().AnyAsync(x => x.WorkspaceId == m.WorkspaceId && x.Id != m.Id && x.Role == MemberRole.Owner && x.Status == MemberStatus.Active, ct);

    /// <summary>Carries out one approved request, if its time has come. False: nothing was touched.</summary>
    public async Task<bool> EraseAsync(Guid requestId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.Set<ErasureRequest>().IgnoreQueryFilters().Where(r => r.Id == requestId && r.DoneAt == null && r.ApprovedAt != null && r.EraseAfter <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.DoneAt, now), ct);
        if (claimed != 1) return false;
        var request = await db.Set<ErasureRequest>().IgnoreQueryFilters().AsNoTracking().FirstAsync(r => r.Id == requestId, ct);
        tenant.Set(request.WorkspaceId);
        var m = await db.Members.FirstOrDefaultAsync(x => x.Id == request.MemberId && x.UserId == request.UserId, ct);
        if (m is not null)
        {
            await PeopleTurn.LockAsync(db, m.WorkspaceId, ct);
            if (await OnlyOwnerAsync(m, ct)) return false; // became the last owner since: the claim is rolled back and it is tried again tomorrow
            await ForgetAsync(m, ct);
        }
        await tx.CommitAsync(ct);
        if (m is not null) LiveConnections.End(m.Id);
        return true;
    }

    /// <summary>In one workspace: everything about the person goes, the work stays under "Former member".</summary>
    private async Task ForgetAsync(Member m, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == m.UserId, ct);
        var ws = await db.Workspaces.FirstAsync(w => w.Id == m.WorkspaceId, ct);
        if (m.Status != MemberStatus.Removed) await leaving.RemoveAsync(ws, m, null, null, null, ct);
        // Another, empty person takes their place, so nothing here leads to them any more, nor to their other workspaces.
        var nobody = new User { Email = $"{Guid.NewGuid():N}{Nobody}", Name = FormerName };
        db.Users.Add(nobody);
        m.UserId = nobody.Id; m.User = nobody;
        m.Title = ""; m.Phone = null; m.WhatsAppOptIn = false; m.AvatarColor = "#E4E4E0"; m.TeamId = null; m.OfficeId = null; m.ReportsToMemberId = null; m.BackupApproverMemberId = null;
        m.Role = MemberRole.Member; m.InvitedByMemberId = null;
        foreach (var l in await db.LeaveRequests.Where(l => l.MemberId == m.Id).ToListAsync(ct))
        {
            l.ReasonCipher = null; l.DecisionNote = ""; l.Kind = null;
            if (l.Type == LeaveType.Sick) l.Type = LeaveType.Leave; // that someone was ill is about them; that they were away is about the work
        }
        foreach (var s in await db.Timesheets.Where(s => s.MemberId == m.Id && s.ReviewNote != "").ToListAsync(ct)) s.ReviewNote = "";
        await db.SaveChangesAsync(ct);

        await db.RefreshTokens.Where(r => r.UserId == user.Id && r.WorkspaceId == m.WorkspaceId).ExecuteDeleteAsync(ct);
        await db.SignInSessions.Where(s => s.UserId == user.Id && s.WorkspaceId == m.WorkspaceId).ExecuteDeleteAsync(ct);
        await db.Notifications.Where(n => n.RecipientMemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.Set<LeaveLine>().Where(l => l.MemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.Set<PresenceChoice>().Where(x => x.MemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.Set<AlertChoice>().Where(x => x.MemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.Set<MemberBlock>().Where(x => x.MemberId == m.Id || x.BlockedMemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.Set<ChatReport>().Where(x => x.ReporterMemberId == m.Id || x.AboutMemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.AiUsage.Where(x => x.MemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.ProjectMembers.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(x => x.MemberId == m.Id).ExecuteDeleteAsync(ct);
        await db.ConversationMembers.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(x => x.MemberId == m.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, (DateTimeOffset?)null).SetProperty(x => x.LastDeliveredAt, (DateTimeOffset?)null), ct);
        await db.AuditLogs.Where(a => a.WorkspaceId == m.WorkspaceId && a.ActorUserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ActorUserId, nobody.Id), ct);

        // Their name inside other people's notices and the activity log. Whole names only: "Dev" must not change "Development".
        if (user.Name.Trim() is { Length: > 1 } name)
        {
            var whole = new Regex($@"(?<![\w]){Regex.Escape(name)}(?![\w])", RegexOptions.IgnoreCase);
            foreach (var n in await db.Notifications.Where(n => n.Title.Contains(name) || n.Body.Contains(name)).ToListAsync(ct)) { n.Title = whole.Replace(n.Title, FormerName); n.Body = whole.Replace(n.Body, FormerName); }
            foreach (var a in await db.AuditLogs.Where(a => a.WorkspaceId == m.WorkspaceId && a.Details.Contains(name)).ToListAsync(ct)) a.Details = whole.Replace(a.Details, FormerName);
        }
        db.AuditLogs.Add(new AuditLog { WorkspaceId = m.WorkspaceId, Action = "privacy.erased", TargetType = "Member", TargetId = m.Id.ToString() });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Once no workspace has them any more, the account itself goes and the promised email is sent. Only for someone who asked for it.
    /// </summary>
    public async Task<bool> CloseAccountAsync(Guid userId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Users.FromSql($"""select * from "Users" where "Id" = {userId} for update""").AsNoTracking().FirstOrDefaultAsync(ct) is not { } user) return false;
        if (!await db.DataRequests.AnyAsync(r => r.UserId == userId && r.Kind == "Erasure" && r.CompletedAt == null, ct)) return false;
        // At least one workspace has carried it out, and nowhere are they still a member.
        if (!await db.Set<ErasureRequest>().IgnoreQueryFilters().AnyAsync(r => r.UserId == userId && r.DoneAt != null, ct)) return false;
        var places = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => m.UserId == userId).ToListAsync(ct);
        if (places.Any(m => m.Status == MemberStatus.Active)) return false;
        foreach (var p in places) // left earlier, or invited and never came
        {
            tenant.Set(p.WorkspaceId);
            await ForgetAsync(await db.Members.FirstAsync(m => m.Id == p.Id, ct), ct);
        }
        var now = clock.GetUtcNow();
        await db.DataRequests.Where(r => r.UserId == userId && r.CompletedAt == null).ExecuteUpdateAsync(s => s.SetProperty(r => r.CompletedAt, now).SetProperty(r => r.Status, "Done"), ct);
        await db.Set<ErasureRequest>().IgnoreQueryFilters().Where(r => r.UserId == userId && r.DoneAt == null).ExecuteDeleteAsync(ct);
        await ForgetUsersAsync([user.Id], ct);
        var (subject, html) = EmailTemplates.Erased();
        outbox.Queue(user.Email, subject, html);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>The accounts themselves, for people who are in no workspace any more.</summary>
    private async Task ForgetUsersAsync(Guid[] ids, CancellationToken ct)
    {
        foreach (var u in await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToListAsync(ct))
        {
            var codes = "%:" + u.Id.ToString("D"); // codes for confirming something end in the person's id
            await db.LoginCodes.Where(c => c.Email == u.Email || EF.Functions.Like(c.Email, codes) || EF.Functions.Like(c.Email, $"email-to:{u.Id:D}:%")).ExecuteDeleteAsync(ct);
            await db.OutboxEmails.Where(e => e.To == u.Email).ExecuteDeleteAsync(ct);
        }
        await db.RefreshTokens.Where(r => ids.Contains(r.UserId)).ExecuteDeleteAsync(ct);
        await db.SignInSessions.Where(s => ids.Contains(s.UserId)).ExecuteDeleteAsync(ct);
        await db.SignInTickets.Where(t => ids.Contains(t.UserId)).ExecuteDeleteAsync(ct);
        await db.KnownBrowsers.Where(k => ids.Contains(k.UserId)).ExecuteDeleteAsync(ct);
        await db.RecoveryCodes.Where(c => ids.Contains(c.UserId)).ExecuteDeleteAsync(ct);
        await db.SecondSteps.Where(s => ids.Contains(s.UserId)).ExecuteDeleteAsync(ct);
        await db.ConsentRecords.Where(c => ids.Contains(c.UserId)).ExecuteDeleteAsync(ct);
        await db.AuditLogs.Where(a => a.ActorUserId != null && ids.Contains(a.ActorUserId.Value)).ExecuteUpdateAsync(s => s.SetProperty(a => a.ActorUserId, (Guid?)null), ct);
        await db.Users.Where(u => ids.Contains(u.Id)).ExecuteDeleteAsync(ct);
    }

    // ---------- A whole workspace ----------
    public async Task<WorkspaceCounts> CountAsync(CancellationToken ct) => new(
        await db.Members.CountAsync(m => m.Status != MemberStatus.Removed, ct), await db.Projects.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(ct), await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(ct),
        await db.Messages.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(m => m.DeletedAt == null, ct), await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(a => a.Size > 0, ct),
        await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).SumAsync(a => a.Size, ct));

    /// <summary>Every table with a WorkspaceId, those that point at others first. Read from the model, so a table added later is never forgotten.</summary>
    public static List<IEntityType> Tables(IModel model)
    {
        var left = model.GetEntityTypes().Where(t => t.FindProperty("WorkspaceId") is not null && !Kept.Contains(t.ClrType)).ToList();
        var order = new List<IEntityType>();
        while (left.Count > 0)
        {
            var next = left.Where(t => !left.Any(o => o != t && o.GetForeignKeys().Any(f => f.PrincipalEntityType == t))).ToList();
            if (next.Count == 0) throw new InvalidOperationException("The tables point at each other in a circle.");
            order.AddRange(next); left.RemoveAll(next.Contains);
        }
        return order;
    }

    /// <summary>Deletes a closed workspace whose time is over: files, rows, its key, and the accounts of people who were only here.</summary>
    public async Task<bool> DeleteWorkspaceAsync(Guid id, CancellationToken ct)
    {
        if (id == Guid.Empty) return false;
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Set<WorkspaceClosure>().IgnoreQueryFilters().Where(c => c.WorkspaceId == id && c.DeleteAfter <= now).ExecuteDeleteAsync(ct) != 1) return false;
        // Both have to agree: opened again by support without the closing note being cleared means it stays.
        if (await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id && w.SuspendedAt != null && w.SuspendedReason == ClosedReason, ct) is not { } ws) return false;
        tenant.Set(id);
        var people = await db.Members.AsNoTracking().Select(m => new { m.UserId, m.User!.Email, Owner = m.Role == MemberRole.Owner && m.Status == MemberStatus.Active }).ToListAsync(ct);
        var ids = people.Select(p => p.UserId).ToList();
        var elsewhere = await db.Members.IgnoreQueryFilters().Where(m => m.WorkspaceId != id && ids.Contains(m.UserId)).Select(m => m.UserId).ToListAsync(ct);
        await blobs.DeleteWorkspaceAsync(id, ct);
        foreach (var t in Tables(db.Model))
        {
            var store = StoreObjectIdentifier.Table(t.GetTableName()!, t.GetSchema());
            // Both names come from our own model, never from a request.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"delete from \"{store.Name}\" where \"{t.FindProperty("WorkspaceId")!.GetColumnName(store)}\" = {{0}}", [id], ct);
#pragma warning restore EF1002
        }
        await db.Workspaces.Where(w => w.Id == id).ExecuteDeleteAsync(ct);
        var alone = ids.Except(elsewhere).ToArray();
        await db.DataRequests.Where(r => alone.Contains(r.UserId) && r.CompletedAt == null).ExecuteUpdateAsync(s => s.SetProperty(r => r.CompletedAt, now).SetProperty(r => r.Status, "Done"), ct);
        await ForgetUsersAsync(alone, ct);
        foreach (var to in people.Where(p => p.Owner).Select(p => p.Email)) { var (subject, html) = EmailTemplates.WorkspaceDeleted(ws.Name); outbox.Queue(to, subject, html); }
        db.AuditLogs.Add(new AuditLog { Action = "platform.workspace_deleted", TargetType = "Workspace", TargetId = id.ToString(), Details = $"{people.Count} people" });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // ---------- Once a day ----------
    public static async Task<int> RunDueAsync(IServiceScopeFactory scopes, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var n = 0;
        async Task<T> Read<T>(Func<AppDbContext, Task<T>> read) { using var s = scopes.CreateScope(); return await read(s.ServiceProvider.GetRequiredService<AppDbContext>()); }
        // Each in its own scope and transaction, so one that fails is undone and doesn't hold up the rest.
        async Task Each(Guid id, string what, Func<Erasure, Task<bool>> act)
        {
            try { using var s = scopes.CreateScope(); if (await act(s.ServiceProvider.GetRequiredService<Erasure>())) { n++; log.LogInformation("{What} {Id} carried out", what, id); } }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogError(ex, "{What} {Id} failed and was undone", what, id); }
        }
        foreach (var id in await Read(db => db.Set<ErasureRequest>().IgnoreQueryFilters().Where(r => r.DoneAt == null && r.ApprovedAt != null && r.EraseAfter <= now).Select(r => r.Id).ToListAsync(ct))) await Each(id, "Erasure", e => e.EraseAsync(id, ct));
        foreach (var id in await Read(db => db.DataRequests.Where(r => r.Kind == "Erasure" && r.CompletedAt == null).Select(r => r.UserId).Distinct().ToListAsync(ct))) await Each(id, "Account deletion", e => e.CloseAccountAsync(id, ct));
        foreach (var id in await Read(db => db.Set<WorkspaceClosure>().IgnoreQueryFilters().Where(c => c.DeleteAfter <= now).Select(c => c.WorkspaceId).ToListAsync(ct))) await Each(id, "Workspace deletion", e => e.DeleteWorkspaceAsync(id, ct));
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Erasure>().RemindAsync(ct);
        return n;
    }

    /// <summary>One reminder a week before a closed workspace is deleted, to everyone who could still open it.</summary>
    private async Task RemindAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var soon = now.AddDays(7);
        foreach (var c in await db.Set<WorkspaceClosure>().IgnoreQueryFilters().AsNoTracking().Where(c => c.RemindedAt == null && c.DeleteAfter <= soon && c.DeleteAfter > now).ToListAsync(ct))
        {
            if (await db.Set<WorkspaceClosure>().IgnoreQueryFilters().Where(x => x.WorkspaceId == c.WorkspaceId && x.RemindedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.RemindedAt, now), ct) == 0) continue;
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == c.WorkspaceId, ct);
            foreach (var to in await db.Members.IgnoreQueryFilters().Where(m => m.WorkspaceId == ws.Id && m.Role == MemberRole.Owner && m.Status == MemberStatus.Active).Select(m => m.User!.Email).ToListAsync(ct))
            { var (subject, html) = EmailTemplates.WorkspaceClosed(ws.Name, WorkCalendar.LocalDate(ws, c.DeleteAfter), links.App, reminder: true); outbox.Queue(to, subject, html); }
        }
        await db.SaveChangesAsync(ct);
    }
}
