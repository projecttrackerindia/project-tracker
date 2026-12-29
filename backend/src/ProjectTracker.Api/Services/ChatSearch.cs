using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

public static class ChatRules
{
    /// <summary>What reaches this person from this chat right now. Off also covers calls.</summary>
    public static ChatAlerts Level(ConversationMember m, Conversation c, DateTimeOffset now) =>
        m.MutedUntil > now ? ChatAlerts.Off : Chosen(m, c);

    public static ChatAlerts Chosen(ConversationMember m, Conversation c) =>
        m.Alerts != ChatAlerts.Usual ? m.Alerts : c.ProjectId is null ? ChatAlerts.All : ChatAlerts.Mentions;

    /// <summary>
    /// Who is named in a text: the people picked from the list, and names typed by hand when exactly one person fits.
    /// With two Priyas, "@Priya" alone tells nobody rather than both.
    /// </summary>
    public static HashSet<Guid> Mentioned(string text, IReadOnlyCollection<(Guid Id, string Name)> people, IEnumerable<Guid>? picked = null)
    {
        var found = people.Select(p => p.Id).Intersect(picked ?? []).ToHashSet();
        if (!text.Contains('@')) return found;
        static Regex At(string name) => new("@" + Regex.Escape(name) + @"(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Longest first, and taken out once dealt with, so "@Priya Nair" isn't read again as "@Priya".
        foreach (var same in people.Where(p => p.Name.Contains(' ')).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Key.Length))
        {
            var at = At(same.Key);
            if (!at.IsMatch(text)) continue;
            if (same.Count() == 1) found.Add(same.First().Id);
            text = at.Replace(text, " ");
        }
        foreach (var same in people.GroupBy(p => p.Name.Split(' ')[0], StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1))
            if (PeopleEndpoints.Mentions(text, same.First().Name)) found.Add(same.First().Id);
        return found;
    }
}

public sealed record Found(Guid Id, Guid ConversationId, Guid? ParentMessageId, Guid AuthorMemberId, DateTimeOffset CreatedAt, string Snippet, string[] Files);
/// <param name="Next">Where to go on. Empty when everything has been looked at.</param>
/// <param name="Back">How far back this went.</param>
public sealed record SearchPage(List<Found> Items, string? Next, DateTimeOffset? Back);

/// <summary>
/// Search inside messages without an index. Messages are stored encrypted, and any index the database could use would say something about
/// what is in them: readable words would undo the encryption, and even scrambled words show which messages share a word and how common it is.
/// So the person's own chats are read newest first, a few hundred at a time, opened in memory, compared, and let go.
/// One search never does more than a fixed amount of work; the page offers to go on from there. At most two run at once.
/// </summary>
public sealed class ChatSearch(AppDbContext db, IFieldCipher cipher, IConfiguration config)
{
    private const int Batch = 500, Finds = 30;
    private static readonly SemaphoreSlim Room = new(2);
    private const int EmptyText = 45; // version, key id, nonce and tag, and nothing in it: a sticker, a call or a file

    /// <summary>Null when too many others are searching.</summary>
    public async Task<SearchPage?> RunAsync(Guid me, string q, Guid? chat, Guid? from, bool files, string? next, CancellationToken ct)
    {
        var words = Normal(q).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
        var chats = await db.ConversationMembers.Where(c => c.MemberId == me && (chat == null || c.ConversationId == chat)).Select(c => c.ConversationId).ToArrayAsync(ct);
        var (at, last) = Cursor(next);
        var most = config.GetValue("ChatSearch:MaxMessages", 20_000);
        var time = TimeSpan.FromMilliseconds(config.GetValue("ChatSearch:MaxMilliseconds", 2000));
        if (chats.Length == 0) return new([], null, null);
        if (!await Room.WaitAsync(TimeSpan.FromSeconds(6), ct)) return null;
        try
        {
            var items = new List<Found>();
            var clock = Stopwatch.StartNew();
            for (var read = 0; ;)
            {
                var rows = db.Messages.AsNoTracking().Where(m => chats.Contains(m.ConversationId) && m.DeletedAt == null);
                if (from is { } who) rows = rows.Where(m => m.AuthorMemberId == who);
                if (files) rows = rows.Where(m => db.Attachments.Any(a => a.MessageId == m.Id));
                if (at is { } t) rows = rows.Where(m => EF.Functions.LessThan(ValueTuple.Create(m.CreatedAt, m.Id), ValueTuple.Create(t, last)));
                var page = await rows.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(Batch)
                    .Select(m => new { m.Id, m.ConversationId, m.ParentMessageId, m.AuthorMemberId, m.WorkspaceId, m.CreatedAt, m.BodyCipher }).ToListAsync(ct);
                var ids = page.Select(m => m.Id).ToArray();
                // A locked file's name stays out of it, like the file.
                var now = DateTimeOffset.UtcNow;
                var names = (await db.Attachments.AsNoTracking().Where(a => a.MessageId != null && ids.Contains(a.MessageId.Value) && !a.Protected && (a.ExpiresAt == null || a.ExpiresAt > now)).OrderBy(a => a.CreatedAt)
                    .Select(a => new { a.MessageId, a.WorkspaceId, a.NameCipher }).ToListAsync(ct)).ToLookup(a => a.MessageId!.Value);
                foreach (var m in page)
                {
                    (at, last) = (m.CreatedAt, m.Id); read++;
                    var text = m.BodyCipher.Length <= EmptyText ? "" : Normal(await cipher.DecryptAsync(m.WorkspaceId, m.BodyCipher, ct));
                    var with = new List<string>();
                    foreach (var a in names[m.Id]) with.Add(Normal(await cipher.DecryptAsync(a.WorkspaceId, a.NameCipher, ct)));
                    if (words.All(w => Has(text, w) || with.Any(f => Has(f, w))))
                    {
                        items.Add(new(m.Id, m.ConversationId, m.ParentMessageId, m.AuthorMemberId, m.CreatedAt, Snippet(text, words), [.. with]));
                        if (items.Count == Finds) return new(items, Mark(at.Value, last), at);
                    }
                    if ((read & 63) == 0 && clock.Elapsed > time) return new(items, Mark(at.Value, last), at);
                }
                if (page.Count < Batch) return new(items, null, null);
                if (read >= most) return new(items, Mark(at!.Value, last), at);
            }
        }
        finally { Room.Release(); }
    }

    /// <summary>One spelling for letters that can be written in two ways, as in Hindi and Tamil.</summary>
    private static string Normal(string s) { try { return s.IsNormalized() ? s : s.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { return s; } }
    private static bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>One line around the first word that was found.</summary>
    internal static string Snippet(string text, string[] words)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length <= 180) return text;
        var hit = words.Select(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        var start = hit < 70 ? 0 : text.IndexOf(' ', hit - 60) is var s && s > 0 && s < hit ? s + 1 : hit;
        var end = Math.Min(text.Length, start + 180);
        if (start > 0 && char.IsLowSurrogate(text[start])) start--;
        if (end < text.Length && char.IsLowSurrogate(text[end])) end--;
        return (start > 0 ? "…" : "") + text[start..end] + (end < text.Length ? "…" : "");
    }

    private static string Mark(DateTimeOffset at, Guid id) => $"{at.UtcTicks}.{id:N}";
    private static (DateTimeOffset?, Guid) Cursor(string? s) =>
        s?.Split('.') is [var t, var id] && long.TryParse(t, out var ticks) && ticks > 0 && ticks < DateTime.MaxValue.Ticks && Guid.TryParse(id, out var g) ? (new DateTimeOffset(ticks, TimeSpan.Zero), g) : (null, default);
}
