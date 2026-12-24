using ProjectTracker.Api.Services.Files;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record GroupRequest(string? Title, Guid[]? MemberIds);
public record RenameRequest(string? Title);
public record AddPeopleRequest(Guid[]? MemberIds);
public record GroupAdminRequest(bool On);
/// <param name="Alerts">All, Mentions or Off. Left out: stays.</param>
/// <param name="Mute">1h, 8h, tomorrow, week, or none to end it. Left out: stays.</param>
public record ChatAlertsRequest(string? Alerts, string? Mute);
public record MessageTaskRequest(Guid TaskId);
/// <summary>A POST, so what people look for never ends up in an address or a log.</summary>
public record ChatSearchRequest(string? Q, Guid? Chat = null, Guid? From = null, bool Files = false, string? Next = null);

/// <summary>Group chats, what each chat may alert, pins, and search inside messages.</summary>
public static class ChatEndpoints
{
    public const int MaxPeople = 200, MaxPins = 20;

    private static IResult NotAGroup() => Results.Problem("This chat follows its project. Change the project's team instead.", statusCode: 409, title: "NOT_A_GROUP");

    /// <summary>The chat, if the person asking is in it and may see it.</summary>
    private static Task<Conversation?> MineAsync(AppDbContext db, Guid id, CurrentMember me, CancellationToken ct) =>
        db.Conversations.Include(c => c.Members).FirstOrDefaultAsync(c => c.Id == id && c.Members.Any(m => m.MemberId == me.Id), ct);

    /// <summary>Its own admins, workspace admins who are in it, and everybody in a group that has no admin (left).</summary>
    internal static bool RunsGroup(Conversation c, CurrentMember me) =>
        c.IsGroup && !me.IsGuest && (me.IsAdmin || c.Members.Any(m => m.MemberId == me.Id && m.IsAdmin) || c.Members.All(m => !m.IsAdmin));

    /// <summary>Everyone's list follows at once, on whatever page they are.</summary>
    private static Task TellAsync(IHubContext<ChatHub> hub, IEnumerable<Guid> people, Guid chat, CancellationToken ct) =>
        hub.Clients.Groups([.. people.Distinct().Select(p => CallEndpoints.GroupPrefix + p)]).SendAsync("chats", new { conversationId = chat }, ct);

    /// <summary>The people as they may be added by this person, or what is wrong. A guest only shares a group with people on their projects.</summary>
    private static async Task<(List<Guid> Add, IResult? No)> PickAsync(AppDbContext db, CurrentMember me, IEnumerable<Guid> wanted, IEnumerable<Guid> here, CancellationToken ct)
    {
        var had = here.ToHashSet();
        var asked = wanted.Where(x => !had.Contains(x)).Distinct().ToList();
        var add = await Refs.MembersAsync(db, asked, ct);
        if (await Viewer.KnownPeopleAsync(db, me, ct) is { } known) add.RemoveAll(x => !known.Contains(x));
        if (add.Count != asked.Count) return ([], Refs.Invalid("memberIds", "Someone you picked isn't in the team any more."));
        if (had.Count + add.Count > MaxPeople) return ([], Refs.Invalid("memberIds", $"A group can have up to {MaxPeople} people."));
        var all = had.Union(add).ToList();
        var people = await db.Members.AsNoTracking().Include(m => m.User).Where(m => all.Contains(m.Id) && m.Status != MemberStatus.Removed).ToListAsync(ct);
        foreach (var g in people.Where(p => p.Role == MemberRole.Guest))
        {
            var theirs = await db.Projects.IgnoreQueryFilters(AppDbContext.AlsoHidden).AsNoTracking().Where(p => p.LeadMemberId == g.Id || p.Members.Any(m => m.MemberId == g.Id))
                .Select(p => new { p.LeadMemberId, Team = p.Members.Select(m => m.MemberId).ToList() }).ToListAsync(ct);
            var works = theirs.SelectMany(p => p.Team).Concat(theirs.Select(p => p.LeadMemberId).OfType<Guid>()).Append(g.ReportsToMemberId ?? g.Id).ToHashSet();
            if (people.FirstOrDefault(p => p.Id != g.Id && !works.Contains(p.Id)) is { } stranger)
                return ([], Results.Problem($"{g.ShownName} is a guest and isn't on a project with {stranger.ShownName}. Guests only join groups with people they work with.", statusCode: 409, title: "GUEST"));
        }
        return (add, null);
    }

    /// <summary>
    /// Forwarded files are copies of their own, so deleting the first message leaves them. Locked ones stay locked: only the bytes are copied.
    /// Their space is taken first, in the same turn as uploads, so several at once can't go over it. Null when there isn't enough.
    /// </summary>
    internal static async Task<List<Attachment>?> CopyFilesAsync(Message from, Guid to, long quota, CurrentMember me, AppDbContext db, FileVault vault, IFieldCipher cipher, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var pairs = new List<(Attachment From, Attachment Copy)>();
        foreach (var a in await db.Attachments.AsNoTracking().Where(a => a.MessageId == from.Id && (a.State == FileState.Ready || a.State == FileState.Careful) && (a.ExpiresAt == null || a.ExpiresAt > now)).OrderBy(a => a.CreatedAt).ToListAsync(ct))
            // What the check found goes along, so a copy never looks safer than the first one.
            pairs.Add((a, new Attachment { WorkspaceId = a.WorkspaceId, ConversationId = to, UploaderMemberId = me.Id, NameCipher = a.NameCipher, ContentType = a.ContentType, Size = a.Size, Protected = a.Protected, ExpiresAt = a.ExpiresAt,
                State = FileState.Uploading, PartBytes = a.PartBytes, KeyId = a.PartBytes > 0 ? await cipher.ActiveKeyIdAsync(a.WorkspaceId, ct) : a.KeyId, HasThumb = a.HasThumb,
                CheckCode = a.CheckCode, CheckMessage = a.CheckMessage, RealType = a.RealType, CheckedBy = a.CheckedBy, CheckedAt = a.CheckedAt }));
        if (pairs.Count == 0) return [];
        await using (var turn = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({me.WorkspaceId.ToString()}, 7))", ct);
            if (await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).SumAsync(a => a.Size, ct) + pairs.Sum(p => p.Copy.Size) > quota) return null;
            db.Attachments.AddRange(pairs.Select(p => p.Copy));
            await db.SaveChangesAsync(ct);
            await turn.CommitAsync(ct);
        }
        var made = new List<Attachment>();
        try
        {
            foreach (var (a, copy) in pairs)
            {
                if (await vault.CopyAsync(a, await db.FileParts.AsNoTracking().Where(p => p.AttachmentId == a.Id).ToListAsync(ct), copy, ct) is not { } parts) { db.Attachments.Remove(copy); continue; }
                db.FileParts.AddRange(parts);
                copy.State = a.State;
                made.Add(copy);
            }
            return made;
        }
        catch { await DropCopiesAsync(pairs.Select(p => p.Copy), db, vault); throw; }
    }

    /// <summary>The message wasn't sent after all.</summary>
    internal static async Task DropCopiesAsync(IEnumerable<Attachment> copies, AppDbContext db, FileVault vault)
    {
        foreach (var c in copies.ToList())
        {
            await db.Attachments.Where(a => a.Id == c.Id && a.MessageId == null).ExecuteDeleteAsync(CancellationToken.None);
            await vault.DeleteAsync(c, CancellationToken.None);
        }
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        g.MapPost("/conversations/group", async (GroupRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Calls) is { } no) return no;
            var title = Validation.Clean(req.Title ?? "", 80);
            if (Validation.Required(title, "title", "Give the group a name.") is { } bad) return bad;
            var (people, wrong) = await PickAsync(db, me, req.MemberIds ?? [], [me.Id], ct);
            if (wrong is not null) return wrong;
            if (people.Count == 0) return Refs.Invalid("memberIds", "Pick at least one person.");
            var c = new Conversation { Kind = ConversationKind.Project, Title = title, CreatedByMemberId = me.Id,
                Members = [new ConversationMember { MemberId = me.Id, IsAdmin = true }, .. people.Select(p => new ConversationMember { MemberId = p })] };
            db.Conversations.Add(c);
            await TellAddedAsync(db, notify, me, c, people, ct);
            audit.Log(me.UserId, "group.created", "Conversation", c.Id); // never its name: not every admin is in it
            await db.SaveChangesAsync(ct);
            await TellAsync(hub, c.Members.Select(m => m.MemberId), c.Id, ct);
            return Results.Ok(new { id = c.Id });
        }).RequireRateLimiting("chat");

        g.MapPatch("/conversations/{id:guid}", async (Guid id, RenameRequest req, CurrentMember me, AppDbContext db, Audit audit, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            if (await MineAsync(db, id, me, ct) is not { } c) return Results.NotFound();
            if (!c.IsGroup) return NotAGroup();
            if (me.IsGuest) return Results.Problem("Guests can't change a group.", statusCode: 403, title: "NOT_ALLOWED");
            var title = Validation.Clean(req.Title ?? "", 80);
            if (Validation.Required(title, "title", "Give the group a name.") is { } bad) return bad;
            c.Title = title;
            audit.Log(me.UserId, "group.renamed", "Conversation", id);
            await db.SaveChangesAsync(ct);
            await TellAsync(hub, c.Members.Select(m => m.MemberId), id, ct);
            return Results.Ok(new { id, title });
        }).RequireRateLimiting("chat");

        // New people see what was written before; it doesn't count as unread for them.
        g.MapPost("/conversations/{id:guid}/members", async (Guid id, AddPeopleRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            if (await MineAsync(db, id, me, ct) is not { } c) return Results.NotFound();
            if (!c.IsGroup) return NotAGroup();
            if (me.IsGuest) return Results.Problem("Guests can't change a group.", statusCode: 403, title: "NOT_ALLOWED");
            var (people, wrong) = await PickAsync(db, me, req.MemberIds ?? [], c.Members.Select(m => m.MemberId), ct);
            if (wrong is not null) return wrong;
            if (people.Count == 0) return Results.Ok(new { added = 0 });
            foreach (var p in people) c.Members.Add(new ConversationMember { MemberId = p });
            await TellAddedAsync(db, notify, me, c, people, ct);
            audit.Log(me.UserId, "group.people_added", "Conversation", id, $"{people.Count}");
            await db.SaveChangesAsync(ct);
            await TellAsync(hub, c.Members.Select(m => m.MemberId), id, ct);
            return Results.Ok(new { added = people.Count });
        }).RequireRateLimiting("chat");

        // Yourself: leaving, which is always possible. The last one out takes the group and everything in it along.
        g.MapDelete("/conversations/{id:guid}/members/{memberId:guid}", async (Guid id, Guid memberId, CurrentMember me, AppDbContext db, Audit audit, FileVault vault, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            if (await MineAsync(db, id, me, ct) is not { } c) return Results.NotFound();
            if (!c.IsGroup) return NotAGroup();
            if (memberId != me.Id && !RunsGroup(c, me)) return Results.Problem("Only an admin of the group can take people out.", statusCode: 403, title: "NOT_ALLOWED");
            if (c.Members.RemoveAll(m => m.MemberId == memberId) == 0) return Results.NotFound();
            var left = c.Members.Select(m => m.MemberId).ToList();
            var link = $"/messages?c={id}";
            if (!await db.Members.AnyAsync(m => left.Contains(m.Id) && m.Status != MemberStatus.Removed, ct))
            {
                var files = await db.Attachments.Where(a => a.ConversationId == id).ToListAsync(ct);
                foreach (var a in files) await vault.DeleteAsync(a, ct);
                db.Attachments.RemoveRange(files);
                await db.Messages.Where(m => m.ConversationId == id).ExecuteDeleteAsync(ct); // reactions, mentions and marks go with them
                await db.Notifications.Where(n => n.Link == link).ExecuteDeleteAsync(ct);
                db.Conversations.Remove(c);
                audit.Log(me.UserId, "group.deleted", "Conversation", id);
            }
            else
            {
                await db.Notifications.Where(n => n.RecipientMemberId == memberId && n.Link == link).ExecuteDeleteAsync(ct); // its lines lead nowhere now
                audit.Log(me.UserId, memberId == me.Id ? "group.left" : "group.person_removed", "Conversation", id, memberId == me.Id ? "" : $"{memberId}");
            }
            await db.SaveChangesAsync(ct);
            await LiveChats.RecheckAsync(db, hub, me.WorkspaceId, ct); // nothing more reaches their open pages
            await TellAsync(hub, left.Append(memberId), id, ct);
            return Results.NoContent();
        });

        g.MapPut("/conversations/{id:guid}/members/{memberId:guid}/admin", async (Guid id, Guid memberId, GroupAdminRequest req, CurrentMember me, AppDbContext db, Audit audit, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            if (await MineAsync(db, id, me, ct) is not { } c) return Results.NotFound();
            if (!c.IsGroup) return NotAGroup();
            if (!RunsGroup(c, me)) return Results.Problem("Only an admin of the group can do this.", statusCode: 403, title: "NOT_ALLOWED");
            if (c.Members.FirstOrDefault(m => m.MemberId == memberId) is not { } who) return Results.NotFound();
            if (req.On && await db.Members.AnyAsync(m => m.Id == memberId && m.Role == MemberRole.Guest, ct)) return Results.Problem("Guests can't run a group.", statusCode: 409, title: "GUEST");
            who.IsAdmin = req.On;
            audit.Log(me.UserId, req.On ? "group.admin_added" : "group.admin_removed", "Conversation", id, $"{memberId}");
            await db.SaveChangesAsync(ct);
            await TellAsync(hub, c.Members.Select(m => m.MemberId), id, ct);
            return Results.NoContent();
        });

        // Yours alone, for any chat. Times are worked out here, on the workspace's clock.
        g.MapPut("/conversations/{id:guid}/alerts", async (Guid id, ChatAlertsRequest req, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await MineAsync(db, id, me, ct) is not { } c) return Results.NotFound();
            var mine = c.Members.First(m => m.MemberId == me.Id);
            if (req.Alerts is { } a)
            {
                if (!Enum.TryParse<ChatAlerts>(a, out var level) || level is not (ChatAlerts.All or ChatAlerts.Mentions or ChatAlerts.Off) || c.Kind == ConversationKind.Direct && level == ChatAlerts.Mentions) return Refs.Invalid("alerts", "Pick one of the choices.");
                mine.Alerts = level;
            }
            var now = clock.GetUtcNow();
            if (req.Mute is { } mute)
            {
                var local = WorkCalendar.LocalNow(me.Workspace!, clock);
                DateTimeOffset NineAm(int days) { var day = local.Date.AddDays(days).AddHours(9); return new DateTimeOffset(day, WorkCalendar.Zone(me.Workspace!).GetUtcOffset(day)).ToUniversalTime(); }
                DateTimeOffset? until = mute switch { "1h" => now.AddHours(1), "8h" => now.AddHours(8), "tomorrow" => NineAm(1), "week" => NineAm(7), _ => null };
                if (until is null && mute != "none") return Refs.Invalid("mute", "Pick one of the choices.");
                mine.MutedUntil = until;
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { alerts = ChatRules.Chosen(mine, c).ToString(), mutedUntil = mine.MutedUntil > now ? mine.MutedUntil : null });
        });

        // ---------- Pins ----------
        g.MapGet("/conversations/{id:guid}/pins", async (Guid id, CurrentMember me, AppDbContext db, IFieldCipher cipher, CancellationToken ct) =>
        {
            if (!await db.ConversationMembers.AnyAsync(c => c.ConversationId == id && c.MemberId == me.Id, ct)) return Results.NotFound();
            return Results.Ok(await PeopleEndpoints.ToDtos(await db.Messages.AsNoTracking().Where(m => m.ConversationId == id && m.PinnedAt != null && m.DeletedAt == null).OrderByDescending(m => m.PinnedAt).Take(MaxPins).ToListAsync(ct), db, cipher, ct));
        });

        static async Task<IResult> Pin(Guid id, bool on, CurrentMember me, AppDbContext db, IHubContext<ChatHub> hub, CancellationToken ct)
        {
            var m = await db.Messages.FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct);
            if (m is null || !await db.ConversationMembers.AnyAsync(c => c.ConversationId == m.ConversationId && c.MemberId == me.Id, ct)) return Results.NotFound();
            if (on == m.PinnedAt is not null) return Results.NoContent();
            if (on && await db.Messages.CountAsync(x => x.ConversationId == m.ConversationId && x.PinnedAt != null && x.DeletedAt == null, ct) >= MaxPins)
                return Results.Problem($"A chat can have {MaxPins} pinned messages. Unpin one first.", statusCode: 409, title: "TOO_MANY_PINS");
            m.PinnedAt = on ? DateTimeOffset.UtcNow : null; m.PinnedByMemberId = on ? me.Id : null;
            await db.SaveChangesAsync(ct);
            await hub.Clients.Group(m.ConversationId.ToString()).SendAsync("pins", new { conversationId = m.ConversationId, id, pinned = on }, ct);
            return Results.NoContent();
        }
        g.MapPut("/messages/{id:guid}/pin", (Guid id, CurrentMember me, AppDbContext db, IHubContext<ChatHub> hub, CancellationToken ct) => Pin(id, true, me, db, hub, ct)).RequireRateLimiting("chat");
        g.MapDelete("/messages/{id:guid}/pin", (Guid id, CurrentMember me, AppDbContext db, IHubContext<ChatHub> hub, CancellationToken ct) => Pin(id, false, me, db, hub, ct)).RequireRateLimiting("chat");

        // The task someone just made from a message shows under it, so nobody makes it twice. Only when everyone in the chat may see it.
        g.MapPut("/messages/{id:guid}/task", async (Guid id, MessageTaskRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            var m = await db.Messages.FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct);
            if (m is null || await MineAsync(db, m.ConversationId, me, ct) is not { } c) return Results.NotFound();
            if (await db.Tasks.Where(t => t.Id == req.TaskId && t.CreatedByMemberId == me.Id).Select(t => (Guid?)t.ProjectId).FirstOrDefaultAsync(ct) is not { } project) return Results.NotFound();
            if (m.SharedTaskId is not null || !await PeopleEndpoints.AllSeeAsync(db, c, project, ct)) return Results.Ok(new { shown = false });
            m.SharedTaskId = req.TaskId;
            await db.SaveChangesAsync(ct);
            await hub.Clients.Group(m.ConversationId.ToString()).SendAsync("changed", (await PeopleEndpoints.ToDtos([m], db, cipher, ct))[0], ct);
            return Results.Ok(new { shown = true });
        }).RequireRateLimiting("chat");

        g.MapPost("/messages/search", async (ChatSearchRequest req, CurrentMember me, ChatSearch search, CancellationToken ct) =>
        {
            var q = Validation.Clean(req.Q ?? "", 100);
            if (q.Length < 2 && !(q.Length == 0 && req.Files)) return Refs.Invalid("q", "Type at least two letters.");
            return await search.RunAsync(me.Id, q, req.Chat, req.From, req.Files, req.Next, ct) is { } found ? Results.Ok(found)
                : Results.Problem("Search is busy. Try again in a moment.", statusCode: 503, title: "BUSY");
        }).RequireRateLimiting("search");
    }

    private static async Task TellAddedAsync(AppDbContext db, Notifier notify, CurrentMember me, Conversation c, IEnumerable<Guid> people, CancellationToken ct)
    {
        var name = await db.Members.Where(m => m.Id == me.Id).Select(m => m.User!.Name).FirstAsync(ct);
        foreach (var p in people) await notify.NotifyAsync(p, "message", $"{name} added you to {c.Title}", "", $"/messages?c={c.Id}", about: new(Chat: c.Id), ct: ct);
    }
}
