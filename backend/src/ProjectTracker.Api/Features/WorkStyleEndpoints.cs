using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

/// <summary>Key is empty for a new one. The order in the list is the order on the board, inside each group.</summary>
public record StatusItem(string? Key, string? Name, string? Color, string? Group);
/// <summary>Moves: for each status that goes and still has tasks, the key of the one that takes them.</summary>
public record StatusesRequest(List<StatusItem>? Statuses, Dictionary<string, string>? Moves = null);
public record PrioritiesRequest(string? Urgent, string? High, string? Normal, string? Low);
public record StatusCountDto(string Key, string Name, string Color, string Group, int Tasks);
public record WorkStyleAdminDto(IReadOnlyList<StatusCountDto> Statuses, IReadOnlyDictionary<string, string> Priorities, int MaxColumns);
public record PhaseItem(Guid? Id, string? Name, DateOnly? StartDate, DateOnly? EndDate, bool Finished = false);
public record PhasesRequest(List<PhaseItem>? Phases);
public record PhaseDto(Guid Id, string Name, DateOnly? StartDate, DateOnly? EndDate, bool Finished, bool ByHand, int Done, int Total, int DaysLate);
/// <summary>A checklist with dates from the earlier product that can become phases.</summary>
public record PlanDto(Guid TaskId, string Title, int Steps);
public record PhasesDto(IReadOnlyList<PhaseDto> Phases, PlanDto? Plan);
public record ColumnsRequest(string[]? Hidden);
public record TemplateRequest(string? Name);
public record TemplateDto(Guid Id, string Name, Guid? CreatedByMemberId, DateTimeOffset CreatedAt, int Phases, int Tasks, int? Days, bool CanDelete);

/// <summary>Own statuses and priority names, phases of a project, and templates.</summary>
public static partial class WorkStyleEndpoints
{
    public const int MaxPhases = 20;
    /// <summary>Steps of an imported plan: "Design (1 Oct 2026 to 24 Oct 2026), Name".</summary>
    [GeneratedRegex(@"^(.+?) \((\d{1,2} [A-Z][a-z]{2} \d{4}) to (\d{1,2} [A-Z][a-z]{2} \d{4})\)(?:, .+)?$")] private static partial Regex Dated();

    private static async Task<WorkStyleAdminDto> AdminAsync(AppDbContext db, CurrentMember me, CancellationToken ct)
    {
        var n = (await db.Tasks.GroupBy(t => new { t.Status, t.StatusId }).Select(g => new { g.Key.Status, g.Key.StatusId, Count = g.Count() }).ToListAsync(ct)).ToDictionary(x => x.StatusId?.ToString() ?? x.Status.ToString(), x => x.Count);
        return new([.. (await WorkStyle.StatusesAsync(db, ct)).Select(s => new StatusCountDto(s.Key, s.Name, s.Color, s.Group.ToString(), n.GetValueOrDefault(s.Key)))], WorkStyle.Priorities(me.Workspace!), WorkStyle.MaxColumns);
    }

    public static async Task<PhasesDto> PhasesAsync(AppDbContext db, Guid project, DateOnly today, bool offerPlan, CancellationToken ct)
    {
        var rows = await db.Set<ProjectPhase>().AsNoTracking().Where(p => p.ProjectId == project).OrderBy(p => p.SortOrder).ToListAsync(ct);
        var n = (await db.Tasks.Where(t => t.ProjectId == project && t.PhaseId != null && t.Status != TaskStatus.Cancelled).GroupBy(t => t.PhaseId!.Value)
            .Select(g => new { g.Key, Done = g.Count(t => t.Status == TaskStatus.Done), Total = g.Count() }).ToListAsync(ct)).ToDictionary(x => x.Key);
        PlanDto? plan = null;
        if (rows.Count == 0 && offerPlan)
        {
            var steps = await db.ChecklistItems.AsNoTracking().Where(c => EF.Functions.Like(c.Text, "% (% to %)%") && db.Tasks.Any(t => t.Id == c.TaskId && t.ProjectId == project)).Select(c => new { c.TaskId, c.Text }).Take(500).ToListAsync(ct);
            if (steps.Where(s => Read(s.Text) is not null).GroupBy(s => s.TaskId).Where(g => g.Count() >= 2).MaxBy(g => g.Count()) is { } best)
                plan = new(best.Key, await db.Tasks.Where(t => t.Id == best.Key).Select(t => t.Title).FirstAsync(ct), Math.Min(best.Count(), MaxPhases));
        }
        return new([.. rows.Select(p =>
        {
            var x = n.GetValueOrDefault(p.Id);
            var finished = p.Finished || x is { Total: > 0 } && x.Done == x.Total;
            return new PhaseDto(p.Id, p.Name, p.StartDate, p.EndDate, finished, p.Finished, x?.Done ?? 0, x?.Total ?? 0, !finished && p.EndDate < today ? today.DayNumber - p.EndDate!.Value.DayNumber : 0);
        })], plan);
    }

    private static (string Name, DateOnly From, DateOnly To)? Read(string text)
    {
        var m = Dated().Match(text);
        return m.Success && DateOnly.TryParseExact(m.Groups[2].Value, "d MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var a)
            && DateOnly.TryParseExact(m.Groups[3].Value, "d MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b) && b >= a ? (Validation.Clean(m.Groups[1].Value, 60), a, b) : null;
    }

    public static void Map(RouteGroupBuilder g)
    {
        // ---------- Statuses and priorities: owners and admins ----------
        g.MapGet("/work-style", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
            !me.IsAdmin ? Results.Problem("Only owners and admins can change statuses.", statusCode: 403) : Results.Ok(await AdminAsync(db, me, ct)));

        g.MapPut("/work-style/statuses", async (StatusesRequest req, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (!me.IsAdmin) return Results.Problem("Only owners and admins can change statuses.", statusCode: 403);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // One at a time: two people saving together must not leave a group with two bases or none.
            await db.Database.ExecuteSqlAsync($"""select 1 from "Workspaces" where "Id" = {me.WorkspaceId} for update""", ct);
            var had = await WorkStyle.StatusesAsync(db, ct);
            var rows = await db.Set<WorkStatus>().ToListAsync(ct);
            if (rows.Count == 0) { foreach (var s in had) s.WorkspaceId = me.WorkspaceId; rows = had; db.Set<WorkStatus>().AddRange(rows); }

            var want = new List<WorkStatus>(); var order = 0;
            foreach (var item in req.Statuses ?? [])
            {
                var name = Validation.Clean(item.Name, 30, false);
                if (name.Length == 0) return Refs.Invalid("statuses", "Give every status a name.");
                if (want.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return Refs.Invalid("statuses", $"There are two statuses called “{name}”.");
                WorkStatus? s;
                if (string.IsNullOrEmpty(item.Key))
                {
                    if (!Enum.TryParse<TaskStatus>(item.Group, out var group) || !Enum.IsDefined(group)) return Refs.Invalid("statuses", "Choose a group for the new status.");
                    db.Set<WorkStatus>().Add(s = new WorkStatus { Name = name, Group = group });
                }
                else if ((s = rows.Find(x => x.Key == item.Key)) is null || want.Contains(s)) return Results.Problem("Somebody else changed the statuses. Open the page again.", statusCode: 409, title: "CHANGED");
                (s.Name, s.Color, s.SortOrder) = (name, Validation.Color(item.Color, s.Color), order++);
                want.Add(s);
            }
            foreach (var needed in WorkStyle.Needed) if (want.All(s => s.Group != needed)) return Refs.Invalid("statuses", $"Keep at least one status in “{WorkStyle.BuiltIn().Find(s => s.Group == needed)!.Name}”. Rename it instead.");
            if (want.Count(s => s.Group != TaskStatus.Cancelled) > WorkStyle.MaxColumns) return Refs.Invalid("statuses", $"The board has room for {WorkStyle.MaxColumns} columns.");
            if (want.Count(s => s.Group == TaskStatus.Cancelled) > WorkStyle.MaxCancelled) return Refs.Invalid("statuses", $"{WorkStyle.MaxCancelled} ways to cancel a task are enough.");

            // Deleted and team-only tasks count too: they would be lost without a status.
            var everything = db.Tasks.IgnoreQueryFilters([.. AppDbContext.AlsoHidden, .. AppDbContext.AlsoDeleted]);
            var gone = rows.Except(want).ToList();
            // Where the tasks of each go is settled first, while the keys still mean what the person saw.
            var moves = new List<(WorkStatus From, WorkStatus To)>();
            foreach (var s in gone)
            {
                var to = req.Moves?.GetValueOrDefault(s.Key) is { } key ? want.Find(x => x.Key == key) : null;
                var n = await (s.IsBase ? everything.Where(t => t.Status == s.Group && t.StatusId == null) : everything.Where(t => t.StatusId == s.Id)).CountAsync(ct);
                if (n == 0) continue;
                if (to is null) return Results.Problem($"{(n == 1 ? "One task is" : $"{n} tasks are")} in “{s.Name}”. Choose where {(n == 1 ? "it goes" : "they go")}.", statusCode: 409, title: "HAS_TASKS");
                moves.Add((s, to));
            }
            await db.SaveChangesAsync(ct); // new statuses first, so tasks can point at them
            var now = DateTimeOffset.UtcNow;
            foreach (var (from, to) in moves)
            {
                var (group, id) = (to.Group, to.IsBase ? (Guid?)null : to.Id);
                await (from.IsBase ? everything.Where(t => t.Status == from.Group && t.StatusId == null) : everything.Where(t => t.StatusId == from.Id)).ExecuteUpdateAsync(x => x
                    .SetProperty(t => t.Status, group).SetProperty(t => t.StatusId, id).SetProperty(t => t.CompletedAt, t => group == TaskStatus.Done ? t.CompletedAt ?? now : null), ct);
                audit.Log(me.UserId, "status.removed", "Status", from.Id, $"{from.Name}, tasks to {to.Name}");
            }
            // A group without its base gets the first of the others as the new one: its tasks no longer need an id.
            foreach (var s in gone.Where(s => s.IsBase))
                if (want.Find(x => x.Group == s.Group) is { } next)
                {
                    next.IsBase = true;
                    await everything.Where(t => t.StatusId == next.Id).ExecuteUpdateAsync(x => x.SetProperty(t => t.StatusId, (Guid?)null), ct);
                    foreach (var p in (await db.Projects.IgnoreQueryFilters(AppDbContext.AlsoHidden).ToListAsync(ct)).Where(p => p.HiddenStatuses.Contains(next.Id.ToString()))) p.HiddenStatuses = [.. p.HiddenStatuses.Where(k => k != next.Id.ToString())];
                }
            db.Set<WorkStatus>().RemoveRange(gone);
            audit.Log(me.UserId, "statuses.changed", "Workspace", me.WorkspaceId, string.Join(", ", want.Select(s => s.Name)));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(await AdminAsync(db, me, ct));
        });

        g.MapPut("/work-style/priorities", async (PrioritiesRequest req, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (!me.IsAdmin) return Results.Problem("Only owners and admins can change priorities.", statusCode: 403);
            string[] plain = ["Urgent", "High", "Normal", "Low"];
            var names = new[] { req.Urgent, req.High, req.Normal, req.Low }.Select((x, i) => Validation.Clean(x, 20, false) is { Length: > 0 } s ? s : plain[i]).ToArray();
            if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() < 4) return Refs.Invalid("priorities", "Give each priority a name of its own.");
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            w.PriorityNames = me.Workspace!.PriorityNames = names.SequenceEqual(plain) ? "" : string.Join('\n', names);
            audit.Log(me.UserId, "priorities.changed", "Workspace", me.WorkspaceId, string.Join(", ", names));
            await db.SaveChangesAsync(ct);
            return Results.Ok(await AdminAsync(db, me, ct));
        });

        // ---------- Phases ----------
        g.MapGet("/projects/{id:guid}/phases", async (Guid id, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var p = await db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            return p is null ? Results.NotFound() : Results.Ok(await PhasesAsync(db, id, WorkCalendar.Today(me.Workspace!, clock), me.CanIn(p.LeadMemberId, Perm.EditProjects), ct));
        });

        // The whole list as it should be. Tasks of a phase that goes stay in the project, without a phase.
        g.MapPut("/projects/{id:guid}/phases", async (Guid id, PhasesRequest req, CurrentMember me, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (!me.CanIn(p.LeadMemberId, Perm.EditProjects)) return Perm.Denied(Perm.EditProjects);
            if (req.Phases is not { Count: <= MaxPhases } list) return Refs.Invalid("phases", $"A project can have up to {MaxPhases} phases.");
            var rows = await db.Set<ProjectPhase>().Where(x => x.ProjectId == id).ToListAsync(ct);
            var keep = new HashSet<ProjectPhase>(); var order = 0;
            foreach (var item in list)
            {
                var name = Validation.Clean(item.Name, 60, false);
                if (name.Length == 0) return Refs.Invalid("phases", "Give every phase a name.");
                if (item.EndDate < item.StartDate) return Refs.Invalid("phases", $"{name} finishes before it starts.");
                var row = item.Id is { } pid ? rows.Find(x => x.Id == pid) : null;
                if (row is null) db.Set<ProjectPhase>().Add(row = new ProjectPhase { ProjectId = id, Name = name });
                if (!keep.Add(row)) return Refs.Invalid("phases", "A phase is in the list twice.");
                (row.Name, row.StartDate, row.EndDate, row.Finished, row.SortOrder) = (name, item.StartDate, item.EndDate, item.Finished, order++);
            }
            db.Set<ProjectPhase>().RemoveRange(rows.Where(x => !keep.Contains(x)));
            audit.Log(me.UserId, "phases.changed", "Project", id, $"{keep.Count} phases");
            await db.SaveChangesAsync(ct);
            return Results.Ok(await PhasesAsync(db, id, WorkCalendar.Today(me.Workspace!, clock), true, ct));
        });

        // A dated checklist from the earlier product becomes real phases. The checklist stays as it was.
        g.MapPost("/projects/{id:guid}/phases/from-task/{taskId:guid}", async (Guid id, Guid taskId, CurrentMember me, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null || !await db.Tasks.AnyAsync(t => t.Id == taskId && t.ProjectId == id, ct)) return Results.NotFound();
            if (!me.CanIn(p.LeadMemberId, Perm.EditProjects)) return Perm.Denied(Perm.EditProjects);
            if (await db.Set<ProjectPhase>().AnyAsync(x => x.ProjectId == id, ct)) return Results.Problem("This project has phases already.", statusCode: 409);
            var order = 0;
            foreach (var step in await db.ChecklistItems.AsNoTracking().Where(c => c.TaskId == taskId).OrderBy(c => c.SortOrder).ToListAsync(ct))
                if (order < MaxPhases && Read(step.Text) is { } x) db.Set<ProjectPhase>().Add(new ProjectPhase { ProjectId = id, Name = x.Name, StartDate = x.From, EndDate = x.To, Finished = step.Done, SortOrder = order++ });
            audit.Log(me.UserId, "phases.changed", "Project", id, $"{order} phases");
            await db.SaveChangesAsync(ct);
            return Results.Ok(await PhasesAsync(db, id, WorkCalendar.Today(me.Workspace!, clock), true, ct));
        });

        // ---------- Which columns a project's board has ----------
        g.MapPut("/projects/{id:guid}/board-columns", async (Guid id, ColumnsRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (!me.CanIn(p.LeadMemberId, Perm.EditProjects)) return Perm.Denied(Perm.EditProjects);
            var all = await WorkStyle.StatusesAsync(db, ct);
            // New tasks, the timer and "Mark done" use the base ones of these groups.
            p.HiddenStatuses = [.. all.Where(s => (req.Hidden ?? []).Contains(s.Key) && s.Group != TaskStatus.Cancelled && !(s.IsBase && WorkStyle.Needed.Contains(s.Group))).Select(s => s.Key)];
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { hidden = p.HiddenStatuses });
        });

        // ---------- Templates ----------
        g.MapGet("/templates", async (CurrentMember me, AppDbContext db, CancellationToken ct) => !me.Can(Perm.CreateProjects) ? Perm.Denied(Perm.CreateProjects)
            : Results.Ok((await db.Set<ProjectTemplate>().AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)).Select(t => Templates.Dto(t, me))));

        g.MapPost("/projects/{id:guid}/template", async (Guid id, TemplateRequest req, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            var p = await db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (!me.CanIn(p.LeadMemberId, Perm.EditProjects)) return Perm.Denied(Perm.EditProjects);
            var name = Validation.Clean(req.Name, 120, false);
            if (name.Length == 0) return Refs.Invalid("name", "Give the template a name.");
            if (await db.Set<ProjectTemplate>().CountAsync(ct) >= Templates.Max) return Results.Problem($"There are {Templates.Max} templates already. Remove some first.", statusCode: 409);
            var t = new ProjectTemplate { Name = name, CreatedByMemberId = me.Id, Body = await Templates.TakeAsync(db, p, ct) };
            db.Add(t);
            audit.Log(me.UserId, "template.created", "Project", id, name);
            await db.SaveChangesAsync(ct);
            return Results.Ok(Templates.Dto(t, me));
        }).RequireRateLimiting("heavy");

        g.MapDelete("/templates/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            var t = await db.Set<ProjectTemplate>().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!me.IsAdmin && t.CreatedByMemberId != me.Id) return Results.Problem("Only whoever made a template, owners and admins can delete it.", statusCode: 403);
            db.Remove(t);
            audit.Log(me.UserId, "template.deleted", "Template", id, t.Name);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }
}
