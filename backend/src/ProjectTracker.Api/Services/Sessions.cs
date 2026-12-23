using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

/// <summary>The browsers someone is signed in on. Kept: a short browser name and when it was used. Never an address or a place.</summary>
public static class Sessions
{
    public sealed record Session(Guid Id, string Device, DateTimeOffset SignedInAt, DateTimeOffset LastUsedAt);

    /// <summary>Rows from before sign-ins had their own id stand for themselves.</summary>
    public static Guid IdOf(RefreshToken r) => r.SessionId == Guid.Empty ? r.Id : r.SessionId;

    public static string Device(HttpContext http) => Device(http.Request.Headers.UserAgent.ToString());
    public static string Device(string agent)
    {
        bool Has(string s) => agent.Contains(s, StringComparison.OrdinalIgnoreCase);
        // Order matters: most browsers also claim to be Chrome and Safari.
        var browser = Has("Edg") ? "Edge" : Has("OPR/") ? "Opera" : Has("SamsungBrowser") ? "Samsung Internet" : Has("Firefox") || Has("FxiOS") ? "Firefox" : Has("Chrome") || Has("CriOS") ? "Chrome" : Has("Safari") ? "Safari" : null;
        var system = Has("iPhone") ? "iPhone" : Has("iPad") ? "iPad" : Has("Android") ? "Android" : Has("Windows") ? "Windows" : Has("CrOS") ? "Chromebook" : Has("Mac OS") ? "Mac" : Has("Linux") ? "Linux" : null;
        return browser is null ? system ?? "Unknown browser" : system is null ? browser : $"{browser} on {system}";
    }

    private static IQueryable<RefreshToken> Live(AppDbContext db, Guid user) => db.RefreshTokens.Where(r => r.UserId == user && r.RevokedAt == null && r.ExpiresAt > DateTimeOffset.UtcNow);

    public static async Task<List<Session>> ListAsync(AppDbContext db, Guid user, CancellationToken ct) =>
        [.. (await Live(db, user).AsNoTracking().ToListAsync(ct)).GroupBy(IdOf).Select(g => new Session(g.Key, g.OrderByDescending(r => r.CreatedAt).First().Device is { Length: > 0 } d ? d : "Unknown browser",
            g.Min(r => r.SignedInAt ?? r.CreatedAt), g.Max(r => r.CreatedAt))).OrderByDescending(s => s.LastUsedAt)];

    /// <summary>Ends one sign-in, or all but one. Its notifications stop too. An open page there closes when its short-lived pass runs out, within 15 minutes.</summary>
    public static async Task<int> EndAsync(AppDbContext db, Guid user, Guid? only, Guid? except, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var ended = (await ListAsync(db, user, ct)).Where(s => (only is null || s.Id == only) && s.Id != except).Select(s => s.Id).ToList();
        // ReplacedById is cleared as well: a token renewed a moment ago would otherwise still be let in for some seconds (two tabs).
        await db.RefreshTokens.Where(r => r.UserId == user && (ended.Contains(r.SessionId) || r.SessionId == Guid.Empty && ended.Contains(r.Id)))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, r => r.RevokedAt ?? now).SetProperty(r => r.ReplacedById, (Guid?)null), ct);
        var mine = db.Members.IgnoreQueryFilters().Where(m => m.UserId == user).Select(m => m.Id);
        var push = db.Set<PushDevice>().IgnoreQueryFilters().Where(d => mine.Contains(d.MemberId));
        // A browser we can't match to a sign-in is let go too when everything else ends; it signs itself up again when it is used.
        push = only is null ? push.Where(d => d.SessionId == null || d.SessionId != except) : push.Where(d => d.SessionId == only);
        await push.ExecuteDeleteAsync(ct);
        return ended.Count;
    }

    /// <summary>An email when an existing account is opened in a kind of browser it wasn't used in lately. Never for the very first sign-in.</summary>
    public static async Task TellAboutNewDeviceAsync(AppDbContext db, EmailOutbox outbox, string app, User user, Member member, string device, TimeProvider clock, CancellationToken ct)
    {
        var known = await db.RefreshTokens.Where(r => r.UserId == user.Id && r.Device != "").Select(r => r.Device).Distinct().ToListAsync(ct);
        if (known.Count == 0 || known.Contains(device)) return;
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == member.WorkspaceId, ct);
        var (subject, html) = EmailTemplates.NewDevice(device, WorkCalendar.LocalNow(ws, clock).ToString("ddd d MMM, h:mm tt"), app);
        outbox.Queue(user.Email, subject, html);
    }
}
