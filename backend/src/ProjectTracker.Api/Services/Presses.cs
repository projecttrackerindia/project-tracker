using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services.Files;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

public enum PressKind : byte { ApproveTimesheet = 1, ApproveLeave = 2, Done = 3, Reply = 4, Hours = 5 }

/// <summary>A button under a notification. D is what it does, O the thing it is about; K lets one device press it, and only while it stays signed in.</summary>
public sealed record PressButton([property: JsonPropertyName("a")] string A, [property: JsonPropertyName("t")] string T, [property: JsonPropertyName("d")] int D, [property: JsonPropertyName("o")] Guid O,
    [property: JsonPropertyName("k"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? K = null);

/// <summary>
/// What the buttons under notifications are allowed to do. A key is signed, names one device, one act and one thing, and ends after a day. It
/// carries no rights: when it is pressed, the device's sign-in and the person's role are looked up again, and the same checks run as in the app.
/// </summary>
public sealed class PressKeys(AuthOptions auth, TimeProvider clock)
{
    private const int Body = 1 + 16 + 16 + 4, Mac = 16;
    private static readonly TimeSpan Life = TimeSpan.FromHours(24);
    private readonly byte[] _key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(auth.CodePepper), "notification-buttons"u8);

    public string Make(PressKind kind, Guid device, Guid target)
    {
        var b = new byte[Body];
        b[0] = (byte)kind; device.TryWriteBytes(b.AsSpan(1)); target.TryWriteBytes(b.AsSpan(17));
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(33), (uint)(clock.GetUtcNow() + Life).ToUnixTimeSeconds());
        return Base64Url.EncodeToString([.. b, .. HMACSHA256.HashData(_key, b).AsSpan(0, Mac)]);
    }

    public (PressKind Kind, Guid Device, Guid Target)? Read(string? key)
    {
        if (key is not { Length: 71 } || !Base64Url.IsValid(key)) return null;
        var raw = Base64Url.DecodeFromChars(key);
        if (raw.Length != Body + Mac || !CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(_key, raw.AsSpan(0, Body)).AsSpan(0, Mac), raw.AsSpan(Body))) return null;
        if (BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(33)) < clock.GetUtcNow().ToUnixTimeSeconds() || !Enum.IsDefined((PressKind)raw[0])) return null;
        return ((PressKind)raw[0], new Guid(raw.AsSpan(1, 16)), new Guid(raw.AsSpan(17, 16)));
    }

    /// <summary>The button that fits this notification, if one does.</summary>
    public static PressButton? For(Alert a) => a.Kind switch
    {
        "approve-timesheet" when a.Target is { } t => new("approve", "Approve", (int)PressKind.ApproveTimesheet, t),
        "approve-leave" when a.Target is { } t => new("approve", "Approve", (int)PressKind.ApproveLeave, t),
        "assigned" when a.Task is { } t => new("done", "Mark done", (int)PressKind.Done, t),
        "hours" when a.Target is { } t => new("hours", "Yes, save", (int)PressKind.Hours, t),
        "message" or "mention" when a.Chat is { } c && AlertRules.Group(a.Kind, a.Title) != "calls" => new("reply", "Reply", (int)PressKind.Reply, c),
        _ => null,
    };

    public PressButton[] On(PushDevice d, PressButton? b) => b is null || d.SessionId is null ? [] : [b with { K = Make((PressKind)b.D, d.Id, b.O) }];
}

/// <summary>Carries a press out as the person themself.</summary>
public sealed class Presses(AppDbContext db, TenantContext tenant, CurrentMember me, PressKeys keys, PlatformAdmins platform, ApprovalRouter router, Notifier notify, Audit audit,
    IFieldCipher cipher, FileVault vault, IConfiguration config, IHubContext<ChatHub> hub, HoursToday hours, TimeProvider clock)
{
    private static IResult No(int status, string why, string code) => Results.Problem(why, statusCode: status, title: code);
    private static IResult Said(string text) => Results.Ok(new { says = text });
    private static IResult Over => No(401, "Open Project Tracker to do this.", "OPEN_APP");

    /// <summary>With a key, from a phone or a browser where the app is closed.</summary>
    public async Task<IResult> ByKeyAsync(string? key, string? text, CancellationToken ct)
    {
        if (keys.Read(key) is not { } k || !await EnterAsync(k.Device, ct)) return Over;
        // The same press sent again after a lost answer is the same message.
        return await DoAsync(k.Kind, k.Target, text, new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key + "\n" + text)).AsSpan(0, 16)), ct);
    }

    /// <summary>Everything a normal request is checked for, from the device's own sign-in: signed out, removed, paused or missing a second step means no.</summary>
    private async Task<bool> EnterAsync(Guid device, CancellationToken ct)
    {
        var row = await (from d in db.Set<PushDevice>().IgnoreQueryFilters().AsNoTracking() where d.Id == device
                         join m in db.Members.IgnoreQueryFilters().AsNoTracking() on d.MemberId equals m.Id
                         join w in db.Workspaces.AsNoTracking() on m.WorkspaceId equals w.Id
                         join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                         join s in db.SignInSessions.AsNoTracking() on d.SessionId equals s.Id
                         select new { Member = m, Workspace = w, u.Email, Session = s }).FirstOrDefaultAsync(ct);
        if (row is null || row.Member.Status != MemberStatus.Active || row.Workspace.SuspendedAt is not null || platform.Has(row.Email)) return false;
        if (row.Session.UserId != row.Member.UserId || row.Session.WorkspaceId != row.Workspace.Id || !Sessions.Stands(row.Session, row.Member.Role, row.Workspace)) return false;
        if (row.Session.SecondStepAt is null && Sessions.SecondStepBy(row.Workspace, row.Member.Role) is { } by && by <= DateTimeOffset.UtcNow) return false;
        tenant.Set(row.Workspace.Id); tenant.Act(row.Member.Id);
        (me.Member, me.UserId, me.Session, me.Workspace) = (row.Member, row.Member.UserId, row.Session, row.Workspace);
        await Viewer.LoadAsync(db, tenant, row.Member, row.Workspace, clock, ct);
        return true;
    }

    public async Task<IResult> DoAsync(PressKind kind, Guid target, string? text, Guid once, CancellationToken ct)
    {
        IResult res; string says;
        switch (kind)
        {
            case PressKind.ApproveTimesheet: res = await TimeEndpoints.DecideAsync(target, new(null), true, me, db, router, notify, audit, ct); says = "Timesheet approved"; break;
            case PressKind.ApproveLeave: res = await LeaveEndpoints.DecideLeaveAsync(target, new(null), true, me, db, router, notify, audit, ct); says = "Time off approved"; break;
            case PressKind.Hours: res = await hours.SaveAsync(me.Workspace!, me.Member!, WorkCalendar.Today(me.Workspace!, clock), null, target, ct); says = "Hours saved"; break;
            case PressKind.Reply:
                if (string.IsNullOrWhiteSpace(text)) return Refs.Invalid("text", "Write a message.");
                res = await PeopleEndpoints.SendAsync(target, new SendMessageRequest(text, null, null, ClientId: once), me, db, cipher, notify, vault, config, hub, ct); says = "Sent";
                if (Good(res)) await db.ConversationMembers.Where(c => c.ConversationId == target && c.MemberId == me.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastReadAt, DateTimeOffset.UtcNow), ct); // answered means read
                break;
            case PressKind.Done:
                var t = await db.Tasks.Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == target, ct);
                if (t is null) return No(404, "That task isn't there any more.", "GONE");
                if (t.Status == TaskStatus.Done) { res = Results.Ok(); says = "Already done"; break; }
                var creator = t.CreatedByMemberId;
                if (await WorkEndpoints.ChangeAsync(t, new TaskRequest(null, null, null, nameof(TaskStatus.Done), null, null, null, null, null, null), me, db, ct) is { } no) return no.Result;
                await WorkEndpoints.TellDoneAsync(creator, [t], me, db, notify, ct);
                await db.SaveChangesAsync(ct);
                res = Results.Ok(); says = "Marked done"; break;
            default: return Over;
        }
        if (!Good(res)) return res;
        await db.Notifications.Where(n => n.RecipientMemberId == me.Id && n.ReadAt == null
            && (kind == PressKind.Reply ? n.ConversationId == target : kind == PressKind.Done ? n.TaskId == target && n.Kind == "assigned" : n.TargetId == target))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
        return Said(says);
    }

    private static bool Good(IResult r) => r is IStatusCodeHttpResult { StatusCode: null or < 400 };
}
