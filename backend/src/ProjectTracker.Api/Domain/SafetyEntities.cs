using Microsoft.EntityFrameworkCore;

namespace ProjectTracker.Api.Domain;

/// <summary>One person doesn't want private messages from another. Work itself (tasks, approvals, project chats) goes on.</summary>
public class MemberBlock : ITenantOwned
{
    public Guid MemberId { get; set; }
    public Guid BlockedMemberId { get; set; }
    public Guid WorkspaceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A message or a person someone reported to the owners and admins. Holds that one message, encrypted, and nothing else from the chat.</summary>
public class ChatReport : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ReporterMemberId { get; set; }
    public Guid AboutMemberId { get; set; }
    public Guid? MessageId { get; set; }
    public required string Reason { get; set; }
    public byte[]? NoteCipher { get; set; }
    /// <summary>What the message said when it was reported, so changing or deleting it doesn't hide it.</summary>
    public byte[]? TextCipher { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedByMemberId { get; set; }
    public bool MessageRemoved { get; set; }
}

public static class SafetyModel
{
    public static void AddSafety(this ModelBuilder b)
    {
        b.Entity<MemberBlock>().ToTable("MemberBlocks").HasKey(x => new { x.MemberId, x.BlockedMemberId });
        b.Entity<MemberBlock>().HasIndex(x => x.WorkspaceId);
        b.Entity<MemberBlock>().HasIndex(x => x.BlockedMemberId);
        b.Entity<MemberBlock>().HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<MemberBlock>().HasOne<Member>().WithMany().HasForeignKey(x => x.BlockedMemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ChatReport>().ToTable("ChatReports").HasIndex(x => new { x.WorkspaceId, x.ClosedAt });
        b.Entity<ChatReport>().Property(x => x.Reason).HasMaxLength(20);
        b.Entity<ChatReport>().HasOne<Member>().WithMany().HasForeignKey(x => x.ReporterMemberId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ChatReport>().HasOne<Member>().WithMany().HasForeignKey(x => x.AboutMemberId).OnDelete(DeleteBehavior.Cascade);
    }
}
