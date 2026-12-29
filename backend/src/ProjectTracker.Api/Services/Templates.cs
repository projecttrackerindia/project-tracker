using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

/// <summary>Taking a project's set-up along, and starting a new one from it. Dates are kept as days from the project's first day.</summary>
public static class Templates
{
    public const int Max = 50, MaxTasks = 300;

    private sealed record Phase(string Name, int? From, int? To);
    private sealed record Work(string Title, string Description, TaskPriority Priority, int? Phase, int? Start, int? Due, decimal? Estimate, string[] Steps, Guid[] Labels, int? Part, int[] After);
    private sealed record Kept(int? Days, List<Phase> Phases, List<Work> Tasks, string[] Hidden);

    public static TemplateDto Dto(ProjectTemplate t, CurrentMember me)
    {
        var k = JsonSerializer.Deserialize<Kept>(t.Body)!;
        return new(t.Id, t.Name, t.CreatedByMemberId, t.CreatedAt, k.Phases.Count, k.Tasks.Count, k.Days, me.IsAdmin || t.CreatedByMemberId == me.Id);
    }

    /// <summary>The project as it is planned. Cancelled tasks stay behind, and so do people, logged hours, comments and files.</summary>
    public static async Task<string> TakeAsync(AppDbContext db, Project p, CancellationToken ct)
    {
        var phases = await db.Set<ProjectPhase>().AsNoTracking().Where(x => x.ProjectId == p.Id).OrderBy(x => x.SortOrder).ToListAsync(ct);
        // Bigger tasks come before their parts, so a part can say which one it belongs to.
        var tasks = await db.Tasks.AsNoTracking().Include(t => t.Checklist).Where(t => t.ProjectId == p.Id && t.Status != TaskStatus.Cancelled).OrderBy(t => t.ParentTaskId != null).ThenBy(t => t.SortOrder).ThenBy(t => t.Number).Take(MaxTasks).ToListAsync(ct);
        var ids = tasks.Select(t => t.Id).ToList();
        var labels = (await db.TaskLabels.AsNoTracking().Where(l => ids.Contains(l.TaskId)).ToListAsync(ct)).ToLookup(l => l.TaskId, l => l.LabelId);
        var waits = (await db.TaskDependencies.AsNoTracking().Where(d => ids.Contains(d.TaskId) && ids.Contains(d.DependsOnTaskId)).ToListAsync(ct)).ToLookup(d => d.TaskId, d => ids.IndexOf(d.DependsOnTaskId));
        var first = p.StartDate ?? phases.Select(x => x.StartDate ?? x.EndDate).Concat(tasks.Select(t => t.StartDate ?? t.DueDate)).Where(d => d is not null).Min();
        int? Day(DateOnly? d) => d is { } x && first is { } f ? x.DayNumber - f.DayNumber : null;
        int? At(int i) => i < 0 ? null : i;
        return JsonSerializer.Serialize(new Kept(Day(p.EndDate), [.. phases.Select(x => new Phase(x.Name, Day(x.StartDate), Day(x.EndDate)))],
            [.. tasks.Select(t => new Work(t.Title, t.Description, t.Priority, At(phases.FindIndex(x => x.Id == t.PhaseId)), Day(t.StartDate), Day(t.DueDate), t.EstimateHours,
                [.. t.Checklist.OrderBy(c => c.SortOrder).Select(c => c.Text)], [.. labels[t.Id]], t.ParentTaskId is { } up ? At(ids.IndexOf(up)) : null, [.. waits[t.Id]]))], p.HiddenStatuses));
    }

    /// <summary>Fills a new project, before it is saved. False: no such template here.</summary>
    public static async Task<bool> UseAsync(AppDbContext db, Guid id, Project p, CurrentMember me, DateOnly today, CancellationToken ct)
    {
        if (await db.Set<ProjectTemplate>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) is not { } t) return false;
        var k = JsonSerializer.Deserialize<Kept>(t.Body)!;
        var first = p.StartDate ??= today;
        DateOnly? On(int? n) => n is { } d ? first.AddDays(d) : null;
        p.EndDate ??= k.Days >= 0 ? On(k.Days) : null;
        var known = (await WorkStyle.StatusesAsync(db, ct)).Select(s => s.Key).ToHashSet();
        p.HiddenStatuses = [.. k.Hidden.Where(known.Contains)];
        var phases = k.Phases.Select((x, i) => new ProjectPhase { ProjectId = p.Id, Name = x.Name, StartDate = On(x.From), EndDate = On(x.To), SortOrder = i }).ToList();
        db.AddRange(phases);
        var here = (await db.Labels.Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        var order = await db.Tasks.MaxAsync(x => (double?)x.SortOrder, ct) ?? 0;
        var made = new List<TaskItem>();
        foreach (var w in k.Tasks)
        {
            var task = new TaskItem
            {
                ProjectId = p.Id, Project = p, Number = p.NextTaskNumber++, Title = w.Title, Description = w.Description, Priority = w.Priority, PhaseId = w.Phase is { } n ? phases[n].Id : null, CreatedByMemberId = me.Id,
                StartDate = On(w.Start), DueDate = On(w.Due), EstimateHours = w.Estimate, SortOrder = order = Numbers.After(order), ParentTaskId = w.Part is { } up ? made[up].Id : null,
                Checklist = [.. w.Steps.Select((s, i) => new ChecklistItem { Text = s, SortOrder = i + 1 })],
            };
            db.Tasks.Add(task); made.Add(task);
            foreach (var l in w.Labels.Where(here.Contains)) db.TaskLabels.Add(new TaskLabel { TaskId = task.Id, LabelId = l });
        }
        for (var i = 0; i < k.Tasks.Count; i++) foreach (var before in k.Tasks[i].After) db.TaskDependencies.Add(new TaskDependency { TaskId = made[i].Id, DependsOnTaskId = made[before].Id });
        return true;
    }
}
