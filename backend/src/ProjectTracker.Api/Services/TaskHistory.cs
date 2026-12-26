using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

/// <summary>Turns a changed task row into lines of its history: one for each field that really changed.</summary>
public static class TaskHistory
{
    private static readonly string[] Fields = [nameof(TaskItem.Title), nameof(TaskItem.Description), nameof(TaskItem.Status), nameof(TaskItem.Priority), nameof(TaskItem.AssigneeMemberId),
        nameof(TaskItem.StartDate), nameof(TaskItem.DueDate), nameof(TaskItem.EstimateHours), nameof(TaskItem.ProjectId), nameof(TaskItem.ParentTaskId), nameof(TaskItem.PhaseId), nameof(TaskItem.RepeatId), nameof(TaskItem.DeletedAt)];

    /// <summary>The name a field has in the history, e.g. "assignee" or "dueDate".</summary>
    private static string Name(string field) => field switch
    {
        nameof(TaskItem.AssigneeMemberId) => "assignee", nameof(TaskItem.ProjectId) => "project", nameof(TaskItem.ParentTaskId) => "parent", nameof(TaskItem.RepeatId) => "repeat", nameof(TaskItem.PhaseId) => "phase",
        nameof(TaskItem.EstimateHours) => "estimate", nameof(TaskItem.DeletedAt) => "deleted", _ => char.ToLowerInvariant(field[0]) + field[1..],
    };

    public static IEnumerable<TaskEvent> Of(EntityEntry<TaskItem> entry, Guid? who)
    {
        foreach (var f in Fields)
        {
            var p = entry.Property(f);
            if (f == nameof(TaskItem.Status))
            {
                string Key(TaskStatus s, Guid? id) => id?.ToString() ?? s.ToString();
                var (old, now) = (Key(entry.Property(t => t.Status).OriginalValue, entry.Property(t => t.StatusId).OriginalValue), Key(entry.Entity.Status, entry.Entity.StatusId));
                if (old != now) yield return new TaskEvent { WorkspaceId = entry.Entity.WorkspaceId, TaskId = entry.Entity.Id, MemberId = who, Field = "status", Old = old, New = now };
                continue;
            }
            if (Equals(p.OriginalValue, p.CurrentValue)) continue;
            // The words of a description aren't copied, and when it was deleted is the event itself.
            var quiet = f is nameof(TaskItem.Description) or nameof(TaskItem.DeletedAt) or nameof(TaskItem.RepeatId);
            yield return new TaskEvent
            {
                WorkspaceId = entry.Entity.WorkspaceId, TaskId = entry.Entity.Id, MemberId = who, Field = Name(f),
                Old = quiet ? p.OriginalValue is null or "" ? "" : "yes" : Text(p.OriginalValue), New = quiet ? p.CurrentValue is null or "" ? "" : "yes" : Text(p.CurrentValue),
            };
        }
    }

    private static string Text(object? v) => v switch
    {
        null => "", DateOnly d => d.ToString("yyyy-MM-dd"), decimal n => n.ToString("0.##", CultureInfo.InvariantCulture), _ => v.ToString() ?? "",
    };
}

/// <summary>Where deleted tasks wait for 30 days.</summary>
public static class TaskBin
{
    public const int Days = 30;

    /// <summary>Puts a task away with its sub-tasks. Everything on it stays as it was. Sub-tasks this person may not delete stay, as tasks of their own. The caller saves.</summary>
    public static async Task PutAsync(AppDbContext db, TaskItem t, CurrentMember me, DateTimeOffset now, CancellationToken ct)
    {
        var by = me.Id; var parts = await db.Tasks.Where(x => x.ParentTaskId == t.Id).ToListAsync(ct);
        foreach (var x in parts.Where(x => !WorkEndpoints.CanDelete(me, x, t.Project!))) x.ParentTaskId = null;
        var all = parts.Where(x => x.ParentTaskId is not null).Append(t).ToList();
        foreach (var x in all) (x.DeletedAt, x.DeletedByMemberId) = (now, by);
        var ids = all.Select(x => x.Id).ToList();
        db.RunningTimers.RemoveRange(await db.RunningTimers.Where(r => ids.Contains(r.TaskId)).ToListAsync(ct));
    }

    /// <summary>Brings a task back, with the sub-tasks that went at the same moment. The caller saves.</summary>
    public static async Task TakeOutAsync(AppDbContext db, TaskItem t, CancellationToken ct)
    {
        var at = t.DeletedAt;
        foreach (var x in (await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoDeleted).Where(x => x.ParentTaskId == t.Id && x.DeletedAt == at).ToListAsync(ct)).Append(t)) (x.DeletedAt, x.DeletedByMemberId) = (null, null);
        // Its bigger task is still deleted: it comes back on its own.
        if (t.ParentTaskId is { } up && await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoDeleted).FirstOrDefaultAsync(x => x.Id == up, ct) is not { DeletedAt: null }) t.ParentTaskId = null;
    }

    /// <summary>For good, in every workspace: called by the daily clean-up. Hours that were worked stay on the project.</summary>
    public static async Task<int> EmptyAsync(AppDbContext db, Files.FileVault vault, DateTimeOffset now, CancellationToken ct)
    {
        var old = now.AddDays(-Days); var n = 0;
        while (true)
        {
            var ids = await db.Tasks.IgnoreQueryFilters().Where(t => t.DeletedAt < old).OrderBy(t => t.DeletedAt).Select(t => t.Id).Take(500).ToListAsync(ct);
            if (ids.Count == 0) return n;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.TimeEntries.IgnoreQueryFilters().Where(e => e.TaskId != null && ids.Contains(e.TaskId.Value)).ExecuteUpdateAsync(s => s.SetProperty(e => e.TaskId, (Guid?)null), ct);
            await db.Tasks.IgnoreQueryFilters().Where(t => t.ParentTaskId != null && ids.Contains(t.ParentTaskId.Value)).ExecuteUpdateAsync(s => s.SetProperty(t => t.ParentTaskId, (Guid?)null), ct);
            await db.TaskDependencies.IgnoreQueryFilters().Where(d => ids.Contains(d.TaskId) || ids.Contains(d.DependsOnTaskId)).ExecuteDeleteAsync(ct);
            await db.ChecklistItems.IgnoreQueryFilters().Where(c => ids.Contains(c.TaskId)).ExecuteDeleteAsync(ct);
            await db.Comments.IgnoreQueryFilters().Where(c => ids.Contains(c.TaskId)).ExecuteDeleteAsync(ct);
            await db.RunningTimers.IgnoreQueryFilters().Where(r => ids.Contains(r.TaskId)).ExecuteDeleteAsync(ct);
            await db.TaskEvents.IgnoreQueryFilters().Where(e => ids.Contains(e.TaskId)).ExecuteDeleteAsync(ct);
            await db.TaskLabels.IgnoreQueryFilters().Where(l => ids.Contains(l.TaskId)).ExecuteDeleteAsync(ct);
            var files = await db.Attachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.TaskId != null && ids.Contains(a.TaskId.Value)).ToListAsync(ct);
            await db.Attachments.IgnoreQueryFilters().Where(a => a.TaskId != null && ids.Contains(a.TaskId.Value)).ExecuteDeleteAsync(ct);
            n += await db.Tasks.IgnoreQueryFilters().Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
            foreach (var f in files) await vault.DeleteAsync(f, ct); // after the rows, so a file never points at nothing
        }
    }
}
