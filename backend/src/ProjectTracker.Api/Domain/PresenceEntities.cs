using Microsoft.EntityFrameworkCore;

namespace ProjectTracker.Api.Domain;

public enum PresenceMode { Auto = 0, Focus = 1, Offline = 2 }
public enum QuietMode { AfterWork = 0, Custom = 1, Never = 2 }

/// <summary>What someone chose to show right now. Overwritten in place: there is no history, and the last visit is only a date.</summary>
public class PresenceChoice : ITenantOwned
{
    public Guid MemberId { get; set; }
    public Guid WorkspaceId { get; set; }
    public PresenceMode Mode { get; set; }
    public DateTimeOffset? ModeUntil { get; set; }
    public string Emoji { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset? TextUntil { get; set; }
    /// <summary>Shares nothing at all.</summary>
    public bool Hidden { get; set; }
    public DateOnly? LastSeen { get; set; }
}

/// <summary>When and how one person wants to be told. Without a row: everything on, quiet from 22:00 to 8:00. Evenings, weekends and holidays are not quiet: people who switch notifications on expect to get them.</summary>
public class AlertChoice : ITenantOwned
{
    public Guid MemberId { get; set; }
    public Guid WorkspaceId { get; set; }
    public QuietMode Quiet { get; set; } = QuietMode.Custom;
    public TimeOnly QuietFrom { get; set; } = new(22, 0);
    public TimeOnly QuietTo { get; set; } = new(8, 0);
    public bool CallsThrough { get; set; }
    public bool MentionsThrough { get; set; }
    /// <summary>Comma-separated groups (see AlertRules.Groups) that don't count on the bell.</summary>
    public string AppOff { get; set; } = "";
    public string DesktopOff { get; set; } = "";
}

/// <summary>One browser that may be told when the app is closed.</summary>
public class PushDevice : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid MemberId { get; set; }
    /// <summary>A random name the browser made up, to know whether that same browser has the app open.</summary>
    public required string Device { get; set; }
    public required string Endpoint { get; set; }
    public required byte[] PublicKey { get; set; }
    public required byte[] Auth { get; set; }
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>The sign-in it belongs to, so ending that one also stops its notifications.</summary>
    public Guid? SessionId { get; set; }
}

/// <summary>"Tell me when they're back." Used once, then removed.</summary>
public class ReturnWatch : ITenantOwned
{
    public Guid WatcherMemberId { get; set; }
    public Guid TargetMemberId { get; set; }
    public Guid WorkspaceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>When the working day starts and ends. Without a row: 9:30 to 18:30.</summary>
public class WorkHours : ITenantOwned
{
    public Guid WorkspaceId { get; set; }
    public TimeOnly Start { get; set; } = new(9, 30);
    public TimeOnly End { get; set; } = new(18, 30);
}

public static class PresenceModel
{
    public static void AddPresence(this ModelBuilder b)
    {
        b.Entity<PresenceChoice>().ToTable("PresenceChoices").HasKey(x => x.MemberId);
        b.Entity<PresenceChoice>().HasIndex(x => x.WorkspaceId);
        b.Entity<PresenceChoice>().Property(x => x.Emoji).HasMaxLength(32);
        b.Entity<PresenceChoice>().Property(x => x.Text).HasMaxLength(80);
        b.Entity<PresenceChoice>().HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<AlertChoice>().ToTable("AlertChoices").HasKey(x => x.MemberId);
        b.Entity<AlertChoice>().HasIndex(x => x.WorkspaceId);
        b.Entity<AlertChoice>().HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<PushDevice>().ToTable("PushDevices").HasIndex(x => x.Endpoint).IsUnique();
        b.Entity<PushDevice>().Property(x => x.Endpoint).HasMaxLength(1000);
        b.Entity<PushDevice>().Property(x => x.Device).HasMaxLength(40);
        b.Entity<PushDevice>().HasIndex(x => x.MemberId);
        b.Entity<PushDevice>().HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ReturnWatch>().ToTable("ReturnWatches").HasKey(x => new { x.WatcherMemberId, x.TargetMemberId });
        b.Entity<ReturnWatch>().HasIndex(x => x.WorkspaceId);
        b.Entity<ReturnWatch>().HasOne<Member>().WithMany().HasForeignKey(x => x.WatcherMemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ReturnWatch>().HasOne<Member>().WithMany().HasForeignKey(x => x.TargetMemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<WorkHours>().ToTable("WorkHours").HasKey(x => x.WorkspaceId);
    }
}
