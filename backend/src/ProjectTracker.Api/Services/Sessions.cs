using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

/// <summary>The browsers someone is signed in on. Kept: a short browser name and when it was used. Never an address or a place.</summary>
public static class Sessions
{
    public sealed record Session(Guid Id, string Device, DateTimeOffset SignedInAt, DateTimeOffset LastUsedAt);

    // ---------- How long ----------
    private static readonly TimeSpan Longest = TimeSpan.FromDays(60);
    /// <summary>How often the time of last use is written, at most.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    /// <summary>What a second step rule leaves people to set it up.</summary>
    public const int GraceDays = 7;

    /// <summary>Unused for this long, and at most this long in all. Owners and admins can do more, so theirs are shorter.</summary>
    public static (TimeSpan Idle, TimeSpan Whole) Limits(MemberRole role, SessionLength length)
    {
        var (idle, whole) = role >= MemberRole.Admin ? (7.0, 30.0) : (14.0, 60.0);
        return length switch
        {
            SessionLength.Day => (TimeSpan.FromHours(12), TimeSpan.FromDays(1)),
            SessionLength.Week => (TimeSpan.FromDays(3), TimeSpan.FromDays(7)),
            _ => (TimeSpan.FromDays(idle), TimeSpan.FromDays(whole)),
        };
    }

    /// <summary>When it ends if nobody uses it again.</summary>
    public static DateTimeOffset Until(SignInSession s, MemberRole role, SessionLength length)
    {
        var (idle, whole) = Limits(role, length);
        DateTimeOffset end = s.EndsAt - Longest + whole, unused = s.LastUsedAt + idle;
        return end < unused ? end : unused;
    }

    public static bool Stands(SignInSession? s, MemberRole role, Workspace ws) => s is { RevokedAt: null } && Until(s, role, ws.SessionLength) > DateTimeOffset.UtcNow;

    public static SignInSession Begin(User user, Member member, string device, DateTimeOffset? secondStep)
    {
        var now = DateTimeOffset.UtcNow;
        return new() { UserId = user.Id, WorkspaceId = member.WorkspaceId, CreatedAt = now, LastUsedAt = now, EndsAt = now + Longest, Device = device, SecondStepAt = secondStep };
    }

    /// <summary>Notes that it was used, if the last note is a few minutes old.</summary>
    public static async Task TouchAsync(AppDbContext db, SignInSession s, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (s.LastUsedAt > now - Every) return;
        await db.SignInSessions.Where(x => x.Id == s.Id && x.LastUsedAt < now - Every).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastUsedAt, now), ct);
    }

    // ---------- The second step a workspace asks for ----------
    public static bool AsksSecondStep(Workspace ws, MemberRole role) => ws.SecondStepFrom == SecondStepFrom.Everyone || ws.SecondStepFrom == SecondStepFrom.Admins && role >= MemberRole.Admin;
    public static DateTimeOffset? SecondStepBy(Workspace ws, MemberRole role) => AsksSecondStep(ws, role) ? (ws.SecondStepSince ?? DateTimeOffset.MinValue.AddDays(1)).AddDays(GraceDays) : null;

    // ---------- Names ----------
    public static string Device(HttpContext http) => Device(http.Request.Headers.UserAgent.ToString());
    public static string Device(string agent)
    {
        bool Has(string s) => agent.Contains(s, StringComparison.OrdinalIgnoreCase);
        // Order matters: most browsers also claim to be Chrome and Safari.
        var browser = Has("Edg") ? "Edge" : Has("OPR/") ? "Opera" : Has("SamsungBrowser") ? "Samsung Internet" : Has("Firefox") || Has("FxiOS") ? "Firefox" : Has("Chrome") || Has("CriOS") ? "Chrome" : Has("Safari") ? "Safari" : null;
        var system = Has("iPhone") ? "iPhone" : Has("iPad") ? "iPad" : Has("Android") ? "Android" : Has("Windows") ? "Windows" : Has("CrOS") ? "Chromebook" : Has("Mac OS") ? "Mac" : Has("Linux") ? "Linux" : null;
        return browser is null ? system ?? "Unknown browser" : system is null ? browser : $"{browser} on {system}";
    }

    // ---------- Listing and ending ----------
    public static async Task<List<Session>> ListAsync(AppDbContext db, Guid user, CancellationToken ct)
    {
        var all = await (from s in db.SignInSessions.AsNoTracking() where s.UserId == user && s.RevokedAt == null
                         join m in db.Members.IgnoreQueryFilters() on new { s.UserId, s.WorkspaceId } equals new { m.UserId, m.WorkspaceId } where m.Status == MemberStatus.Active
                         join w in db.Workspaces on s.WorkspaceId equals w.Id select new { s, m.Role, w }).ToListAsync(ct);
        return [.. all.Where(x => Stands(x.s, x.Role, x.w)).OrderByDescending(x => x.s.LastUsedAt)
            .Select(x => new Session(x.s.Id, x.s.Device is { Length: > 0 } d ? d : "Unknown browser", x.s.CreatedAt, x.s.LastUsedAt))];
    }

    /// <summary>Ends one sign-in, or all but one, everywhere and at once: the next request is refused, live connections close, notifications stop.</summary>
    public static async Task<int> EndAsync(AppDbContext db, Guid user, Guid? only, Guid? except, CancellationToken ct)
    {
        var ended = await EndAsync(db, db.SignInSessions.Where(s => s.UserId == user && (only == null || s.Id == only) && s.Id != except), ct);
        // A browser we can't match to a sign-in is let go too when everything else ends; it signs itself up again when it is used.
        if (only is null)
        {
            var mine = db.Members.IgnoreQueryFilters().Where(m => m.UserId == user).Select(m => m.Id);
            await db.Set<PushDevice>().IgnoreQueryFilters().Where(d => mine.Contains(d.MemberId) && (d.SessionId == null || d.SessionId != except)).ExecuteDeleteAsync(ct);
        }
        return ended;
    }

    /// <summary>The same for any group of them, such as everyone's in one workspace.</summary>
    public static async Task<int> EndAsync(AppDbContext db, IQueryable<SignInSession> which, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var ids = await which.Where(s => s.RevokedAt == null).Select(s => s.Id).ToListAsync(ct);
        if (ids.Count == 0) return 0;
        await db.SignInSessions.Where(s => ids.Contains(s.Id) && s.RevokedAt == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, now), ct);
        await db.RefreshTokens.Where(r => ids.Contains(r.SessionId)).ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, r => r.RevokedAt ?? now).SetProperty(r => r.ReplacedById, (Guid?)null), ct);
        await db.Set<PushDevice>().IgnoreQueryFilters().Where(d => d.SessionId != null && ids.Contains(d.SessionId.Value)).ExecuteDeleteAsync(ct);
        LiveSessions.End(ids);
        return ids.Count;
    }

    // ---------- Browsers ----------
    /// <summary>
    /// Remembers this browser, and sends an email when an existing account is opened in one it wasn't used in before. Never for the very first
    /// sign-in. People from before browsers were remembered are warned about a new kind of browser, as they were until then.
    /// </summary>
    public static async Task RememberBrowserAsync(AppDbContext db, EmailOutbox outbox, string app, User user, Member member, string device, byte[] browser, bool first, TimeProvider clock, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (await db.KnownBrowsers.Where(b => b.UserId == user.Id && b.Hash == browser).ExecuteUpdateAsync(u => u.SetProperty(b => b.LastUsedAt, now), ct) > 0) return;
        var before = await db.KnownBrowsers.AnyAsync(b => b.UserId == user.Id, ct);
        var warn = !first && (before || await db.SignInSessions.AnyAsync(s => s.UserId == user.Id && s.Device != "", ct) && !await db.SignInSessions.AnyAsync(s => s.UserId == user.Id && s.Device == device, ct));
        await db.Database.ExecuteSqlAsync($"""insert into "KnownBrowsers" ("UserId", "Hash", "CreatedAt", "LastUsedAt") values ({user.Id}, {browser}, {now}, {now}) on conflict do nothing""", ct);
        if (!warn) return;
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == member.WorkspaceId, ct);
        var (subject, html) = EmailTemplates.NewDevice(device, WorkCalendar.LocalNow(ws, clock).ToString("ddd d MMM, h:mm tt"), app);
        outbox.Queue(user.Email, subject, html);
    }
}

/// <summary>Live connections by sign-in and person, so that ending one closes them at once. Other servers find out within half a minute.</summary>
public static class LiveSessions
{
    private sealed record Line(Guid Session, Guid Member, HubCallerContext Context);
    private static readonly ConcurrentDictionary<string, Line> Open = new();

    public static void Opened(HubCallerContext c)
    {
        if (Guid.TryParse(c.User?.FindFirst(Claims.Session)?.Value, out var s) && Guid.TryParse(c.User?.FindFirst(Claims.Member)?.Value, out var m)) Open[c.ConnectionId] = new(s, m, c);
    }
    public static void Closed(HubCallerContext c) => Open.TryRemove(c.ConnectionId, out _);
    public static void End(IReadOnlyCollection<Guid> sessions) => Close(l => sessions.Contains(l.Session));
    /// <summary>For someone who was removed. Call it after saving, or the page is let in again in between.</summary>
    public static void EndMember(Guid member) => Close(l => l.Member == member);
    private static void Close(Func<Line, bool> which) { foreach (var (id, l) in Open.Where(o => which(o.Value)).ToList()) { Open.TryRemove(id, out _); l.Context.Abort(); } }

    public static async Task SweepAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        var ids = Open.Values.Select(l => l.Session).Distinct().ToList();
        if (ids.Count == 0) return;
        using var scope = scopes.CreateScope();
        var live = await scope.ServiceProvider.GetRequiredService<AppDbContext>().SignInSessions.Where(s => ids.Contains(s.Id) && s.RevokedAt == null).Select(s => s.Id).ToListAsync(ct);
        End([.. ids.Except(live)]);
    }
}

public sealed class LiveSessionFilter : IHubFilter
{
    public Task OnConnectedAsync(HubLifetimeContext c, Func<HubLifetimeContext, Task> next) { LiveSessions.Opened(c.Context); return next(c); }
    public Task OnDisconnectedAsync(HubLifetimeContext c, Exception? e, Func<HubLifetimeContext, Exception?, Task> next) { LiveSessions.Closed(c.Context); return next(c, e); }
}

public sealed class LiveSessionSweeper(IServiceScopeFactory scopes, ILogger<LiveSessionSweeper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stop))
            try { await LiveSessions.SweepAsync(scopes, stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "Looking for ended sign-ins failed"); }
    }
}
