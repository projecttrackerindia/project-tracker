using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;

namespace ProjectTracker.Api.Services;

/// <summary>How far one person got in one chat. SeenAt is empty when they don't share it.</summary>
public sealed record ReceiptDto(Guid Id, DateTimeOffset? DeliveredAt, DateTimeOffset? SeenAt);

/// <summary>
/// Collects "it reached me" and "I have seen it" for a moment and saves and sends them together: a message to a chat of a hundred
/// people causes a hundred answers, but one update and one event. What is lost if the server stops is caught up when pages reconnect.
/// </summary>
public sealed class Receipts(IServiceScopeFactory scopes, IHubContext<ChatHub> hub, ILogger<Receipts> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(300);
    private readonly ConcurrentDictionary<(Guid Chat, Guid Member), DateTimeOffset> _reached = new();
    private readonly ConcurrentQueue<(Guid Chat, Guid? Thread, ReceiptDto Mark)> _news = new();
    private sealed record Saved(Guid Chat, Guid Member, DateTimeOffset At);

    /// <summary>Connections in this chat whose person shares and sees read receipts.</summary>
    public static string Room(Guid chat) => "seen:" + chat;

    /// <summary>This person's page has the newest messages of a chat. Not saved here, and only counts if they are in that chat.</summary>
    public void Reached(Guid chat, Guid member) => _reached[(chat, member)] = DateTimeOffset.UtcNow;

    /// <summary>Already saved; the people who have the chat open are told.</summary>
    public void Tell(Guid chat, ReceiptDto mark, Guid? thread = null) => _news.Enqueue((chat, thread, mark));

    /// <summary>Tells every page of these people that there is something new, so it can answer that it arrived.</summary>
    public static async Task AnnounceAsync(IHubContext<ChatHub> hub, Message m, IEnumerable<Guid> people, CancellationToken ct) =>
        await hub.Clients.Groups([.. people.Select(p => CallEndpoints.GroupPrefix + p)]).SendAsync("inbox", new { conversationId = m.ConversationId, id = m.Id }, ct);

    /// <summary>The person asked for a chat, or opened the app: what waited there has reached them. Null: all their chats.</summary>
    public static async Task FetchedAsync(AppDbContext db, Guid member, Receipts receipts, Guid? chat, CancellationToken ct)
    {
        var waiting = await db.ConversationMembers.Where(c => c.MemberId == member && (chat == null || c.ConversationId == chat)
                && db.Messages.Any(m => m.ConversationId == c.ConversationId && m.AuthorMemberId != member && (c.LastDeliveredAt == null || m.CreatedAt > c.LastDeliveredAt)))
            .Select(c => c.ConversationId).ToListAsync(ct);
        foreach (var id in waiting) receipts.Reached(id, member);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                try { await FlushAsync(stop); }
                catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Receipts round failed"); }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    public async Task FlushAsync(CancellationToken ct)
    {
        var news = new List<(Guid Chat, Guid? Thread, ReceiptDto Mark)>();
        while (news.Count < 5000 && _news.TryDequeue(out var n)) news.Add(n);
        var reached = new List<((Guid Chat, Guid Member) Key, DateTimeOffset At)>();
        foreach (var k in _reached.Keys.Take(5000).ToList()) if (_reached.TryRemove(k, out var at)) reached.Add((k, at));
        if (reached.Count > 0)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Guid[] chats = [.. reached.Select(r => r.Key.Chat)], people = [.. reached.Select(r => r.Key.Member)];
            DateTimeOffset[] times = [.. reached.Select(r => r.At)];
            // Only rows that exist: nobody can put a mark in a chat they aren't part of.
            var saved = await db.Database.SqlQuery<Saved>($"""
                update "ConversationMembers" c set "LastDeliveredAt" = x.at from unnest({chats}, {people}, {times}) as x(chat, member, at)
                where c."ConversationId" = x.chat and c."MemberId" = x.member and (c."LastDeliveredAt" is null or c."LastDeliveredAt" < x.at)
                returning c."ConversationId" as "Chat", c."MemberId" as "Member", c."LastDeliveredAt" as "At"
                """).ToListAsync(ct);
            news.AddRange(saved.Select(s => (s.Chat, (Guid?)null, new ReceiptDto(s.Member, s.At, null))));
        }
        foreach (var chat in news.GroupBy(n => (n.Chat, n.Thread)))
        {
            // One line a person, the latest of each kind.
            var all = chat.GroupBy(n => n.Mark.Id).Select(g => new ReceiptDto(g.Key, g.Max(x => x.Mark.DeliveredAt), g.Max(x => x.Mark.SeenAt))).ToList();
            var reachedOnly = all.Where(p => p.DeliveredAt is not null).Select(p => p with { SeenAt = null }).ToList();
            var seen = all.Where(p => p.SeenAt is not null).ToList();
            if (reachedOnly.Count > 0) await hub.Clients.Group(chat.Key.Chat.ToString()).SendAsync("receipts", new { conversationId = chat.Key.Chat, threadId = chat.Key.Thread, people = reachedOnly }, ct);
            if (seen.Count > 0) await hub.Clients.Group(Room(chat.Key.Chat)).SendAsync("receipts", new { conversationId = chat.Key.Chat, threadId = chat.Key.Thread, people = seen }, ct);
        }
    }
}
