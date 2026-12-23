using Microsoft.EntityFrameworkCore;

namespace ProjectTracker.Api.Domain;

/// <summary>Usual: everything in direct and group chats, only mentions in a project's chat.</summary>
public enum ChatAlerts { Usual = 0, All = 1, Mentions = 2, Off = 3 }

/// <summary>Someone named with @ in a message. Written once when it is sent, so it doesn't depend on how names are spelled later.</summary>
public class MessageMention : ITenantOwned
{
    public Guid MessageId { get; set; }
    public Guid MemberId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid WorkspaceId { get; set; }
}

/// <summary>How far someone has read the replies under one message. A chat's own mark says nothing about threads: people read past them.</summary>
public class ThreadSeen : ITenantOwned
{
    /// <summary>The message the thread hangs under.</summary>
    public Guid MessageId { get; set; }
    public Guid MemberId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid WorkspaceId { get; set; }
    public DateTimeOffset SeenAt { get; set; }
}

public static class ChatModel
{
    public static void AddChat(this ModelBuilder b)
    {
        b.Entity<MessageMention>().ToTable("MessageMentions").HasKey(x => new { x.MessageId, x.MemberId });
        b.Entity<MessageMention>().HasIndex(x => x.MemberId);
        b.Entity<MessageMention>().HasOne<Message>().WithMany().HasForeignKey(x => x.MessageId);
        b.Entity<ThreadSeen>().ToTable("ThreadSeen").HasKey(x => new { x.MessageId, x.MemberId });
        b.Entity<ThreadSeen>().HasOne<Message>().WithMany().HasForeignKey(x => x.MessageId);

        b.Entity<Conversation>().Ignore(x => x.IsGroup);
        // Database defaults, so the version still running while a new one is rolled out can keep adding rows.
        b.Entity<ConversationMember>().Property(x => x.IsAdmin).HasDefaultValue(false);
        b.Entity<ConversationMember>().Property(x => x.Alerts).HasDefaultValue(ChatAlerts.Usual);
        b.Entity<Message>().Property(x => x.Forwarded).HasDefaultValue(false);
        b.Entity<Message>().Property(x => x.MentionsAll).HasDefaultValue(false);
        b.Entity<Message>().HasIndex(x => x.ConversationId).HasFilter("\"PinnedAt\" is not null").HasDatabaseName("IX_Messages_Pinned");
        // Searching walks a person's chats from the newest message back.
        b.Entity<Message>().HasIndex(x => new { x.WorkspaceId, x.CreatedAt, x.Id });
        // Finds the one line a chat has in somebody's notifications.
        b.Entity<Notification>().HasIndex(x => new { x.RecipientMemberId, x.Link }).HasFilter("\"Kind\" = 'message'").HasDatabaseName("IX_Notifications_Chat");
    }
}
