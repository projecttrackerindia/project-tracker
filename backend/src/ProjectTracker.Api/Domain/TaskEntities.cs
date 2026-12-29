using Microsoft.EntityFrameworkCore;

namespace ProjectTracker.Api.Domain;

public enum RepeatEvery { Day = 0, Week = 1, Month = 2 }

/// <summary>One change to one task: who moved what from where to where. Written where rows are saved (AppDbContext), so no way of changing a task skips it.</summary>
public class TaskEvent : ITenantOwned
{
    /// <summary>Counts up, so it also says what came first.</summary>
    public long Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid TaskId { get; set; }
    /// <summary>Null when the app did it by itself.</summary>
    public Guid? MemberId { get; set; }
    public required string Field { get; set; }
    /// <summary>Ids for people, projects and tasks: names are looked up for whoever reads it, so nothing hidden shows.</summary>
    public string Old { get; set; } = "";
    public string New { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A task that comes back. Holds its own copy of what the next one looks like, so changing one task leaves the others alone.</summary>
public class TaskRepeat : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ProjectId { get; set; }
    public RepeatEvery Every { get; set; }
    /// <summary>For weeks: Monday = 1 ... Sunday = 64, as in Workspace.WorkDays.</summary>
    public int Days { get; set; }
    /// <summary>For months: 1 to 31, or 0 for the last work day. A month without that day uses its last one.</summary>
    public int MonthDay { get; set; }
    /// <summary>How many days before it is due the task appears.</summary>
    public int LeadDays { get; set; }
    /// <summary>The next date by the rule, before days off are taken into account.</summary>
    public DateOnly Next { get; set; }
    public Guid CreatedByMemberId { get; set; }
    public required string Title { get; set; }
    public string Description { get; set; } = "";
    public string[] Steps { get; set; } = [];
    public Guid[] LabelIds { get; set; } = [];
    public TaskPriority Priority { get; set; } = TaskPriority.Normal;
    public Guid? AssigneeMemberId { get; set; }
    public decimal? EstimateHours { get; set; }
    /// <summary>Days from start to due, when the task had both.</summary>
    public int? SpanDays { get; set; }
}

public class Label : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public string Color { get; set; } = "#CDBEFF";
}

public class TaskLabel : ITenantOwned
{
    public Guid TaskId { get; set; }
    public Guid LabelId { get; set; }
    public Guid WorkspaceId { get; set; }
}

public static class TaskModel
{
    public static void AddTaskExtras(this ModelBuilder b)
    {
        b.Entity<TaskItem>().HasIndex(x => x.ParentTaskId).HasFilter("\"ParentTaskId\" is not null");
        b.Entity<TaskItem>().HasIndex(x => x.RepeatId).HasFilter("\"RepeatId\" is not null");
        b.Entity<TaskItem>().HasIndex(x => x.DeletedAt).HasFilter("\"DeletedAt\" is not null");
        b.Entity<TaskEvent>().ToTable("TaskEvents").HasIndex(x => new { x.TaskId, x.Id });
        b.Entity<TaskEvent>().HasIndex(x => new { x.WorkspaceId, x.MemberId });
        b.Entity<TaskEvent>().Property(x => x.Field).HasMaxLength(20);
        b.Entity<TaskEvent>().Property(x => x.Old).HasMaxLength(500);
        b.Entity<TaskEvent>().Property(x => x.New).HasMaxLength(500);
        b.Entity<TaskRepeat>().ToTable("TaskRepeats").HasIndex(x => new { x.WorkspaceId, x.Next });
        b.Entity<TaskRepeat>().Property(x => x.Title).HasMaxLength(300);
        b.Entity<Label>().ToTable("Labels").HasIndex(x => new { x.WorkspaceId, x.Name }).IsUnique();
        b.Entity<Label>().Property(x => x.Name).HasMaxLength(40);
        b.Entity<Label>().Property(x => x.Color).HasMaxLength(7);
        b.Entity<TaskLabel>().ToTable("TaskLabels").HasKey(x => new { x.TaskId, x.LabelId });
        b.Entity<TaskLabel>().HasIndex(x => x.LabelId);
        b.Entity<TaskLabel>().HasOne<Label>().WithMany().HasForeignKey(x => x.LabelId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<TaskLabel>().HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
    }
}
