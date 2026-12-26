using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Domain;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Data;

/// <summary>The workspace the current request (or background job) acts in.</summary>
public class TenantContext
{
    public Guid WorkspaceId { get; private set; }
    public bool HasTenant => WorkspaceId != Guid.Empty;
    public void Set(Guid workspaceId) { if (workspaceId != WorkspaceId) Hide([], []); WorkspaceId = workspaceId; }

    /// <summary>Who is making this change, for the history of tasks. Null in background jobs.</summary>
    public Guid? Actor { get; private set; }
    public void Act(Guid memberId) => Actor = memberId;

    /// <summary>Projects (and their chats) the person asking may not see. Every query leaves them out. Empty in background jobs.</summary>
    public Guid[] HiddenProjects { get; private set; } = [];
    public Guid[] HiddenChats { get; private set; } = [];
    public void Hide(Guid[] projects, Guid[] chats) => (HiddenProjects, HiddenChats) = (projects, chats);
}

public class AppDbContext(DbContextOptions<AppDbContext> options, TenantContext tenant) : DbContext(options)
{
    // Read by the global query filters below; EF re-evaluates it for every query.
    public Guid CurrentWorkspaceId => tenant.WorkspaceId;
    public Guid[] HiddenProjects => tenant.HiddenProjects;
    public Guid[] HiddenChats => tenant.HiddenChats;

    public DbSet<User> Users => Set<User>();
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Office> Offices => Set<Office>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<Holiday> Holidays => Set<Holiday>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<TaskDependency> TaskDependencies => Set<TaskDependency>();
    public DbSet<ChecklistItem> ChecklistItems => Set<ChecklistItem>();
    public DbSet<TaskEvent> TaskEvents => Set<TaskEvent>();
    public DbSet<TaskRepeat> TaskRepeats => Set<TaskRepeat>();
    public DbSet<Label> Labels => Set<Label>();
    public DbSet<TaskLabel> TaskLabels => Set<TaskLabel>();
    public DbSet<Comment> Comments => Set<Comment>();
    public DbSet<TimeEntry> TimeEntries => Set<TimeEntry>();
    public DbSet<RunningTimer> RunningTimers => Set<RunningTimer>();
    public DbSet<Timesheet> Timesheets => Set<Timesheet>();
    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMember> ConversationMembers => Set<ConversationMember>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageReaction> MessageReactions => Set<MessageReaction>();
    public DbSet<MessageMention> MessageMentions => Set<MessageMention>();
    public DbSet<ThreadSeen> ThreadSeen => Set<ThreadSeen>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<FilePart> FileParts => Set<FilePart>();
    public DbSet<MeetConnection> MeetConnections => Set<MeetConnection>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<LoginCode> LoginCodes => Set<LoginCode>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<SignInSession> SignInSessions => Set<SignInSession>();
    public DbSet<KnownBrowser> KnownBrowsers => Set<KnownBrowser>();
    public DbSet<SecondStep> SecondSteps => Set<SecondStep>();
    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();
    public DbSet<SignInTicket> SignInTickets => Set<SignInTicket>();
    public DbSet<DataKey> DataKeys => Set<DataKey>();
    public DbSet<OutboxEmail> OutboxEmails => Set<OutboxEmail>();
    public DbSet<ConsentRecord> ConsentRecords => Set<ConsentRecord>();
    public DbSet<DataRequest> DataRequests => Set<DataRequest>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<ProviderPlan> ProviderPlans => Set<ProviderPlan>();
    public DbSet<PlatformSetting> PlatformSettings => Set<PlatformSetting>();
    public DbSet<AiUsage> AiUsage => Set<AiUsage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>().HasIndex(x => x.Email).IsUnique();
        b.Entity<User>().Property(x => x.Email).HasMaxLength(320);
        b.Entity<User>().Property(x => x.Name).HasMaxLength(120);
        b.Entity<Workspace>().Property(x => x.Name).HasMaxLength(120);

        b.Entity<Member>().HasIndex(x => new { x.WorkspaceId, x.UserId }).IsUnique();
        b.Entity<Member>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);

        b.Entity<Project>().HasIndex(x => new { x.WorkspaceId, x.Key }).IsUnique();
        b.Entity<Project>().HasMany(x => x.Members).WithOne().HasForeignKey(x => x.ProjectId);
        b.Entity<ProjectMember>().HasKey(x => new { x.ProjectId, x.MemberId });

        b.Entity<TaskItem>().HasIndex(x => new { x.ProjectId, x.Number }).IsUnique();
        b.Entity<TaskItem>().HasIndex(x => new { x.WorkspaceId, x.AssigneeMemberId, x.Status });
        b.Entity<TaskItem>().HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId);
        b.Entity<TaskItem>().HasMany(x => x.Checklist).WithOne().HasForeignKey(x => x.TaskId);
        b.Entity<TaskItem>().Property(x => x.Title).HasMaxLength(300);
        // Infinity and NaN fit in a double but not in JSON: one of them would break every list of tasks. The same limit is in Services/Numbers.cs.
        b.Entity<TaskItem>().ToTable(t => t.HasCheckConstraint("CK_Tasks_SortOrder", "\"SortOrder\" between -1000000000000 and 1000000000000"));
        b.Entity<TaskDependency>().HasKey(x => new { x.TaskId, x.DependsOnTaskId });

        b.Entity<TimeEntry>().HasIndex(x => new { x.WorkspaceId, x.MemberId, x.Date });
        b.Entity<RunningTimer>().HasKey(x => x.MemberId);
        b.Entity<Timesheet>().HasIndex(x => new { x.MemberId, x.WeekStart }).IsUnique();
        b.Entity<LeaveRequest>().HasIndex(x => new { x.WorkspaceId, x.StartDate });
        b.Entity<Holiday>().HasIndex(x => new { x.WorkspaceId, x.Date });

        b.Entity<Conversation>().HasMany(x => x.Members).WithOne().HasForeignKey(x => x.ConversationId);
        b.Entity<ConversationMember>().HasKey(x => new { x.ConversationId, x.MemberId });
        b.Entity<Message>().HasIndex(x => new { x.ConversationId, x.CreatedAt });
        b.Entity<Message>().Property(x => x.Sticker).HasMaxLength(40);
        b.Entity<MessageReaction>().HasKey(x => new { x.MessageId, x.MemberId, x.Emoji });
        b.Entity<MessageReaction>().Property(x => x.Emoji).HasMaxLength(32);
        b.Entity<MessageReaction>().HasOne<Message>().WithMany().HasForeignKey(x => x.MessageId);
        b.Entity<Attachment>().HasIndex(x => x.MessageId);
        b.Entity<Attachment>().HasIndex(x => x.ExpiresAt);
        b.Entity<Attachment>().HasIndex(x => x.WorkspaceId);
        b.Entity<Attachment>().HasIndex(x => x.TaskId);
        b.Entity<Attachment>().HasIndex(x => new { x.ConversationId, x.CreatedAt });
        b.Entity<Attachment>().HasIndex(x => x.State).HasFilter("\"State\" in (1, 2)"); // the few that are on their way
        b.Entity<Attachment>().Property(x => x.ContentType).HasMaxLength(100);
        b.Entity<Attachment>().Property(x => x.State).HasDefaultValue(FileState.Ready).HasSentinel(FileState.Ready);
        b.Entity<Attachment>().Property(x => x.PartBytes).HasDefaultValue(0);
        b.Entity<Attachment>().Property(x => x.HasThumb).HasDefaultValue(false);
        b.Entity<Attachment>().Property(x => x.CheckCode).HasMaxLength(60).HasDefaultValue("");
        b.Entity<Attachment>().Property(x => x.CheckMessage).HasMaxLength(400).HasDefaultValue("");
        b.Entity<Attachment>().Property(x => x.RealType).HasMaxLength(100).HasDefaultValue("");
        b.Entity<Attachment>().Property(x => x.CheckedBy).HasMaxLength(100).HasDefaultValue("");
        b.Entity<FilePart>().HasKey(x => new { x.AttachmentId, x.Number });
        b.Entity<FilePart>().HasOne<Attachment>().WithMany().HasForeignKey(x => x.AttachmentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Workspace>().Property(x => x.ProgramFiles).HasDefaultValue(ProgramFiles.NotAllowed);
        b.Entity<MeetConnection>().HasKey(x => x.MemberId);
        b.Entity<Notification>().HasIndex(x => new { x.RecipientMemberId, x.CreatedAt });
        b.Entity<Notification>().HasIndex(x => x.TaskId).HasFilter("\"TaskId\" is not null"); // they follow a task that moves
        // Database defaults, so the version still running while a new one is rolled out can keep adding rows.
        b.Entity<Member>().Property(x => x.NameHidden).HasDefaultValue(false);

        b.Entity<OwnerSession>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<OwnerPasskey>().HasIndex(x => x.CredentialId).IsUnique();
        b.Entity<OwnerRecoveryCode>().HasIndex(x => x.UserId);
        b.Entity<LoginCode>().HasIndex(x => new { x.Email, x.CreatedAt });
        b.Entity<RefreshToken>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<DataKey>().HasIndex(x => new { x.WorkspaceId, x.Active });
        b.Entity<OutboxEmail>().HasIndex(x => x.SentAt);
        // Database defaults, so the version still running while a new one is rolled out can keep adding rows.
        b.Entity<OutboxEmail>().Property(x => x.GroupKey).HasMaxLength(120).HasDefaultValue("");
        b.Entity<OutboxEmail>().Property(x => x.Data).HasDefaultValue("");
        b.Entity<OutboxEmail>().Property(x => x.UnsubscribeUrl).HasDefaultValue("");
        b.Entity<OutboxEmail>().Property(x => x.Priority).HasDefaultValue(0);
        b.Entity<OutboxEmail>().Property(x => x.Kind).HasMaxLength(20).HasDefaultValue("");
        b.Entity<OutboxEmail>().HasIndex(x => new { x.To, x.CreatedAt });
        b.Entity<OutboxEmail>().HasIndex(x => new { x.FromWorkspace, x.CreatedAt }).HasFilter("\"Kind\" <> ''");
        b.Entity<Member>().Property(x => x.EmailOff).HasDefaultValue(EmailTopic.None);
        b.Entity<AuditLog>().HasIndex(x => new { x.WorkspaceId, x.CreatedAt });

        b.Entity<Subscription>().HasIndex(x => x.ProviderId).IsUnique();
        b.Entity<Subscription>().HasIndex(x => x.WorkspaceId);
        b.Entity<Payment>().HasIndex(x => x.ProviderPaymentId).IsUnique();
        b.Entity<Payment>().HasIndex(x => new { x.WorkspaceId, x.PaidAt });
        b.Entity<ProviderPlan>().HasKey(x => x.Key);
        b.Entity<PlatformSetting>().HasKey(x => x.Key);
        b.Entity<AiUsage>().HasIndex(x => new { x.WorkspaceId, x.MemberId, x.Day }).IsUnique();
        b.Entity<AiUsage>().HasIndex(x => x.Day);

        // What lists, counts and reports look up in big workspaces (measured with 20,000 tasks and 60,000 time entries).
        b.Entity<TimeEntry>().HasIndex(x => x.TaskId).IncludeProperties(x => x.Minutes);
        b.Entity<TimeEntry>().HasIndex(x => x.ProjectId).IncludeProperties(x => x.Minutes);
        b.Entity<TimeEntry>().HasIndex(x => new { x.WorkspaceId, x.Date });
        b.Entity<TaskItem>().HasIndex(x => new { x.WorkspaceId, x.Status, x.DueDate });
        b.Entity<TaskItem>().HasIndex(x => new { x.WorkspaceId, x.SortOrder });
        b.Entity<TaskItem>().HasIndex(x => new { x.WorkspaceId, x.CompletedAt });
        b.Entity<Comment>().HasIndex(x => x.TaskId);
        b.Entity<Message>().HasIndex(x => x.ParentMessageId);
        b.Entity<Message>().HasIndex(x => new { x.AuthorMemberId, x.ClientId }).IsUnique().HasFilter("\"ClientId\" is not null");
        b.Entity<ConversationMember>().HasIndex(x => x.MemberId);
        b.Entity<Conversation>().HasIndex(x => x.ProjectId);
        b.Entity<Timesheet>().HasIndex(x => new { x.WorkspaceId, x.WeekStart });
        b.Entity<TaskDependency>().HasIndex(x => x.DependsOnTaskId);

        b.AddPresence();
        b.AddTaskExtras();
        b.AddChat();
        b.AddAccount();
        b.AddSecurity();
        b.AddSafety();
        b.AddWorkStyle();

        // Default-deny multi-tenancy: a tenant row is only visible to queries made in its workspace.
        foreach (var type in b.Model.GetEntityTypes().Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType)))
        {
            var method = typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter),
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            method.MakeGenericMethod(type.ClrType).Invoke(this, [b]);
        }

        // Team-only projects: what the person asking may not see is left out of every query, whichever page asks.
        // Ignoring only "visible" (never both) is for bookkeeping such as unique keys; nothing read that way may be shown.
        b.Entity<Project>().HasQueryFilter(Visible, e => !HiddenProjects.Contains(e.Id));
        b.Entity<ProjectMember>().HasQueryFilter(Visible, e => !HiddenProjects.Contains(e.ProjectId));
        b.Entity<TaskItem>().HasQueryFilter(Visible, e => !HiddenProjects.Contains(e.ProjectId));
        b.Entity<TaskItem>().HasQueryFilter(Deleted, e => e.DeletedAt == null);
        b.Entity<TaskRepeat>().HasQueryFilter(Visible, e => !HiddenProjects.Contains(e.ProjectId));
        b.Entity<Conversation>().HasQueryFilter(Visible, e => !HiddenChats.Contains(e.Id));
        b.Entity<ConversationMember>().HasQueryFilter(Visible, e => !HiddenChats.Contains(e.ConversationId));
        b.Entity<Message>().HasQueryFilter(Visible, e => !HiddenChats.Contains(e.ConversationId));
        b.Entity<Attachment>().HasQueryFilter(Visible, e => (e.ConversationId == null || !HiddenChats.Contains(e.ConversationId.Value))
            && (e.TaskId == null || !Tasks.Any(t => t.Id == e.TaskId && HiddenProjects.Contains(t.ProjectId))));
        b.Entity<MessageMention>().HasQueryFilter(Visible, e => !HiddenChats.Contains(e.ConversationId));
        b.Entity<ThreadSeen>().HasQueryFilter(Visible, e => !HiddenChats.Contains(e.ConversationId));
    }

    private const string Visible = "visible", Deleted = "deleted";
    /// <summary>For <c>IgnoreQueryFilters(AppDbContext.AlsoHidden)</c>: this workspace's rows, team-only ones included.</summary>
    public static readonly string[] AlsoHidden = [Visible];

    /// <summary>For the list of deleted tasks and bringing them back. What the person may not see stays hidden.</summary>
    public static readonly string[] AlsoDeleted = [Deleted];

    private void ApplyTenantFilter<T>(ModelBuilder b) where T : class, ITenantOwned =>
        b.Entity<T>().HasQueryFilter("workspace", e => e.WorkspaceId == CurrentWorkspaceId);

    // Every way of saving ends in one of these two.
    public override int SaveChanges(bool acceptAllChangesOnSuccess) { BeforeSaving(); NumberTasksAsync(default).GetAwaiter().GetResult(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        BeforeSaving();
        await NumberTasksAsync(cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Two people can add a task to one project at the same moment, and both were counting from the same number. The database hands the numbers
    /// out here, in one step, and new tasks move up when someone else was first. If saving fails after this, those numbers are skipped.
    /// </summary>
    private async Task NumberTasksAsync(CancellationToken ct)
    {
        foreach (var project in ChangeTracker.Entries<Project>().Where(e => e.State == EntityState.Modified && e.Property(p => p.NextTaskNumber).IsModified).OrderBy(e => e.Entity.Id).ToList())
        {
            var next = project.Property(p => p.NextTaskNumber);
            int from = next.OriginalValue, count = next.CurrentValue - from;
            if (count <= 0) continue;
            var after = (await Database.SqlQuery<int>($"""UPDATE "Projects" SET "NextTaskNumber" = "NextTaskNumber" + {count} WHERE "Id" = {project.Entity.Id} AND "WorkspaceId" = {tenant.WorkspaceId} RETURNING "NextTaskNumber" AS "Value" """).ToListAsync(ct)).Single();
            var ahead = after - count - from;
            if (ahead != 0)
                foreach (var t in ChangeTracker.Entries<TaskItem>().Where(t => t.Entity.ProjectId == project.Entity.Id && t.Entity.Number >= from
                    && (t.State == EntityState.Added || t.State == EntityState.Modified && t.Property(x => x.ProjectId).IsModified)))
                    t.Property(x => x.Number).CurrentValue += ahead;
            next.CurrentValue = next.OriginalValue = after;
            next.IsModified = false;
        }
    }

    private void BeforeSaving()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State == EntityState.Added && entry.Entity.WorkspaceId == Guid.Empty)
                entry.Entity.WorkspaceId = tenant.WorkspaceId;

            // A request can never write rows of another workspace.
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                && (entry.Entity.WorkspaceId != tenant.WorkspaceId || entry.State != EntityState.Added && (Guid)entry.Property(nameof(ITenantOwned.WorkspaceId)).OriginalValue! != tenant.WorkspaceId))
                throw new InvalidOperationException("Cross-workspace write blocked.");
        }
        foreach (var entry in ChangeTracker.Entries<TaskItem>().Where(e => e.State == EntityState.Modified).ToList())
        {
            entry.Entity.UpdatedAt = DateTimeOffset.UtcNow;
            // Whoever only knows groups (the timer, "Mark done", an import) moves it to the base status of that group. Phases stay in their project.
            if (entry.Property(t => t.Status).OriginalValue != entry.Entity.Status && entry.Entity.StatusId is not null && entry.Property(t => t.StatusId).OriginalValue == entry.Entity.StatusId) entry.Entity.StatusId = null;
            if (entry.Property(t => t.ProjectId).OriginalValue != entry.Entity.ProjectId && entry.Property(t => t.PhaseId).OriginalValue == entry.Entity.PhaseId) entry.Entity.PhaseId = null;
            if (entry.Entity.Status == TaskStatus.Done && entry.Entity.CompletedAt is null)
                entry.Entity.CompletedAt = DateTimeOffset.UtcNow;
            if (entry.Entity.Status != TaskStatus.Done) entry.Entity.CompletedAt = null;
            TaskEvents.AddRange(Services.TaskHistory.Of(entry, tenant.Actor));
        }
    }
}
