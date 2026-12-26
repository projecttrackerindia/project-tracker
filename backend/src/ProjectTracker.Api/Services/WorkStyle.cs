using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

public sealed record StatusDto(string Key, string Name, string Color, string Group);
/// <summary>The words this workspace uses for its work. Comes with the signed-in person, so no page shows the built-in names first.</summary>
public sealed record WorkStyleDto(IReadOnlyList<StatusDto> Statuses, IReadOnlyDictionary<string, string> Priorities);

/// <summary>The statuses and priorities of a workspace: its own, or the built-in ones until somebody changes them.</summary>
public static class WorkStyle
{
    public const int MaxColumns = 8, MaxCancelled = 4;
    /// <summary>Left to right on the board. Cancelled has no column.</summary>
    public static readonly TaskStatus[] Groups = [TaskStatus.ToDo, TaskStatus.InProgress, TaskStatus.InReview, TaskStatus.Waiting, TaskStatus.Done, TaskStatus.Cancelled];
    /// <summary>The timer, "Mark done" and new tasks need one of each of these.</summary>
    public static readonly TaskStatus[] Needed = [TaskStatus.ToDo, TaskStatus.InProgress, TaskStatus.Done];

    public static List<WorkStatus> BuiltIn() =>
    [
        new() { Group = TaskStatus.ToDo, Name = "To do", Color = "#8F8F88", IsBase = true }, new() { Group = TaskStatus.InProgress, Name = "In progress", Color = "#7B5FE0", IsBase = true },
        new() { Group = TaskStatus.InReview, Name = "In review", Color = "#E0A800", IsBase = true }, new() { Group = TaskStatus.Waiting, Name = "Waiting", Color = "#FF8A65", IsBase = true },
        new() { Group = TaskStatus.Done, Name = "Done", Color = "#1F8A5B", IsBase = true }, new() { Group = TaskStatus.Cancelled, Name = "Cancelled", Color = "#2B2B2B", IsBase = true },
    ];

    public static async Task<List<WorkStatus>> StatusesAsync(AppDbContext db, CancellationToken ct) => InOrder(await db.Set<WorkStatus>().AsNoTracking().ToListAsync(ct));
    private static List<WorkStatus> InOrder(List<WorkStatus> rows)
    {
        return rows.Count == 0 ? BuiltIn() : [.. rows.OrderBy(s => Array.IndexOf(Groups, s.Group)).ThenBy(s => s.SortOrder).ThenBy(s => s.Id)];
    }

    /// <summary>A status by its key. Null when this workspace has none like it.</summary>
    public static async Task<WorkStatus?> FindAsync(AppDbContext db, string? key, CancellationToken ct) =>
        (await StatusesAsync(db, ct)).Find(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    public static string KeyOf(TaskItem t) => t.StatusId?.ToString() ?? t.Status.ToString();

    public static Dictionary<string, string> Priorities(Workspace w)
    {
        var own = w.PriorityNames.Split('\n');
        return new[] { TaskPriority.Urgent, TaskPriority.High, TaskPriority.Normal, TaskPriority.Low }.Select((p, i) => (p, i))
            .ToDictionary(x => x.p.ToString(), x => own.Length == 4 && own[x.i].Length > 0 ? own[x.i] : x.p.ToString());
    }

    public static async Task<WorkStyleDto> ForAsync(AppDbContext db, Workspace w, CancellationToken ct) =>
        // While signing in, the workspace isn't chosen yet for this request: asked for by its id.
        new([.. InOrder(await db.Set<WorkStatus>().IgnoreQueryFilters().AsNoTracking().Where(s => s.WorkspaceId == w.Id).ToListAsync(ct)).Select(s => new StatusDto(s.Key, s.Name, s.Color, s.Group.ToString()))], Priorities(w));
}
