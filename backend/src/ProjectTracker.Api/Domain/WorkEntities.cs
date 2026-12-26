using Microsoft.EntityFrameworkCore;

namespace ProjectTracker.Api.Domain;

/// <summary>
/// A status with the workspace's own name. Reports, reminders and hours only look at its group. A workspace without rows uses the built-in ones
/// (WorkStyle.BuiltIn). In each group one is the base: tasks in it have no StatusId, so everything that only knows groups keeps working.
/// </summary>
public class WorkStatus : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public TaskStatus Group { get; set; }
    public required string Name { get; set; }
    public string Color { get; set; } = "#8F8F88";
    public int SortOrder { get; set; }
    public bool IsBase { get; set; }
    /// <summary>What the app and addresses call it: the group for a base status, its own id for the others.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped] public string Key => IsBase ? Group.ToString() : Id.ToString();
}

/// <summary>A part of a project with its own dates, such as Design or Testing. A task is in one phase or none.</summary>
public class ProjectPhase : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ProjectId { get; set; }
    public required string Name { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public int SortOrder { get; set; }
    /// <summary>Said to be finished by hand. Otherwise it is finished when its tasks are.</summary>
    public bool Finished { get; set; }
}

/// <summary>How a project was set up, to start the next one from. No people, logged hours, comments or files.</summary>
public class ProjectTemplate : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public Guid? CreatedByMemberId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>TemplateBody as JSON.</summary>
    public string Body { get; set; } = "{}";
}

public static class WorkModel
{
    public static void AddWorkStyle(this ModelBuilder b)
    {
        b.Entity<WorkStatus>().ToTable("WorkStatuses").HasIndex(x => new { x.WorkspaceId, x.Group });
        b.Entity<WorkStatus>().Property(x => x.Name).HasMaxLength(30);
        b.Entity<WorkStatus>().Property(x => x.Color).HasMaxLength(7);
        b.Entity<TaskItem>().HasOne<WorkStatus>().WithMany().HasForeignKey(x => x.StatusId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<ProjectPhase>().ToTable("ProjectPhases").HasIndex(x => new { x.ProjectId, x.SortOrder });
        b.Entity<ProjectPhase>().Property(x => x.Name).HasMaxLength(60);
        b.Entity<ProjectPhase>().HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<TaskItem>().HasOne<ProjectPhase>().WithMany().HasForeignKey(x => x.PhaseId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<ProjectTemplate>().ToTable("ProjectTemplates").HasIndex(x => x.WorkspaceId);
        b.Entity<ProjectTemplate>().Property(x => x.Name).HasMaxLength(120);
        // Defaults, so the version still running while a new one is rolled out can keep adding rows.
        b.Entity<Project>().Property(x => x.HiddenStatuses).HasDefaultValueSql("'{}'");
        b.Entity<Workspace>().Property(x => x.PriorityNames).HasMaxLength(200).HasDefaultValue("");
    }
}
