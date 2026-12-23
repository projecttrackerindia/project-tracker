using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

public record ProjectRequest(string Name, string? Goal, string? Color, Guid? LeadMemberId, Guid[]? MemberIds,
    DateOnly? StartDate, DateOnly? EndDate, decimal? HoursBudget, bool CreateChat = true, string? Visibility = null);
public record ProjectDto(Guid Id, string Name, string Key, string Goal, string Color, Guid? LeadMemberId, Guid[] MemberIds,
    DateOnly? StartDate, DateOnly? EndDate, decimal? HoursBudget, decimal LoggedHours, int OpenTasks, int DoneTasks,
    int Progress, string Health, bool BudgetWarning, string Visibility);

public record TaskRequest(Guid? ProjectId, string? Title, string? Description, string? Status, string? Priority,
    Guid? AssigneeMemberId, DateOnly? StartDate, DateOnly? DueDate, decimal? EstimateHours, double? SortOrder,
    bool ClearAssignee = false, bool ClearDueDate = false, bool ClearStartDate = false);
public record TaskDto(Guid Id, string Key, Guid ProjectId, string ProjectName, string ProjectColor, string Title,
    string Description, string Status, string Priority, Guid? AssigneeMemberId, DateOnly? StartDate, DateOnly? DueDate,
    decimal? EstimateHours, decimal LoggedHours, int ChecklistDone, int ChecklistTotal, bool IsLate, int DaysLate,
    double SortOrder, DateTimeOffset? CompletedAt, Guid CreatedByMemberId, bool CanEdit, int FileCount = 0);
public record TaskBatchItem(string? Title, string? Description, string? Priority, Guid? AssigneeMemberId, DateOnly? StartDate, DateOnly? DueDate, decimal? EstimateHours, int[]? After);
public record TaskBatchRequest(Guid? ProjectId, List<TaskBatchItem>? Tasks);
public record ChecklistRequest(string? Text, bool? Done);
public record CommentRequest(string Body);
public record CommentDto(Guid Id, Guid AuthorMemberId, string Body, DateTimeOffset CreatedAt);
public record TimeLogDto(Guid Id, Guid MemberId, DateOnly Date, decimal Hours, string Note, string Source);
public record DependencyDto(Guid TaskId, string Key, string Title, string Status, string Direction);
public record TaskDetailDto(TaskDto Task, Guid CreatedByMemberId, IEnumerable<ChecklistItem> Checklist, IEnumerable<CommentDto> Comments,
    IEnumerable<TimeLogDto> TimeLog, IEnumerable<DependencyDto> Dependencies, bool CanEdit, bool CanDelete, bool CanAssign, int HiddenBlockers);

public static class WorkEndpoints
{
    private static readonly string[] ProjectColors = ["#CDBEFF", "#FFD54A", "#8DE5BE", "#F7A8D0", "#FF8A65"];

    /// <summary>Tasks as the app shows them, in the order asked. Brief leaves out the description, for long lists.</summary>
    public static async Task<List<TaskDto>> ToDtosAsync(AppDbContext db, CurrentMember me, IQueryable<TaskItem> q, DateOnly today, CancellationToken ct, bool brief = false)
    {
        var rows = await q.AsNoTracking().Select(t => new
        {
            t, ProjectName = t.Project!.Name, ProjectKey = t.Project.Key, ProjectColor = t.Project.Color, t.Project.LeadMemberId,
        }).ToListAsync(ct);
        // Counted once for all rows, not once a row.
        var ids = rows.Select(r => r.t.Id).ToList();
        var minutes = await db.TimeEntries.Where(e => e.TaskId != null && ids.Contains(e.TaskId.Value)).GroupBy(e => e.TaskId!.Value)
            .Select(x => new { x.Key, Sum = x.Sum(e => e.Minutes) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
        var steps = await db.ChecklistItems.Where(c => ids.Contains(c.TaskId)).GroupBy(c => c.TaskId)
            .Select(x => new { x.Key, Done = x.Count(c => c.Done), Total = x.Count() }).ToDictionaryAsync(x => x.Key, ct);
        var files = await db.Attachments.Where(a => a.TaskId != null && ids.Contains(a.TaskId.Value) && a.State != FileState.Uploading && a.State != FileState.Blocked).GroupBy(a => a.TaskId!.Value)
            .Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        return rows.Select(r =>
        {
            var late = r.t.Status != TaskStatus.Done && r.t.DueDate is { } d && d < today;
            var step = steps.GetValueOrDefault(r.t.Id);
            return new TaskDto(r.t.Id, $"{r.ProjectKey}-{r.t.Number}", r.t.ProjectId, r.ProjectName, r.ProjectColor, r.t.Title,
                brief ? "" : r.t.Description, r.t.Status.ToString(), r.t.Priority.ToString(), r.t.AssigneeMemberId, r.t.StartDate, r.t.DueDate,
                r.t.EstimateHours, Math.Round(minutes.GetValueOrDefault(r.t.Id) / 60m, 2), step?.Done ?? 0, step?.Total ?? 0, late,
                late ? today.DayNumber - r.t.DueDate!.Value.DayNumber : 0, r.t.SortOrder, r.t.CompletedAt,
                r.t.CreatedByMemberId, CanEdit(me, r.t, r.LeadMemberId), files.GetValueOrDefault(r.t.Id));
        }).ToList();
    }

    public static async Task<List<ProjectDto>> ProjectDtosAsync(AppDbContext db, IQueryable<Project> q, DateOnly today, CancellationToken ct)
    {
        var projects = await q.AsNoTracking().Select(p => new { p, MemberIds = p.Members.Select(m => m.MemberId).ToArray() }).ToListAsync(ct);
        var ids = projects.Select(r => r.p.Id).ToList();
        var tasks = await db.Tasks.Where(t => ids.Contains(t.ProjectId)).GroupBy(t => t.ProjectId)
            .Select(x => new { x.Key, Done = x.Count(t => t.Status == TaskStatus.Done), All = x.Count() }).ToDictionaryAsync(x => x.Key, ct);
        var minutes = await db.TimeEntries.Where(e => e.ProjectId != null && ids.Contains(e.ProjectId.Value)).GroupBy(e => e.ProjectId!.Value)
            .Select(x => new { x.Key, Sum = x.Sum(e => e.Minutes) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
        var rows = projects.Select(r => (r.p, r.MemberIds, Done: tasks.GetValueOrDefault(r.p.Id)?.Done ?? 0, Open: tasks.GetValueOrDefault(r.p.Id) is { } n ? n.All - n.Done : 0, Minutes: minutes.GetValueOrDefault(r.p.Id)));
        return rows.Select(r =>
        {
            var total = r.Open + r.Done;
            var progress = total == 0 ? 0 : (int)Math.Round(100.0 * r.Done / total);
            var health = r.p.EndDate is { } end && progress < 100
                ? end < today ? "Late" : end.DayNumber - today.DayNumber <= 7 && progress < 90 ? "AtRisk" : "OnTrack"
                : "OnTrack";
            var logged = Math.Round(r.Minutes / 60m, 2);
            return new ProjectDto(r.p.Id, r.p.Name, r.p.Key, r.p.Goal, r.p.Color, r.p.LeadMemberId, r.MemberIds,
                r.p.StartDate, r.p.EndDate, r.p.HoursBudget, logged, r.Open, r.Done, progress, health,
                r.p.HoursBudget is { } b && b > 0 && logged >= b * 0.8m, r.p.Visibility.ToString());
        }).ToList();
    }

    internal static async Task<DateOnly> TodayAsync(AppDbContext db, CurrentMember me, TimeProvider clock, CancellationToken ct) =>
        WorkCalendar.Today(await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct), clock);

    internal static bool CanEdit(CurrentMember me, TaskItem t, Project p) => CanEdit(me, t, p.LeadMemberId);
    private static bool CanEdit(CurrentMember me, TaskItem t, Guid? projectLeadId) =>
        t.AssigneeMemberId == me.Id || t.CreatedByMemberId == me.Id || me.CanIn(projectLeadId, Perm.EditTasks);

    /// <summary>
    /// Giving a task to someone puts them on the project. That is only for people who run the project when it opens the project to
    /// them: a guest, or anyone new on a team-only project.
    /// </summary>
    internal static async Task<string?> JoinAsync(AppDbContext db, CurrentMember me, Project p, Guid who, CancellationToken ct)
    {
        if (db.ProjectMembers.Local.Any(m => m.ProjectId == p.Id && m.MemberId == who) || await db.ProjectMembers.AnyAsync(m => m.ProjectId == p.Id && m.MemberId == who, ct)) return null;
        if (p.LeadMemberId != who && !me.CanIn(p.LeadMemberId, Perm.EditProjects))
        {
            var guest = await db.Members.AnyAsync(m => m.Id == who && m.Role == MemberRole.Guest, ct);
            if (guest || p.Visibility == ProjectVisibility.Team && !(await ProjectAccess.WhoSeesAsync(db, p.Id, ct)).Contains(who))
                return "That person isn't on this project's team. Ask the project lead to add them first.";
        }
        db.ProjectMembers.Add(new ProjectMember { ProjectId = p.Id, MemberId = who });
        return null;
    }

    /// <summary>Only an admin's project setting or its lead counts; a guest can be on a team but never lead it.</summary>
    private static Task<bool> IsGuestAsync(AppDbContext db, Guid? id, CancellationToken ct) => db.Members.AnyAsync(m => m.Id == id && m.Role == MemberRole.Guest, ct);

    /// <summary>One notice and one email a person, however many tasks. More tasks in the next minutes join the same email.</summary>
    internal static async Task TellAssigneeAsync(Guid who, IReadOnlyList<TaskItem> tasks, CurrentMember me, AppDbContext db, Notifier notify, CancellationToken ct)
    {
        var by = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
        var t = tasks[0];
        await notify.NotifyAsync(who, "assigned", tasks.Count == 1 ? $"You have a new task: {t.Title}" : $"You have {tasks.Count} new tasks",
            $"{t.Project!.Name}{(tasks.Count == 1 && t.DueDate is { } d ? $" · due {d:ddd d MMM}" : "")}",
            tasks.Count == 1 ? $"/tasks/{t.Id}" : $"/tasks?project={t.ProjectId}&assignee={who}", mail: _ => MailGroups.TaskMail(tasks, [by], notify.App), ct: ct);
    }

    private static async Task TellProjectAsync(Project p, IEnumerable<Guid> people, CurrentMember me, AppDbContext db, Notifier notify, CancellationToken ct)
    {
        var list = people.Where(id => id != me.Id).Distinct().ToList();
        if (list.Count == 0) return;
        var by = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
        var lead = await db.Members.Where(m => m.Id == p.LeadMemberId).Select(m => m.User!.Name).FirstOrDefaultAsync(ct) ?? "";
        foreach (var id in list)
        {
            var leads = id == p.LeadMemberId;
            var (subject, html) = EmailTemplates.ProjectAdded(p.Name, p.Color, p.Goal, lead, p.StartDate, p.EndDate, by, leads, $"{notify.App}/board?project={p.Id}");
            await notify.NotifyAsync(id, "project", leads ? $"You're leading {p.Name}" : $"{by} added you to {p.Name}", p.Goal, $"/board?project={p.Id}", mail: _ => new Mail(EmailTopic.Projects, subject, html), ct: ct);
        }
    }

    /// <summary>Checks a new task and adds it. Every way of creating tasks comes through here. The caller tells people and saves.</summary>
    private static async Task<(TaskItem? task, IResult? bad)> AddTaskAsync(TaskRequest req, CurrentMember me, AppDbContext db, CancellationToken ct)
    {
        if (req.ProjectId is null) return (null, Refs.Invalid("projectId", "Pick a project."));
        if (Validation.Required(req.Title, "title", "Say what needs doing.") is { } bad) return (null, bad);
        var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == req.ProjectId && x.ArchivedAt == null, ct);
        if (p is null) return (null, Results.NotFound());
        if (!me.CanIn(p.LeadMemberId, Perm.CreateTasks)) return (null, Perm.Denied(Perm.CreateTasks));
        if (!await Refs.MemberAsync(db, req.AssigneeMemberId, ct)) return (null, Refs.Invalid("assigneeMemberId", "That person isn't in this workspace."));
        if (req.AssigneeMemberId is { } to && to != me.Id && !me.CanIn(p.LeadMemberId, Perm.Assign)) return (null, Perm.Denied(Perm.Assign));
        if (req.StartDate is { } s && req.DueDate is { } d && d < s) return (null, Refs.Invalid("dueDate", "The due date is before the start."));

        var last = Math.Max(await db.Tasks.MaxAsync(x => (double?)x.SortOrder, ct) ?? 0, db.Tasks.Local.Select(x => x.SortOrder).DefaultIfEmpty(0).Max());
        var t = new TaskItem
        {
            ProjectId = p.Id, Project = p, Number = p.NextTaskNumber++, Title = Validation.Clean(req.Title, 300),
            Description = Validation.Clean(req.Description, 10_000),
            Status = Enum.TryParse<TaskStatus>(req.Status, out var st) ? st : TaskStatus.ToDo,
            Priority = Enum.TryParse<TaskPriority>(req.Priority, out var pr) ? pr : TaskPriority.Normal,
            AssigneeMemberId = req.AssigneeMemberId, CreatedByMemberId = me.Id,
            StartDate = req.StartDate, DueDate = req.DueDate,
            EstimateHours = req.EstimateHours is > 0 ? Math.Min(req.EstimateHours.Value, 1000) : null,
            SortOrder = req.SortOrder ?? last + 1,
        };
        if (t.AssigneeMemberId is { } add && await JoinAsync(db, me, p, add, ct) is { } no) return (null, Refs.Invalid("assigneeMemberId", no));
        db.Tasks.Add(t);
        return (t, null);
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- Projects ----------
        g.MapGet("/projects", async (bool? archived, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var q = db.Projects.Where(p => archived == true ? p.ArchivedAt != null : p.ArchivedAt == null);
            return Results.Ok(await ProjectDtosAsync(db, q.OrderBy(p => p.Name), await TodayAsync(db, me, clock, ct), ct));
        });

        g.MapPost("/projects", async (ProjectRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.CreateProjects) is { } no) return no;
            if (Validation.Required(req.Name, "name", "Give the project a name.") is { } bad) return bad;
            if (req.StartDate is { } s && req.EndDate is { } e && e < s) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["The end date is before the start."] });

            if (!await Refs.MemberAsync(db, req.LeadMemberId, ct)) return Refs.Invalid("leadMemberId", "That person isn't in this workspace.");
            if (await IsGuestAsync(db, req.LeadMemberId, ct)) return Refs.Invalid("leadMemberId", "A guest can't lead a project.");
            var name = Validation.Clean(req.Name, 120);
            if (name.Length == 0) return Refs.Invalid("name", "Give the project a name.");
            var baseKey = new string(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]))
                .Where(char.IsAsciiLetterOrDigit).Take(3).ToArray());
            if (baseKey.Length < 2) baseKey = (new string(name.Where(char.IsAsciiLetter).ToArray()).ToUpperInvariant() + "PRJ")[..3];
            var key = baseKey; var n = 2;
            while (await db.Projects.IgnoreQueryFilters(AppDbContext.AlsoHidden).AnyAsync(p => p.Key == key, ct)) key = baseKey + n++;

            var count = await db.Projects.CountAsync(ct);
            var p = new Project
            {
                Name = name, Key = key, Goal = Validation.Clean(req.Goal, 300),
                Color = Validation.Color(req.Color, ProjectColors[count % ProjectColors.Length]),
                LeadMemberId = req.LeadMemberId ?? me.Id, StartDate = req.StartDate, EndDate = req.EndDate,
                HoursBudget = req.HoursBudget is > 0 ? req.HoursBudget : null,
                Visibility = Enum.TryParse<ProjectVisibility>(req.Visibility, out var vis) && Enum.IsDefined(vis) ? vis : me.Workspace!.DefaultProjectVisibility,
            };
            var memberIds = (req.MemberIds ?? []).Append(p.LeadMemberId!.Value).Append(me.Id).Distinct().ToList();
            var valid = await Refs.MembersAsync(db, memberIds, ct);
            p.Members = valid.Select(id => new ProjectMember { MemberId = id }).ToList();
            db.Projects.Add(p);
            if (req.CreateChat)
                db.Conversations.Add(new Conversation { Kind = ConversationKind.Project, ProjectId = p.Id, Title = p.Name,
                    Members = valid.Select(id => new ConversationMember { MemberId = id }).ToList() });
            await TellProjectAsync(p, valid, me, db, notify, ct);
            audit.Log(me.UserId, "project.created", "Project", p.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok((await ProjectDtosAsync(db, db.Projects.Where(x => x.Id == p.Id), await TodayAsync(db, me, clock, ct), ct))[0]);
        });

        // Dates and hours budget are replaced as sent: leaving one out, or null, clears it.
        g.MapPut("/projects/{id:guid}", async (Guid id, ProjectRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, Microsoft.AspNetCore.SignalR.IHubContext<ChatHub> hub, TimeProvider clock, CancellationToken ct) =>
        {
            var p = await db.Projects.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (!me.CanIn(p.LeadMemberId, Perm.EditProjects)) return Perm.Denied(Perm.EditProjects);
            if (!await Refs.MemberAsync(db, req.LeadMemberId, ct)) return Refs.Invalid("leadMemberId", "That person isn't in this workspace.");
            if (req.LeadMemberId != p.LeadMemberId && await IsGuestAsync(db, req.LeadMemberId, ct)) return Refs.Invalid("leadMemberId", "A guest can't lead a project.");
            if (Validation.Clean(req.Name, 120) is { Length: > 0 } newName) p.Name = newName;
            p.Goal = Validation.Clean(req.Goal ?? p.Goal, 300);
            p.Color = Validation.Color(req.Color, p.Color);
            var (hadLead, had) = (p.LeadMemberId, p.Members.Select(m => m.MemberId).ToHashSet());
            p.LeadMemberId = req.LeadMemberId ?? p.LeadMemberId;
            p.StartDate = req.StartDate; p.EndDate = req.EndDate;
            if (p.StartDate is { } ps && p.EndDate is { } pe && pe < ps) return Refs.Invalid("endDate", "The end date is before the start.");
            p.HoursBudget = req.HoursBudget is > 0 ? req.HoursBudget : null;
            if (req.MemberIds is { } ids)
            {
                var keep = (await Refs.MembersAsync(db, ids.Append(p.LeadMemberId!.Value), ct)).ToHashSet();
                var left = p.Members.Select(m => m.MemberId).Where(m => !keep.Contains(m)).ToHashSet();
                p.Members.RemoveAll(m => left.Contains(m.MemberId));
                foreach (var mid in keep.Where(k => p.Members.All(m => m.MemberId != k))) p.Members.Add(new ProjectMember { MemberId = mid });
                var chat = await db.Conversations.Include(c => c.Members).FirstOrDefaultAsync(c => c.ProjectId == p.Id, ct);
                if (chat is not null)
                {
                    chat.Members.RemoveAll(m => left.Contains(m.MemberId)); // off the project means out of its chat
                    foreach (var mid in keep.Where(k => chat.Members.All(m => m.MemberId != k))) chat.Members.Add(new ConversationMember { MemberId = mid });
                }
            }
            if (Enum.TryParse<ProjectVisibility>(req.Visibility, out var vis) && Enum.IsDefined(vis) && vis != p.Visibility)
            {
                p.Visibility = vis;
                audit.Log(me.UserId, "project.visibility_changed", "Project", p.Id, $"{p.Name}: {(vis == ProjectVisibility.Team ? "only its team" : "everyone")}");
            }
            // Only people who are new to it, and a new lead. Changing dates or the goal tells nobody.
            await TellProjectAsync(p, p.Members.Select(m => m.MemberId).Where(id => !had.Contains(id) || (id == p.LeadMemberId && id != hadLead)), me, db, notify, ct);
            await db.SaveChangesAsync(ct);
            await LiveChats.RecheckAsync(db, hub, me.WorkspaceId, ct);
            return Results.Ok((await ProjectDtosAsync(db, db.Projects.Where(x => x.Id == p.Id), await TodayAsync(db, me, clock, ct), ct))[0]);
        });

        // Archive hides a finished project everywhere but keeps its tasks and hours; ?restore=true brings it back.
        g.MapPost("/projects/{id:guid}/archive", async (Guid id, bool? restore, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (!me.CanIn(p.LeadMemberId, Perm.ArchiveProjects)) return Perm.Denied(Perm.ArchiveProjects);
            p.ArchivedAt = restore == true ? null : DateTimeOffset.UtcNow;
            audit.Log(me.UserId, restore == true ? "project.restored" : "project.archived", "Project", p.Id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // ---------- Tasks ----------
        // Without take: up to 1,000 in board order. With take: a page in list order, from skip on.
        g.MapGet("/tasks", async ([AsParameters] TaskFilter f, int? skip, int? take, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var today = await TodayAsync(db, me, clock, ct);
            var q = TaskLists.Filter(db, me, f, today);
            q = take is null ? q.OrderBy(t => t.SortOrder).ThenBy(t => t.DueDate).Take(1000) : TaskLists.InOrder(q).Skip(Math.Max(0, skip ?? 0)).Take(Math.Clamp(take.Value, 1, TaskLists.MaxEach));
            return Results.Ok(await ToDtosAsync(db, me, q, today, ct, brief: take is not null));
        });
        TaskLists.Map(g);

        g.MapPost("/tasks", async (TaskRequest req, CurrentMember me, AppDbContext db, Notifier notify, TimeProvider clock, CancellationToken ct) =>
        {
            var (t, bad) = await AddTaskAsync(req, me, db, ct);
            if (t is null) return bad!;
            if (t.AssigneeMemberId is { } who && who != me.Id)
                await TellAssigneeAsync(who, [t], me, db, notify, ct);
            await db.SaveChangesAsync(ct);
            var today = await TodayAsync(db, me, clock, ct);
            return Results.Ok((await ToDtosAsync(db, me, db.Tasks.Where(x => x.Id == t.Id), today, ct))[0]);
        });

        // Several tasks at once, all or none. After holds positions of earlier tasks in the same list, so a loop can't be made.
        g.MapPost("/tasks/batch", async (TaskBatchRequest req, CurrentMember me, AppDbContext db, Notifier notify, TimeProvider clock, CancellationToken ct) =>
        {
            if (req.Tasks is not { Count: > 0 and <= 50 }) return Refs.Invalid("tasks", "Choose between 1 and 50 tasks.");
            var made = new List<TaskItem>();
            foreach (var r in req.Tasks)
            {
                var (t, bad) = await AddTaskAsync(new TaskRequest(req.ProjectId, r.Title, r.Description, null, r.Priority, r.AssigneeMemberId, r.StartDate, r.DueDate, r.EstimateHours, null), me, db, ct);
                if (t is null) return bad!;
                foreach (var i in (r.After ?? []).Distinct())
                {
                    if (i < 0 || i >= made.Count) return Refs.Invalid("after", "A task can only wait for one that comes before it in the list.");
                    db.TaskDependencies.Add(new TaskDependency { TaskId = t.Id, DependsOnTaskId = made[i].Id });
                }
                made.Add(t);
            }
            // One message a person, not one a task.
            foreach (var g in made.Where(t => t.AssigneeMemberId is { } a && a != me.Id).GroupBy(t => t.AssigneeMemberId!.Value))
                await TellAssigneeAsync(g.Key, [.. g], me, db, notify, ct);
            await db.SaveChangesAsync(ct);
            var ids = made.Select(t => t.Id).ToList();
            return Results.Ok(await ToDtosAsync(db, me, db.Tasks.Where(x => ids.Contains(x.Id)).OrderBy(x => x.Number), await TodayAsync(db, me, clock, ct), ct));
        }).RequireRateLimiting("heavy");

        g.MapGet("/tasks/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, IFieldCipher cipher, TimeProvider clock, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).Include(x => x.Checklist).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            var today = await TodayAsync(db, me, clock, ct);
            var dto = (await ToDtosAsync(db, me, db.Tasks.Where(x => x.Id == id), today, ct))[0];
            var comments = new List<CommentDto>();
            foreach (var c in await db.Comments.AsNoTracking().Where(c => c.TaskId == id).OrderBy(c => c.CreatedAt).ToListAsync(ct))
                comments.Add(new CommentDto(c.Id, c.AuthorMemberId, await cipher.DecryptAsync(c.WorkspaceId, c.BodyCipher, ct), c.CreatedAt));
            // The total on the task is for everyone; who worked which hours follows the hours-privacy setting.
            var seen = HoursPrivacy.Visible(me.Workspace!, me.Member!, await db.Members.AsNoTracking().ToListAsync(ct)).ToList();
            var log = await db.TimeEntries.AsNoTracking().Where(e => e.TaskId == id && seen.Contains(e.MemberId)).OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt)
                .Select(e => new TimeLogDto(e.Id, e.MemberId, e.Date, Math.Round(e.Minutes / 60m, 2), e.Note, e.Source.ToString())).ToListAsync(ct);
            var deps = await db.TaskDependencies.AsNoTracking().Where(d => d.TaskId == id || d.DependsOnTaskId == id).ToListAsync(ct);
            var otherIds = deps.Select(d => d.TaskId == id ? d.DependsOnTaskId : d.TaskId).ToList();
            var others = await db.Tasks.AsNoTracking().Include(x => x.Project).Where(x => otherIds.Contains(x.Id)).ToListAsync(ct);
            var gone = deps.Where(d => d.TaskId == id && others.All(o => o.Id != d.DependsOnTaskId)).Select(d => d.DependsOnTaskId).ToList();
            var hiddenBlockers = gone.Count == 0 ? 0 : await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(x => gone.Contains(x.Id) && x.Status != TaskStatus.Done, ct);
            var depDtos = deps.Where(d => others.Any(o => o.Id == (d.TaskId == id ? d.DependsOnTaskId : d.TaskId))).Select(d =>
            {
                var o = others.First(x => x.Id == (d.TaskId == id ? d.DependsOnTaskId : d.TaskId));
                return new DependencyDto(o.Id, $"{o.Project!.Key}-{o.Number}", o.Title, o.Status.ToString(), d.TaskId == id ? "NeedsFirst" : "WaitingOnThis");
            });
            return Results.Ok(new TaskDetailDto(dto, t.CreatedByMemberId, t.Checklist.OrderBy(c => c.SortOrder), comments, log, depDtos, CanEdit(me, t, t.Project!),
                t.CreatedByMemberId == me.Id || me.CanIn(t.Project!.LeadMemberId, Perm.DeleteTasks), me.CanIn(t.Project!.LeadMemberId, Perm.Assign), hiddenBlockers));
        });

        g.MapPatch("/tasks/{id:guid}", async (Guid id, TaskRequest req, CurrentMember me, AppDbContext db, Notifier notify, TimeProvider clock, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!CanEdit(me, t, t.Project!)) return Results.Problem("Only the assignee, the creator, the project lead or a lead can change this task.", statusCode: 403);

            if (req.Title is not null) t.Title = Validation.Clean(req.Title, 300) is { Length: > 0 } title ? title : t.Title;
            if (req.Description is not null) t.Description = Validation.Clean(req.Description, 10_000);
            if (Enum.TryParse<TaskStatus>(req.Status, out var st) && st != t.Status)
            {
                if (st is TaskStatus.InProgress or TaskStatus.Done)
                {
                    // A blocker in a project this person can't see still blocks, but its title stays there.
                    var hidden = db.HiddenProjects;
                    var blockers = (await db.TaskDependencies.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(d => d.TaskId == id)
                        .Join(db.Tasks, d => d.DependsOnTaskId, x => x.Id, (d, x) => x).Where(x => x.Status != TaskStatus.Done).Select(x => new { x.Title, x.ProjectId }).ToListAsync(ct))
                        .Select(x => hidden.Contains(x.ProjectId) ? "a task in a project you can't see" : x.Title).ToList();
                    if (blockers.Count > 0) return Results.Problem(blockers.Count == 1 ? $"Finish “{blockers[0]}” first. This task depends on it." : $"Finish these first: {string.Join(", ", blockers.Select(b => $"“{b}”"))}.", statusCode: 409, title: "BLOCKED");
                }
                t.Status = st;
                if (st == TaskStatus.Done && t.CreatedByMemberId != me.Id && (await ProjectAccess.WhoSeesAsync(db, t.ProjectId, ct)).Contains(t.CreatedByMemberId))
                    await notify.NotifyAsync(t.CreatedByMemberId, "done", $"{t.Title} is done", t.Project!.Name, $"/tasks/{t.Id}", ct: ct);
            }
            if (Enum.TryParse<TaskPriority>(req.Priority, out var pr)) t.Priority = pr;
            var before = t.AssigneeMemberId;
            // Taking a task, or giving back your own, is always fine.
            if ((req.ClearAssignee ? t.AssigneeMemberId is { } had && had != me.Id : req.AssigneeMemberId is { } to && to != me.Id && to != t.AssigneeMemberId)
                && !me.CanIn(t.Project!.LeadMemberId, Perm.Assign)) return Perm.Denied(Perm.Assign);
            if (req.ClearAssignee) t.AssigneeMemberId = null;
            else if (req.AssigneeMemberId is { } a && a != t.AssigneeMemberId)
            {
                if (!await db.Members.AnyAsync(m => m.Id == a && m.Status != MemberStatus.Removed, ct)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["assigneeMemberId"] = ["That person isn't in this workspace."] });
                if (await JoinAsync(db, me, t.Project!, a, ct) is { } no) return Refs.Invalid("assigneeMemberId", no);
                t.AssigneeMemberId = a;
            }
            if (req.ClearStartDate) t.StartDate = null; else if (req.StartDate is not null) t.StartDate = req.StartDate;
            if (req.ClearDueDate) t.DueDate = null; else if (req.DueDate is not null) t.DueDate = req.DueDate;
            if (t.StartDate is { } s && t.DueDate is { } d && d < s) return Results.ValidationProblem(new Dictionary<string, string[]> { ["dueDate"] = ["The due date is before the start."] });
            if (req.EstimateHours is { } e) t.EstimateHours = e > 0 ? Math.Min(e, 1000) : null;
            if (req.SortOrder is { } so) t.SortOrder = so;
            if (t.AssigneeMemberId is { } now && now != before && now != me.Id) await TellAssigneeAsync(now, [t], me, db, notify, ct);
            await db.SaveChangesAsync(ct);
            var today = await TodayAsync(db, me, clock, ct);
            return Results.Ok((await ToDtosAsync(db, me, db.Tasks.Where(x => x.Id == id), today, ct))[0]);
        });

        g.MapDelete("/tasks/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, Audit audit, Services.Files.FileVault vault, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (t.CreatedByMemberId != me.Id && !me.CanIn(t.Project!.LeadMemberId, Perm.DeleteTasks)) return Perm.Denied(Perm.DeleteTasks);
            await db.TaskDependencies.Where(d => d.TaskId == id || d.DependsOnTaskId == id).ExecuteDeleteAsync(ct);
            await db.ChecklistItems.Where(c => c.TaskId == id).ExecuteDeleteAsync(ct);
            await db.Comments.Where(c => c.TaskId == id).ExecuteDeleteAsync(ct);
            await db.RunningTimers.Where(r => r.TaskId == id).ExecuteDeleteAsync(ct);
            // Logged hours are kept (they were worked); they stay on the project.
            await db.TimeEntries.Where(e => e.TaskId == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.TaskId, (Guid?)null), ct);
            var files = await db.Attachments.Where(a => a.TaskId == id).ToListAsync(ct);
            db.Attachments.RemoveRange(files);
            db.Tasks.Remove(t);
            audit.Log(me.UserId, "task.deleted", "Task", id, t.Title);
            await db.SaveChangesAsync(ct);
            foreach (var f in files) await vault.DeleteAsync(f, ct);
            return Results.NoContent();
        });

        g.MapPost("/tasks/{id:guid}/checklist", async (Guid id, ChecklistRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!CanEdit(me, t, t.Project!)) return Results.Forbid();
            if (Validation.Required(req.Text, "text", "Write the item.") is { } bad) return bad;
            var item = new ChecklistItem { TaskId = id, Text = Validation.Clean(req.Text, 300),
                SortOrder = (await db.ChecklistItems.Where(c => c.TaskId == id).MaxAsync(c => (int?)c.SortOrder, ct) ?? 0) + 1 };
            db.ChecklistItems.Add(item); await db.SaveChangesAsync(ct);
            return Results.Ok(item);
        });

        g.MapPatch("/checklist/{id:guid}", async (Guid id, ChecklistRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var item = await db.ChecklistItems.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (item is null) return Results.NotFound();
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == item.TaskId, ct);
            if (t is null) return Results.NotFound();
            if (!CanEdit(me, t, t.Project!)) return Results.Forbid();
            if (req.Done is { } done) item.Done = done;
            if (!string.IsNullOrWhiteSpace(req.Text)) item.Text = Validation.Clean(req.Text, 300);
            await db.SaveChangesAsync(ct);
            return Results.Ok(item);
        });

        g.MapDelete("/checklist/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var item = await db.ChecklistItems.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (item is null) return Results.NotFound();
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == item.TaskId, ct);
            if (t is null) return Results.NotFound();
            if (!CanEdit(me, t, t.Project!)) return Results.Forbid();
            db.ChecklistItems.Remove(item); await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/tasks/{id:guid}/comments", async (Guid id, CommentRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher,
            Notifier notify, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (Validation.Required(req.Body, "body", "Write a comment.") is { } bad) return bad;
            var body = Validation.Clean(req.Body, 4000);
            var c = new Comment { TaskId = id, AuthorMemberId = me.Id, BodyCipher = await cipher.EncryptAsync(me.WorkspaceId, body, ct) };
            db.Comments.Add(c);
            // Tell anyone @mentioned, then the assignee and creator, once each; the comment text itself is not copied into the notification.
            var people = await db.Members.AsNoTracking().Include(m => m.User).Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
            var author = people.First(p => p.Id == me.Id).User!.Name;
            // Nobody hears about a task in a project they can't open.
            var sees = await ProjectAccess.WhoSeesAsync(db, t.ProjectId, ct);
            var mentioned = people.Where(p => p.Id != me.Id && sees.Contains(p.Id) && PeopleEndpoints.Mentions(body, p.User!.Name)).Select(p => p.Id).ToList();
            foreach (var who in mentioned)
                await notify.NotifyAsync(who, "mention", $"{author} mentioned you in {t.Title}", "", $"/tasks/{t.Id}", mail: n => MailGroups.CommentMail(t, [new(t.Id, author, n.Id, true)], notify.App), ct: ct);
            foreach (var who in new[] { t.AssigneeMemberId, t.CreatedByMemberId }.OfType<Guid>().Distinct().Where(x => x != me.Id && sees.Contains(x) && !mentioned.Contains(x)))
                await notify.NotifyAsync(who, "comment", $"New comment on {t.Title}", t.Project!.Name, $"/tasks/{t.Id}", mail: n => MailGroups.CommentMail(t, [new(t.Id, author, n.Id)], notify.App), ct: ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new CommentDto(c.Id, c.AuthorMemberId, body, c.CreatedAt));
        }).RequireRateLimiting("chat");

        g.MapPost("/tasks/{id:guid}/dependencies/{dependsOn:guid}", async (Guid id, Guid dependsOn, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (id == dependsOn) return Results.Problem("A task can't wait on itself.", statusCode: 409);
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            var other = await db.Tasks.FirstOrDefaultAsync(x => x.Id == dependsOn, ct);
            if (t is null || other is null) return Results.NotFound();
            if (!CanEdit(me, t, t.Project!)) return Results.Forbid();
            // Reject loops: does `dependsOn` already (indirectly) wait on `id`?
            var edges = await db.TaskDependencies.AsNoTracking().ToListAsync(ct);
            var stack = new Stack<Guid>([dependsOn]); var seen = new HashSet<Guid>();
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                if (cur == id) return Results.Problem("That would make a loop of tasks waiting on each other.", statusCode: 409);
                if (!seen.Add(cur)) continue;
                foreach (var e in edges.Where(e => e.TaskId == cur)) stack.Push(e.DependsOnTaskId);
            }
            if (!edges.Any(e => e.TaskId == id && e.DependsOnTaskId == dependsOn))
                db.TaskDependencies.Add(new TaskDependency { TaskId = id, DependsOnTaskId = dependsOn });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapDelete("/tasks/{id:guid}/dependencies/{dependsOn:guid}", async (Guid id, Guid dependsOn, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!CanEdit(me, t, t.Project!)) return Results.Forbid();
            await db.TaskDependencies.Where(d => d.TaskId == id && d.DependsOnTaskId == dependsOn).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
    }
}
