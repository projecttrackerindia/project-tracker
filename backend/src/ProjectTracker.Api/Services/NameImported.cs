using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

/// <summary>
/// The import gave every project's stage plan and notes the same title. This names them after their project, once, from the command line:
/// "name-imported check" lists what would change, "name-imported run" changes it. Only tasks the import made and nobody renamed; running it again finds nothing.
/// </summary>
public static class NameImported
{
    private const string Stages = "Project stages", Notes = "Project notes", StageText = "The stage plan from the earlier Project Tracker.";

    public static async Task RunAsync(IServiceProvider services, bool write, Action<string> say, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // The import gave these the very moment their project was made, which no task added by hand has.
        // Notes carry the project's own words, so that moment stands in for a fixed description.
        var found = await db.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.CreatedAt == t.Project!.CreatedAt && (t.Title == Stages && t.Description == StageText || t.Title == Notes && t.Description != ""))
            .OrderBy(t => t.WorkspaceId).ThenBy(t => t.Project!.Name)
            .Select(t => new { t.Id, t.WorkspaceId, t.Title, Project = t.Project!.Name }).ToListAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var t in found)
        {
            var title = $"{t.Project}: {(t.Title == Stages ? "stages" : "notes")}";
            say($"  {t.Title} -> {title}");
            if (write) await db.Tasks.IgnoreQueryFilters().Where(x => x.Id == t.Id && x.Title == t.Title).ExecuteUpdateAsync(s => s.SetProperty(x => x.Title, title), ct);
        }
        if (write)
        {
            foreach (var g in found.GroupBy(t => t.WorkspaceId))
                db.AuditLogs.Add(new AuditLog { WorkspaceId = g.Key, Action = "tasks.renamed", TargetType = "Workspace", TargetId = g.Key.ToString(), Details = $"{g.Count()} imported plans and notes named after their projects" });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        say($"{found.Count} tasks in {found.Select(t => t.WorkspaceId).Distinct().Count()} workspaces {(write ? "renamed" : "would be renamed. Nothing was changed")}.");
    }
}
