using Microsoft.EntityFrameworkCore;

namespace ProjectTracker.Api.Domain;

/// <summary>What leave is counted against. LeaveType says how someone is away (all day, half, from home); this says from which allowance.</summary>
public enum LeaveKind { Paid = 0, Casual = 1, Sick = 2, CompOff = 3, Unpaid = 4 }
public enum LeaveLineKind { Allowance = 0, CarriedOver = 1, Correction = 2 }

/// <summary>Leave counting for one workspace. Without a row nothing is counted: no numbers are filled in as "the law".</summary>
public class LeavePolicy : ITenantOwned
{
    public Guid WorkspaceId { get; set; }
    public bool On { get; set; }
    /// <summary>1 or 4: the leave year starts in January or April.</summary>
    public int YearStartMonth { get; set; } = 1;
    /// <summary>When counting began. Everyone who was here by then has the full year; people who join later get their share.</summary>
    public DateOnly StartedOn { get; set; }
    /// <summary>The last day the allowances were brought up to date.</summary>
    public DateOnly? CreditedOn { get; set; }
}

public class LeaveRule : ITenantOwned
{
    public Guid WorkspaceId { get; set; }
    public LeaveKind Kind { get; set; }
    public bool Active { get; set; }
    public decimal DaysPerYear { get; set; }
    /// <summary>A twelfth every month instead of everything at the start of the year.</summary>
    public bool Monthly { get; set; }
    /// <summary>The most unused days that move into the next year.</summary>
    public decimal CarryOver { get; set; }
}

/// <summary>One change to someone's allowance. What is left = these lines minus approved working days of that leave year.</summary>
public class LeaveLine : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid MemberId { get; set; }
    public LeaveKind Kind { get; set; }
    /// <summary>First day of the leave year it counts in.</summary>
    public DateOnly Year { get; set; }
    public decimal Days { get; set; }
    public LeaveLineKind Reason { get; set; }
    /// <summary>The same allowance has the same key, so it can never be given twice.</summary>
    public required string Key { get; set; }
    /// <summary>Encrypted: a note can say something about someone's health.</summary>
    public byte[]? NoteCipher { get; set; }
    public Guid? ByMemberId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Someone asked for their account to be deleted. One row for each workspace they are in: its owner approves, then it waits, then it happens.</summary>
public class ErasureRequest : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid MemberId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ApprovedAt { get; set; }
    /// <summary>Nothing is erased before this moment.</summary>
    public DateTimeOffset? EraseAfter { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
}

/// <summary>A workspace its owner closed. While this row is here it is locked; after DeleteAfter everything in it is deleted.</summary>
public class WorkspaceClosure : ITenantOwned
{
    public Guid WorkspaceId { get; set; }
    public DateTimeOffset ClosedAt { get; set; }
    public DateTimeOffset DeleteAfter { get; set; }
    public DateTimeOffset? RemindedAt { get; set; }
}

public static class AccountModel
{
    public static void AddAccount(this ModelBuilder b)
    {
        b.Entity<LeavePolicy>().ToTable("LeavePolicies").HasKey(x => x.WorkspaceId);
        b.Entity<LeaveRule>().ToTable("LeaveRules").HasKey(x => new { x.WorkspaceId, x.Kind });
        b.Entity<LeaveRule>().Property(x => x.DaysPerYear).HasPrecision(6, 2);
        b.Entity<LeaveRule>().Property(x => x.CarryOver).HasPrecision(6, 2);
        b.Entity<LeaveLine>().ToTable("LeaveLines").HasIndex(x => new { x.MemberId, x.Key }).IsUnique();
        b.Entity<LeaveLine>().HasIndex(x => new { x.WorkspaceId, x.Year });
        b.Entity<LeaveLine>().Property(x => x.Days).HasPrecision(6, 2);
        b.Entity<LeaveLine>().Property(x => x.Key).HasMaxLength(60);
        b.Entity<LeaveLine>().HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ErasureRequest>().ToTable("ErasureRequests").HasIndex(x => x.UserId);
        b.Entity<ErasureRequest>().HasIndex(x => x.WorkspaceId);
        b.Entity<ErasureRequest>().HasIndex(x => x.EraseAfter);
        b.Entity<WorkspaceClosure>().ToTable("WorkspaceClosures").HasKey(x => x.WorkspaceId);
        // Database defaults, so the version still running while a new one is rolled out can keep adding rows.
        b.Entity<RefreshToken>().Property(x => x.Device).HasMaxLength(60).HasDefaultValue("");
        b.Entity<RefreshToken>().HasIndex(x => x.UserId);
    }
}
