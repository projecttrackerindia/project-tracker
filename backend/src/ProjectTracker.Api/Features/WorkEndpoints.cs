using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

public record ProjectRequest(string Name, string? Goal, string? Color, Guid? LeadMemberId, Guid[]? MemberIds,
    DateOnly? StartDate, DateOnly? EndDate, decimal? HoursBudget, bool CreateChat = true, string? Visibility = null, bool SameNameOk = false, Guid? TemplateId = null);
public record ProjectDto(Guid Id, string Name, string Key, string Goal, string Color, Guid? LeadMemberId, Guid[] MemberIds,
    DateOnly? StartDate, DateOnly? EndDate, decimal? HoursBudget, decimal? LoggedHours, int OpenTasks, int DoneTasks,
    int Progress, string Health, bool BudgetWarning, string Visibility, string[] HiddenStatuses, PhaseName[] Phases);
public record PhaseName(Guid Id, string Name);

public record TaskRequest(Guid? ProjectId, string? Title, string? Description, string? Status, string? Priority,
    Guid? AssigneeMemberId, DateOnly? StartDate, DateOnly? DueDate, decimal? EstimateHours, double? SortOrder,
    bool ClearAssignee = false, bool ClearDueDate = false, bool ClearStartDate = false,
    // FinishAnyway: done although sub-tasks are open. AlsoLater: for a repeating task, the ones still to come change too.
    Guid? ParentTaskId = null, bool ClearParent = false, bool FinishAnyway = false, bool AlsoLater = false,
    // Status takes a group (ToDo, InProgress, InReview, Waiting, Done, Cancelled) or the id of one of the workspace's own statuses.
    Guid? PhaseId = null, bool ClearPhase = false);
public record TaskDto(Guid Id, string Key, Guid ProjectId, string ProjectName, string ProjectColor, string Title,
    string Description, string Status, string Priority, Guid? AssigneeMemberId, DateOnly? StartDate, DateOnly? DueDate,
    decimal? EstimateHours, decimal? LoggedHours, int ChecklistDone, int ChecklistTotal, bool IsLate, int DaysLate,
    double SortOrder, DateTimeOffset? CompletedAt, Guid CreatedByMemberId, bool CanEdit,
    Guid? ParentTaskId, string? ParentTitle, int SubtasksDone, int SubtasksTotal, bool Repeats, Guid[] Labels, int FileCount = 0, string StatusKey = "", Guid? PhaseId = null);
public record TaskBatchItem(string? Title, string? Description, string? Priority, Guid? AssigneeMemberId, DateOnly? StartDate, DateOnly? DueDate, decimal? EstimateHours, int[]? After);
public record TaskBatchRequest(Guid? ProjectId, List<TaskBatchItem>? Tasks);
public record ChecklistRequest(string? Text, bool? Done);
public record CommentRequest(string Body, Guid[]? MentionIds = null);
public record CommentDto(Guid Id, Guid AuthorMemberId, string Body, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, bool CanDelete);
public record TimeLogDto(Guid Id, Guid MemberId, DateOnly Date, decimal Hours, string Note, string Source);
public record DependencyDto(Guid TaskId, string Key, string Title, string Status, string Direction);
public record TaskDetailDto(TaskDto Task, Guid CreatedByMemberId, IEnumerable<ChecklistItem> Checklist, IEnumerable<CommentDto> Comments,
    IEnumerable<TimeLogDto> TimeLog, IEnumerable<DependencyDto> Dependencies, bool CanEdit, bool CanDelete, bool CanAssign, bool Blocked,
    IReadOnlyList<TaskDto> Subtasks, decimal? HoursWithSubtasks, RepeatDto? Repeat, IReadOnlyList<PhaseName> Phases);

/// <summary>Why something about a task was turned down. As an answer for one task, or as a line in the answer for many.</summary>
internal sealed record No(int Status, string Why, string? Code = null, string? Field = null)
{
    public static No Role(string permission) => new(403, Perm.DeniedText(permission), "NOT_ALLOWED");
    public IResult Result => Field is not null ? Refs.Invalid(Field, Why) : Status == 404 ? Results.NotFound() : Results.Problem(Why, statusCode: Status, title: Code);
}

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
        var hours = await HoursAsync(db, me, db.TimeEntries.Where(e => e.TaskId != null && ids.Contains(e.TaskId.Value)), e => e.TaskId!.Value, ct);
        var steps = await db.ChecklistItems.Where(c => ids.Contains(c.TaskId)).GroupBy(c => c.TaskId)
            .Select(x => new { x.Key, Done = x.Count(c => c.Done), Total = x.Count() }).ToDictionaryAsync(x => x.Key, ct);
        var files = await db.Attachments.Where(a => a.TaskId != null && ids.Contains(a.TaskId.Value) && a.State != FileState.Uploading && a.State != FileState.Blocked).GroupBy(a => a.TaskId!.Value)
            .Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var parts = await db.Tasks.Where(t => t.ParentTaskId != null && ids.Contains(t.ParentTaskId.Value)).GroupBy(t => t.ParentTaskId!.Value)
            .Select(x => new { x.Key, Done = x.Count(t => t.Status == TaskStatus.Done), Total = x.Count(t => t.Status != TaskStatus.Cancelled) }).ToDictionaryAsync(x => x.Key, ct);
        var ups = rows.Where(r => r.t.ParentTaskId != null).Select(r => r.t.ParentTaskId!.Value).Distinct().ToList();
        var parents = ups.Count == 0 ? [] : await db.Tasks.Where(t => ups.Contains(t.Id)).Select(t => new { t.Id, t.Title }).ToDictionaryAsync(t => t.Id, t => t.Title, ct);
        var labels = (await db.TaskLabels.AsNoTracking().Where(l => ids.Contains(l.TaskId)).ToListAsync(ct)).ToLookup(l => l.TaskId, l => l.LabelId);
        return rows.Select(r =>
        {
            var part = parts.GetValueOrDefault(r.t.Id);
            var parent = r.t.ParentTaskId is { } up ? parents.GetValueOrDefault(up) : null;
            var late = r.t.Status != TaskStatus.Done && r.t.Status != TaskStatus.Cancelled && r.t.Status != TaskStatus.Waiting && r.t.DueDate is { } d && d < today;
            var step = steps.GetValueOrDefault(r.t.Id);
            return new TaskDto(r.t.Id, $"{r.ProjectKey}-{r.t.Number}", r.t.ProjectId, r.ProjectName, r.ProjectColor, r.t.Title,
                brief ? "" : r.t.Description, r.t.Status.ToString(), r.t.Priority.ToString(), r.t.AssigneeMemberId, r.t.StartDate, r.t.DueDate,
                r.t.EstimateHours, hours.GetValueOrDefault(r.t.Id, 0), step?.Done ?? 0, step?.Total ?? 0, late,
                late ? today.DayNumber - r.t.DueDate!.Value.DayNumber : 0, r.t.SortOrder, r.t.CompletedAt,
                r.t.CreatedByMemberId, CanEdit(me, r.t, r.LeadMemberId),
                parent is null ? null : r.t.ParentTaskId, parent, part?.Done ?? 0, part?.Total ?? 0, r.t.RepeatId != null, [.. labels[r.t.Id]], files.GetValueOrDefault(r.t.Id), WorkStyle.KeyOf(r.t), r.t.PhaseId);
        }).ToList();
    }

    /// <summary>
    /// Hours by task or project, for this person. Empty where someone worked whose hours they may not see: with one person on it, the total is that
    /// person's hours.
    /// </summary>
    private static async Task<Dictionary<Guid, decimal?>> HoursAsync(AppDbContext db, CurrentMember me, IQueryable<TimeEntry> entries, System.Linq.Expressions.Expression<Func<TimeEntry, Guid>> by, CancellationToken ct)
    {
        if (me.Can(Perm.SeeHours)) return await entries.GroupBy(by).Select(x => new { x.Key, Sum = x.Sum(e => e.Minutes) }).ToDictionaryAsync(x => x.Key, x => (decimal?)Math.Round(x.Sum / 60m, 2), ct);
        var seen = HoursPrivacy.Visible(me.Workspace!, me.Member!, await db.Members.AsNoTracking().ToListAsync(ct)).ToList();
        return await entries.GroupBy(by).Select(x => new { x.Key, Sum = x.Sum(e => e.Minutes), Others = x.Count(e => !seen.Contains(e.MemberId)) })
            .ToDictionaryAsync(x => x.Key, x => x.Others > 0 ? null : (decimal?)Math.Round(x.Sum / 60m, 2), ct);
    }

    public static async Task<List<ProjectDto>> ProjectDtosAsync(AppDbContext db, CurrentMember me, IQueryable<Project> q, DateOnly today, CancellationToken ct)
    {
        var projects = await q.AsNoTracking().Select(p => new { p, MemberIds = p.Members.Select(m => m.MemberId).ToArray() }).ToListAsync(ct);
        var ids = projects.Select(r => r.p.Id).ToList();
        var tasks = await db.Tasks.Where(t => ids.Contains(t.ProjectId)).GroupBy(t => t.ProjectId)
            .Select(x => new { x.Key, Done = x.Count(t => t.Status == TaskStatus.Done), All = x.Count(t => t.Status != TaskStatus.Cancelled) }).ToDictionaryAsync(x => x.Key, ct);
        var hours = await HoursAsync(db, me, db.TimeEntries.Where(e => e.ProjectId != null && ids.Contains(e.ProjectId.Value)), e => e.ProjectId!.Value, ct);
        var phases = (await db.Set<ProjectPhase>().AsNoTracking().Where(x => ids.Contains(x.ProjectId)).OrderBy(x => x.SortOrder).ToListAsync(ct)).ToLookup(x => x.ProjectId, x => new PhaseName(x.Id, x.Name));
        var rows = projects.Select(r => (r.p, r.MemberIds, Done: tasks.GetValueOrDefault(r.p.Id)?.Done ?? 0, Open: tasks.GetValueOrDefault(r.p.Id) is { } n ? n.All - n.Done : 0, Logged: hours.GetValueOrDefault(r.p.Id, 0)));
        return rows.Select(r =>
        {
            var total = r.Open + r.Done;
            var progress = total == 0 ? 0 : (int)Math.Round(100.0 * r.Done / total);
            var health = r.p.EndDate is { } end && progress < 100
                ? end < today ? "Late" : end.DayNumber - today.DayNumber <= 7 && progress < 90 ? "AtRisk" : "OnTrack"
                : "OnTrack";
            var budget = me.IsGuest ? null : r.p.HoursBudget; // what was agreed on is for the company
            return new ProjectDto(r.p.Id, r.p.Name, r.p.Key, r.p.Goal, r.p.Color, r.p.LeadMemberId, r.MemberIds,
                r.p.StartDate, r.p.EndDate, budget, r.Logged, r.Open, r.Done, progress, health,
                budget is { } b && b > 0 && r.Logged >= b * 0.8m, r.p.Visibility.ToString(), r.p.HiddenStatuses, [.. phases[r.p.Id]]);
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

    /// <summary>A name without capitals, spaces and signs: "Phone Pay API" and "phonepay-api" are the same.</summary>
    internal static string Plain(string name) => new string([.. name.Normalize(System.Text.NormalizationForm.FormKC).Where(char.IsLetterOrDigit)]).ToLowerInvariant() is { Length: > 0 } s ? s : name.Trim();

    /// <summary>Another project with this name, if there is one this person can see. A hidden one isn't given away.</summary>
    private static async Task<IResult?> AlikeAsync(AppDbContext db, string name, Guid? self, CancellationToken ct)
    {
        var want = Plain(name);
        var twin = (await db.Projects.Where(p => p.ArchivedAt == null && p.Id != self).Select(p => p.Name).ToListAsync(ct)).Find(n => Plain(n) == want);
        return twin is null ? null : Results.Problem($"There is already a project called “{twin}”.", statusCode: 409, title: "SAME_NAME");
    }

    /// <summary>Only an admin's project setting or its lead counts; a guest can be on a team but never lead it.</summary>
    private static Task<bool> IsGuestAsync(AppDbContext db, Guid? id, CancellationToken ct) => db.Members.AnyAsync(m => m.Id == id && m.Role == MemberRole.Guest, ct);

    /// <summary>One notice and one email a person, however many tasks. More tasks in the next minutes join the same email.</summary>
    internal static async Task TellAssigneeAsync(Guid who, IReadOnlyList<TaskItem> tasks, CurrentMember me, AppDbContext db, Notifier notify, CancellationToken ct)
    {
        var by = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
        var t = tasks[0];
        var projects = tasks.Select(x => x.ProjectId).Distinct().Count();
        await notify.NotifyAsync(who, "assigned", tasks.Count == 1 ? $"{(t.Priority == TaskPriority.Urgent ? "Urgent" : "You have a new task")}: {t.Title}" : $"You have {tasks.Count} new tasks",
            projects > 1 ? $"In {projects} projects" : $"{t.Project!.Name}{(tasks.Count == 1 && t.DueDate is { } d ? $" · due {d:ddd d MMM}" : "")}",
            tasks.Count == 1 ? $"/tasks/{t.Id}" : projects > 1 ? $"/tasks?assignee={who}" : $"/tasks?project={t.ProjectId}&assignee={who}", mail: _ => MailGroups.TaskMail(tasks, [by], notify.App), about: tasks.Count == 1 ? About.This(t) : projects > 1 ? default : new(t.ProjectId), ct: ct);
    }

    /// <summary>Drop other work: whoever has the task hears at once that it has become urgent.</summary>
    internal static async Task TellUrgentAsync(TaskItem t, CurrentMember me, Notifier notify, CancellationToken ct)
    {
        if (t.AssigneeMemberId is not { } who || who == me.Id || t.Status is TaskStatus.Done or TaskStatus.Cancelled) return;
        await notify.NotifyAsync(who, "assigned", $"Urgent now: {t.Title}", $"{t.Project!.Name}{(t.DueDate is { } d ? $" · due {d:ddd d MMM}" : "")}", $"/tasks/{t.Id}", about: About.This(t), ct: ct);
    }

    /// <summary>Tells whoever made these tasks that they are done: one notice, however many.</summary>
    internal static async Task TellDoneAsync(Guid creator, IReadOnlyList<TaskItem> tasks, CurrentMember me, AppDbContext db, Notifier notify, CancellationToken ct)
    {
        if (creator == me.Id) return;
        var seen = new List<TaskItem>();
        foreach (var g in tasks.GroupBy(t => t.ProjectId)) if ((await ProjectAccess.WhoSeesAsync(db, g.Key, ct)).Contains(creator)) seen.AddRange(g);
        if (seen.Count == 0) return;
        var t = seen[0];
        await notify.NotifyAsync(creator, "done", seen.Count == 1 ? $"{t.Title} is done" : $"{seen.Count} tasks you made are done", t.Project!.Name, seen.Count == 1 ? $"/tasks/{t.Id}" : $"/tasks?project={t.ProjectId}&status={WorkStyle.KeyOf(t)}", about: seen.Count == 1 ? About.This(t) : new(t.ProjectId), ct: ct);
    }

    private static async Task TellProjectAsync(Project p, IEnumerable<Guid> people, CurrentMember me, AppDbContext db, Notifier notify, CancellationToken ct)
    {
        var list = people.Where(id => id != me.Id).Distinct().ToList();
        if (list.Count == 0) return;
        var by = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
        var lead = await db.Members.Where(m => m.Id == p.LeadMemberId).Select(m => m.NameHidden && m.Status != MemberStatus.Active ? "" : m.User!.Name).FirstOrDefaultAsync(ct) ?? "";
        foreach (var id in list)
        {
            var leads = id == p.LeadMemberId;
            var (subject, html) = EmailTemplates.ProjectAdded(p.Name, p.Color, p.Goal, lead, p.StartDate, p.EndDate, by, leads, $"{notify.App}/board?project={p.Id}");
            await notify.NotifyAsync(id, "project", leads ? $"You're leading {p.Name}" : $"{by} added you to {p.Name}", p.Goal, $"/board?project={p.Id}", mail: _ => new Mail(EmailTopic.Projects, subject, html), about: new(p.Id), ct: ct);
        }
    }

    /// <summary>Checks a new task and adds it. Every way of creating tasks comes through here. The caller tells people and saves.</summary>
    internal static async Task<(TaskItem? task, IResult? bad)> AddTaskAsync(TaskRequest req, CurrentMember me, AppDbContext db, CancellationToken ct)
    {
        if (req.ProjectId is null) return (null, Refs.Invalid("projectId", "Pick a project."));
        if (Choices.Wrong(req) is { } odd) return (null, odd.Result);
        if (Validation.Required(req.Title, "title", "Say what needs doing.") is { } bad) return (null, bad);
        var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == req.ProjectId && x.ArchivedAt == null, ct);
        if (p is null) return (null, Results.NotFound());
        if (!me.CanIn(p.LeadMemberId, Perm.CreateTasks)) return (null, Perm.Denied(Perm.CreateTasks));
        if (!await Refs.MemberAsync(db, req.AssigneeMemberId, ct)) return (null, Refs.Invalid("assigneeMemberId", "That person isn't in this workspace."));
        if (req.AssigneeMemberId is { } to && to != me.Id && !me.CanIn(p.LeadMemberId, Perm.Assign)) return (null, Perm.Denied(Perm.Assign));
        if (req.StartDate is { } s && req.DueDate is { } d && d < s) return (null, Refs.Invalid("dueDate", "The due date is before the start."));

        if (req.ParentTaskId is { } up && await ParentAsync(db, null, p.Id, up, ct) is { } wrong) return (null, wrong.Result);

        WorkStatus? into = null;
        if (req.Status is not null && (into = await WorkStyle.FindAsync(db, req.Status, ct)) is null) return (null, Refs.Invalid("status", "That status isn't known."));
        if (req.PhaseId is { } ph && !await db.Set<ProjectPhase>().AnyAsync(x => x.Id == ph && x.ProjectId == p.Id, ct)) return (null, Refs.Invalid("phaseId", "That phase isn't in this project."));

        var last = Math.Max(await db.Tasks.MaxAsync(x => (double?)x.SortOrder, ct) ?? 0, db.Tasks.Local.Select(x => x.SortOrder).DefaultIfEmpty(0).Max());
        var t = new TaskItem
        {
            ProjectId = p.Id, Project = p, Number = p.NextTaskNumber++, Title = Validation.Clean(req.Title, 300),
            Description = Validation.Clean(req.Description, 10_000),
            Status = into?.Group ?? TaskStatus.ToDo, StatusId = into is { IsBase: false } ? into.Id : null, PhaseId = req.PhaseId,
            Priority = Enum.TryParse<TaskPriority>(req.Priority, out var pr) ? pr : TaskPriority.Normal,
            AssigneeMemberId = req.AssigneeMemberId, CreatedByMemberId = me.Id,
            StartDate = req.StartDate, DueDate = req.DueDate,
            EstimateHours = req.EstimateHours is > 0 ? Math.Min(req.EstimateHours.Value, 1000) : null,
            SortOrder = req.SortOrder ?? Numbers.After(last), ParentTaskId = req.ParentTaskId,
        };
        if (t.AssigneeMemberId is { } add && await JoinAsync(db, me, p, add, ct) is { } no) return (null, Refs.Invalid("assigneeMemberId", no));
        db.Tasks.Add(t);
        return (t, null);
    }

    /// <summary>Can this task be a part of that one? One level deep, in the same project. Child is null for a new task.</summary>
    internal static async Task<No?> ParentAsync(AppDbContext db, TaskItem? child, Guid projectId, Guid parentId, CancellationToken ct)
    {
        No Wrong(string why) => new(400, why, Field: "parentTaskId");
        if (child?.Id == parentId) return Wrong("A task can't be part of itself.");
        if (await db.Tasks.FirstOrDefaultAsync(x => x.Id == parentId, ct) is not { } up || up.ProjectId != projectId) return Wrong("Pick a task in the same project.");
        if (up.ParentTaskId is not null) return Wrong($"“{up.Title}” is a sub-task itself. Sub-tasks go one level deep.");
        if (child is null) return null;
        if (await db.Tasks.AnyAsync(x => x.ParentTaskId == child.Id, ct)) return Wrong("This task has sub-tasks of its own, so it can't become one.");
        return child.RepeatId is not null ? Wrong("A repeating task can't be a sub-task. Stop repeating it first.") : null;
    }

    /// <summary>
    /// Changes a task as asked, or says why not. Every way of changing tasks comes through here, one or many. Nothing is saved and nobody is
    /// told: that is for the caller. After a refusal the task may be half changed, so it must not be saved.
    /// </summary>
    internal static async Task<No?> ChangeAsync(TaskItem t, TaskRequest req, CurrentMember me, AppDbContext db, CancellationToken ct)
    {
        if (!CanEdit(me, t, t.Project!)) return new(403, "Only the assignee, the creator, the project lead or a lead can change this task.");
        if (Choices.Wrong(req) is { } odd) return odd;
        if (req.Title is not null) t.Title = Validation.Clean(req.Title, 300) is { Length: > 0 } title ? title : t.Title;
        if (req.Description is not null) t.Description = Validation.Clean(req.Description, 10_000);
        if (req.Status is not null && !string.Equals(req.Status, WorkStyle.KeyOf(t), StringComparison.OrdinalIgnoreCase))
        {
            if (await WorkStyle.FindAsync(db, req.Status, ct) is not { } into) return new(400, "That status isn't known.", Field: "status");
            var (from, st) = (t.Status, into.Group);
            var doneNow = db.Tasks.Local.Where(x => x.Status == TaskStatus.Done).Select(x => x.Id).ToHashSet(); // finished in this same request
            if (st != from && (st is TaskStatus.InProgress or TaskStatus.Done))
            {
                // A blocker in a project this person can't see still blocks, but nothing is said about it.
                var hidden = db.HiddenProjects;
                var all = (await db.TaskDependencies.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(d => d.TaskId == t.Id)
                    .Join(db.Tasks, d => d.DependsOnTaskId, x => x.Id, (d, x) => x).Where(x => x.Status != TaskStatus.Done && x.Status != TaskStatus.Cancelled).Select(x => new { x.Id, x.Title, x.ProjectId }).ToListAsync(ct))
                    .Where(x => !doneNow.Contains(x.Id)).ToList();
                if (all.Count > 0 && all.TrueForAll(x => hidden.Contains(x.ProjectId))) return new(409, "Blocked. This task can't start yet.", "BLOCKED");
                var blockers = all.Where(x => !hidden.Contains(x.ProjectId)).Select(x => x.Title).ToList();
                if (blockers.Count > 0) return new(409, blockers.Count == 1 ? $"Finish “{blockers[0]}” first. This task depends on it." : $"Finish these first: {string.Join(", ", blockers.Select(b => $"“{b}”"))}.", "BLOCKED");
            }
            if (st != from && st == TaskStatus.Done && !req.FinishAnyway)
            {
                var open = (await db.Tasks.AsNoTracking().Where(x => x.ParentTaskId == t.Id && x.Status != TaskStatus.Done && x.Status != TaskStatus.Cancelled).Select(x => x.Id).ToListAsync(ct)).Count(x => !doneNow.Contains(x));
                if (open > 0) return new(409, open == 1 ? "One sub-task is still open." : $"{open} sub-tasks are still open.", "OPEN_SUBTASKS");
            }
            (t.Status, t.StatusId) = (st, into.IsBase ? null : into.Id);
        }
        if (req.ClearPhase) t.PhaseId = null;
        else if (req.PhaseId is { } ph && ph != t.PhaseId)
        {
            if (!await db.Set<ProjectPhase>().AnyAsync(x => x.Id == ph && x.ProjectId == t.ProjectId, ct)) return new(400, "That phase isn't in this project.", Field: "phaseId");
            t.PhaseId = ph;
        }
        if (Enum.TryParse<TaskPriority>(req.Priority, out var pr)) t.Priority = pr;
        // Taking a task, or giving back your own, is always fine.
        if ((req.ClearAssignee ? t.AssigneeMemberId is { } had && had != me.Id : req.AssigneeMemberId is { } to && to != me.Id && to != t.AssigneeMemberId)
            && !me.CanIn(t.Project!.LeadMemberId, Perm.Assign)) return No.Role(Perm.Assign);
        if (req.ClearAssignee) t.AssigneeMemberId = null;
        else if (req.AssigneeMemberId is { } a && a != t.AssigneeMemberId)
        {
            if (!await db.Members.AnyAsync(m => m.Id == a && m.Status != MemberStatus.Removed, ct)) return new(400, "That person isn't in this workspace.", Field: "assigneeMemberId");
            if (await JoinAsync(db, me, t.Project!, a, ct) is { } no) return new(400, no, Field: "assigneeMemberId");
            t.AssigneeMemberId = a;
        }
        if (req.ClearStartDate) t.StartDate = null; else if (req.StartDate is not null) t.StartDate = req.StartDate;
        if (req.ClearDueDate) t.DueDate = null; else if (req.DueDate is not null) t.DueDate = req.DueDate;
        if (t.StartDate is { } s && t.DueDate is { } d && d < s) return new(400, "The due date is before the start.", Field: "dueDate");
        if (req.EstimateHours is { } e) t.EstimateHours = e > 0 ? Math.Min(e, 1000) : null;
        if (req.SortOrder is { } so) t.SortOrder = so;
        if (req.ClearParent) t.ParentTaskId = null;
        else if (req.ParentTaskId is { } up && up != t.ParentTaskId)
        {
            if (await ParentAsync(db, t, t.ProjectId, up, ct) is { } wrong) return wrong;
            t.ParentTaskId = up;
        }
        if (req.AlsoLater && t.RepeatId is { } rid && await db.TaskRepeats.FirstOrDefaultAsync(r => r.Id == rid, ct) is { } repeat) await Repeats.CopyAsync(db, repeat, t, ct);
        return null;
    }

    /// <summary>May delete it, and so may bring it back.</summary>
    internal static bool CanDelete(CurrentMember me, TaskItem t, Project p) => t.CreatedByMemberId == me.Id || me.CanIn(p.LeadMemberId, Perm.DeleteTasks);
    /// <summary>Removing a comment: whoever wrote it, the project's lead, owners and admins.</summary>
    internal static bool CanDrop(CurrentMember me, Comment c, Project p) => c.AuthorMemberId == me.Id || me.IsAdmin || !me.IsGuest && p.LeadMemberId == me.Id;

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- Projects ----------
        g.MapGet("/projects", async (bool? archived, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var q = db.Projects.Where(p => archived == true ? p.ArchivedAt != null : p.ArchivedAt == null);
            return Results.Ok(await ProjectDtosAsync(db, me, q.OrderBy(p => p.Name), await TodayAsync(db, me, clock, ct), ct));
        });

        g.MapPost("/projects", async (ProjectRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.CreateProjects) is { } no) return no;
            if (Validation.Required(req.Name, "name", "Give the project a name.") is { } bad) return bad;
            if (req.StartDate is { } s && req.EndDate is { } e && e < s) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["The end date is before the start."] });

            if (!await Refs.MemberAsync(db, req.LeadMemberId, ct)) return Refs.Invalid("leadMemberId", "That person isn't in this workspace.");
            if (await IsGuestAsync(db, req.LeadMemberId, ct)) return Refs.Invalid("leadMemberId", "A guest can't lead a project.");
            if (Names.Refuse(req.Name, "name") is { } badName) return badName;
            var name = Names.Clean(req.Name, 120);
            if (name.Length == 0) return Refs.Invalid("name", "Give the project a name.");
            if (!req.SameNameOk && await AlikeAsync(db, name, null, ct) is { } twin) return twin;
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
            if (req.TemplateId is { } tid && !await Templates.UseAsync(db, tid, p, me, WorkCalendar.Today(me.Workspace!, clock), ct)) return Refs.Invalid("templateId", "That template isn't there any more.");
            if (req.CreateChat)
                db.Conversations.Add(new Conversation { Kind = ConversationKind.Project, ProjectId = p.Id, Title = p.Name,
                    Members = valid.Select(id => new ConversationMember { MemberId = id }).ToList() });
            await TellProjectAsync(p, valid, me, db, notify, ct);
            audit.Log(me.UserId, "project.created", "Project", p.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok((await ProjectDtosAsync(db, me, db.Projects.Where(x => x.Id == p.Id), await TodayAsync(db, me, clock, ct), ct))[0]);
        });

        // Dates and hours budget are replaced as sent: leaving one out, or null, clears it.
        g.MapPut("/projects/{id:guid}", async (Guid id, ProjectRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, Microsoft.AspNetCore.SignalR.IHubContext<ChatHub> hub, TimeProvider clock, CancellationToken ct) =>
        {
            var p = await db.Projects.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (!me.CanIn(p.LeadMemberId, Perm.EditProjects)) return Perm.Denied(Perm.EditProjects);
            if (!await Refs.MemberAsync(db, req.LeadMemberId, ct)) return Refs.Invalid("leadMemberId", "That person isn't in this workspace.");
            if (req.LeadMemberId != p.LeadMemberId && await IsGuestAsync(db, req.LeadMemberId, ct)) return Refs.Invalid("leadMemberId", "A guest can't lead a project.");
            if (Names.Refuse(req.Name, "name", p.Name) is { } badName) return badName;
            if (Names.Clean(req.Name, 120) is { Length: > 0 } newName)
            {
                if (!req.SameNameOk && Plain(newName) != Plain(p.Name) && await AlikeAsync(db, newName, p.Id, ct) is { } twin) return twin;
                p.Name = newName;
            }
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
            return Results.Ok((await ProjectDtosAsync(db, me, db.Projects.Where(x => x.Id == p.Id), await TodayAsync(db, me, clock, ct), ct))[0]);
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
                comments.Add(new CommentDto(c.Id, c.AuthorMemberId, await cipher.DecryptAsync(c.WorkspaceId, c.BodyCipher, ct), c.CreatedAt, c.EditedAt, CanDrop(me, c, t.Project!)));
            // Who worked which hours, and the total, follow the hours-privacy setting.
            var seen = HoursPrivacy.Visible(me.Workspace!, me.Member!, await db.Members.AsNoTracking().ToListAsync(ct)).ToList();
            var log = await db.TimeEntries.AsNoTracking().Where(e => e.TaskId == id && seen.Contains(e.MemberId)).OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt)
                .Select(e => new TimeLogDto(e.Id, e.MemberId, e.Date, Math.Round(e.Minutes / 60m, 2), e.Note, e.Source.ToString())).ToListAsync(ct);
            var deps = await db.TaskDependencies.AsNoTracking().Where(d => d.TaskId == id || d.DependsOnTaskId == id).ToListAsync(ct);
            var otherIds = deps.Select(d => d.TaskId == id ? d.DependsOnTaskId : d.TaskId).ToList();
            var others = await db.Tasks.AsNoTracking().Include(x => x.Project).Where(x => otherIds.Contains(x.Id)).ToListAsync(ct);
            var gone = deps.Where(d => d.TaskId == id && others.All(o => o.Id != d.DependsOnTaskId)).Select(d => d.DependsOnTaskId).ToList();
            // Only that it waits, never for what: the blocker can be in a project this person can't see.
            var blocked = deps.Any(d => d.TaskId == id && others.Any(o => o.Id == d.DependsOnTaskId && o.Status != TaskStatus.Done && o.Status != TaskStatus.Cancelled))
                || gone.Count > 0 && await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoHidden).AnyAsync(x => gone.Contains(x.Id) && x.Status != TaskStatus.Done && x.Status != TaskStatus.Cancelled, ct);
            var depDtos = deps.Where(d => others.Any(o => o.Id == (d.TaskId == id ? d.DependsOnTaskId : d.TaskId))).Select(d =>
            {
                var o = others.First(x => x.Id == (d.TaskId == id ? d.DependsOnTaskId : d.TaskId));
                return new DependencyDto(o.Id, $"{o.Project!.Key}-{o.Number}", o.Title, o.Status.ToString(), d.TaskId == id ? "NeedsFirst" : "WaitingOnThis");
            });
            var parts = await ToDtosAsync(db, me, db.Tasks.Where(x => x.ParentTaskId == id).OrderBy(x => x.SortOrder).ThenBy(x => x.Number), today, ct, brief: true);
            var repeat = t.RepeatId is { } rid ? await db.TaskRepeats.AsNoTracking().FirstOrDefaultAsync(r => r.Id == rid, ct) : null;
            return Results.Ok(new TaskDetailDto(dto, t.CreatedByMemberId, t.Checklist.OrderBy(c => c.SortOrder), comments, log, depDtos, CanEdit(me, t, t.Project!),
                CanDelete(me, t, t.Project!), me.CanIn(t.Project!.LeadMemberId, Perm.Assign), blocked, parts, parts.Aggregate(dto.LoggedHours, (sum, x) => sum + x.LoggedHours), repeat is null ? null : RepeatDto.Of(repeat),
                await db.Set<ProjectPhase>().AsNoTracking().Where(x => x.ProjectId == t.ProjectId).OrderBy(x => x.SortOrder).Select(x => new PhaseName(x.Id, x.Name)).ToListAsync(ct)));
        });

        g.MapPatch("/tasks/{id:guid}", async (Guid id, TaskRequest req, CurrentMember me, AppDbContext db, Notifier notify, TimeProvider clock, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            var (creator, before) = (t.CreatedByMemberId, (t.Status, t.AssigneeMemberId, t.Priority));
            if (await ChangeAsync(t, req, me, db, ct) is { } no) return no.Result;
            if (t.Status == TaskStatus.Done && before.Status != TaskStatus.Done) await TellDoneAsync(creator, [t], me, db, notify, ct);
            if (t.AssigneeMemberId is { } now && now != before.AssigneeMemberId && now != me.Id) await TellAssigneeAsync(now, [t], me, db, notify, ct);
            else if (t.Priority == TaskPriority.Urgent && before.Priority != TaskPriority.Urgent) await TellUrgentAsync(t, me, notify, ct);
            await db.SaveChangesAsync(ct);
            var today = await TodayAsync(db, me, clock, ct);
            return Results.Ok((await ToDtosAsync(db, me, db.Tasks.Where(x => x.Id == id), today, ct))[0]);
        });

        // Kept for 30 days with everything on it. ?later=true also ends its repeats.
        g.MapDelete("/tasks/{id:guid}", async (Guid id, bool? later, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!CanDelete(me, t, t.Project!)) return Perm.Denied(Perm.DeleteTasks);
            if (later == true && t.RepeatId is { } r) await Repeats.StopAsync(db, r, ct);
            await TaskBin.PutAsync(db, t, me, DateTimeOffset.UtcNow, ct);
            audit.Log(me.UserId, "task.deleted", "Task", id, t.Title);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        WorkStyleEndpoints.Map(g);
        TaskActions.Map(g);
        TaskExtras.Map(g);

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
            var others = people.Where(p => p.Id != me.Id && sees.Contains(p.Id)).Select(p => (p.Id, p.User!.Name)).ToList();
            if (req.MentionIds?.Any(x => x != me.Id && others.All(o => o.Id != x)) == true) return Refs.Invalid("mentionIds", "Someone you mentioned can't open this task.");
            var mentioned = ChatRules.Mentioned(body, others, req.MentionIds);
            foreach (var who in mentioned)
                await notify.NotifyAsync(who, "mention", $"{author} mentioned you in {t.Title}", "", $"/tasks/{t.Id}", mail: n => MailGroups.CommentMail(t, [new(t.Id, author, n.Id, true)], notify.App), about: About.This(t), ct: ct);
            foreach (var who in new[] { t.AssigneeMemberId, t.CreatedByMemberId }.OfType<Guid>().Distinct().Where(x => x != me.Id && sees.Contains(x) && !mentioned.Contains(x)))
                await notify.NotifyAsync(who, "comment", $"New comment on {t.Title}", t.Project!.Name, $"/tasks/{t.Id}", mail: n => MailGroups.CommentMail(t, [new(t.Id, author, n.Id)], notify.App), about: About.This(t), ct: ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new CommentDto(c.Id, c.AuthorMemberId, body, c.CreatedAt, null, true));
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
