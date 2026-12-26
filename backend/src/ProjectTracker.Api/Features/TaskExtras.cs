using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

/// <summary>Every: Day, Week or Month. Days for weeks (Monday = 1 ... Sunday = 64), MonthDay for months (0 = the last work day), LeadDays: how long before it is due it appears.</summary>
public record RepeatRequest(string? Every, int Days = 0, int MonthDay = 1, int LeadDays = 0);
public record RepeatDto(string Every, int Days, int MonthDay, int LeadDays, DateOnly Next)
{
    public static RepeatDto Of(TaskRepeat r) => new(r.Every.ToString(), r.Days, r.MonthDay, r.LeadDays, r.Next);
}
public record LabelRequest(string? Name, string? Color);
public record TaskLabelsRequest(Guid[]? Ids);

/// <summary>Repeating tasks, labels, and tasks as a spreadsheet.</summary>
public static class TaskExtras
{
    private const int MaxLabels = 200, MaxOnTask = 10, MaxRows = 20_000;
    private static readonly string[] Colors = ["#CDBEFF", "#8DE5BE", "#FFD54A", "#FF8A65", "#F7A8D0", "#9AD0F5", "#D7D7CF", "#C5E17A"];

    /// <summary>Sets which labels a task has, with a line in its history. Turned down when there are too many.</summary>
    internal static async Task<No?> LabelAsync(AppDbContext db, TaskItem t, List<Guid> had, List<Guid> want, IReadOnlyDictionary<Guid, string> names, CurrentMember me, CancellationToken ct)
    {
        if (want.Count > MaxOnTask) return new(400, $"A task can have up to {MaxOnTask} labels.", Field: "ids");
        if (had.ToHashSet().SetEquals(want)) return null;
        db.TaskLabels.RemoveRange(await db.TaskLabels.Where(l => l.TaskId == t.Id && !want.Contains(l.LabelId)).ToListAsync(ct));
        foreach (var id in want.Except(had)) db.TaskLabels.Add(new TaskLabel { TaskId = t.Id, LabelId = id });
        string Say(IEnumerable<Guid> ids) => string.Join(", ", ids.Select(i => names.GetValueOrDefault(i, "")).Where(n => n.Length > 0).Order());
        db.TaskEvents.Add(new TaskEvent { WorkspaceId = t.WorkspaceId, TaskId = t.Id, MemberId = me.Id, Field = "labels", Old = Validation.Clean(Say(had), 500), New = Validation.Clean(Say(want), 500) });
        return null;
    }

    public static void Map(RouteGroupBuilder g)
    {
        // ---------- Repeating ----------
        g.MapPut("/tasks/{id:guid}/repeat", async (Guid id, RepeatRequest req, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!WorkEndpoints.CanEdit(me, t, t.Project!)) return Results.Problem("Only the assignee, the creator, the project lead or a lead can change this task.", statusCode: 403);
            if (!Enum.TryParse<RepeatEvery>(req.Every, out var every) || !Enum.IsDefined(every)) return Refs.Invalid("every", "Choose day, week or month.");
            if (every == RepeatEvery.Week && (req.Days & 127) == 0) return Refs.Invalid("days", "Choose at least one day of the week.");
            if (every == RepeatEvery.Month && req.MonthDay is < 0 or > 31) return Refs.Invalid("monthDay", "Choose a day from 1 to 31.");
            if (t.ParentTaskId is not null || await db.Tasks.AnyAsync(x => x.ParentTaskId == id, ct)) return Results.Problem("A task with sub-tasks, or one that is a sub-task, can't repeat. Use the checklist for its steps.", statusCode: 409);
            var r = t.RepeatId is { } rid ? await db.TaskRepeats.FirstOrDefaultAsync(x => x.Id == rid, ct) : null;
            if (r is null) { db.TaskRepeats.Add(r = new TaskRepeat { Title = t.Title, CreatedByMemberId = me.Id }); t.RepeatId = r.Id; }
            (r.Every, r.Days, r.MonthDay, r.LeadDays) = (every, every == RepeatEvery.Week ? req.Days & 127 : 0, every == RepeatEvery.Month ? req.MonthDay : 1, every == RepeatEvery.Day ? 0 : Math.Clamp(req.LeadDays, 0, Repeats.MaxLead));
            await Repeats.CopyAsync(db, r, t, ct);
            // After this one, and never a date that has already gone by.
            var today = WorkCalendar.Today(me.Workspace!, clock);
            r.Next = Repeats.After(r, t.DueDate is { } due && due > today ? due : today, await Repeats.WorksAsync(db, me.Workspace!, r.AssigneeMemberId, ct));
            await db.SaveChangesAsync(ct);
            return Results.Ok(RepeatDto.Of(r));
        });

        g.MapDelete("/tasks/{id:guid}/repeat", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!WorkEndpoints.CanEdit(me, t, t.Project!)) return Results.Problem("Only the assignee, the creator, the project lead or a lead can change this task.", statusCode: 403);
            if (t.RepeatId is { } r) await Repeats.StopAsync(db, r, ct);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // ---------- Labels: one list for the workspace ----------
        g.MapGet("/labels", async (CurrentMember me, AppDbContext db, CancellationToken ct) => // guests: only those on tasks they see
            Results.Ok(await db.Labels.AsNoTracking().Where(l => !me.IsGuest || db.TaskLabels.Any(x => x.LabelId == l.Id && db.Tasks.Any(t => t.Id == x.TaskId))).OrderBy(l => l.Name.ToLower()).Select(l => new { l.Id, l.Name, l.Color }).ToListAsync(ct)));

        g.MapPost("/labels", async (LabelRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.IsGuest || !me.Can(Perm.CreateTasks)) return Perm.Denied(Perm.CreateTasks);
            var name = Validation.Clean(req.Name, 40);
            if (Validation.Required(name, "name", "Give the label a name.") is { } bad) return bad;
            var all = await db.Labels.AsNoTracking().ToListAsync(ct);
            if (all.FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } same) return Results.Ok(new { same.Id, same.Name, same.Color });
            if (all.Count >= MaxLabels) return Results.Problem($"There are {MaxLabels} labels already. Remove some first.", statusCode: 409);
            var l = new Label { Name = name, Color = Validation.Color(req.Color, Colors[all.Count % Colors.Length]) };
            db.Labels.Add(l); await db.SaveChangesAsync(ct);
            return Results.Ok(new { l.Id, l.Name, l.Color });
        });

        // Changing or removing one touches everybody's tasks.
        g.MapPut("/labels/{id:guid}", async (Guid id, LabelRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.IsGuest || !me.Can(Perm.EditTasks)) return Perm.Denied(Perm.EditTasks);
            var l = await db.Labels.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l is null) return Results.NotFound();
            var name = Validation.Clean(req.Name ?? l.Name, 40);
            if (Validation.Required(name, "name", "Give the label a name.") is { } bad) return bad;
            if (await db.Labels.AnyAsync(x => x.Id != id && x.Name.ToLower() == name.ToLower(), ct)) return Refs.Invalid("name", "There is a label with that name already.");
            (l.Name, l.Color) = (name, Validation.Color(req.Color, l.Color));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { l.Id, l.Name, l.Color });
        });

        g.MapDelete("/labels/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (me.IsGuest || !me.Can(Perm.EditTasks)) return Perm.Denied(Perm.EditTasks);
            if (await db.Labels.FirstOrDefaultAsync(x => x.Id == id, ct) is { } l) { db.Labels.Remove(l); audit.Log(me.UserId, "label.deleted", "Label", id, l.Name); }
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPut("/tasks/{id:guid}/labels", async (Guid id, TaskLabelsRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!WorkEndpoints.CanEdit(me, t, t.Project!)) return Results.Problem("Only the assignee, the creator, the project lead or a lead can change this task.", statusCode: 403);
            var names = await db.Labels.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Name, ct);
            var had = await db.TaskLabels.Where(l => l.TaskId == id).Select(l => l.LabelId).ToListAsync(ct);
            if (await LabelAsync(db, t, had, [.. (req.Ids ?? []).Distinct().Where(names.ContainsKey)], names, me, ct) is { } no) return no.Result;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // ---------- As a spreadsheet, with the filters of the list ----------
        // Everyone may take the tasks they see. The hours are in it for roles with "Download hours as a file".
        foreach (var kind in new[] { "csv", "xlsx" })
            g.MapGet($"/tasks/export.{kind}", async ([AsParameters] TaskFilter f, CurrentMember me, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct) =>
            {
                var today = await WorkEndpoints.TodayAsync(db, me, clock, ct);
                var tasks = await WorkEndpoints.ToDtosAsync(db, me, TaskLists.InOrder(TaskLists.Filter(db, me, f, today)).Take(MaxRows), today, ct);
                var people = await Viewer.NamesAsync(db, me, ct);
                var labels = await db.Labels.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Name, ct);
                var states = (await WorkStyle.StatusesAsync(db, ct)).ToDictionary(s => s.Key, s => s.Name);
                var levels = WorkStyle.Priorities(me.Workspace!);
                var hours = me.Can(Perm.Export);
                string[] head = ["Key", "Title", "Project", "Status", "Priority", "Person", "Start", "Due", "Estimate (hours)", .. hours ? ["Logged (hours)"] : Array.Empty<string>(), "Labels", "Part of", "Steps", "Finished", "Details"];
                var rows = tasks.Select(t => (object?[])[t.Key, t.Title, t.ProjectName, states.GetValueOrDefault(t.StatusKey, t.Status), levels[t.Priority],
                    t.AssigneeMemberId is { } a ? people.GetValueOrDefault(a) : null, t.StartDate, t.DueDate, t.EstimateHours, .. hours ? [t.LoggedHours] : Array.Empty<object?>(),
                    string.Join(", ", t.Labels.Select(l => labels.GetValueOrDefault(l)).Where(l => l is not null).Order()), t.ParentTitle, t.ChecklistTotal > 0 ? $"{t.ChecklistDone} of {t.ChecklistTotal}" : null,
                    t.CompletedAt is { } done ? WorkCalendar.LocalDate(me.Workspace!, done) : null, t.Description]).ToList();
                audit.Log(me.UserId, "tasks.exported", "Workspace", me.WorkspaceId, $"{tasks.Count} tasks");
                await db.SaveChangesAsync(ct);
                var name = $"tasks-{today:yyyy-MM-dd}.{kind}";
                if (kind == "xlsx") return Results.File(Xlsx.Write("Tasks", head, rows), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
                var sb = new StringBuilder(string.Join(',', head.Select(Csv.Cell))).Append("\r\n");
                foreach (var r in rows) sb.AppendJoin(',', r.Select(v => v switch { decimal n => n.ToString("0.##", CultureInfo.InvariantCulture), DateOnly d => d.ToString("yyyy-MM-dd"), _ => Csv.Cell(v as string) })).Append("\r\n");
                return Results.File([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())], "text/csv; charset=utf-8", name);
            }).RequireRateLimiting("heavy");
    }
}
