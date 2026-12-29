using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

/// <summary>
/// Brings workspaces over from the earlier Project Tracker (another database on the same server). Run once from the command line:
/// "import-earlier check" does everything and then undoes it, "import-earlier run" keeps it. A workspace is written whole or not at all,
/// keeps its ids, and is skipped when it is already here. People arrive as invited, so they get no email until they sign in themselves.
/// </summary>
public sealed class EarlierImport(IServiceScopeFactory scopes, NpgsqlDataSource old, bool write, Action<string> say)
{
    private sealed class Row(Dictionary<string, object?> v)
    {
        public Guid Id(string c) => (Guid)v[c]!;
        public Guid? IdOrNull(string c) => v[c] as Guid?;
        public string Text(string c) => v[c] as string ?? "";
        public int Int(string c) => Convert.ToInt32(v[c] ?? 0);
        public int? IntOrNull(string c) => v[c] is null ? null : Convert.ToInt32(v[c]);
        public decimal? Number(string c) => v[c] is null ? null : Convert.ToDecimal(v[c]);
        public bool Bool(string c) => v[c] is true;
        public DateOnly? Date(string c) => v[c] is DateOnly d ? d : v[c] is DateTime t ? DateOnly.FromDateTime(t) : null;
        public TimeOnly? DueTime() => v["DueTime"] is TimeOnly o ? o : v["DueTime"] is TimeSpan s ? TimeOnly.FromTimeSpan(s) : null;
        public DateTimeOffset? Time(string c) => v[c] is DateTime t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null;
    }

    private async Task<List<Row>> ReadAsync(string sql, Guid? tenant, CancellationToken ct)
    {
        await using var cmd = old.CreateCommand(sql);
        if (tenant is { } t) cmd.Parameters.AddWithValue("t", t);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<Row>();
        while (await r.ReadAsync(ct))
        {
            var d = new Dictionary<string, object?>();
            for (var i = 0; i < r.FieldCount; i++) d[r.GetName(i)] = await r.IsDBNullAsync(i, ct) ? null : r.GetValue(i);
            rows.Add(new Row(d));
        }
        return rows;
    }

    /// <summary>All text there was plain text, so tags in it are what someone typed and stay. Only the hidden ids behind @names go.</summary>
    public static string Plain(string s, int max = int.MaxValue) =>
        Validation.Clean(Regex.Replace(s, @"@\[([^\]\n]{1,100})\]\([0-9a-fA-F-]{36}\)", "@$1"), max, multiline: true);

    // What has no place in the new app (or, for files, isn't in the database). Counted at the end, so nobody is surprised later.
    private static readonly string[] NotMoved = ["Notes", "Attachments", "WorkItemAttachments", "ChatAttachments", "ChatReactions", "ChatPolls", "Milestones", "Sprints", "TaskLabels", "Documents", "ProjectMeetings", "WorkspaceMeetings"];

    public async Task<bool> RunAsync(CancellationToken ct)
    {
        // Everything somebody put something in. The order matters: a person who is in several workspaces lands in the one written first.
        const string Live = """
            (exists (select 1 from "WorkItems" x where x."TenantId" = t."Id" and not x."IsDeleted") or exists (select 1 from "Projects" x where x."TenantId" = t."Id" and not x."IsDeleted")
             or exists (select 1 from "ChatMessages" x where x."TenantId" = t."Id" and x."Kind" = 'User' and x."DeletedAt" is null) or exists (select 1 from "TimeEntries" x where x."TenantId" = t."Id" and x."Minutes" > 0)
             or exists (select 1 from "PlannedLeaves" x where x."TenantId" = t."Id" and not x."IsDeleted") or exists (select 1 from "Holidays" x where x."TenantId" = t."Id"))
            """;
        var tenants = await ReadAsync($"""
            select t.* from "Tenants" t where not t."IsDeleted" and {Live}
            order by t."Type" = 'Personal', (select count(*) from "Projects" p where p."TenantId" = t."Id" and not p."IsDeleted") desc, t."CreatedAt"
            """, null, ct);
        var ok = true; var done = new List<string>();
        foreach (var t in tenants)
        {
            try { done.Add(await OneAsync(t, ct)); }
            catch (Exception ex) { ok = false; say($"FAILED {t.Text("Name")}: {ex.GetBaseException().Message}. Nothing of this workspace was written."); }
        }
        foreach (var g in (await ReadAsync($"""select t."Name", t."Type", t."IsDeleted" from "Tenants" t where t."IsDeleted" or not {Live} order by t."Name" """, null, ct))
                .GroupBy(x => x.Bool("IsDeleted") ? "deleted there" : "empty: no projects, tasks, messages, hours, leave or holidays"))
            say($"Skipped workspaces, {g.Key}: {g.Count()} ({string.Join(", ", g.Select(x => x.Text("Type") == "Personal" ? "personal " + x.Text("Name") : x.Text("Name")))}).");
        var left = new List<string>();
        foreach (var table in NotMoved)
            if ((await ReadAsync($"""select to_regclass('public."{table}"') is not null as here""", null, ct))[0].Bool("here")
                && (await ReadAsync($"""select count(*) as n from "{table}" """, null, ct))[0].Int("n") is > 0 and var n) left.Add($"{table} {n}");
        if (left.Count > 0) say($"Stays in the earlier database only: {string.Join(", ", left)}.");
        say(ok ? $"{(write ? "IMPORT" : "CHECK")} finished: {string.Join(", ", done.GroupBy(x => x).Select(g => $"{g.Count()} {g.Key}"))}." : "Finished with problems, see above.");
        return ok;
    }

    private async Task<string> OneAsync(Row t, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var cipher = sp.GetRequiredService<IFieldCipher>();
        var ws = t.Id("Id");
        sp.GetRequiredService<TenantContext>().Set(ws);
        if (await db.Workspaces.AnyAsync(w => w.Id == ws, ct)) { say($"{t.Text("Name")}: already here, skipped."); return "already here"; }
        var skipped = new List<(string reason, int count)>(); // everything that doesn't come over, for the report
        void Skip(string reason, int count = 1) { if (count > 0) skipped.Add((reason, count)); }

        Task<List<Row>> Of(string table, string where = "true", string order = "\"CreatedAt\"") => ReadAsync($"select * from \"{table}\" where \"TenantId\" = @t and ({where}) order by {order}", ws, ct);
        var oldMembers = await Of("TenantMembers");
        var users = (await ReadAsync("""select "Id","Email","DisplayName","CreatedAt","IsActive" from "Users" """, null, ct)).ToDictionary(u => u.Id("Id"));
        var owner = t.IdOrNull("OwnerUserId") is { } o && users.TryGetValue(o, out var ou) ? ou.Text("DisplayName") : "";
        var name = t.Text("Type") == "Personal" && owner.Length > 0 ? $"{owner}'s workspace" : t.Text("Name");
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        db.Workspaces.Add(new Workspace
        {
            Id = ws, Name = Validation.Clean(name, 120), CreatedAt = t.Time("CreatedAt") ?? DateTimeOffset.UtcNow,
            TimeZone = TimeZoneInfo.TryFindSystemTimeZoneById(t.Text("TimeZone"), out _) && t.Text("TimeZone").Contains('/') ? t.Text("TimeZone") : "Asia/Kolkata",
            SuspendedAt = t.Text("Status") == "Suspended" ? DateTimeOffset.UtcNow : null, SuspendedReason = t.Text("Status") == "Suspended" ? "Was suspended in the earlier Project Tracker" : "",
            BillingName = Validation.Clean(t.Text("BillingName"), 160),
        });

        // ---------- People ----------
        string[] colors = ["#CDBEFF", "#FFD54A", "#8DE5BE", "#F7A8D0", "#FF8A65"];
        var members = new Dictionary<Guid, Member>(); // by the earlier user id
        async Task<Member?> PersonAsync(Guid? userId, Row? m)
        {
            if (userId is not { } id || !users.TryGetValue(id, out var u)) return null;
            if (members.TryGetValue(id, out var known)) return known;
            var email = LoginCodeService.Normalize(u.Text("Email"));
            var user = db.Users.Local.FirstOrDefault(x => x.Email == email) ?? await db.Users.FirstOrDefaultAsync(x => x.Email == email, ct);
            if (user is null) db.Users.Add(user = new User { Email = email, Name = Validation.Clean(u.Text("DisplayName"), 120) is { Length: > 0 } n ? n : email.Split('@')[0], CreatedAt = u.Time("CreatedAt") ?? DateTimeOffset.UtcNow });
            // Not a member there any more, but named on old work: kept as removed, so the work still says who did it. Guests saw only
            // their own projects there; a member here sees every project, so an admin decides whether to invite them again.
            var inside = m is not null && m.Text("Status") == "Active" && m.Text("Role") != "Guest" && u.Bool("IsActive");
            var member = new Member
            {
                WorkspaceId = ws, UserId = user.Id, AvatarColor = colors[members.Count % colors.Length],
                Role = m?.Text("Role") switch { "Owner" => MemberRole.Owner, "Admin" => MemberRole.Admin, "Manager" => MemberRole.Lead, _ => MemberRole.Member },
                Status = inside ? MemberStatus.Invited : MemberStatus.Removed,
                WeeklyHours = m?.IntOrNull("WeeklyCapacityMinutes") is { } min and > 0 ? Math.Clamp(min / 60m, 1, 80) : 40,
            };
            db.Members.Add(member); members[id] = member;
            return member;
        }
        foreach (var m in oldMembers) await PersonAsync(m.Id("UserId"), m);
        if (members.Values.All(m => m.Status == MemberStatus.Removed)) { say($"{name}: skipped, nobody there could still sign in ({oldMembers.Count} people, all guests, suspended or switched off)."); return "skipped"; }
        // Reporting lines skip people who are gone, as removing someone does here.
        var bosses = oldMembers.ToDictionary(m => m.Id("UserId"), m => m.IdOrNull("ReportsToUserId"));
        foreach (var (id, m) in members)
        {
            var boss = bosses.GetValueOrDefault(id); var seen = new HashSet<Guid> { id };
            while (boss is { } x && seen.Add(x) && members.TryGetValue(x, out var b) && b.Status == MemberStatus.Removed) boss = bosses.GetValueOrDefault(x);
            if (boss is { } y && y != id && members.TryGetValue(y, out var up) && up.Status != MemberStatus.Removed) m.ReportsToMemberId = up.Id;
        }
        foreach (var m in members.Values) // a reporting line that goes round in a circle can't be drawn: cut it
        {
            var seen = new HashSet<Guid> { m.Id }; var at = m;
            while (at.ReportsToMemberId is { } up && members.Values.FirstOrDefault(x => x.Id == up) is { } next) { if (!seen.Add(up)) { at.ReportsToMemberId = null; break; } at = next; }
        }
        var first = (t.IdOrNull("OwnerUserId") is { } own && members.TryGetValue(own, out var om) && om.Status != MemberStatus.Removed ? om : null)
            ?? members.Values.Where(m => m.Status != MemberStatus.Removed).OrderByDescending(m => m.Role).First();
        first.Role = MemberRole.Owner; // every workspace needs one
        var teamPeople = (await Of("TeamMembers", "true", "\"IsLead\" desc, \"CreatedAt\"")).ToLookup(x => x.Id("TeamId"));
        var teams = await Of("Teams");
        foreach (var x in teams)
        {
            var made = new Team { Id = x.Id("Id"), WorkspaceId = ws, Name = Validation.Clean(x.Text("Name"), 80) is { Length: > 0 } tn ? tn : "Team", Color = colors[db.Teams.Local.Count % colors.Length] };
            foreach (var p in teamPeople[made.Id])
            {
                if (!members.TryGetValue(p.Id("UserId"), out var who) || who.Status == MemberStatus.Removed) continue;
                if (p.Bool("IsLead")) made.HeadMemberId ??= who.Id;
                who.TeamId ??= made.Id; // one team a person here
            }
            db.Teams.Add(made);
        }

        // ---------- Projects ----------
        string[] projectColors = ["#CDBEFF", "#FFD54A", "#8DE5BE", "#F7A8D0", "#FF8A65"];
        var projects = new Dictionary<Guid, Project>(); var keys = new HashSet<string>();
        string Key(string wanted)
        {
            var k = new string(wanted.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray()).TrimStart("0123456789".ToCharArray());
            if (k.Length < 2) k = "PRJ"; // keys had up to 10 letters there and are kept, so people still find "ABC-12"
            var x = k; for (var i = 2; !keys.Add(x); i++) x = k + i; return x;
        }
        var allProjects = await Of("Projects"); var oldProjects = allProjects.Where(p => !p.Bool("IsDeleted")).ToList();
        Skip("projects deleted there", allProjects.Count - oldProjects.Count);
        var projectNotes = new List<(Project project, string text)>();
        var team = (await Of("ProjectMembers")).ToLookup(x => x.Id("ProjectId"));
        foreach (var p in oldProjects)
        {
            var lead = await PersonAsync(p.IdOrNull("OwnerId"), null) is { Status: not MemberStatus.Removed } boss ? boss : first;
            var closed = p.Text("Status") is "Archived" or "Cancelled";
            // A goal here holds 300 letters. A longer description also becomes a task, whole.
            var goal = Plain(p.Text("Description")); var extra = new List<string>();
            if (goal.Length > 300) { extra.Add(goal); goal = goal[..299].TrimEnd() + "…"; }
            var project = new Project
            {
                Id = p.Id("Id"), WorkspaceId = ws, Name = Validation.Clean(p.Text("Name"), 120) is { Length: > 0 } n ? n : "Project", Key = Key(p.Text("Key")), Goal = goal,
                Color = projectColors[projects.Count % projectColors.Length], LeadMemberId = lead.Id, StartDate = p.Date("StartDate"), EndDate = p.Date("DueDate"),
                HoursBudget = p.Number("BudgetHours") is > 0 and var h ? h : null, CreatedAt = p.Time("CreatedAt") ?? DateTimeOffset.UtcNow,
                ArchivedAt = p.Time("ArchivedAt") ?? (closed ? p.Time("UpdatedAt") ?? DateTimeOffset.UtcNow : null),
            };
            var on = new HashSet<Guid> { lead.Id };
            foreach (var m in team[p.Id("Id")]) if (await PersonAsync(m.Id("UserId"), null) is { Status: not MemberStatus.Removed } pm) on.Add(pm.Id);
            if (project.EndDate < project.StartDate) { extra.Add($"Start date there: {project.StartDate:yyyy-MM-dd}, after the end date."); project.StartDate = null; } // the app refuses every later change to such a project
            if (extra.Count > 0) projectNotes.Add((project, string.Join("\n\n", extra)));
            project.Members = [.. on.Select(id => new ProjectMember { MemberId = id, WorkspaceId = ws })];
            db.Projects.Add(project); projects[project.Id] = project;
        }

        // ---------- Tasks: project tasks, issues, and work without a project ----------
        var allItems = await Of("WorkItems", "true", "case \"ItemType\" when 'Task' then 0 else 1 end, \"Number\", \"CreatedAt\"");
        var items = allItems.Where(w => !w.Bool("IsDeleted")).ToList(); Skip("tasks deleted there", allItems.Count - items.Count);
        var statuses = (await Of("WorkflowStatuses", "true", "\"Order\"")).ToDictionary(s => s.Id("Id"));
        var stages = await Of("ProjectStages", "true", "\"ProjectId\", \"Order\"");
        var stageNames = stages.ToDictionary(s => s.Id("Id"), s => s.Text("Name"));
        var tasks = new Dictionary<Guid, TaskItem>(); var used = new Dictionary<Guid, HashSet<int>>();
        Project? loose = null; int skippedItems = 0, longTexts = 0;
        int Number(Project p, int wanted)
        {
            if (!used.TryGetValue(p.Id, out var set)) used[p.Id] = set = [];
            var n = wanted > 0 && !set.Contains(wanted) ? wanted : (set.Count == 0 ? 1 : set.Max() + 1);
            set.Add(n); return n;
        }
        foreach (var w in items)
        {
            Project? project;
            // An issue, a task or an action item is part of its project and went with it. Other work only pointed at one, and stays.
            var pid = w.IdOrNull("ScopeProjectId"); var orphan = pid is { } known && !projects.ContainsKey(known);
            if (orphan && !(w.Text("ItemType") == "Work" && w.Text("Kind") == "Operational")) { skippedItems++; Skip(w.Text("ItemType") switch { "Task" => "tasks", "Issue" => "issues", _ => "action items" } + " of a deleted project"); continue; }
            if (pid is { } there && !orphan) project = projects[there];
            else
            {
                if (loose is null)
                {
                    loose = new Project { WorkspaceId = ws, Name = "General work", Key = Key("GEN"), Goal = "Work that didn't belong to a project.", Color = "#CDBEFF", LeadMemberId = first.Id, Members = [.. members.Values.Where(m => m.Status != MemberStatus.Removed).Select(m => new ProjectMember { MemberId = m.Id, WorkspaceId = ws })] };
                    db.Projects.Add(loose);
                }
                project = loose;
            }
            var cancelled = false; TaskStatus status;
            if (w.Text("ItemType") == "Task")
            {
                var s = w.IdOrNull("StatusId") is { } sid ? statuses.GetValueOrDefault(sid) : null;
                cancelled = s?.Text("Category") == "Cancelled";
                status = s?.Text("Category") switch { "Done" or "Cancelled" => TaskStatus.Done, "Active" => s.Text("Name").Contains("review", StringComparison.OrdinalIgnoreCase) ? TaskStatus.InReview : TaskStatus.InProgress, _ => TaskStatus.ToDo };
            }
            else
            {
                cancelled = w.Text("Status") == "Cancelled";
                status = w.Text("Status") switch { "Completed" or "Resolved" or "Cancelled" => TaskStatus.Done, "InProgress" => TaskStatus.InProgress, "Fixed" => TaskStatus.InReview, _ => TaskStatus.ToDo };
            }
            string text = Plain(w.Text("Description")), details = Plain(w.Text("Details"));
            var about = new List<string> { text.Length > 0 ? text : details };
            if (text.Length > 0 && details.Length > 0 && details != text) about.Add($"First version: {details}");
            if (w.Text("Status") == "OnHold") about.Add("On hold.");
            if (orphan) about.Add("The project it was linked to was deleted.");
            // A real sub-task where that is possible here: one level deep, in the same project. Otherwise a line in the text.
            var big = w.IdOrNull("ParentTaskId") is { } parent ? items.FirstOrDefault(x => x.Id("Id") == parent) : null;
            var fits = big is not null && big.Id("Id") != w.Id("Id") && !orphan && pid is not null && big.IdOrNull("ScopeProjectId") == pid && (big.IdOrNull("ParentTaskId") is not { } above || items.All(x => x.Id("Id") != above));
            if (big is not null && !fits) about.Add($"Part of: {project.Key}-{big.Int("Number")} {big.Text("Title")}");
            if (w.DueTime() is { } at) about.Add($"Due at {at:HH:mm}.");
            if (w.Date("DueDate") < w.Date("StartDate")) about.Add($"Start date there: {w.Date("StartDate"):yyyy-MM-dd}, after the due date.");
            if (w.IdOrNull("StageId") is { } st && stageNames.TryGetValue(st, out var stage)) about.Add($"Stage: {stage}");
            if (w.Text("LatestNote") is { Length: > 0 } note) about.Add($"Latest note: {Plain(note)}");
            if (w.Text("ResolutionNote") is { Length: > 0 } res) about.Add($"Resolution: {Plain(res)}");
            var created = w.Time("CreatedAt") ?? DateTimeOffset.UtcNow;
            var task = new TaskItem
            {
                Id = w.Id("Id"), WorkspaceId = ws, ProjectId = project.Id, ParentTaskId = fits ? big!.Id("Id") : null, Number = Number(project, w.Text("ItemType") == "Task" ? w.Int("Number") : 0),
                Title = Validation.Clean((cancelled ? "Cancelled: " : "") + w.Text("Title"), 300) is { Length: > 0 } title ? title : "Untitled",
                Description = string.Join("\n\n", about.Where(a => a.Length > 0)), Status = status,
                Priority = w.Text("Priority") switch { "Low" => TaskPriority.Low, "High" or "Critical" => TaskPriority.High, _ => TaskPriority.Normal },
                AssigneeMemberId = (await PersonAsync(w.IdOrNull("AssigneeId"), null))?.Id, CreatedByMemberId = (await PersonAsync(w.IdOrNull("ReporterId"), null) ?? first).Id,
                StartDate = w.Date("StartDate"), DueDate = w.Date("DueDate"), EstimateHours = w.Number("EstimatedHours") is > 0 and var est ? est : null, SortOrder = tasks.Count,
                CompletedAt = status == TaskStatus.Done ? w.Time("CompletedAt") ?? w.Time("ResolvedAt") ?? w.Time("UpdatedAt") ?? created : null, CreatedAt = created, UpdatedAt = w.Time("UpdatedAt") ?? created,
            };
            if (task.DueDate < task.StartDate) task.StartDate = null; // the app refuses every later change to such a task
            if (task.Description.Length > 10_000) longTexts++;
            db.Tasks.Add(task); tasks[task.Id] = task;
        }
        var allChecks = await Of("ChecklistItems", "true", "\"Position\""); var checklist = allChecks.Where(c => tasks.ContainsKey(c.Id("TaskId"))).ToList();
        Skip("checklist items of tasks left out", allChecks.Count - checklist.Count);
        for (var i = 0; i < checklist.Count; i++) db.ChecklistItems.Add(new ChecklistItem { WorkspaceId = ws, TaskId = checklist[i].Id("TaskId"), Text = Validation.Clean(checklist[i].Text("Title"), 300), Done = checklist[i].Bool("IsDone"), SortOrder = i });
        foreach (var d in await Of("TaskDependencies"))
            if (tasks.ContainsKey(d.Id("TaskId")) && tasks.ContainsKey(d.Id("DependsOnTaskId")) && d.Id("TaskId") != d.Id("DependsOnTaskId"))
                db.TaskDependencies.Add(new TaskDependency { WorkspaceId = ws, TaskId = d.Id("TaskId"), DependsOnTaskId = d.Id("DependsOnTaskId") });
            else Skip("links to tasks left out");

        // The earlier site planned projects in stages. Each plan that was used becomes one task with a checklist.
        var plans = 0;
        foreach (var group in stages.Where(s => projects.ContainsKey(s.Id("ProjectId"))).GroupBy(s => s.Id("ProjectId")))
        {
            if (!group.Any(s => s.Date("PlannedStart") != null || s.Date("PlannedEnd") != null || s.Text("Status") != "Pending")) { Skip("stage lists nobody used"); continue; }
            var project = projects[group.Key]; var list = group.ToList(); plans++;
            var status = list.All(s => s.Text("Status") == "Completed") ? TaskStatus.Done : list.Any(s => s.Text("Status") != "Pending") ? TaskStatus.InProgress : TaskStatus.ToDo;
            var plan = new TaskItem
            {
                WorkspaceId = ws, ProjectId = project.Id, Number = Number(project, 0), Title = "Project stages", Description = "The stage plan from the earlier Project Tracker.", Status = status,
                AssigneeMemberId = project.LeadMemberId, CreatedByMemberId = first.Id, StartDate = list.Min(s => s.Date("PlannedStart")), DueDate = list.Max(s => s.Date("PlannedEnd")), SortOrder = -1,
                CreatedAt = project.CreatedAt, UpdatedAt = project.CreatedAt, CompletedAt = status == TaskStatus.Done ? list.Max(s => s.Time("UpdatedAt")) ?? project.CreatedAt : null,
            };
            if (plan.DueDate < plan.StartDate) plan.StartDate = null;
            db.Tasks.Add(plan);
            for (var i = 0; i < list.Count; i++)
            {
                var s = list[i]; var who = await PersonAsync(s.IdOrNull("AssigneeId") ?? s.IdOrNull("OwnerId"), null);
                var dates = s.Date("PlannedStart") is { } a && s.Date("PlannedEnd") is { } z ? $" ({a:d MMM yyyy} to {z:d MMM yyyy})" : "";
                var person = who is null ? "" : ", " + users[members.First(m => m.Value == who).Key].Text("DisplayName");
                db.ChecklistItems.Add(new ChecklistItem { WorkspaceId = ws, TaskId = plan.Id, Text = Validation.Clean(s.Text("Name") + dates + person, 300), Done = s.Text("Status") == "Completed", SortOrder = i });
            }
        }

        foreach (var (project, text) in projectNotes)
        {
            if (text.Length > 10_000) longTexts++;
            db.Tasks.Add(new TaskItem { WorkspaceId = ws, ProjectId = project.Id, Number = Number(project, 0), Title = "Project notes", Description = text, Status = TaskStatus.ToDo, CreatedByMemberId = first.Id, SortOrder = -2, CreatedAt = project.CreatedAt, UpdatedAt = project.CreatedAt });
        }

        // ---------- Hours, leave, holidays ----------
        var time = 0;
        var itemProject = allItems.ToDictionary(w => w.Id("Id"), w => w.IdOrNull("ScopeProjectId")); // deleted ones too: their hours were worked
        foreach (var e in await Of("TimeEntries"))
        {
            if (e.Int("Minutes") <= 0 || await PersonAsync(e.Id("UserId"), null) is not { } who || e.Date("WorkDate") is not { } day) { Skip("time entries without minutes (a timer left running)"); continue; }
            var on = e.IdOrNull("TaskId") ?? e.IdOrNull("WorkTaskId");
            var task = on is { } tid ? tasks.GetValueOrDefault(tid) : null;
            var project = task?.ProjectId ?? e.IdOrNull("ProjectId") ?? (on is { } gone ? itemProject.GetValueOrDefault(gone) : null);
            var note = e.Text("Note").Length > 0 || e.Text("MeetingTitle").Length == 0 ? e.Text("Note") : "Meeting: " + e.Text("MeetingTitle");
            db.TimeEntries.Add(new TimeEntry { WorkspaceId = ws, MemberId = who.Id, TaskId = task?.Id, ProjectId = task is not null || project is { } pr && projects.ContainsKey(pr) ? project : null, Date = day, Minutes = e.Int("Minutes"), Note = Plain(note), Source = TimeSource.Manual, CreatedAt = e.Time("CreatedAt") ?? DateTimeOffset.UtcNow });
            time++;
        }
        var allHolidays = await Of("Holidays", "true", "\"Date\""); var holidays = allHolidays.DistinctBy(h => (h.Date("Date"), h.Text("Name"))).ToList();
        Skip("holidays listed twice", allHolidays.Count - holidays.Count);
        var daysOff = holidays.Select(h => h.Date("Date")).ToHashSet();
        foreach (var h in holidays) db.Holidays.Add(new Holiday { WorkspaceId = ws, Name = Validation.Clean(h.Text("Name"), 120), Date = h.Date("Date")!.Value });

        foreach (var p in projects.Values.Append(loose).OfType<Project>()) p.NextTaskNumber = used.TryGetValue(p.Id, out var n) && n.Count > 0 ? n.Max() + 1 : 1;

        // ---------- Comments and messages: encrypted with this workspace's own key ----------
        if (write) { await db.SaveChangesAsync(ct); await cipher.EnsureWorkspaceKeyAsync(ws, ct); }
        async Task<byte[]> Lock(string s) => write ? await cipher.EncryptAsync(ws, s, ct) : [];
        // Leave was one row a day. Days that follow each other (weekends and holidays aside) become one request.
        var leave = 0; LeaveRequest? run = null; Guid? runOf = null; var said = "";
        foreach (var l in await Of("PlannedLeaves", "true", "\"UserId\", \"RequestId\", \"WorkDate\""))
        {
            if (l.Bool("IsDeleted")) { Skip("leave days cancelled there"); continue; }
            var why = Plain(l.Text("Note"));
            if (await PersonAsync(l.Id("UserId"), null) is not { } who || l.Date("WorkDate") is not { } day) continue;
            if (run is not null && run.MemberId == who.Id && runOf == l.Id("RequestId") && said == why && Enumerable.Range(1, day.DayNumber - run.EndDate.DayNumber - 1).Select(run.EndDate.AddDays)
                    .All(d => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || daysOff.Contains(d))) { run.EndDate = day; continue; }
            var at = l.Time("CreatedAt") ?? DateTimeOffset.UtcNow; runOf = l.Id("RequestId"); said = why; leave++;
            db.LeaveRequests.Add(run = new LeaveRequest { WorkspaceId = ws, MemberId = who.Id, Type = LeaveType.Leave, StartDate = day, EndDate = day, Status = LeaveStatus.Approved, DecidedAt = at, CreatedAt = at, ReasonCipher = why.Length > 0 ? await Lock(why) : null });
        }
        var texts = new Dictionary<Guid, string>(); // to compare with what was stored
        var comments = 0;
        foreach (var c in await Of("WorkItemComments"))
        {
            if (c.Bool("IsDeleted")) { Skip("comments deleted there"); continue; }
            if (c.IdOrNull("WorkItemId") is not { } on || !tasks.ContainsKey(on)) { Skip("comments on tasks left out"); continue; }
            if (Plain(c.Text("Body")) is not { Length: > 0 } body) { Skip("comments without text"); continue; }
            var id = Guid.NewGuid(); texts[id] = body;
            db.Comments.Add(new Comment { Id = id, WorkspaceId = ws, TaskId = on, AuthorMemberId = (await PersonAsync(c.IdOrNull("AuthorId"), null) ?? first).Id, BodyCipher = await Lock(body), CreatedAt = c.Time("CreatedAt") ?? DateTimeOffset.UtcNow });
            comments++;
        }
        var chatPeople = (await Of("ConversationMembers")).ToLookup(m => m.Id("ConversationId"));
        var talk = (await Of("ChatMessages")).ToLookup(m => m.Id("ConversationId"));
        var files = (await Of("ChatAttachments")).ToLookup(a => a.IdOrNull("MessageId"));
        var messages = 0; var withChat = new HashSet<Guid>(); var pairs = new Dictionary<string, Conversation>();
        foreach (var c in await Of("Conversations"))
        {
            var type = c.Text("Type"); var pid = type == "Project" ? c.IdOrNull("ProjectId") : null;
            if (type == "Project" && (pid is null || !projects.ContainsKey(pid.Value))) { Skip("chats of a deleted project"); Skip("messages in the chat of a deleted project", talk[c.Id("Id")].Count()); continue; }
            var written = new List<(Row row, string text)>();
            foreach (var m in talk[c.Id("Id")])
            {
                if (m.Time("DeletedAt") is not null) { Skip("messages deleted there"); continue; }
                if (m.Text("Kind") is not ("User" or "Poll")) { Skip(m.Text("Kind") == "Meeting" ? "meeting cards in chat" : "chat lines written by the app itself"); continue; }
                if (m.Text("Cipher").Length > 0) { Skip("messages locked on the sender's own device (nobody can move those)"); continue; }
                var names = files[m.Id("Id")].Select(f => f.Bool("IsVoice") && f.Text("Transcript").Length > 0 ? $"[Voice note in the earlier app: {f.Text("Transcript")}]" : $"[File in the earlier app: {f.Text("FileName")}]");
                var body = Plain(string.Join("\n", new[] { m.Text("Kind") == "Poll" ? "Poll: " + m.Text("Body") : m.Text("Body") }.Concat(names).Where(x => x.Length > 0)));
                if (body.Length > 0 && m.IdOrNull("SenderId") is { } from && users.ContainsKey(from)) written.Add((m, body));
                else Skip(body.Length == 0 ? "messages without text" : "messages whose writer is unknown");
            }
            if (c.Bool("IsPrivate") && written.Count == 0) { Skip("private chats with nothing readable in them"); continue; }
            var inside = new HashSet<Guid>();
            var ids = chatPeople[c.Id("Id")].Select(m => m.Id("UserId"));
            // Someone who left is no longer listed in a direct chat, but its key still names both people.
            if (type == "Direct") ids = ids.Concat(c.Text("DirectKey").Split(':').Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty)).Where(users.ContainsKey);
            foreach (var id in ids) if (await PersonAsync(id, null) is { } pm && (type == "Direct" || pm.Status != MemberStatus.Removed)) inside.Add(pm.Id);
            if (pid is { } q) { foreach (var m in projects[q].Members) inside.Add(m.MemberId); withChat.Add(q); }
            if (inside.Count == 0 || (type == "Direct" && inside.Count != 2)) { if (written.Count > 0) throw new InvalidOperationException("a chat with messages has nobody in it"); Skip("empty chats with nobody in them"); continue; }
            var pair = type == "Direct" ? string.Join(':', inside.Order()) : null;
            if (pair is null || !pairs.TryGetValue(pair, out var conv))
            {
                // A named group is a chat without a project here.
                conv = new Conversation { Id = c.Id("Id"), WorkspaceId = ws, Kind = pair is null ? ConversationKind.Project : ConversationKind.Direct, ProjectId = pid, Title = pid is { } of ? projects[of].Name : pair is not null ? "" : Validation.Clean(c.Text("Name"), 120) is { Length: > 0 } called ? called : "Group", CreatedAt = c.Time("CreatedAt") ?? DateTimeOffset.UtcNow };
                conv.Members = [.. inside.Select(id => new ConversationMember { MemberId = id, WorkspaceId = ws, LastReadAt = DateTimeOffset.UtcNow })];
                db.Conversations.Add(conv); if (pair is not null) pairs[pair] = conv;
            }
            // Threads are one level deep here: an answer to an answer joins the first message's thread.
            var above = written.ToDictionary(x => x.row.Id("Id"), x => x.row.IdOrNull("ThreadRootId") ?? x.row.IdOrNull("ReplyToId"));
            Guid? Root(Guid id)
            {
                Guid? top = null; var seen = new HashSet<Guid> { id };
                while (above[id] is { } up && above.ContainsKey(up) && seen.Add(up)) top = id = up;
                return top;
            }
            foreach (var (m, body) in written)
            {
                var id = m.Id("Id"); texts[id] = body; messages++;
                db.Messages.Add(new Message { Id = id, WorkspaceId = ws, ConversationId = conv.Id, AuthorMemberId = (await PersonAsync(m.IdOrNull("SenderId"), null))!.Id, ParentMessageId = Root(id), BodyCipher = await Lock(body), CreatedAt = m.Time("CreatedAt") ?? DateTimeOffset.UtcNow, EditedAt = m.Time("EditedAt") });
            }
        }
        // Every project has a chat here.
        foreach (var p in projects.Values.Append(loose).OfType<Project>().Where(p => !withChat.Contains(p.Id)))
            db.Conversations.Add(new Conversation { WorkspaceId = ws, Kind = ConversationKind.Project, ProjectId = p.Id, Title = p.Name, Members = [.. p.Members.Select(m => new ConversationMember { MemberId = m.MemberId, WorkspaceId = ws })] });

        db.AuditLogs.Add(new AuditLog { WorkspaceId = ws, Action = "workspace.imported", TargetType = "Workspace", TargetId = ws.ToString(), Details = "Brought over from the earlier Project Tracker" });
        await db.SaveChangesAsync(ct);
        // Read back and compare before keeping any of it.
        var stored = (await db.Projects.CountAsync(ct), await db.Tasks.CountAsync(ct), await db.Comments.CountAsync(ct), await db.Messages.CountAsync(ct), await db.TimeEntries.CountAsync(ct), await db.LeaveRequests.CountAsync(ct));
        var expected = (projects.Count + (loose is null ? 0 : 1), tasks.Count + plans + projectNotes.Count, comments, messages, time, leave);
        if (stored != expected) throw new InvalidOperationException($"stored {stored}, expected {expected}");
        if (items.Count != tasks.Count + skippedItems) throw new InvalidOperationException("some tasks were not read");
        if (write)
        {
            var kept = (await db.Comments.AsNoTracking().Select(c => new { c.Id, c.BodyCipher }).ToListAsync(ct)).Concat(await db.Messages.AsNoTracking().Select(m => new { m.Id, m.BodyCipher }).ToListAsync(ct));
            foreach (var k in kept) if (await cipher.DecryptAsync(ws, k.BodyCipher, ct) != texts[k.Id]) throw new InvalidOperationException("a comment or message did not read back the same");
            await tx.CommitAsync(ct);
        }
        else await tx.RollbackAsync(ct);
        var coming = members.Values.Count(m => m.Status != MemberStatus.Removed); var guests = oldMembers.Count(m => m.Text("Role") == "Guest");
        say($"{name}{(t.Text("Status") == "Suspended" ? " (paused, as it was there)" : "")}: people {coming}, teams {teams.Count}, projects {projects.Count}, tasks {tasks.Count}, stage plans {plans}, project notes {projectNotes.Count}, comments {comments}, messages {messages}, time entries {time}, leave {leave}, holidays {holidays.Count}");
        if (guests > 0) skipped.Add(("guests (invite them again if they should see every project)", guests));
        Skip("people suspended or switched off there", oldMembers.Count(m => m.Text("Role") != "Guest" && members[m.Id("UserId")].Status == MemberStatus.Removed));
        foreach (var g in skipped.GroupBy(x => x.reason)) say($"  skipped {g.Sum(x => x.count)} {g.Key}");
        if (longTexts > 0) say($"  {longTexts} descriptions are longer than 10000 letters: kept whole, but editing one here cuts it to that");
        if (coming > PlanCatalog.FreeSeats) say($"  more people than the free plan's {PlanCatalog.FreeSeats}: all of them can sign in, but nobody new can be invited without a plan");
        if (t.Int("ProjectVisibility") == 1) say("  projects were limited to their teams there; here everyone in the workspace sees every project");
        return write ? "brought over" : "would come over";
    }
}
