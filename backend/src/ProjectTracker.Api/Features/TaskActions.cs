using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

/// <summary>One change for many tasks. Exactly one thing at a time, so the answer can say what happened.</summary>
public record BulkRequest(Guid[]? Ids, string? Status = null, string? Priority = null, Guid? AssigneeMemberId = null, bool ClearAssignee = false, DateOnly? DueDate = null, bool ClearDueDate = false,
    Guid? ProjectId = null, Guid? AddLabelId = null, Guid? RemoveLabelId = null, bool Delete = false, bool Restore = false, bool FinishAnyway = false, Guid? PhaseId = null, bool ClearPhase = false);
public record BulkSkip(Guid Id, string Title, string Why, string? Code);
public record BulkDto(IReadOnlyList<Guid> Changed, IReadOnlyList<BulkSkip> Skipped);
public record MoveRequest(Guid ProjectId);
public record MoveDto(TaskDto Task, bool AssigneeCleared);
public record TaskEventDto(long Id, Guid? MemberId, string Field, string Old, string New, DateTimeOffset At);
public record TaskHistoryDto(IReadOnlyList<TaskEventDto> Items, bool More, Guid CreatedByMemberId, DateTimeOffset CreatedAt);
public record DeletedTaskDto(Guid Id, string Key, string Title, DateTimeOffset DeletedAt, Guid? DeletedByMemberId, int DaysLeft, int Subtasks, bool CanRestore);

/// <summary>History, deleted tasks, comments that can be fixed, and changing, copying and moving tasks.</summary>
public static class TaskActions
{
    private const int MaxBulk = 200, Page = 50;

    /// <summary>Moves a task and its sub-tasks to another project. It gets a new number there and keeps its address, links, comments and hours. The caller saves, then moves the hours.</summary>
    private static async Task<(No? bad, List<TaskItem> moved, bool cleared)> MoveAsync(TaskItem t, Project to, CurrentMember me, AppDbContext db, CancellationToken ct)
    {
        if (!WorkEndpoints.CanEdit(me, t, t.Project!)) return (new(403, "Only the assignee, the creator, the project lead or a lead can move this task."), [], false);
        if (t.ProjectId == to.Id) return (new(409, $"It is already in {to.Name}."), [], false);
        // Out of a team-only project means that others can read it, with its comments and files: for whoever runs the project.
        if (t.Project!.Visibility == ProjectVisibility.Team && !me.CanIn(t.Project.LeadMemberId, Perm.EditProjects))
            return (new(403, "Only its team can see this project. Ask the project lead or an admin to move the task.", "NOT_ALLOWED"), [], false);
        if (!me.CanIn(to.LeadMemberId, Perm.CreateTasks)) return (No.Role(Perm.CreateTasks), [], false);
        var all = new List<TaskItem> { t }; var cleared = false;
        all.AddRange(await db.Tasks.Where(x => x.ParentTaskId == t.Id).OrderBy(x => x.Number).ToListAsync(ct));
        t.ParentTaskId = null; // its bigger task stays where it is
        foreach (var x in all)
        {
            (x.ProjectId, x.Project, x.Number) = (to.Id, to, to.NextTaskNumber++);
            // Someone who may not be let into the other project doesn't go along.
            if (x.AssigneeMemberId is { } who && await WorkEndpoints.JoinAsync(db, me, to, who, ct) is not null) { x.AssigneeMemberId = null; cleared = true; }
        }
        if (t.RepeatId is { } rid && await db.TaskRepeats.FirstOrDefaultAsync(r => r.Id == rid, ct) is { } repeat) repeat.ProjectId = to.Id;
        return (null, all, cleared);
    }

    /// <summary>The hours go along, and notices about the tasks follow who may see them now.</summary>
    private static async Task MoveHoursAsync(AppDbContext db, IReadOnlyCollection<Guid> tasks, Guid to, CancellationToken ct)
    {
        await db.TimeEntries.Where(e => e.TaskId != null && tasks.Contains(e.TaskId.Value)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, to), ct);
        await db.Notifications.Where(n => n.TaskId != null && tasks.Contains(n.TaskId.Value)).ExecuteUpdateAsync(s => s.SetProperty(n => n.ProjectId, to), ct);
    }

    public static void Map(RouteGroupBuilder g)
    {
        // ---------- History ----------
        g.MapGet("/tasks/{id:guid}/history", async (Guid id, long? before, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var t = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            var rows = await db.TaskEvents.AsNoTracking().Where(e => e.TaskId == id && (before == null || e.Id < before)).OrderByDescending(e => e.Id).Take(Page + 1).ToListAsync(ct);
            var ids = rows.Where(e => e.Field is "project" or "parent").SelectMany(e => new[] { e.Old, e.New }).Where(x => x.Length > 0).Select(Guid.Parse).Distinct().ToList();
            var names = ids.Count == 0 ? [] : await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id.ToString(), p => p.Name, ct);
            if (ids.Count > 0) foreach (var x in await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoDeleted).AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, x.Title }).ToListAsync(ct)) names[x.Id.ToString()] = x.Title;
            var book = await WorkStyle.StatusesAsync(db, ct);
            var phases = rows.Any(e => e.Field == "phase") ? await db.Set<ProjectPhase>().AsNoTracking().Where(p => p.ProjectId == t.ProjectId).ToDictionaryAsync(p => p.Id.ToString(), p => p.Name, ct) : [];
            string Say(TaskEvent e, string v) => e.Field == "status" ? (Guid.TryParse(v, out _) ? book.Find(s => s.Key == v)?.Name ?? "a removed status" : v) : e.Field == "phase" ? v.Length > 0 ? phases.GetValueOrDefault(v, "a removed phase") : "" : e.Field is "project" or "parent" && v.Length > 0 ? names.GetValueOrDefault(v, e.Field == "project" ? "another project" : "a task") : v;
            return Results.Ok(new TaskHistoryDto([.. rows.Take(Page).Select(e => new TaskEventDto(e.Id, e.MemberId, e.Field, Say(e, e.Old), Say(e, e.New), e.At))], rows.Count > Page, t.CreatedByMemberId, t.CreatedAt));
        });

        // ---------- Deleted tasks ----------
        g.MapGet("/projects/{id:guid}/deleted-tasks", async (Guid id, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var p = await db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            var rows = await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoDeleted).AsNoTracking().Where(t => t.ProjectId == id && t.DeletedAt != null).OrderByDescending(t => t.DeletedAt).ThenBy(t => t.Number).Take(500).ToListAsync(ct);
            var at = rows.ToDictionary(t => t.Id, t => t.DeletedAt);
            bool Within(TaskItem t) => t.ParentTaskId is { } up && at.GetValueOrDefault(up) == t.DeletedAt; // went with its bigger task, and comes back with it
            var parts = rows.Where(Within).GroupBy(t => t.ParentTaskId!.Value).ToDictionary(x => x.Key, x => x.Count());
            var now = clock.GetUtcNow();
            return Results.Ok(rows.Where(t => !Within(t)).Select(t => new DeletedTaskDto(t.Id, $"{p.Key}-{t.Number}", t.Title, t.DeletedAt!.Value, t.DeletedByMemberId,
                Math.Max(0, (int)Math.Ceiling((t.DeletedAt.Value.AddDays(TaskBin.Days) - now).TotalDays)), parts.GetValueOrDefault(t.Id), WorkEndpoints.CanDelete(me, t, p))));
        });

        g.MapPost("/tasks/{id:guid}/restore", async (Guid id, CurrentMember me, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var t = await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoDeleted).Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt != null, ct);
            if (t is null) return Results.NotFound();
            if (!WorkEndpoints.CanDelete(me, t, t.Project!)) return Perm.Denied(Perm.DeleteTasks);
            await TaskBin.TakeOutAsync(db, t, ct);
            audit.Log(me.UserId, "task.restored", "Task", id, t.Title);
            await db.SaveChangesAsync(ct);
            return Results.Ok((await WorkEndpoints.ToDtosAsync(db, me, db.Tasks.Where(x => x.Id == id), await WorkEndpoints.TodayAsync(db, me, clock, ct), ct))[0]);
        });

        // ---------- Comments ----------
        g.MapPatch("/comments/{id:guid}", async (Guid id, CommentRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, CancellationToken ct) =>
        {
            var c = await db.Comments.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c is null || !await db.Tasks.AnyAsync(t => t.Id == c.TaskId, ct)) return Results.NotFound();
            if (c.AuthorMemberId != me.Id) return Results.Problem("Only the person who wrote a comment can change it.", statusCode: 403);
            var body = Validation.Clean(req.Body, 4000);
            if (Validation.Required(body, "body", "Write a comment.") is { } bad) return bad;
            if (body != await cipher.DecryptAsync(c.WorkspaceId, c.BodyCipher, ct)) (c.BodyCipher, c.EditedAt) = (await cipher.EncryptAsync(c.WorkspaceId, body, ct), DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new CommentDto(c.Id, c.AuthorMemberId, body, c.CreatedAt, c.EditedAt, true));
        }).RequireRateLimiting("chat");

        g.MapDelete("/comments/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var c = await db.Comments.FirstOrDefaultAsync(x => x.Id == id, ct);
            var t = c is null ? null : await db.Tasks.AsNoTracking().Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == c.TaskId, ct);
            if (t is null) return Results.NotFound();
            if (!WorkEndpoints.CanDrop(me, c!, t.Project!)) return Results.Problem("Only the person who wrote it, the project lead or an admin can delete a comment.", statusCode: 403);
            db.Comments.Remove(c!);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // ---------- Many at once ----------
        // Each task keeps its own rules; the answer says which were left alone, and why.
        g.MapPost("/tasks/bulk", async (BulkRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, CancellationToken ct) =>
        {
            var ids = (req.Ids ?? []).Distinct().ToList();
            if (ids.Count is 0 or > MaxBulk) return Refs.Invalid("ids", $"Choose between 1 and {MaxBulk} tasks.");
            if (new[] { req.Status is not null, req.Priority is not null, req.AssigneeMemberId is not null, req.ClearAssignee, req.DueDate is not null, req.ClearDueDate, req.ProjectId is not null, req.AddLabelId is not null, req.RemoveLabelId is not null, req.Delete, req.Restore, req.PhaseId is not null, req.ClearPhase }.Count(x => x) != 1)
                return Refs.Invalid("ids", "Choose one change at a time.");
            if (Choices.Wrong(req.Status, req.Priority) is { } odd) return odd.Result;
            var to = req.ProjectId is { } pid ? await db.Projects.FirstOrDefaultAsync(p => p.Id == pid && p.ArchivedAt == null, ct) : null;
            if (req.ProjectId is not null && to is null) return Results.NotFound();
            if ((req.AddLabelId ?? req.RemoveLabelId) is { } lid && !await db.Labels.AnyAsync(l => l.Id == lid, ct)) return Results.NotFound();

            var found = req.Restore ? db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoDeleted).Where(t => t.DeletedAt != null) : db.Tasks;
            // Bigger tasks first: their sub-tasks go along with them.
            var tasks = await found.Include(t => t.Project).Where(t => ids.Contains(t.Id)).OrderBy(t => t.ParentTaskId != null).ThenBy(t => t.SortOrder).ToListAsync(ct);
            var was = tasks.ToDictionary(t => t.Id, t => (t.Status, t.AssigneeMemberId, t.Priority));
            var names = req.AddLabelId is not null || req.RemoveLabelId is not null ? await db.Labels.ToDictionaryAsync(l => l.Id, l => l.Name, ct) : [];
            var (now, moved, changed, skipped) = (DateTimeOffset.UtcNow, new HashSet<Guid>(), new List<Guid>(), new List<BulkSkip>());

            async Task<No?> DoAsync(TaskItem t)
            {
                if (req.Delete || req.Restore)
                {
                    if (!WorkEndpoints.CanDelete(me, t, t.Project!)) return No.Role(Perm.DeleteTasks);
                    if (req.Delete && t.DeletedAt is null) { await TaskBin.PutAsync(db, t, me, now, ct); audit.Log(me.UserId, "task.deleted", "Task", t.Id, t.Title); }
                    if (req.Restore && t.DeletedAt is not null) { await TaskBin.TakeOutAsync(db, t, ct); audit.Log(me.UserId, "task.restored", "Task", t.Id, t.Title); }
                    return null;
                }
                if (to is not null)
                {
                    if (moved.Contains(t.Id)) return null;
                    var (bad, all, _) = await MoveAsync(t, to, me, db, ct);
                    moved.UnionWith(all.Select(x => x.Id));
                    return bad;
                }
                if ((req.AddLabelId ?? req.RemoveLabelId) is { } label)
                {
                    if (!WorkEndpoints.CanEdit(me, t, t.Project!)) return new(403, "Only the assignee, the creator, the project lead or a lead can change this task.");
                    var on = await db.TaskLabels.Where(l => l.TaskId == t.Id).Select(l => l.LabelId).ToListAsync(ct);
                    return await TaskExtras.LabelAsync(db, t, on, req.AddLabelId is null ? [.. on.Where(x => x != label)] : [.. on.Union([label])], names, me, ct);
                }
                return await WorkEndpoints.ChangeAsync(t, new TaskRequest(null, null, null, req.Status, req.Priority, req.AssigneeMemberId, null, req.DueDate, null, null,
                    ClearAssignee: req.ClearAssignee, ClearDueDate: req.ClearDueDate, FinishAnyway: req.FinishAnyway, PhaseId: req.PhaseId, ClearPhase: req.ClearPhase), me, db, ct);
            }

            // One that waits for another in the same list gets a second try once that one is done.
            var left = tasks;
            while (left.Count > 0)
            {
                var (again, did) = (new List<(TaskItem t, No no)>(), 0);
                foreach (var t in left)
                {
                    if (await DoAsync(t) is not { } no) { changed.Add(t.Id); did++; continue; }
                    var e = db.Entry(t); // a refused change leaves nothing behind
                    e.CurrentValues.SetValues(e.OriginalValues); e.State = EntityState.Unchanged;
                    if (no.Code is "BLOCKED" or "OPEN_SUBTASKS") again.Add((t, no)); else skipped.Add(new(t.Id, t.Title, no.Why, no.Code));
                }
                if (did > 0 && again.Count > 0) { left = [.. again.Select(x => x.t)]; continue; }
                skipped.AddRange(again.Select(x => new BulkSkip(x.t.Id, x.t.Title, x.no.Why, x.no.Code)));
                break;
            }

            // One notice a person, not one a task.
            foreach (var x in tasks.Where(t => t.AssigneeMemberId is { } a && a != me.Id && a != was[t.Id].AssigneeMemberId).GroupBy(t => t.AssigneeMemberId!.Value)) await WorkEndpoints.TellAssigneeAsync(x.Key, [.. x], me, db, notify, ct);
            foreach (var x in tasks.Where(t => t.Status == TaskStatus.Done && was[t.Id].Status != TaskStatus.Done).GroupBy(t => t.CreatedByMemberId)) await WorkEndpoints.TellDoneAsync(x.Key, [.. x], me, db, notify, ct);
            foreach (var x in tasks.Where(t => t.Priority == TaskPriority.Urgent && was[t.Id].Priority != TaskPriority.Urgent)) await WorkEndpoints.TellUrgentAsync(x, me, notify, ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.SaveChangesAsync(ct);
            if (to is not null) await MoveHoursAsync(db, moved, to.Id, ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new BulkDto(changed, skipped));
        }).RequireRateLimiting("chat");

        // ---------- Copy and move ----------
        // To do again, with its steps, labels and sub-tasks. Not its comments, hours or repeats.
        g.MapPost("/tasks/{id:guid}/duplicate", async (Guid id, CurrentMember me, AppDbContext db, Notifier notify, TimeProvider clock, CancellationToken ct) =>
        {
            var t = await db.Tasks.AsNoTracking().Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            var here = (await Refs.MembersAsync(db, await db.Tasks.Where(x => (x.Id == id || x.ParentTaskId == id) && x.AssigneeMemberId != null).Select(x => x.AssigneeMemberId!.Value).ToListAsync(ct), ct)).ToHashSet();
            var mayGive = me.CanIn(t.Project!.LeadMemberId, Perm.Assign);
            var made = new List<TaskItem>();
            async Task<IResult?> CopyAsync(TaskItem from, string title, Guid? parent)
            {
                Guid? who = from.AssigneeMemberId is { } a && here.Contains(a) && (a == me.Id || mayGive) ? a : null;
                var req = new TaskRequest(from.ProjectId, title, from.Description, null, from.Priority.ToString(), who, from.StartDate, from.DueDate, from.EstimateHours, null, PhaseId: from.PhaseId);
                var (copy, bad) = await WorkEndpoints.AddTaskAsync(req, me, db, ct);
                if (copy is null && who is not null) (copy, bad) = await WorkEndpoints.AddTaskAsync(req with { AssigneeMemberId = null }, me, db, ct); // no longer let into this project
                if (copy is null) return bad;
                copy.ParentTaskId = parent;
                foreach (var c in await db.ChecklistItems.AsNoTracking().Where(c => c.TaskId == from.Id).ToListAsync(ct)) db.ChecklistItems.Add(new ChecklistItem { TaskId = copy.Id, Text = c.Text, SortOrder = c.SortOrder });
                foreach (var l in await db.TaskLabels.AsNoTracking().Where(l => l.TaskId == from.Id).ToListAsync(ct)) db.TaskLabels.Add(new TaskLabel { TaskId = copy.Id, LabelId = l.LabelId });
                made.Add(copy);
                return null;
            }
            if (await CopyAsync(t, Validation.Clean(t.Title, 293) + " (copy)", t.ParentTaskId) is { } no) return no;
            foreach (var x in await db.Tasks.AsNoTracking().Where(x => x.ParentTaskId == id).OrderBy(x => x.SortOrder).ToListAsync(ct)) if (await CopyAsync(x, x.Title, made[0].Id) is { } nope) return nope;
            foreach (var x in made.Where(x => x.AssigneeMemberId is { } a && a != me.Id).GroupBy(x => x.AssigneeMemberId!.Value)) await WorkEndpoints.TellAssigneeAsync(x.Key, [.. x], me, db, notify, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok((await WorkEndpoints.ToDtosAsync(db, me, db.Tasks.Where(x => x.Id == made[0].Id), await WorkEndpoints.TodayAsync(db, me, clock, ct), ct))[0]);
        }).RequireRateLimiting("chat");

        g.MapPost("/tasks/{id:guid}/move", async (Guid id, MoveRequest req, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            var to = await db.Projects.FirstOrDefaultAsync(p => p.Id == req.ProjectId && p.ArchivedAt == null, ct);
            if (t is null || to is null) return Results.NotFound();
            var (bad, moved, cleared) = await MoveAsync(t, to, me, db, ct);
            if (bad is not null) return bad.Result;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.SaveChangesAsync(ct);
            await MoveHoursAsync(db, [.. moved.Select(x => x.Id)], to.Id, ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new MoveDto((await WorkEndpoints.ToDtosAsync(db, me, db.Tasks.Where(x => x.Id == id), await WorkEndpoints.TodayAsync(db, me, clock, ct), ct))[0], cleared));
        });
    }
}
