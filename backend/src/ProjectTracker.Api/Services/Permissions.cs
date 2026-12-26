using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

/// <summary>One switch. Default: the lowest role that has it unless the workspace changed it. Lowest: roles below can never have it.</summary>
public sealed record PermInfo(string Key, string Group, string Label, string Hint, MemberRole Default, MemberRole Lowest = MemberRole.Member, bool Fixed = false);

/// <summary>
/// The one place that says what a role may do. Owners can do everything. Two rules come on top of the switches: a project's lead
/// can always run that project, and a manager can always see and approve the hours and leave of the people below them.
/// </summary>
public static class Perm
{
    public const string CreateProjects = "projects.create", EditProjects = "projects.edit", ArchiveProjects = "projects.archive",
        CreateTasks = "tasks.create", Assign = "tasks.assign", EditTasks = "tasks.edit", DeleteTasks = "tasks.delete",
        SeeHours = "hours.see", ApproveTimesheets = "timesheets.approve", ApproveLeave = "leave.approve",
        Invite = "people.invite", ManagePeople = "people.manage", ManagePlaces = "places.manage",
        SeeReport = "report.see", Export = "data.export", Calls = "calls.start", UseAi = "ai.use", Billing = "billing.manage", Settings = "workspace.settings";

    public static readonly PermInfo[] All =
    [
        new(CreateProjects, "Projects", "Create projects", "Start a new project and choose who is on it.", MemberRole.Lead),
        new(EditProjects, "Projects", "Edit any project", "Change name, dates, budget, team and who can see it. A project's lead can always edit their own.", MemberRole.Admin),
        new(ArchiveProjects, "Projects", "Archive any project", "Hide a finished project, or bring it back. A project's lead can always archive their own.", MemberRole.Admin),
        new(CreateTasks, "Tasks", "Create tasks", "Add tasks to the projects they can see.", MemberRole.Guest, MemberRole.Guest),
        new(Assign, "Tasks", "Give tasks to others", "Without this, people can only take tasks themselves.", MemberRole.Member, MemberRole.Guest),
        new(EditTasks, "Tasks", "Edit other people's tasks", "Everyone can always edit tasks they created or were given.", MemberRole.Lead, MemberRole.Guest),
        new(DeleteTasks, "Tasks", "Delete other people's tasks", "Everyone can always delete tasks they created.", MemberRole.Lead),
        new(SeeHours, "Hours and time off", "See everyone's hours", "Managers see their own team's hours without this.", MemberRole.Admin),
        new(ApproveTimesheets, "Hours and time off", "Approve anyone's timesheet", "Managers approve their own team without this.", MemberRole.Admin),
        new(ApproveLeave, "Hours and time off", "Approve anyone's time off", "Managers approve their own team without this.", MemberRole.Admin),
        new(Invite, "People", "Invite people", "Send invitations, with a role up to their own.", MemberRole.Admin),
        new(ManagePeople, "People", "Manage people and their roles", "Change role, manager, team and hours, and remove people. Never anyone above them.", MemberRole.Admin),
        new(ManagePlaces, "People", "Manage teams, offices and holidays", "Add or remove teams, offices and days off.", MemberRole.Admin),
        new(SeeReport, "Reports and tools", "Open the weekly report", "They only ever see hours they may see.", MemberRole.Member),
        new(Export, "Reports and tools", "Download hours as a file", "A spreadsheet with the hours they may see.", MemberRole.Member),
        new(Calls, "Reports and tools", "Start calls and group chats", "Everyone can always answer a call and write in their chats.", MemberRole.Member, MemberRole.Guest),
        new(UseAi, "Reports and tools", "Use the assistant", "Only when the assistant is on for the workspace.", MemberRole.Member),
        new(Settings, "Workspace", "Change workspace settings", "Name, work days, weekly report and the assistant.", MemberRole.Admin),
        new(Billing, "Workspace", "Manage plan and billing", "Always owners and admins, because it spends money.", MemberRole.Admin, MemberRole.Admin, Fixed: true),
    ];
    private static readonly Dictionary<string, PermInfo> ByKey = All.ToDictionary(p => p.Key);
    public static readonly MemberRole[] Roles = [MemberRole.Owner, MemberRole.Admin, MemberRole.Lead, MemberRole.Member, MemberRole.Guest];

    public static string Meaning(MemberRole role) => role switch
    {
        MemberRole.Owner => "Can do everything, and decides what admins can do.",
        MemberRole.Admin => "Runs the workspace: people, settings and every project.",
        MemberRole.Lead => "Creates projects and looks after everyone's tasks.",
        MemberRole.Member => "Works on tasks, logs time and asks for time off.",
        _ => "Someone from outside. Sees only the projects they were added to.",
    };

    // ---------- What a workspace changed ----------
    // Only differences are stored, so a workspace that never touched this follows the defaults. "Managers" holds what managers may do for their line.
    private const string Managers = "Managers", EditLine = "edit";
    private static readonly ConcurrentDictionary<string, Dictionary<string, Dictionary<string, bool>>> Read = new();
    private static readonly Dictionary<string, Dictionary<string, bool>> None = [];
    private static Dictionary<string, Dictionary<string, bool>> Changes(Workspace ws)
    {
        if (ws.RolePermissions.Length == 0) return None;
        if (Read.Count > 2000) Read.Clear();
        return Read.GetOrAdd(ws.RolePermissions, s => JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, bool>>>(s) ?? []);
    }

    public static bool Has(Workspace ws, MemberRole role, string key)
    {
        if (role == MemberRole.Owner) return true;
        var p = ByKey[key];
        if (role < p.Lowest) return false;
        if (!p.Fixed && Changes(ws).TryGetValue(role.ToString(), out var r) && r.TryGetValue(key, out var on)) return on;
        // "Everyone sees everyone's hours" under Settings, General is the same switch for leads and members.
        return role >= p.Default || key == SeeHours && ws.HoursVisibility == HoursVisibility.Everyone;
    }

    public static string[] For(Workspace ws, MemberRole role) => [.. All.Where(p => Has(ws, role, p.Key)).Select(p => p.Key)];

    /// <summary>May managers change the job title and weekly hours of people below them?</summary>
    public static bool ManagersEditLine(Workspace ws) => Changes(ws).TryGetValue(Managers, out var m) && m.GetValueOrDefault(EditLine);

    /// <summary>Stores the wanted switches as differences from the defaults. Roles that aren't named stay as they are.</summary>
    public static void Save(Workspace ws, IReadOnlyDictionary<MemberRole, HashSet<string>> wanted, bool managersSeeHours, bool managersEditLine)
    {
        var now = Roles.Where(r => r != MemberRole.Owner).ToDictionary(r => r, r => wanted.GetValueOrDefault(r) ?? [.. For(ws, r)]);
        // One truth for hours: leads and members both on is the "Everyone" setting, so the older switch on the General page stays right.
        ws.HoursVisibility = now[MemberRole.Lead].Contains(SeeHours) && now[MemberRole.Member].Contains(SeeHours) ? HoursVisibility.Everyone
            : managersSeeHours ? HoursVisibility.ManagersSeeTeam : HoursVisibility.AdminsOnly;
        var stored = new SortedDictionary<string, SortedDictionary<string, bool>>();
        ws.RolePermissions = "";
        foreach (var (role, keys) in now)
        {
            var diff = new SortedDictionary<string, bool>();
            foreach (var p in All.Where(p => !p.Fixed && role >= p.Lowest))
                if (keys.Contains(p.Key) != Has(ws, role, p.Key)) diff[p.Key] = keys.Contains(p.Key);
            if (diff.Count > 0) stored[role.ToString()] = diff;
        }
        if (managersEditLine) stored[Managers] = new() { [EditLine] = true };
        if (stored.Count > 0) ws.RolePermissions = JsonSerializer.Serialize(stored);
    }

    /// <summary>The older setting on the General page was changed: it wins over the switch it stands for.</summary>
    public static void HoursSettingChanged(Workspace ws)
    {
        var c = Changes(ws).ToDictionary(x => x.Key, x => x.Key is "Lead" or "Member" ? x.Value.Where(y => y.Key != SeeHours).ToDictionary() : x.Value)
            .Where(x => x.Value.Count > 0).OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary();
        ws.RolePermissions = c.Count == 0 ? "" : JsonSerializer.Serialize(c);
    }

    // ---------- Ready-made sets ----------
    public static object[] Presets()
    {
        static Dictionary<string, string[]> Set(Func<PermInfo, MemberRole, bool> on) =>
            Roles.Where(r => r != MemberRole.Owner).ToDictionary(r => r.ToString(), r => All.Where(p => r >= p.Lowest && on(p, r)).Select(p => p.Key).ToArray());
        string[] openMember = [CreateProjects, EditTasks, SeeHours], openLead = [EditProjects, ArchiveProjects, SeeHours, Invite, ManagePlaces];
        string[] strictMember = [Assign, SeeReport, Export], strictLead = [DeleteTasks, Export], strictGuest = [CreateTasks];
        return
        [
            new { key = "open", name = "Open team", about = "Small teams that trust each other. Everyone can start projects and see everyone's hours.", managersSeeHours = true, projects = "Everyone",
                roles = Set((p, r) => r >= p.Default || r == MemberRole.Lead && (openLead.Contains(p.Key) || openMember.Contains(p.Key)) || r == MemberRole.Member && openMember.Contains(p.Key)) },
            new { key = "balanced", name = "Balanced", about = "What we recommend, and how every workspace starts. Leads run projects, admins run the workspace.", managersSeeHours = true, projects = "Everyone",
                roles = Set((p, r) => r >= p.Default) },
            new { key = "strict", name = "Strict", about = "Larger companies and client work. People do their own work; new projects are for their team only.", managersSeeHours = true, projects = "Team",
                roles = Set((p, r) => r >= p.Default && !(r == MemberRole.Lead && strictLead.Contains(p.Key)) && !(r == MemberRole.Member && strictMember.Contains(p.Key)) && !(r == MemberRole.Guest && strictGuest.Contains(p.Key))) },
        ];
    }

    /// <summary>A refusal people can act on. The app shows who to ask.</summary>
    public static IResult Denied(string key) => Results.Problem(DeniedText(key), statusCode: 403, title: "NOT_ALLOWED");
    public static string DeniedText(string key) => $"Your role doesn't include this: {ByKey[key].Label.ToLowerInvariant()}. Ask an owner or admin of your workspace.";
    public static IResult? Refuse(this CurrentMember me, string key) => me.Can(key) ? null : Denied(key);
}

/// <summary>Who may see a team-only project.</summary>
public static class ProjectAccess
{
    public static bool CanSee(Member m, ProjectVisibility visibility, Guid? leadId, IReadOnlyCollection<Guid> team, IReadOnlyCollection<Member> all)
    {
        if (m.Role >= MemberRole.Admin || leadId == m.Id || team.Contains(m.Id)) return true;
        if (m.Role == MemberRole.Guest) return false; // guests need to be added, whatever the project says
        if (visibility == ProjectVisibility.Everyone) return true;
        var below = OrgChart.Below(all.Where(x => x.Status != MemberStatus.Removed), m.Id); // whoever left opens no doors for their manager
        return leadId is { } l && below.Contains(l) || team.Any(below.Contains);
    }

    /// <summary>Everyone (still here) who may see this project. For deciding whom to tell.</summary>
    public static async Task<HashSet<Guid>> WhoSeesAsync(AppDbContext db, Guid projectId, CancellationToken ct)
    {
        var p = await db.Projects.IgnoreQueryFilters(AppDbContext.AlsoHidden).AsNoTracking().Where(x => x.Id == projectId)
            .Select(x => new { x.Visibility, x.LeadMemberId, Team = x.Members.Select(m => m.MemberId).ToList() }).FirstOrDefaultAsync(ct);
        if (p is null) return [];
        var all = await db.Members.AsNoTracking().Where(m => m.Status != MemberStatus.Removed).ToListAsync(ct);
        return all.Where(m => CanSee(m, p.Visibility, p.LeadMemberId, p.Team, all)).Select(m => m.Id).ToHashSet();
    }

    /// <summary>For emails written in the background: only the tasks this person may open. The projects must come with their members.</summary>
    public static List<TaskItem> Seen(Member m, IEnumerable<TaskItem> tasks, IReadOnlyCollection<Member> all) =>
        [.. tasks.Where(t => CanSee(m, t.Project!.Visibility, t.Project.LeadMemberId, [.. t.Project.Members.Select(x => x.MemberId)], all))];
}

/// <summary>Fills in, once per request, what the person asking may not see and whom they stand in for.</summary>
public static class Viewer
{
    public static async Task LoadAsync(AppDbContext db, TenantContext tenant, Member me, Workspace ws, TimeProvider clock, CancellationToken ct)
    {
        tenant.Hide([], []);
        if (me.Role != MemberRole.Guest)
        {
            var today = WorkCalendar.Today(ws, clock);
            me.StandsInFor = await db.Members.AsNoTracking().Where(m => m.BackupApproverMemberId == me.Id && m.Status == MemberStatus.Active
                    && db.LeaveRequests.Any(l => l.MemberId == m.Id && l.Status == LeaveStatus.Approved && l.Type != LeaveType.WorkFromHome && l.StartDate <= today && l.EndDate >= today))
                .Select(m => m.Id).ToListAsync(ct);
        }
        await HideAsync(db, tenant, me, ct);
    }

    /// <summary>Also used by the weekly email, which writes one report per reader.</summary>
    public static async Task HideAsync(AppDbContext db, TenantContext tenant, Member me, CancellationToken ct)
    {
        tenant.Hide([], []);
        if (me.Role >= MemberRole.Admin) return;
        var guest = me.Role == MemberRole.Guest;
        var closed = await db.Projects.AsNoTracking()
            .Where(p => (guest || p.Visibility == ProjectVisibility.Team) && p.LeadMemberId != me.Id && p.Members.All(m => m.MemberId != me.Id))
            .Select(p => new { p.Id, p.LeadMemberId, Team = p.Members.Select(m => m.MemberId).ToList() }).ToListAsync(ct);
        if (closed.Count == 0) return;
        if (!guest)
        {
            var below = OrgChart.Below(await db.Members.AsNoTracking().Where(m => m.Status != MemberStatus.Removed).ToListAsync(ct), me.Id);
            closed.RemoveAll(p => p.LeadMemberId is { } l && below.Contains(l) || p.Team.Any(below.Contains));
        }
        var ids = closed.Select(p => p.Id).ToArray();
        tenant.Hide(ids, await db.Conversations.Where(c => c.ProjectId != null && ids.Contains(c.ProjectId.Value)).Select(c => c.Id).ToArrayAsync(ct));
    }

    /// <summary>
    /// The person's notices, without those about something they can no longer open or decide: their titles say what is in it. A notice says itself
    /// which project, chat and person it is about. One that points somewhere without saying so (from before that) stays hidden.
    /// </summary>
    public static async Task<IQueryable<Notification>> NoticesAsync(AppDbContext db, CurrentMember me, CancellationToken ct)
    {
        var (id, hidden) = (me.Id, db.HiddenProjects);
        var q = db.Notifications.AsNoTracking().Where(n => n.RecipientMemberId == id && n.ClearedAt == null
            && (n.ProjectId == null ? !n.Link.StartsWith("/tasks/") && !n.Link.Contains("project=") : !hidden.Contains(n.ProjectId.Value))
            && (n.ConversationId == null ? !n.Link.Contains("?c=") : db.ConversationMembers.Any(c => c.ConversationId == n.ConversationId && c.MemberId == id)));
        if (me.Can(Perm.ApproveTimesheets) && me.Can(Perm.ApproveLeave) || !await q.AnyAsync(n => n.Kind == "approve-timesheet" || n.Kind == "approve-leave" || n.Kind == "leave-cancelled", ct)) return q;
        // Someone's hours and time off: only while this person decides about them.
        var all = await db.Members.AsNoTracking().ToListAsync(ct);
        var sheets = ApprovalRouter.CanApprove(me.Workspace!, me.Member!, all, Perm.ApproveTimesheets).ToList();
        var leave = ApprovalRouter.CanApprove(me.Workspace!, me.Member!, all, Perm.ApproveLeave).ToList();
        var staff = !me.IsGuest;
        return q.Where(n => n.Kind == "approve-timesheet" ? n.AboutMemberId != null && (sheets.Contains(n.AboutMemberId.Value) || staff && db.Timesheets.Any(s => s.MemberId == n.AboutMemberId && s.ReviewerMemberId == id && s.Status == TimesheetStatus.Submitted))
            : n.Kind == "approve-leave" || n.Kind == "leave-cancelled" ? n.AboutMemberId != null && (leave.Contains(n.AboutMemberId.Value) || staff && db.LeaveRequests.Any(l => l.MemberId == n.AboutMemberId && l.ApproverMemberId == id && l.Status == LeaveStatus.Pending))
            : true);
    }

    /// <summary>What to call everybody. Of someone who hasn't accepted yet only the address is known here, and guests aren't told that either.</summary>
    public static Task<Dictionary<Guid, string>> NamesAsync(AppDbContext db, CurrentMember me, CancellationToken ct)
    {
        var guest = me.IsGuest;
        return db.Members.AsNoTracking().Select(m => new { m.Id, Name = !m.NameHidden || m.Status == MemberStatus.Active ? m.User!.Name : guest ? Member.NotJoined : m.User!.Email }).ToDictionaryAsync(m => m.Id, m => m.Name, ct);
    }

    /// <summary>The people a guest may know about: those on their projects and in their chats, and whoever approves for them. Null means everyone.</summary>
    public static async Task<HashSet<Guid>?> KnownPeopleAsync(AppDbContext db, CurrentMember me, CancellationToken ct)
    {
        if (!me.IsGuest) return null;
        var ids = new HashSet<Guid> { me.Id };
        if (me.Member!.ReportsToMemberId is { } boss) ids.Add(boss);
        ids.UnionWith(await db.ProjectMembers.Select(m => m.MemberId).ToListAsync(ct));
        ids.UnionWith(await db.Projects.Where(p => p.LeadMemberId != null).Select(p => p.LeadMemberId!.Value).ToListAsync(ct));
        ids.UnionWith(await db.Tasks.Select(t => t.CreatedByMemberId).Distinct().ToListAsync(ct));
        ids.UnionWith(await db.Tasks.Where(t => t.AssigneeMemberId != null).Select(t => t.AssigneeMemberId!.Value).Distinct().ToListAsync(ct));
        ids.UnionWith(await db.ConversationMembers.Where(c => db.ConversationMembers.Any(x => x.ConversationId == c.ConversationId && x.MemberId == me.Id)).Select(c => c.MemberId).ToListAsync(ct));
        return ids;
    }
}

/// <summary>
/// Which open connections listen to which chat, so someone who loses access stops receiving at once and not when they next reload.
/// Kept per server; with several servers the others notice when the person's page reconnects.
/// </summary>
public static class LiveChats
{
    private static readonly ConcurrentDictionary<(string Connection, Guid Chat), (Guid Workspace, Guid Member)> Open = new();
    public static void Joined(string connection, Guid workspace, Guid member, Guid chat) => Open[(connection, chat)] = (workspace, member);
    public static void Closed(string connection, Guid chat) => Open.TryRemove((connection, chat), out _);
    public static void Closed(string connection) { foreach (var o in Open.Keys.Where(o => o.Connection == connection)) Open.TryRemove(o, out _); }
    public static bool IsOpen(string connection, Guid chat) => Open.ContainsKey((connection, chat));
    /// <summary>The chats one person has open, by connection.</summary>
    public static List<(string Connection, Guid Chat)> Of(Guid member) => [.. Open.Where(o => o.Value.Member == member).Select(o => o.Key)];

    /// <summary>Call after saving anything that can take access away: a project's team or visibility, a role, a reporting line, a removal.</summary>
    public static async Task RecheckAsync(AppDbContext db, IHubContext<ChatHub> hub, Guid workspace, CancellationToken ct)
    {
        var open = Open.Where(o => o.Value.Workspace == workspace).ToList();
        if (open.Count == 0) return;
        var chats = open.Select(o => o.Key.Chat).Distinct().ToList();
        var rows = await db.Conversations.IgnoreQueryFilters(AppDbContext.AlsoHidden).AsNoTracking().Where(c => chats.Contains(c.Id))
            .Select(c => new { c.Id, c.ProjectId, Members = c.Members.Select(m => m.MemberId).ToList() }).ToListAsync(ct);
        var here = await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active).Select(m => m.Id).ToListAsync(ct);
        foreach (var c in rows)
        {
            var allowed = c.Members.Intersect(here).ToHashSet();
            if (c.ProjectId is { } p) allowed.IntersectWith(await ProjectAccess.WhoSeesAsync(db, p, ct));
            foreach (var o in open.Where(o => o.Key.Chat == c.Id && !allowed.Contains(o.Value.Member)))
            {
                await hub.Groups.RemoveFromGroupAsync(o.Key.Connection, c.Id.ToString(), ct);
                await hub.Groups.RemoveFromGroupAsync(o.Key.Connection, Receipts.Room(c.Id), ct);
                Closed(o.Key.Connection, c.Id);
            }
        }
    }
}

/// <summary>The live connections each person has open, so they can be ended. Per server, like <see cref="LiveChats"/>.</summary>
public static class LiveConnections
{
    private static readonly ConcurrentDictionary<string, (Guid Member, HubCallerContext Context)> Open = new();
    public static void Add(Guid member, HubCallerContext context) => Open[context.ConnectionId] = (member, context);
    public static void Gone(string connection) => Open.TryRemove(connection, out _);
    /// <summary>After saving that someone left or has another role. Pages of people who are still here connect again by themselves, as who they are now.</summary>
    public static void End(params Guid[] members)
    {
        foreach (var o in Open.Values.Where(o => members.Contains(o.Member)).ToList()) o.Context.Abort();
    }
}

/// <summary>Changes to who runs a workspace wait for each other, so two at the same moment can't leave it without an owner.</summary>
public static class PeopleTurn
{
    /// <summary>Call inside a transaction, before any check. Reads the person asking again. False: they aren't here any more.</summary>
    public static async Task<bool> TakeAsync(AppDbContext db, CurrentMember me, CancellationToken ct)
    {
        await LockAsync(db, me.WorkspaceId, ct);
        if (await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.Id == me.Id && m.Status == MemberStatus.Active, ct) is not { } now) return false;
        now.StandsInFor = me.Member!.StandsInFor;
        me.Member = now;
        me.Workspace = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == now.WorkspaceId, ct);
        return true;
    }
    public static Task LockAsync(AppDbContext db, Guid workspace, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""select 1 from "Workspaces" where "Id" = {workspace} for no key update""", ct);
}
