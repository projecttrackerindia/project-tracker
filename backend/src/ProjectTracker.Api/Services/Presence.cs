using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;

namespace ProjectTracker.Api.Services;

/// <summary>What everybody sees of one person. State: available, away, focus, call, leave, offline, or none when they don't share it.</summary>
/// <param name="Place">home or half, on days with approved leave of that kind.</param>
/// <param name="Until">When focus ends.</param>
/// <param name="Back">First working day after leave.</param>
/// <param name="Seen">today, yesterday or week. Never a time.</param>
/// <param name="Off">Offline, and it is outside work hours.</param>
public sealed record PresenceDto(Guid Id, string State, string? Place = null, DateTimeOffset? Until = null, DateOnly? Back = null,
    string? Seen = null, bool Off = false, string? Emoji = null, string? Text = null);

/// <summary>Who is here. In memory on one server; with several, this is the part to move to a shared store.</summary>
public interface IPresence
{
    /// <summary>False when this person is no longer in the workspace.</summary>
    Task<bool> HereAsync(Guid workspaceId, Guid memberId, string connection, string device, bool active, CancellationToken ct);
    void Gone(Guid workspaceId, Guid memberId, string connection);
    void Call(Guid workspaceId, Guid memberId, bool on);
    bool InCall(Guid workspaceId, Guid memberId);
    /// <summary>True when that browser has the app open, so it needs no push.</summary>
    bool DeviceOpen(Guid workspaceId, Guid memberId, string device);
    Task<List<PresenceDto>> AllAsync(Guid workspaceId, CancellationToken ct);
    Task<SpaceFacts> FactsAsync(Guid workspaceId, CancellationToken ct);
    /// <summary>Leave, people, settings or choices changed.</summary>
    void Refresh(Guid workspaceId);
}

/// <summary>What presence needs from the database for one workspace.</summary>
public sealed class SpaceFacts
{
    public required Workspace Workspace { get; init; }
    public required WorkHours Hours { get; init; }
    /// <summary>Active people and their office.</summary>
    public required Dictionary<Guid, Guid?> Members { get; init; }
    /// <summary>People from outside, who are told only about those they work with.</summary>
    public HashSet<Guid> Guests { get; init; } = [];
    public required ILookup<Guid, LeaveRequest> Leave { get; init; }
    public required List<Holiday> Holidays { get; init; }
    public required Dictionary<Guid, PresenceChoice> Choices { get; init; }
    public required Dictionary<Guid, AlertChoice> Alerts { get; init; }
    public required HashSet<Guid> Watched { get; init; }

    public DateTime Local(DateTimeOffset now) => TimeZoneInfo.ConvertTime(now, WorkCalendar.Zone(Workspace)).DateTime;
    public bool DayOff(Guid member, DateOnly day) => !WorkCalendar.IsWorkDay(Workspace, day)
        || Holidays.Any(h => h.Date == day && (h.OfficeId == null || h.OfficeId == Members.GetValueOrDefault(member)));
    public LeaveRequest? LeaveOn(Guid member, DateOnly day, params LeaveType[] types) =>
        Leave[member].FirstOrDefault(l => l.StartDate <= day && l.EndDate >= day && types.Contains(l.Type));
    public bool Away(Guid member, DateOnly day) => LeaveOn(member, day, LeaveType.Leave, LeaveType.Sick) is not null;

    public bool OutsideWork(Guid member, DateTimeOffset now)
    {
        var local = Local(now);
        return DayOff(member, DateOnly.FromDateTime(local)) || !Between(TimeOnly.FromDateTime(local), Hours.Start, Hours.End);
    }

    /// <summary>First day at work after today, past weekends, holidays and any leave that follows on.</summary>
    public DateOnly? BackAfter(Guid member, DateOnly day)
    {
        for (var i = 0; i < 120; i++) { day = day.AddDays(1); if (!DayOff(member, day) && !Away(member, day)) return day; }
        return null;
    }

    /// <summary>From is included, to is not. Works past midnight. The same time twice means the whole day.</summary>
    public static bool Between(TimeOnly t, TimeOnly from, TimeOnly to) => from == to || (from < to ? t >= from && t < to : t >= from || t < to);
}

public static class PresenceRules
{
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(10), Grace = TimeSpan.FromSeconds(45), Silent = TimeSpan.FromMinutes(3),
        CallLasts = TimeSpan.FromHours(1), LeftFor = TimeSpan.FromMinutes(2), BackFor = TimeSpan.FromMinutes(5);

    /// <summary>One person's live connections.</summary>
    public sealed class Live
    {
        public Dictionary<string, (string Device, DateTimeOffset Beat)> Connections { get; } = [];
        public DateTimeOffset LastActive { get; set; }
        public DateTimeOffset? GoneAt { get; set; }
        public DateTimeOffset? CallUntil { get; set; }
        public DateTimeOffset? BackSince { get; set; }

        /// <summary>A beat. During a call, steady use here after having left means the call is over.</summary>
        public void Beat(string connection, string device, bool active, DateTimeOffset now)
        {
            var isNew = !Connections.ContainsKey(connection);
            Connections[connection] = (device, now); GoneAt = null;
            if (!active && !(isNew && LastActive == default)) return;
            if (CallUntil is not null)
            {
                if (now - LastActive >= LeftFor) BackSince = now;
                else if (BackSince is { } b && now - b >= BackFor) EndCall();
            }
            LastActive = now;
        }
        public void StartCall(DateTimeOffset now) { CallUntil = now + CallLasts; BackSince = null; }
        public void EndCall() { CallUntil = null; BackSince = null; }
        public bool Calling(DateTimeOffset now) => CallUntil > now;
        public bool Online(DateTimeOffset now) => Connections.Count > 0 || GoneAt is { } g && now - g < Grace;
        /// <summary>Connections that went silent without saying goodbye (a frozen phone, a lost network).</summary>
        public void Sweep(DateTimeOffset now)
        {
            foreach (var c in Connections.Where(c => now - c.Value.Beat > Silent).Select(c => c.Key).ToList()) Connections.Remove(c);
            if (Connections.Count == 0) GoneAt ??= now;
        }
    }

    public static bool Focused(PresenceChoice? c, DateTimeOffset now) => c is { Mode: PresenceMode.Focus } && (c.ModeUntil is null || c.ModeUntil > now);

    public static PresenceDto Show(Guid id, SpaceFacts f, Live? live, DateTimeOffset now)
    {
        var c = f.Choices.GetValueOrDefault(id);
        if (c is { Hidden: true }) return new(id, "none");
        var today = DateOnly.FromDateTime(f.Local(now));
        var said = c is not null && (c.TextUntil is null || c.TextUntil > now) && (c.Text.Length > 0 || c.Emoji.Length > 0);
        var place = f.LeaveOn(id, today, LeaveType.HalfDay) is not null ? "half" : f.LeaveOn(id, today, LeaveType.WorkFromHome) is not null ? "home" : null;
        var dto = new PresenceDto(id, "offline", place, Emoji: said && c!.Emoji.Length > 0 ? c.Emoji : null, Text: said && c!.Text.Length > 0 ? c.Text : null);
        if (f.Away(id, today)) return dto with { State = "leave", Back = f.BackAfter(id, today) };
        if (c is not { Mode: PresenceMode.Offline } || c.ModeUntil <= now)
        {
            if (live?.Calling(now) == true) return dto with { State = "call" };
            if (Focused(c, now)) return dto with { State = "focus", Until = c!.ModeUntil };
            if (live?.Online(now) == true) return dto with { State = now - live.LastActive < AwayAfter ? "available" : "away" };
        }
        var days = c?.LastSeen is { } s ? today.DayNumber - s.DayNumber : 99;
        return dto with { Off = f.OutsideWork(id, now), Seen = days <= 0 ? "today" : days == 1 ? "yesterday" : days < 7 ? "week" : null };
    }
}

public sealed class Presence(IServiceScopeFactory scopes, IHubContext<ChatHub> hub, TimeProvider clock, ILogger<Presence> log) : BackgroundService, IPresence
{
    private sealed class Space
    {
        public readonly Lock Gate = new();
        public readonly SemaphoreSlim Loading = new(1, 1);
        public readonly Dictionary<Guid, PresenceRules.Live> People = [];
        public Dictionary<Guid, PresenceDto>? Sent;
        public SpaceFacts? Facts;
        /// <summary>Whom each guest may hear about. Used only by the round that sends.</summary>
        public readonly Dictionary<Guid, (HashSet<Guid> People, DateTimeOffset At)> Known = [];
        public DateTimeOffset FactsAt, LookedAt, UsedAt;
        public volatile bool Stale = true, Changed = true;
    }
    private static readonly TimeSpan FactsLast = TimeSpan.FromMinutes(2), Look = TimeSpan.FromSeconds(20), Forget = TimeSpan.FromMinutes(15);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Space> _spaces = new();
    public static string Room(Guid workspaceId) => "presence:" + workspaceId;

    private DateTimeOffset Now => clock.GetUtcNow();
    private Space Of(Guid ws) { var s = _spaces.GetOrAdd(ws, _ => new Space()); s.UsedAt = Now; return s; }

    public async Task<bool> HereAsync(Guid ws, Guid member, string connection, string device, bool active, CancellationToken ct)
    {
        var space = Of(ws);
        if (!(await FactsAsync(ws, ct)).Members.ContainsKey(member)) return false;
        lock (space.Gate)
        {
            if (!space.People.TryGetValue(member, out var live)) space.People[member] = live = new();
            live.Beat(connection, device, active, Now);
        }
        space.Changed = true;
        return true;
    }

    public void Gone(Guid ws, Guid member, string connection)
    {
        if (!_spaces.TryGetValue(ws, out var space)) return;
        lock (space.Gate)
            if (space.People.TryGetValue(member, out var live) && live.Connections.Remove(connection) && live.Connections.Count == 0) live.GoneAt = Now;
        space.Changed = true;
    }

    public void Call(Guid ws, Guid member, bool on)
    {
        var space = Of(ws);
        lock (space.Gate)
        {
            if (!space.People.TryGetValue(member, out var live)) { if (!on) return; space.People[member] = live = new() { LastActive = Now }; }
            if (on) live.StartCall(Now); else live.EndCall();
        }
        space.Changed = true;
    }

    private T Ask<T>(Guid ws, Guid member, Func<PresenceRules.Live, T> ask, T none)
    {
        if (!_spaces.TryGetValue(ws, out var space)) return none;
        lock (space.Gate) return space.People.TryGetValue(member, out var live) ? ask(live) : none;
    }
    public bool InCall(Guid ws, Guid member) => Ask(ws, member, l => l.Calling(Now), false);
    public bool DeviceOpen(Guid ws, Guid member, string device) => Ask(ws, member, l => l.Connections.Values.Any(c => c.Device == device && Now - c.Beat < PresenceRules.Silent), false);

    public void Refresh(Guid ws) { if (_spaces.TryGetValue(ws, out var s)) { s.Stale = true; s.Changed = true; } }

    public async Task<List<PresenceDto>> AllAsync(Guid ws, CancellationToken ct) { var f = await FactsAsync(ws, ct); return Snapshot(Of(ws), f); }

    private List<PresenceDto> Snapshot(Space space, SpaceFacts f)
    {
        var now = Now;
        lock (space.Gate)
        {
            foreach (var l in space.People.Values) l.Sweep(now);
            foreach (var id in space.People.Where(p => !p.Value.Online(now) && !p.Value.Calling(now)).Select(p => p.Key).ToList()) space.People.Remove(id);
            return [.. f.Members.Keys.Select(id => PresenceRules.Show(id, f, space.People.GetValueOrDefault(id), now))];
        }
    }

    public async Task<SpaceFacts> FactsAsync(Guid ws, CancellationToken ct)
    {
        var space = Of(ws);
        if (space.Facts is { } known && !space.Stale && Now - space.FactsAt < FactsLast) return known;
        await space.Loading.WaitAsync(ct);
        try
        {
            if (space.Facts is { } fresh && !space.Stale && Now - space.FactsAt < FactsLast) return fresh;
            space.Stale = false; // before reading, so a change during the read is read again
            try { space.Facts = await ReadAsync(ws, ct); } catch { space.Stale = true; throw; }
            space.FactsAt = Now;
            return space.Facts;
        }
        finally { space.Loading.Release(); }
    }

    private async Task<SpaceFacts> ReadAsync(Guid ws, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(ws);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var w = await db.Workspaces.AsNoTracking().FirstAsync(x => x.Id == ws, ct);
        var today = WorkCalendar.Today(w, clock);
        return new SpaceFacts
        {
            Workspace = w, Hours = await db.Set<WorkHours>().AsNoTracking().FirstOrDefaultAsync(ct) ?? new WorkHours(),
            Guests = [.. await db.Members.Where(m => m.Status == MemberStatus.Active && m.Role == MemberRole.Guest).Select(m => m.Id).ToListAsync(ct)],
            Members = await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active).ToDictionaryAsync(m => m.Id, m => m.OfficeId, ct),
            Leave = (await db.LeaveRequests.AsNoTracking().Where(l => l.Status == LeaveStatus.Approved && l.EndDate >= today && l.StartDate <= today.AddDays(120)).ToListAsync(ct)).ToLookup(l => l.MemberId),
            Holidays = await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && h.Date >= today && h.Date <= today.AddDays(150)).ToListAsync(ct),
            Choices = await db.Set<PresenceChoice>().AsNoTracking().ToDictionaryAsync(c => c.MemberId, ct),
            Alerts = await db.Set<AlertChoice>().AsNoTracking().ToDictionaryAsync(c => c.MemberId, ct),
            Watched = [.. await db.Set<ReturnWatch>().Select(x => x.TargetMemberId).Distinct().ToListAsync(ct)],
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                foreach (var (id, space) in _spaces)
                    try { await TickAsync(id, space, stop); }
                    catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Presence round failed"); }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    /// <summary>Sends what differs from last time, to everyone in the workspace at once.</summary>
    private async Task TickAsync(Guid ws, Space space, CancellationToken ct)
    {
        var now = Now;
        bool empty; lock (space.Gate) empty = space.People.Count == 0;
        if (empty && now - space.UsedAt > Forget) { _spaces.TryRemove(ws, out _); return; }
        if (empty && space.Sent is null || !space.Changed && now - space.LookedAt < Look) return;
        space.Changed = false; space.LookedAt = now;
        var used = space.UsedAt;
        var facts = await FactsAsync(ws, ct);
        space.UsedAt = used; // looking doesn't count as use
        var all = Snapshot(space, facts).ToDictionary(p => p.Id);
        var before = space.Sent; space.Sent = all;
        // Compared with what a page fetches on opening, the first round has nothing new; it still goes out once, in case it was asked earlier.
        var diff = all.Values.Where(p => before is null || before.GetValueOrDefault(p.Id) != p).ToList();
        if (diff.Count > 0)
        {
            await hub.Clients.Group(Room(ws)).SendAsync("presence", diff, ct);
            await TellGuestsAsync(ws, space, facts, diff, ct);
        }
        var back = diff.Where(p => p.State == "available" && facts.Watched.Contains(p.Id)).Select(p => p.Id).ToList();
        await RememberAsync(ws, space, facts, all, back, ct);
    }

    /// <summary>Guests get the same news, but only about people on their projects and in their chats.</summary>
    private async Task TellGuestsAsync(Guid ws, Space space, SpaceFacts facts, List<PresenceDto> diff, CancellationToken ct)
    {
        List<Guid> here;
        lock (space.Gate) here = [.. space.People.Keys.Where(facts.Guests.Contains)];
        if (here.Count == 0) return;
        using var scope = scopes.CreateScope();
        var tenant = scope.ServiceProvider.GetRequiredService<TenantContext>(); tenant.Set(ws);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var id in here)
        {
            if (!space.Known.TryGetValue(id, out var known) || Now - known.At > TimeSpan.FromMinutes(1))
            {
                if (await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct) is not { } m) continue;
                await Viewer.HideAsync(db, tenant, m, ct);
                known = (await Viewer.KnownPeopleAsync(db, new Security.CurrentMember { Member = m, Workspace = facts.Workspace }, ct) ?? [], Now);
                space.Known[id] = known;
            }
            var theirs = diff.Where(p => known.People.Contains(p.Id)).ToList();
            if (theirs.Count > 0) await hub.Clients.Group(AlertWorker.Room(id)).SendAsync("presence", theirs, ct);
        }
    }

    /// <summary>Writes today's date for people who are here (once a day, never while hidden), and tells those who asked.</summary>
    private async Task RememberAsync(Guid ws, Space space, SpaceFacts facts, Dictionary<Guid, PresenceDto> all, List<Guid> back, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(facts.Local(Now));
        List<Guid> here;
        lock (space.Gate) here = [.. space.People.Keys.Where(id => facts.Members.ContainsKey(id) && all.GetValueOrDefault(id) is { State: not ("none" or "offline") } && facts.Choices.GetValueOrDefault(id)?.LastSeen != today)];
        if (here.Count == 0 && back.Count == 0) return;
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(ws);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var id in here)
        {
            await db.Database.ExecuteSqlAsync($"""
                insert into "PresenceChoices" ("MemberId", "WorkspaceId", "Mode", "Emoji", "Text", "Hidden", "LastSeen") values ({id}, {ws}, 0, '', '', false, {today})
                on conflict ("MemberId") do update set "LastSeen" = excluded."LastSeen" where not "PresenceChoices"."Hidden"
                """, ct);
            space.Stale = true;
        }
        if (back.Count == 0) return;
        var watches = await db.Set<ReturnWatch>().Where(x => back.Contains(x.TargetMemberId)).ToListAsync(ct);
        foreach (var x in watches)
        {
            var name = await db.Members.Where(m => m.Id == x.TargetMemberId).Select(m => m.User!.Name).FirstAsync(ct);
            var chat = await db.Conversations.Where(c => c.Kind == ConversationKind.Direct && c.Members.Any(m => m.MemberId == x.WatcherMemberId) && c.Members.Any(m => m.MemberId == x.TargetMemberId)).Select(c => c.Id).FirstOrDefaultAsync(ct);
            db.Notifications.Add(new Notification { RecipientMemberId = x.WatcherMemberId, Kind = "back", Title = $"{name} is back", Link = chat == Guid.Empty ? "/messages" : $"/messages?c={chat}", ConversationId = chat == Guid.Empty ? null : chat });
            db.Remove(x);
        }
        await db.SaveChangesAsync(ct);
    }
}
