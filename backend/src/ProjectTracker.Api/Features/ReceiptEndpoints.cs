using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

/// <param name="MessageId">The newest message that was on the screen.</param>
public record ReadRequest(Guid? MessageId);
public record ReceiptsRequest(bool On);

public sealed partial class ChatHub
{
    /// <summary>"New messages of these chats have reached me." Sent by every open page, whichever part of the app it shows.</summary>
    public void Delivered(Guid[] conversationIds)
    {
        if (conversationIds is not { Length: > 0 and <= 200 } || !Guid.TryParse(Context.User?.FindFirst(Claims.Member)?.Value, out var who)) return;
        var receipts = Context.GetHttpContext()!.RequestServices.GetRequiredService<Receipts>();
        foreach (var id in conversationIds.Distinct()) receipts.Reached(id, who);
    }
}

/// <summary>Sent, delivered, seen; reading a chat, and marking it unread.</summary>
public static class ReceiptEndpoints
{
    /// <summary>Everyone else in the chat who is here and may open it, with how far they got. SeenAt is left out for people who keep it to themselves, and for a viewer who does.
    /// With a thread, SeenAt is about its replies.</summary>
    internal static async Task<List<ReceiptDto>> OthersAsync(AppDbContext db, CurrentMember me, Guid chat, CancellationToken ct, Guid? thread = null)
    {
        var project = await db.Conversations.Where(c => c.Id == chat).Select(c => c.ProjectId).FirstOrDefaultAsync(ct);
        var sees = project is { } p ? await ProjectAccess.WhoSeesAsync(db, p, ct) : null;
        var mine = !me.Member!.ReceiptsOff;
        var rows = await db.ConversationMembers.AsNoTracking().Where(c => c.ConversationId == chat && c.MemberId != me.Id)
            .Join(db.Members.Where(m => m.Status == MemberStatus.Active), c => c.MemberId, m => m.Id, (c, m) => new { c.MemberId, c.LastDeliveredAt, SeenAt = !mine || m.ReceiptsOff ? null : thread == null ? c.LastSeenAt : db.ThreadSeen.Where(t => t.MessageId == thread && t.MemberId == c.MemberId).Select(t => (DateTimeOffset?)t.SeenAt).FirstOrDefault() }).ToListAsync(ct);
        return [.. rows.Where(r => sees?.Contains(r.MemberId) != false).Select(r => new ReceiptDto(r.MemberId, r.LastDeliveredAt, r.SeenAt))];
    }

    private static IQueryable<Message> Unread(AppDbContext db, Guid me, Guid chat) =>
        from c in db.ConversationMembers where c.MemberId == me && c.ConversationId == chat
        from m in db.Messages where m.ConversationId == chat && m.CreatedAt > c.LastReadAt && m.AuthorMemberId != me && m.DeletedAt == null
        select m;

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // Asked when a chat opens, before anything in it counts as read: where "New" goes, and how far the others are.
        g.MapGet("/conversations/{id:guid}/receipts", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var mine = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(c => c.ConversationId == id && c.MemberId == me.Id, ct);
            if (mine is null) return Results.NotFound();
            var first = await Unread(db, me.Id, id).Where(m => m.ParentMessageId == null).OrderBy(m => m.CreatedAt).Select(m => new { m.Id, m.CreatedAt }).FirstOrDefaultAsync(ct);
            return Results.Ok(new { mine.LastReadAt, unread = await Unread(db, me.Id, id).CountAsync(ct), firstUnread = first, people = await OthersAsync(db, me, id, ct) });
        });

        // The page says this only for what was on the screen of a window in use.
        g.MapPost("/conversations/{id:guid}/read", async (Guid id, ReadRequest req, CurrentMember me, AppDbContext db, Receipts receipts, CancellationToken ct) =>
        {
            var mine = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(c => c.ConversationId == id && c.MemberId == me.Id, ct);
            if (mine is null) return Results.NotFound();
            DateTimeOffset at = DateTimeOffset.UtcNow; var all = true;
            if (req.MessageId is { } mid)
            {
                if (await db.Messages.Where(m => m.Id == mid && m.ConversationId == id).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(ct) is not { } upTo) return Refs.Invalid("messageId", "That message isn't in this chat.");
                // Something newer that wasn't on the screen yet stays unread.
                if (await db.Messages.AnyAsync(m => m.ConversationId == id && m.ParentMessageId == null && m.AuthorMemberId != me.Id && m.DeletedAt == null && m.CreatedAt > upTo && m.CreatedAt <= at, ct)) (at, all) = (upTo, false);
            }
            var row = db.ConversationMembers.Where(c => c.ConversationId == id && c.MemberId == me.Id);
            await row.Where(c => c.LastReadAt < at).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastReadAt, at), ct);
            // The time others see is when something new was first seen, so opening the chat again changes nothing.
            var fresh = await db.Messages.AnyAsync(m => m.ConversationId == id && m.ParentMessageId == null && m.AuthorMemberId != me.Id && m.CreatedAt <= at && (mine.LastSeenAt == null || m.CreatedAt > mine.LastSeenAt), ct);
            if (fresh)
            {
                var reached = await row.Where(c => c.LastDeliveredAt == null || c.LastDeliveredAt < at).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastDeliveredAt, at), ct) > 0;
                var seen = !me.Member!.ReceiptsOff && await row.Where(c => c.LastSeenAt == null || c.LastSeenAt < at).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastSeenAt, at), ct) > 0;
                if (reached || seen) receipts.Tell(id, new ReceiptDto(me.Id, reached ? at : null, seen ? at : null));
            }
            // Reading the chat also reads the bell's notes about it.
            if (all) await db.Notifications.Where(n => n.RecipientMemberId == me.Id && n.ReadAt == null && n.Link == $"/messages?c={id}").ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
            return Results.Ok(new { unread = all ? 0 : await Unread(db, me.Id, id).CountAsync(ct) });
        });

        // The same for the replies under a message, while its thread is open in a window in use.
        g.MapPost("/messages/{id:guid}/thread/seen", async (Guid id, ReadRequest req, CurrentMember me, AppDbContext db, Receipts receipts, CancellationToken ct) =>
        {
            var chat = await db.Messages.Where(m => m.Id == id && m.ParentMessageId == null).Select(m => m.ConversationId).FirstOrDefaultAsync(ct);
            if (chat == Guid.Empty || !await db.ConversationMembers.AnyAsync(c => c.ConversationId == chat && c.MemberId == me.Id, ct)) return Results.NotFound();
            if (me.Member!.ReceiptsOff) return Results.NoContent();
            var at = DateTimeOffset.UtcNow;
            var others = db.Messages.Where(m => m.ParentMessageId == id && m.AuthorMemberId != me.Id && m.CreatedAt <= at);
            if (req.MessageId is { } mid)
            {
                if (await db.Messages.Where(m => m.Id == mid && m.ParentMessageId == id).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(ct) is not { } upTo) return Refs.Invalid("messageId", "That reply isn't in this thread.");
                if (await others.AnyAsync(m => m.CreatedAt > upTo && m.DeletedAt == null, ct)) at = upTo;
            }
            var had = await db.ThreadSeen.Where(t => t.MessageId == id && t.MemberId == me.Id).Select(t => (DateTimeOffset?)t.SeenAt).FirstOrDefaultAsync(ct);
            if (!await others.AnyAsync(m => m.CreatedAt <= at && (had == null || m.CreatedAt > had), ct)) return Results.NoContent();
            await db.Database.ExecuteSqlAsync($"""
                insert into "ThreadSeen" ("MessageId", "MemberId", "ConversationId", "WorkspaceId", "SeenAt") values ({id}, {me.Id}, {chat}, {me.WorkspaceId}, {at})
                on conflict ("MessageId", "MemberId") do update set "SeenAt" = greatest("ThreadSeen"."SeenAt", excluded."SeenAt")
                """, ct);
            receipts.Tell(chat, new ReceiptDto(me.Id, null, at), id);
            return Results.NoContent();
        });

        // From a message on, or the newest one. Only for this person: what others saw as "Seen" stays.
        g.MapPost("/conversations/{id:guid}/unread", async (Guid id, ReadRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (!await db.ConversationMembers.AnyAsync(c => c.ConversationId == id && c.MemberId == me.Id, ct)) return Results.NotFound();
            var from = await db.Messages.Where(m => m.ConversationId == id && m.ParentMessageId == null && m.AuthorMemberId != me.Id && m.DeletedAt == null && (req.MessageId == null || m.Id == req.MessageId))
                .OrderByDescending(m => m.CreatedAt).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(ct);
            if (from is not { } at) return Results.Problem("There is no message from someone else to mark.", statusCode: 409);
            await db.ConversationMembers.Where(c => c.ConversationId == id && c.MemberId == me.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastReadAt, at.AddMicroseconds(-1)), ct);
            return Results.Ok(new { unread = await Unread(db, me.Id, id).CountAsync(ct) });
        });

        // "Message info", for its author. Exact is false when the person has been back for newer messages since: then the time is the latest it can have been.
        g.MapGet("/messages/{id:guid}/receipts", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var m = await db.Messages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.AuthorMemberId == me.Id && x.DeletedAt == null, ct);
            if (m is null || !await db.ConversationMembers.AnyAsync(c => c.ConversationId == m.ConversationId && c.MemberId == me.Id, ct)) return Results.NotFound();
            var people = await OthersAsync(db, me, m.ConversationId, ct, m.ParentMessageId);
            var later = await db.Messages.AsNoTracking().Where(x => x.ConversationId == m.ConversationId && x.ParentMessageId == m.ParentMessageId && x.CreatedAt > m.CreatedAt).OrderBy(x => x.CreatedAt).Select(x => new { x.CreatedAt, x.AuthorMemberId }).Take(50).ToListAsync(ct);
            object Line(Guid who, DateTimeOffset at) => new { id = who, at, exact = !later.Any(x => x.AuthorMemberId != who && x.CreatedAt <= at) };
            var seen = people.Where(p => p.SeenAt >= m.CreatedAt).OrderBy(p => p.SeenAt).ToList();
            var reached = people.Except(seen).Where(p => p.DeliveredAt >= m.CreatedAt).OrderBy(p => p.DeliveredAt).ToList();
            return Results.Ok(new
            {
                seen = seen.Select(p => Line(p.Id, p.SeenAt!.Value)), delivered = reached.Select(p => Line(p.Id, p.DeliveredAt!.Value)),
                waiting = people.Except(seen).Except(reached).Select(p => p.Id), sharing = !me.Member!.ReceiptsOff,
            });
        });

        g.MapGet("/me/receipts", (CurrentMember me) => Results.Ok(new { on = !me.Member!.ReceiptsOff }));
        g.MapPut("/me/receipts", async (ReceiptsRequest req, CurrentMember me, AppDbContext db, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            await db.Members.Where(m => m.Id == me.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.ReceiptsOff, !req.On), ct);
            // Pages that are open now follow at once.
            foreach (var (connection, chat) in LiveChats.Of(me.Id))
                if (req.On) await hub.Groups.AddToGroupAsync(connection, Receipts.Room(chat), ct); else await hub.Groups.RemoveFromGroupAsync(connection, Receipts.Room(chat), ct);
            return Results.Ok(new { on = req.On });
        });
    }
}
