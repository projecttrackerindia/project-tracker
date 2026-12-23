using System.Net;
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
/// "import-earlier check" counts, "import-earlier run" writes. A workspace is written whole or not at all, keeps its ids, and is
/// skipped when it is already here. People arrive as invited, so they get no email of any kind until they sign in themselves.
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

    /// <summary>Plain text from what may be formatted text.</summary>
    public static string Plain(string s, int max)
    {
        if (Regex.IsMatch(s, "</?[a-zA-Z][^>]*>"))
        {
            s = Regex.Replace(s, "(?i)<br ?/?>|</p>|</div>|</li>|</h[1-6]>", "\n");
            s = Regex.Replace(s, "(?i)<li[^>]*>", "- ");
            s = WebUtility.HtmlDecode(Regex.Replace(s, "</?[a-zA-Z][^>]*>", ""));
        }
        return Validation.Clean(s, max);
    }

    public async Task<bool> RunAsync(CancellationToken ct)
    {
        // Real work only: company workspaces, and personal ones that hold at least one task.
        var tenants = await ReadAsync("""
            select t.* from "Tenants" t where not t."IsDeleted" and (
              exists (select 1 from "WorkItems" w where w."TenantId" = t."Id" and not w."IsDeleted")
              or (t."Type" = 'Organization' and exists (select 1 from "Projects" p where p."TenantId" = t."Id" and not p."IsDeleted")))
            order by t."CreatedAt"
            """, null, ct);
        var ok = true;
        foreach (var t in tenants)
        {
            try { await OneAsync(t, ct); }
            catch (Exception ex) { ok = false; say($"FAILED {t.Text("Name")}: {ex.GetBaseException().Message}. Nothing of this workspace was written."); }
        }
        say(ok ? $"{(write ? "IMPORT" : "CHECK")} finished: {tenants.Count} workspaces." : "Finished with problems, see above.");
        return ok;
    }

    private async Task OneAsync(Row t, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var cipher = sp.GetRequiredService<IFieldCipher>();
        var ws = t.Id("Id");
        sp.GetRequiredService<TenantContext>().Set(ws);
        if (await db.Workspaces.AnyAsync(w => w.Id == ws, ct)) { say($"{t.Text("Name")}: already here, skipped."); return; }

        Task<List<Row>> Of(string table, string where = "true", string order = "\"CreatedAt\"") => ReadAsync($"select * from \"{table}\" where \"TenantId\" = @t and ({where}) order by {order}", ws, ct);
        var oldMembers = await Of("TenantMembers");
        var users = (await ReadAsync("""select "Id","Email","DisplayName","CreatedAt" from "Users" """, null, ct)).ToDictionary(u => u.Id("Id"));
        var owner = t.IdOrNull("OwnerUserId") is { } o && users.TryGetValue(o, out var ou) ? ou.Text("DisplayName") : "";
        var name = t.Text("Type") == "Personal" && owner.Length > 0 ? $"{owner}'s workspace" : t.Text("Name");
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        db.Workspaces.Add(new Workspace
        {
            Id = ws, Name = Validation.Clean(name, 120), CreatedAt = t.Time("CreatedAt") ?? DateTimeOffset.UtcNow,
            TimeZone = TimeZoneInfo.TryFindSystemTimeZoneById(t.Text("TimeZone"), out _) && t.Text("TimeZone").Contains('/') ? t.Text("TimeZone") : "Asia/Kolkata",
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
            var member = new Member
            {
                WorkspaceId = ws, UserId = user.Id, AvatarColor = colors[members.Count % colors.Length],
                Role = m?.Text("Role") switch { "Owner" => MemberRole.Owner, "Admin" => MemberRole.Admin, "Manager" => MemberRole.Lead, _ => MemberRole.Member },
                // Not a member there any more, but named on old work: kept as removed, so the work still says who did it.
                Status = m is null || m.Text("Status") != "Active" ? MemberStatus.Removed : MemberStatus.Invited,
                WeeklyHours = m?.IntOrNull("WeeklyCapacityMinutes") is { } min and > 0 ? Math.Clamp(min / 60m, 1, 80) : 40,
            };
            db.Members.Add(member); members[id] = member;
            return member;
        }
        foreach (var m in oldMembers) await PersonAsync(m.Id("UserId"), m);
        foreach (var m in oldMembers) if (m.IdOrNull("ReportsToUserId") is { } boss && boss != m.Id("UserId") && members.TryGetValue(boss, out var b)) members[m.Id("UserId")].ReportsToMemberId = b.Id;
        foreach (var m in members.Values) // a reporting line that goes round in a circle can't be drawn: cut it
        {
            var seen = new HashSet<Guid> { m.Id }; var at = m;
            while (at.ReportsToMemberId is { } up && members.Values.FirstOrDefault(x => x.Id == up) is { } next) { if (!seen.Add(up)) { at.ReportsToMemberId = null; break; } at = next; }
        }
        var first = members.Values.OrderByDescending(m => m.Role).FirstOrDefault() ?? throw new InvalidOperationException("no members");
        if (first.Role != MemberRole.Owner) first.Role = MemberRole.Owner;

        // ---------- Projects ----------
        string[] projectColors = ["#CDBEFF", "#FFD54A", "#8DE5BE", "#F7A8D0", "#FF8A65"];
        var projects = new Dictionary<Guid, Project>(); var keys = new HashSet<string>();
        string Key(string wanted)
        {
            var k = new string(wanted.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray()).TrimStart("0123456789".ToCharArray());
            if (k.Length < 2) k = "PRJ"; if (k.Length > 8) k = k[..8];
            var x = k; for (var i = 2; !keys.Add(x); i++) x = k + i; return x;
        }
        var oldProjects = await Of("Projects", "not \"IsDeleted\"");
        var team = (await Of("ProjectMembers")).ToLookup(x => x.Id("ProjectId"));
        foreach (var p in oldProjects)
        {
            var lead = await PersonAsync(p.IdOrNull("OwnerId"), null) ?? first;
            var closed = p.Text("Status") is "Archived" or "Cancelled";
            var project = new Project
            {
                Id = p.Id("Id"), WorkspaceId = ws, Name = Validation.Clean(p.Text("Name"), 120) is { Length: > 0 } n ? n : "Project", Key = Key(p.Text("Key")), Goal = Plain(p.Text("Description"), 300),
                Color = projectColors[projects.Count % projectColors.Length], LeadMemberId = lead.Id, StartDate = p.Date("StartDate"), EndDate = p.Date("DueDate"),
                HoursBudget = p.Number("BudgetHours") is > 0 and var h ? h : null, CreatedAt = p.Time("CreatedAt") ?? DateTimeOffset.UtcNow,
                ArchivedAt = p.Time("ArchivedAt") ?? (closed ? p.Time("UpdatedAt") ?? DateTimeOffset.UtcNow : null),
            };
            var on = new HashSet<Guid> { lead.Id };
            foreach (var m in team[p.Id("Id")]) if (await PersonAsync(m.Id("UserId"), null) is { } pm) on.Add(pm.Id);
            project.Members = [.. on.Select(id => new ProjectMember { MemberId = id, WorkspaceId = ws })];
            db.Projects.Add(project); projects[project.Id] = project;
        }

        // ---------- Tasks: project tasks, issues, and work without a project ----------
        var items = await Of("WorkItems", "not \"IsDeleted\"", "case \"ItemType\" when 'Task' then 0 else 1 end, \"Number\", \"CreatedAt\"");
        var statuses = (await Of("WorkflowStatuses", "true", "\"Order\"")).ToDictionary(s => s.Id("Id"));
        var stages = await Of("ProjectStages", "true", "\"ProjectId\", \"Order\"");
        var stageNames = stages.ToDictionary(s => s.Id("Id"), s => s.Text("Name"));
        var tasks = new Dictionary<Guid, TaskItem>(); var used = new Dictionary<Guid, HashSet<int>>();
        Project? loose = null; int skippedItems = 0;
        int Number(Project p, int wanted)
        {
            if (!used.TryGetValue(p.Id, out var set)) used[p.Id] = set = [];
            var n = wanted > 0 && !set.Contains(wanted) ? wanted : (set.Count == 0 ? 1 : set.Max() + 1);
            set.Add(n); return n;
        }
        foreach (var w in items)
        {
            Project? project;
            if (w.IdOrNull("ScopeProjectId") is { } pid) { if (!projects.TryGetValue(pid, out project)) { skippedItems++; continue; } } // its project was deleted there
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
            var about = new List<string> { Plain(w.Text("Description").Length > 0 ? w.Text("Description") : w.Text("Details"), 9000) };
            if (w.IdOrNull("StageId") is { } st && stageNames.TryGetValue(st, out var stage)) about.Add($"Stage: {stage}");
            if (w.Text("LatestNote") is { Length: > 0 } note) about.Add($"Latest note: {Plain(note, 500)}");
            if (w.Text("ResolutionNote") is { Length: > 0 } res) about.Add($"Resolution: {Plain(res, 1000)}");
            var created = w.Time("CreatedAt") ?? DateTimeOffset.UtcNow;
            var task = new TaskItem
            {
                Id = w.Id("Id"), WorkspaceId = ws, ProjectId = project.Id, Number = Number(project, w.Text("ItemType") == "Task" ? w.Int("Number") : 0),
                Title = Validation.Clean((cancelled ? "Cancelled: " : "") + w.Text("Title"), 300) is { Length: > 0 } title ? title : "Untitled",
                Description = string.Join("\n\n", about.Where(a => a.Length > 0)), Status = status,
                Priority = (w.Text("Priority").Length > 0 ? w.Text("Priority") : w.Text("Severity")) switch { "Low" => TaskPriority.Low, "High" or "Critical" => TaskPriority.High, _ => TaskPriority.Normal },
                AssigneeMemberId = (await PersonAsync(w.IdOrNull("AssigneeId"), null))?.Id, CreatedByMemberId = (await PersonAsync(w.IdOrNull("ReporterId"), null) ?? first).Id,
                StartDate = w.Date("StartDate"), DueDate = w.Date("DueDate"), EstimateHours = w.Number("EstimatedHours") is > 0 and var est ? est : null, SortOrder = tasks.Count,
                CompletedAt = status == TaskStatus.Done ? w.Time("CompletedAt") ?? w.Time("ResolvedAt") ?? w.Time("UpdatedAt") ?? created : null, CreatedAt = created, UpdatedAt = w.Time("UpdatedAt") ?? created,
            };
            db.Tasks.Add(task); tasks[task.Id] = task;
        }
        var checklist = (await Of("ChecklistItems", "true", "\"Position\"")).Where(c => tasks.ContainsKey(c.Id("TaskId"))).ToList();
        for (var i = 0; i < checklist.Count; i++) db.ChecklistItems.Add(new ChecklistItem { WorkspaceId = ws, TaskId = checklist[i].Id("TaskId"), Text = Validation.Clean(checklist[i].Text("Title"), 300), Done = checklist[i].Bool("IsDone"), SortOrder = i });
        foreach (var d in await Of("TaskDependencies"))
            if (tasks.ContainsKey(d.Id("TaskId")) && tasks.ContainsKey(d.Id("DependsOnTaskId")) && d.Id("TaskId") != d.Id("DependsOnTaskId"))
                db.TaskDependencies.Add(new TaskDependency { WorkspaceId = ws, TaskId = d.Id("TaskId"), DependsOnTaskId = d.Id("DependsOnTaskId") });

        // The earlier site planned projects in stages. Each plan that was used becomes one task with a checklist.
        var plans = 0;
        foreach (var group in stages.Where(s => projects.ContainsKey(s.Id("ProjectId"))).GroupBy(s => s.Id("ProjectId")))
        {
            if (!group.Any(s => s.Date("PlannedStart") != null || s.Date("PlannedEnd") != null || s.Text("Status") != "Pending")) continue;
            var project = projects[group.Key]; var list = group.ToList(); plans++;
            var status = list.All(s => s.Text("Status") == "Completed") ? TaskStatus.Done : list.Any(s => s.Text("Status") != "Pending") ? TaskStatus.InProgress : TaskStatus.ToDo;
            var plan = new TaskItem
            {
                WorkspaceId = ws, ProjectId = project.Id, Number = Number(project, 0), Title = "Project stages", Description = "The stage plan from the earlier Project Tracker.", Status = status,
                AssigneeMemberId = project.LeadMemberId, CreatedByMemberId = first.Id, StartDate = list.Min(s => s.Date("PlannedStart")), DueDate = list.Max(s => s.Date("PlannedEnd")), SortOrder = -1,
                CreatedAt = project.CreatedAt, UpdatedAt = project.CreatedAt, CompletedAt = status == TaskStatus.Done ? list.Max(s => s.Time("UpdatedAt")) ?? project.CreatedAt : null,
            };
            db.Tasks.Add(plan);
            for (var i = 0; i < list.Count; i++)
            {
                var s = list[i]; var who = await PersonAsync(s.IdOrNull("AssigneeId") ?? s.IdOrNull("OwnerId"), null);
                var dates = s.Date("PlannedStart") is { } a && s.Date("PlannedEnd") is { } z ? $" ({a:d MMM yyyy} to {z:d MMM yyyy})" : "";
                var person = who is null ? "" : ", " + users[members.First(m => m.Value == who).Key].Text("DisplayName");
                db.ChecklistItems.Add(new ChecklistItem { WorkspaceId = ws, TaskId = plan.Id, Text = Validation.Clean(s.Text("Name") + dates + person, 300), Done = s.Text("Status") == "Completed", SortOrder = i });
            }
        }

        // ---------- Hours, leave, holidays ----------
        var time = 0;
        foreach (var e in await Of("TimeEntries"))
        {
            if (e.Int("Minutes") <= 0 || await PersonAsync(e.Id("UserId"), null) is not { } who || e.Date("WorkDate") is not { } day) continue;
            var task = (e.IdOrNull("TaskId") ?? e.IdOrNull("WorkTaskId")) is { } tid && tasks.TryGetValue(tid, out var tk) ? tk : null;
            db.TimeEntries.Add(new TimeEntry { WorkspaceId = ws, MemberId = who.Id, TaskId = task?.Id, ProjectId = task?.ProjectId ?? (e.IdOrNull("ProjectId") is { } ep && projects.ContainsKey(ep) ? ep : null), Date = day, Minutes = Math.Min(e.Int("Minutes"), 1440), Note = Plain(e.Text("Note"), 300), Source = TimeSource.Manual, CreatedAt = e.Time("CreatedAt") ?? DateTimeOffset.UtcNow });
            time++;
        }
        var leave = (await Of("PlannedLeaves", "not \"IsDeleted\"", "\"WorkDate\"")).GroupBy(l => (l.Id("RequestId"), l.Id("UserId"))).ToList();
        foreach (var l in leave)
            if (await PersonAsync(l.Key.Item2, null) is { } who)
                db.LeaveRequests.Add(new LeaveRequest { WorkspaceId = ws, MemberId = who.Id, Type = LeaveType.Leave, StartDate = l.Min(x => x.Date("WorkDate"))!.Value, EndDate = l.Max(x => x.Date("WorkDate"))!.Value, Status = LeaveStatus.Approved, DecidedAt = l.First().Time("CreatedAt"), CreatedAt = l.First().Time("CreatedAt") ?? DateTimeOffset.UtcNow });
        var holidays = (await Of("Holidays", "true", "\"Date\"")).DistinctBy(h => (h.Date("Date"), h.Text("Name"))).ToList();
        foreach (var h in holidays) db.Holidays.Add(new Holiday { WorkspaceId = ws, Name = Validation.Clean(h.Text("Name"), 80), Date = h.Date("Date")!.Value });

        foreach (var p in projects.Values.Append(loose).OfType<Project>()) p.NextTaskNumber = used.TryGetValue(p.Id, out var n) && n.Count > 0 ? n.Max() + 1 : 1;

        // ---------- Comments and messages: encrypted with this workspace's own key ----------
        if (write) { await db.SaveChangesAsync(ct); await cipher.EnsureWorkspaceKeyAsync(ws, ct); }
        async Task<byte[]> Lock(string s) => write ? await cipher.EncryptAsync(ws, s, ct) : [];
        var comments = 0;
        foreach (var c in await Of("WorkItemComments", "not \"IsDeleted\""))
        {
            if (c.IdOrNull("WorkItemId") is not { } on || !tasks.ContainsKey(on) || Plain(c.Text("Body"), 5000) is not { Length: > 0 } body) continue;
            db.Comments.Add(new Comment { WorkspaceId = ws, TaskId = on, AuthorMemberId = (await PersonAsync(c.IdOrNull("AuthorId"), null) ?? first).Id, BodyCipher = await Lock(body), CreatedAt = c.Time("CreatedAt") ?? DateTimeOffset.UtcNow });
            comments++;
        }
        var chatPeople = (await Of("ConversationMembers")).ToLookup(m => m.Id("ConversationId"));
        var talk = (await Of("ChatMessages", "\"DeletedAt\" is null and \"Kind\" = 'User'")).ToLookup(m => m.Id("ConversationId"));
        var files = (await Of("ChatAttachments")).ToLookup(a => a.IdOrNull("MessageId"));
        int messages = 0, sealedMessages = 0; var withChat = new HashSet<Guid>();
        foreach (var c in await Of("Conversations"))
        {
            var type = c.Text("Type"); var pid = c.IdOrNull("ProjectId");
            if (type == "Project" && (pid is null || !projects.ContainsKey(pid.Value))) continue;
            var conv = new Conversation { Id = c.Id("Id"), WorkspaceId = ws, Kind = type == "Direct" ? ConversationKind.Direct : ConversationKind.Project, ProjectId = type == "Project" ? pid : null, Title = Validation.Clean(type == "Project" ? projects[pid!.Value].Name : c.Text("Name").Length > 0 ? c.Text("Name") : type == "Direct" ? "" : "Group", 120), CreatedAt = c.Time("CreatedAt") ?? DateTimeOffset.UtcNow };
            var inside = new HashSet<Guid>();
            foreach (var m in chatPeople[conv.Id]) if (await PersonAsync(m.Id("UserId"), null) is { } pm) inside.Add(pm.Id);
            if (type == "Project") foreach (var m in projects[pid!.Value].Members) inside.Add(m.MemberId);
            if (inside.Count == 0 || (type == "Direct" && inside.Count < 2)) continue;
            conv.Members = [.. inside.Select(id => new ConversationMember { MemberId = id, WorkspaceId = ws, LastReadAt = DateTimeOffset.UtcNow })];
            db.Conversations.Add(conv); if (pid is { } q) withChat.Add(q);
            foreach (var m in talk[conv.Id])
            {
                if (m.Text("Cipher").Length > 0) { sealedMessages++; continue; } // locked on the sender's own device: nobody can move it
                var names = files[m.Id("Id")].Select(f => $"[File in the earlier app: {f.Text("FileName")}]");
                var body = Plain(string.Join("\n", new[] { m.Text("Body") }.Concat(names).Where(x => x.Length > 0)), 8000);
                if (body.Length == 0 || await PersonAsync(m.IdOrNull("SenderId"), null) is not { } author) continue;
                db.Messages.Add(new Message { WorkspaceId = ws, ConversationId = conv.Id, AuthorMemberId = author.Id, BodyCipher = await Lock(body), CreatedAt = m.Time("CreatedAt") ?? DateTimeOffset.UtcNow, EditedAt = m.Time("EditedAt") });
                messages++;
            }
        }
        // Every project has a chat here.
        foreach (var p in projects.Values.Append(loose).OfType<Project>().Where(p => !withChat.Contains(p.Id)))
            db.Conversations.Add(new Conversation { WorkspaceId = ws, Kind = ConversationKind.Project, ProjectId = p.Id, Title = p.Name, Members = [.. p.Members.Select(m => new ConversationMember { MemberId = m.MemberId, WorkspaceId = ws })] });

        db.AuditLogs.Add(new AuditLog { WorkspaceId = ws, Action = "workspace.imported", TargetType = "Workspace", TargetId = ws.ToString(), Details = "Brought over from the earlier Project Tracker" });
        if (write)
        {
            await db.SaveChangesAsync(ct);
            // Read back and compare before keeping any of it.
            var stored = (await db.Projects.CountAsync(ct), await db.Tasks.CountAsync(ct), await db.Comments.CountAsync(ct), await db.Messages.CountAsync(ct), await db.TimeEntries.CountAsync(ct));
            var expected = (projects.Count + (loose is null ? 0 : 1), tasks.Count + plans, comments, messages, time);
            if (stored != expected) throw new InvalidOperationException($"stored {stored}, expected {expected}");
            if (items.Count != tasks.Count + skippedItems) throw new InvalidOperationException("some tasks were not read");
            if (await db.Comments.OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct) is { } sample) await cipher.DecryptAsync(ws, sample.BodyCipher, ct);
            await tx.CommitAsync(ct);
        }
        say($"{name}: people {oldMembers.Count}, projects {projects.Count}, tasks {tasks.Count}{(skippedItems > 0 ? $" ({skippedItems} of deleted projects left out)" : "")}, stage plans {plans}, comments {comments}, messages {messages}{(sealedMessages > 0 ? $" ({sealedMessages} locked on a device left out)" : "")}, time entries {time}, leave {leave.Count}, holidays {holidays.Count}");
    }
}
