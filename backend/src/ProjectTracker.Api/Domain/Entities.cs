namespace ProjectTracker.Api.Domain;

/// <summary>Rows that belong to one workspace (tenant). The DbContext filters them by the signed-in workspace.</summary>
public interface ITenantOwned
{
    Guid WorkspaceId { get; set; }
}

/// <summary>Stored as numbers and compared by rank (role >= Lead), so Guest sits below Member.</summary>
public enum MemberRole { Guest = -1, Member = 0, Lead = 1, Admin = 2, Owner = 3 }
public enum MemberStatus { Invited = 0, Active = 1, Removed = 2 }
public enum HoursVisibility { AdminsOnly = 0, ManagersSeeTeam = 1, Everyone = 2 }
/// <summary>What a status means to the app. People see their own names for them (WorkStatus). Waiting: held up by someone else, never late. Cancelled: closed, and not counted as done.</summary>
public enum TaskStatus { ToDo = 0, InProgress = 1, InReview = 2, Done = 3, Waiting = 4, Cancelled = 5 }
public enum TaskPriority { Low = 0, Normal = 1, High = 2, Urgent = 3 }
public enum TimeSource { Timer = 0, Manual = 1 }
public enum TimesheetStatus { Draft = 0, Submitted = 1, Approved = 2, Returned = 3 }
public enum LeaveType { Leave = 0, Sick = 1, HalfDay = 2, WorkFromHome = 3 }
public enum LeaveStatus { Pending = 0, Approved = 1, Declined = 2, Cancelled = 3 }
public enum ConversationKind { Project = 0, Direct = 1 }
/// <summary>Everyone in the workspace, or only its team: members, lead, managers above any of them, owners and admins.</summary>
public enum ProjectVisibility { Everyone = 0, Team = 1 }
public enum ReportAudience { Everyone = 0, LeadsOnly = 1 }
/// <summary>Where a file is on its way from the sender to everyone else. Zero is Ready, so files from before the checks stay readable.</summary>
public enum FileState { Ready = 0, Uploading = 1, Checking = 2, Careful = 3, Blocked = 4 }

/// <summary>Kinds of email a person can turn off. Codes, invitations, billing and privacy emails are always sent.</summary>
[Flags] public enum EmailTopic { None = 0, Tasks = 1, Comments = 2, Projects = 4, Digest = 8, Weekly = 16, Time = 32 }

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Email { get; set; }
    public required string Name { get; set; }
    /// <summary>The mailbox behind the address: "+something" and Gmail's dots left out. Only for limits, never to sign in.</summary>
    public string Inbox { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Workspace
{
    /// <summary>Own names for Urgent, High, Normal and Low, one a line. Empty: those words.</summary>
    public string PriorityNames { get; set; } = "";
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public string TimeZone { get; set; } = "Asia/Kolkata";
    public HoursVisibility HoursVisibility { get; set; } = HoursVisibility.ManagersSeeTeam;
    public decimal DailyHours { get; set; } = 8;
    public decimal OvertimeThresholdHours { get; set; } = 45;
    /// <summary>Bit flags, Monday = 1 ... Sunday = 64. Default Monday to Friday.</summary>
    public int WorkDays { get; set; } = 0b0011111;
    public DayOfWeek TimesheetDueDay { get; set; } = DayOfWeek.Friday;
    public TimeOnly TimesheetDueTime { get; set; } = new(16, 0);
    public bool WeeklyReportEnabled { get; set; } = true;
    public DayOfWeek WeeklyReportDay { get; set; } = DayOfWeek.Friday;
    public TimeOnly WeeklyReportTime { get; set; } = new(18, 0);
    public ReportAudience WeeklyReportAudience { get; set; } = ReportAudience.Everyone;
    public DateOnly? LastWeeklyReportWeek { get; set; }
    public DateOnly? LastDigestDate { get; set; }
    /// <summary>The day the evening question about hours went out (HoursToday).</summary>
    public DateOnly? LastHoursAskDate { get; set; }
    public bool FestivalThemesEnabled { get; set; } = true;
    public bool AllowThemeOptOut { get; set; } = true;
    /// <summary>Comma-separated festival keys the workspace switched off.</summary>
    public string DisabledFestivals { get; set; } = "";
    /// <summary>Set by a platform admin: everyone is locked out until it is cleared. Nothing is deleted.</summary>
    public DateTimeOffset? SuspendedAt { get; set; }
    public string SuspendedReason { get; set; } = "";
    /// <summary>A plan given without payment (trial, partner, purchase order), until GrantedUntil or for good when that is empty.</summary>
    public string? GrantedPlan { get; set; }
    public int? GrantedSeats { get; set; }
    public DateTimeOffset? GrantedUntil { get; set; }
    /// <summary>Company name and GSTIN for invoices.</summary>
    public string BillingName { get; set; } = "";
    public string BillingGstin { get; set; } = "";
    /// <summary>When an owner or admin agreed to the assistant. Empty means off: nothing is sent to Anthropic.</summary>
    public DateTimeOffset? AiEnabledAt { get; set; }
    public ProgramFiles ProgramFiles { get; set; } = ProgramFiles.NotAllowed;
    /// <summary>Only what differs from the defaults in Services/Permissions.cs, as JSON. Empty means all defaults.</summary>
    public string RolePermissions { get; set; } = "";
    /// <summary>What a new project starts with.</summary>
    public ProjectVisibility DefaultProjectVisibility { get; set; }
    /// <summary>Settings, Security: only addresses at these domains can be invited, comma-separated. Empty: any.</summary>
    public string InviteDomains { get; set; } = "";
    public SecondStepFrom SecondStepFrom { get; set; }
    /// <summary>When the rule was turned on or made to cover more people. They have 7 days from then.</summary>
    public DateTimeOffset? SecondStepSince { get; set; }
    public SessionLength SessionLength { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Team : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public string Color { get; set; } = "#CDBEFF";
    public Guid? HeadMemberId { get; set; }
}

public class Office : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public required string City { get; set; }
    /// <summary>Indian state or union territory code, e.g. KA, KL, MH. Picks the regional holiday list.</summary>
    public required string StateCode { get; set; }
}

public class Member : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public MemberRole Role { get; set; } = MemberRole.Member;
    public MemberStatus Status { get; set; } = MemberStatus.Invited;
    public string Title { get; set; } = "";
    public Guid? ReportsToMemberId { get; set; }
    public Guid? BackupApproverMemberId { get; set; }
    public Guid? TeamId { get; set; }
    public Guid? OfficeId { get; set; }
    public decimal WeeklyHours { get; set; } = 40;
    public string AvatarColor { get; set; } = "#CDBEFF";
    public bool ThemeOptOut { get; set; }
    /// <summary>E.164 phone number, used only for WhatsApp reminders the person opted into.</summary>
    public string? Phone { get; set; }
    public bool WhatsAppOptIn { get; set; }
    /// <summary>Kinds of email this person switched off. Zero: everything is on.</summary>
    public EmailTopic EmailOff { get; set; }
    public DateTimeOffset? InvitedAt { get; set; }
    public Guid? InvitedByMemberId { get; set; }
    public DateTimeOffset? InviteRemindedAt { get; set; }
    /// <summary>Doesn't tell others when they have read a message, and isn't told by others either.</summary>
    /// <summary>Invited here and not joined since: the name on the account comes from elsewhere, so only the address is shown. No effect once active.</summary>
    public bool NameHidden { get; set; }
    public const string NotJoined = "Invited person";
    /// <summary>Needs User.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped, System.Text.Json.Serialization.JsonIgnore] public string ShownName => User is null ? "" : NameHidden && Status != MemberStatus.Active ? User.Email : User.Name;
    public bool ReceiptsOff { get; set; }
    /// <summary>For the signed-in person only: managers who are away today and named them as backup approver.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped, System.Text.Json.Serialization.JsonIgnore] public List<Guid> StandsInFor { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Holiday : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>Null means every office.</summary>
    public Guid? OfficeId { get; set; }
    public required string Name { get; set; }
    public DateOnly Date { get; set; }
    public bool IsDayOff { get; set; } = true;
    /// <summary>Optional festival theme key shown on this date (see FestivalCatalog).</summary>
    public string? FestivalKey { get; set; }
}

public class Project : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public string Key { get; set; } = "PRJ";
    public string Goal { get; set; } = "";
    public string Color { get; set; } = "#CDBEFF";
    public Guid? LeadMemberId { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public decimal? HoursBudget { get; set; }
    public ProjectVisibility Visibility { get; set; }
    /// <summary>Keys of statuses this project has no column for.</summary>
    public string[] HiddenStatuses { get; set; } = [];
    public int NextTaskNumber { get; set; } = 1;
    public DateTimeOffset? ArchivedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ProjectMember> Members { get; set; } = [];
}

public class ProjectMember : ITenantOwned
{
    public Guid ProjectId { get; set; }
    public Guid MemberId { get; set; }
    public Guid WorkspaceId { get; set; }
}

public class TaskItem : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }
    public int Number { get; set; }
    public required string Title { get; set; }
    public string Description { get; set; } = "";
    public TaskStatus Status { get; set; } = TaskStatus.ToDo;
    /// <summary>One of the workspace's own statuses in that group. Null: the group's base status. Setting only Status clears it (AppDbContext).</summary>
    public Guid? StatusId { get; set; }
    public Guid? PhaseId { get; set; }
    public TaskPriority Priority { get; set; } = TaskPriority.Normal;
    public Guid? AssigneeMemberId { get; set; }
    public Guid CreatedByMemberId { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? DueDate { get; set; }
    public decimal? EstimateHours { get; set; }
    public double SortOrder { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ChecklistItem> Checklist { get; set; } = [];
    /// <summary>The bigger task this is a part of: one level deep, in the same project.</summary>
    public Guid? ParentTaskId { get; set; }
    /// <summary>Set for tasks of a repeating series, for as long as it repeats.</summary>
    public Guid? RepeatId { get; set; }
    /// <summary>Deleted tasks leave every query and are kept for 30 days, so they can be brought back.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByMemberId { get; set; }
}

public class TaskDependency : ITenantOwned
{
    public Guid TaskId { get; set; }
    public Guid DependsOnTaskId { get; set; }
    public Guid WorkspaceId { get; set; }
}

public class ChecklistItem : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid TaskId { get; set; }
    public required string Text { get; set; }
    public bool Done { get; set; }
    public int SortOrder { get; set; }
}

public class Comment : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid TaskId { get; set; }
    public Guid AuthorMemberId { get; set; }
    /// <summary>Encrypted with the workspace data key (AES-256-GCM).</summary>
    public required byte[] BodyCipher { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EditedAt { get; set; }
}

public class TimeEntry : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid MemberId { get; set; }
    public Guid? TaskId { get; set; }
    public Guid? ProjectId { get; set; }
    /// <summary>Working day in the workspace time zone.</summary>
    public DateOnly Date { get; set; }
    public int Minutes { get; set; }
    public string Note { get; set; } = "";
    public TimeSource Source { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class RunningTimer : ITenantOwned
{
    public Guid MemberId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid TaskId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
}

public class Timesheet : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid MemberId { get; set; }
    /// <summary>Monday of the week.</summary>
    public DateOnly WeekStart { get; set; }
    public TimesheetStatus Status { get; set; } = TimesheetStatus.Draft;
    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid? ReviewerMemberId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string ReviewNote { get; set; } = "";
}

public class LeaveRequest : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid MemberId { get; set; }
    public LeaveType Type { get; set; }
    /// <summary>Which allowance it counts against. Half a sick day has Type HalfDay and Kind Sick. Empty on older requests: see LeaveBook.KindOf.</summary>
    public LeaveKind? Kind { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    /// <summary>Encrypted: a reason can contain personal or health information.</summary>
    public byte[]? ReasonCipher { get; set; }
    public LeaveStatus Status { get; set; } = LeaveStatus.Pending;
    public Guid? ApproverMemberId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string DecisionNote { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Conversation : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public ConversationKind Kind { get; set; }
    public Guid? ProjectId { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Who made a group. Empty for project and direct chats, and for groups from the earlier product.</summary>
    public Guid? CreatedByMemberId { get; set; }
    /// <summary>Direct chats: the other person, once they have left the workspace and with it the chat.</summary>
    public Guid? LeftMemberId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ConversationMember> Members { get; set; } = [];
    /// <summary>A chat people made themselves. A project's chat follows the project's team instead.</summary>
    public bool IsGroup => Kind == ConversationKind.Project && ProjectId is null;
}

public class ConversationMember : ITenantOwned
{
    public Guid ConversationId { get; set; }
    public Guid MemberId { get; set; }
    public Guid WorkspaceId { get; set; }
    /// <summary>What comes after this is unread. Private to the person, who can set it back ("Mark as unread").</summary>
    public DateTimeOffset LastReadAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Everything up to here has reached one of their devices. Only moves forward.</summary>
    public DateTimeOffset? LastDeliveredAt { get; set; }
    /// <summary>Everything up to here was on their screen: what others see as "Seen". Only moves forward, and not while they keep it to themselves.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }
    /// <summary>Groups only: may take people out and make others admins.</summary>
    public bool IsAdmin { get; set; }
    /// <summary>What reaches this person from this chat.</summary>
    public ChatAlerts Alerts { get; set; }
    /// <summary>Nothing until then, whatever Alerts says.</summary>
    public DateTimeOffset? MutedUntil { get; set; }
}

public class Message : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid AuthorMemberId { get; set; }
    /// <summary>Set for replies inside a thread.</summary>
    public Guid? ParentMessageId { get; set; }
    public required byte[] BodyCipher { get; set; }
    public Guid? SharedTaskId { get; set; }
    /// <summary>Name of a drawing the app ships with, e.g. "done-2". Never a link or an upload.</summary>
    public string? Sticker { get; set; }
    /// <summary>Encrypted Google Meet link when this message is a call.</summary>
    public byte[]? CallUrlCipher { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Made up by the sender's page, so sending the same message again after a lost answer can't double it.</summary>
    public Guid? ClientId { get; set; }
    /// <summary>The message this one answers, in the same chat. Its text is read from there each time, never copied.</summary>
    public Guid? QuotedMessageId { get; set; }
    /// <summary>A copy of a message from somewhere. From where, and from whom, isn't kept.</summary>
    public bool Forwarded { get; set; }
    public bool MentionsAll { get; set; }
    public DateTimeOffset? PinnedAt { get; set; }
    public Guid? PinnedByMemberId { get; set; }
    public DateTimeOffset? EditedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public class MessageReaction : ITenantOwned
{
    public Guid MessageId { get; set; }
    public Guid MemberId { get; set; }
    public required string Emoji { get; set; }
    public Guid WorkspaceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A file in a chat or on a task. The bytes live in blob storage, encrypted with the workspace key; this row holds the details.</summary>
public class Attachment : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>Exactly one of these two is set.</summary>
    public Guid? ConversationId { get; set; }
    public Guid? TaskId { get; set; }
    public Guid UploaderMemberId { get; set; }
    /// <summary>For a chat: empty until the message is sent. Files never sent are removed after a day.</summary>
    public Guid? MessageId { get; set; }
    public required byte[] NameCipher { get; set; }
    public string ContentType { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    /// <summary>Locked in the sender's browser with a password we never receive.</summary>
    public bool Protected { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public FileState State { get; set; }
    /// <summary>Size of each stored part (see FileVault). Zero: one sealed blob, from before files were sent in parts.</summary>
    public int PartBytes { get; set; }
    /// <summary>The workspace key this file's own key is made from.</summary>
    public Guid? KeyId { get; set; }
    public bool HasThumb { get; set; }
    /// <summary>What the check said. The message is for people; the code is for logs.</summary>
    public string CheckCode { get; set; } = "";
    public string CheckMessage { get; set; } = "";
    public string RealType { get; set; } = "";
    public string CheckedBy { get; set; } = "";
    public DateTimeOffset? CheckedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>One stored part of a file.</summary>
public class FilePart : ITenantOwned
{
    public Guid AttachmentId { get; set; }
    public int Number { get; set; }
    public Guid WorkspaceId { get; set; }
    /// <summary>Name of its blob. New each time the part is sent.</summary>
    public Guid Blob { get; set; }
    /// <summary>Of the readable bytes. Kept only while the file is being sent, to continue where it stopped.</summary>
    public byte[]? Sha256 { get; set; }
}

/// <summary>A person's permission to create Google Meet links. The token can do nothing else.</summary>
public class MeetConnection : ITenantOwned
{
    public Guid MemberId { get; set; }
    public Guid WorkspaceId { get; set; }
    public required byte[] RefreshTokenCipher { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Notification : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid RecipientMemberId { get; set; }
    public required string Kind { get; set; }
    public required string Title { get; set; }
    public string Body { get; set; } = "";
    public string Link { get; set; } = "";
    // What it is about: decides whether it may still be shown (Viewer.NoticesAsync). Follows a task that moves to another project.
    [System.Text.Json.Serialization.JsonIgnore] public Guid? ProjectId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public Guid? TaskId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public Guid? ConversationId { get; set; }
    /// <summary>Whose hours or time off, for the kinds that ask for a decision.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Guid? AboutMemberId { get; set; }
    /// <summary>What its button acts on: a timesheet, a leave request, or one suggestion for today's hours.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Guid? TargetId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReadAt { get; set; }
    /// <summary>Taken off the list by the person. Kept for a day so it can be brought back, then deleted.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public DateTimeOffset? ClearedAt { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public Guid? WorkspaceId { get; set; }
    public Guid? ActorUserId { get; set; }
    public required string Action { get; set; }
    public string TargetType { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string Details { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class LoginCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Email { get; set; }
    public required byte[] CodeHash { get; set; }
    /// <summary>The browser that asked, by the hash of its cookie: the code works only there. Empty for codes that confirm something inside the app.</summary>
    public byte[]? Browser { get; set; }
    /// <summary>A longer code with letters, sent while someone is guessing at this address.</summary>
    public bool Letters { get; set; }
    /// <summary>Asked for in a browser this person has signed in on before. Such browsers are counted apart, so strangers can't use up their tries.</summary>
    public bool Known { get; set; }
    public required byte[] Salt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid WorkspaceId { get; set; }
    public required byte[] TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedById { get; set; }
    /// <summary>The sign-in it belongs to (SignInSession).</summary>
    public Guid SessionId { get; set; }
    /// <summary>These two moved to SignInSession. They stay for one release, so the one before this can still run on the same database.</summary>
    public string Device { get; set; } = "";
    public DateTimeOffset? SignedInAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A workspace data-encryption key, stored only wrapped by the key-encryption key (Cloud KMS in production).</summary>
public class DataKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public required byte[] WrappedKey { get; set; }
    public required string KekName { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class OutboxEmail
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string To { get; set; }
    public required string Subject { get; set; }
    public required string HtmlBody { get; set; }
    /// <summary>Waiting emails with the same key are sent as one. Empty: sent as it is.</summary>
    public string GroupKey { get; set; } = "";
    public string Data { get; set; } = "";
    public string UnsubscribeUrl { get; set; } = "";
    /// <summary>1 for sign-in and confirmation codes, which have a lane of their own. 0 for everything else.</summary>
    public int Priority { get; set; }
    /// <summary>Of no use after this time: dropped, not sent. For codes.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    /// <summary>What it is, where that is counted: "invite" for the daily limits. Empty for the rest.</summary>
    public string Kind { get; set; } = "";
    /// <summary>The workspace it comes from, so that workspaces take turns. Named this way because the row outlives the workspace.</summary>
    public Guid? FromWorkspace { get; set; }
    /// <summary>Not before this time. Empty: at once.</summary>
    public DateTimeOffset? SendAfter { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string LastError { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class ConsentRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public required string Document { get; set; }
    public int Version { get; set; }
    public DateTimeOffset AcceptedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class DataRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public required string Kind { get; set; }
    public string Status { get; set; } = "Received";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>One Razorpay subscription. Not tenant-filtered: Razorpay's notices arrive without a signed-in workspace, so every query names the workspace.</summary>
public class Subscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public required string ProviderId { get; set; }
    public required string Plan { get; set; }
    public required string Period { get; set; }
    public int Seats { get; set; }
    /// <summary>For one whole cycle, tax included.</summary>
    public long AmountPaise { get; set; }
    /// <summary>Razorpay's own word: created, authenticated, active, pending, halted, cancelled, completed, expired.</summary>
    public string Status { get; set; } = "created";
    /// <summary>Set when it replaces a running subscription: its first full charge waits until that one ends.</summary>
    public DateTimeOffset? StartsAt { get; set; }
    /// <summary>The part charged at once for moving up in the middle of a cycle. Zero means the change waits for StartsAt.</summary>
    public long UpfrontPaise { get; set; }
    public DateTimeOffset? PaidThrough { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public string PayUrl { get; set; } = "";
    public DateTimeOffset? SyncedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid SubscriptionId { get; set; }
    public required string ProviderPaymentId { get; set; }
    public long AmountPaise { get; set; }
    public DateTimeOffset PaidAt { get; set; }
}

/// <summary>A price already set up at Razorpay, so it is created there only once.</summary>
public class ProviderPlan
{
    public required string Key { get; set; }
    public required string ProviderId { get; set; }
}

/// <summary>A switch for the whole product, changed in the owner admin panel.</summary>
public class PlatformSetting
{
    public required string Key { get; set; }
    public string Value { get; set; } = "";
}

/// <summary>How much one person used the assistant on one day (India time). Numbers only: questions and answers are never stored.</summary>
public class AiUsage : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid MemberId { get; set; }
    public DateOnly Day { get; set; }
    public int Requests { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long CacheWriteTokens { get; set; }
    /// <summary>Estimated from list prices, in millionths of a US dollar.</summary>
    public long CostMicroUsd { get; set; }
}
