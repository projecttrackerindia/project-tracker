using System.Buffers.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record PresenceModeRequest(string Mode, DateTimeOffset? Until);
public record PresenceStatusRequest(string? Emoji, string? Text, DateTimeOffset? Until);
public record PresenceOnRequest(bool On);
public record WorkHoursRequest(TimeOnly Start, TimeOnly End);
public record PushRequest(string Endpoint, string P256dh, string Auth, string Device);
public record DeviceRequest(string Device);
public record AlertChoiceDto(string Quiet, TimeOnly QuietFrom, TimeOnly QuietTo, bool CallsThrough, bool MentionsThrough, string[] AppOff, string[] DesktopOff);

public sealed partial class ChatHub
{
    /// <summary>"I'm here", once a minute and on coming back. Active: used this app since the last time. Nothing else is told.</summary>
    public async Task Here(string device, bool active)
    {
        if (device is not { Length: > 0 and <= 40 } || !Guid.TryParse(Context.User?.FindFirst(Claims.Workspace)?.Value, out var ws)
            || !Guid.TryParse(Context.User?.FindFirst(Claims.Member)?.Value, out var who)) return;
        var presence = Context.GetHttpContext()!.RequestServices.GetRequiredService<IPresence>();
        // Someone removed from the workspace stops seeing it at once.
        if (!await presence.HereAsync(ws, who, Context.ConnectionId, device, active, Context.ConnectionAborted)) { Context.Abort(); return; }
        // Guests hear only about people they work with: Presence sends those to them one by one. Looked at again each minute, in case the role changed.
        var guest = (await presence.FactsAsync(ws, Context.ConnectionAborted)).Guests.Contains(who);
        if (!Context.Items.TryGetValue("guest", out var was) || (bool)was! != guest)
        {
            Context.Items["guest"] = guest;
            if (guest) await Groups.RemoveFromGroupAsync(Context.ConnectionId, Presence.Room(ws)); else await Groups.AddToGroupAsync(Context.ConnectionId, Presence.Room(ws));
        }
        if (!Context.Items.TryAdd("here", (ws, who))) return;
        await Groups.AddToGroupAsync(Context.ConnectionId, AlertWorker.Room(who));
        // The app is open here now, so whatever was waiting has reached this person.
        tenant.Set(ws);
        if (await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.Id == who && m.Status == MemberStatus.Active) is not { } me) return;
        await Viewer.HideAsync(db, tenant, me, Context.ConnectionAborted);
        await Receipts.FetchedAsync(db, who, Context.GetHttpContext()!.RequestServices.GetRequiredService<Receipts>(), null, Context.ConnectionAborted);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        LiveChats.Closed(Context.ConnectionId); LiveConnections.Gone(Context.ConnectionId);
        if (Context.Items.TryGetValue("here", out var h) && h is ValueTuple<Guid, Guid> x)
            Context.GetHttpContext()?.RequestServices.GetRequiredService<IPresence>().Gone(x.Item1, x.Item2, Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

public static class PresenceEndpoints
{
    private static async Task<T> MineAsync<T>(AppDbContext db, Guid key, Func<T> make, CancellationToken ct) where T : class, ITenantOwned
    {
        if (await db.Set<T>().FindAsync([key], ct) is { } row) return row;
        var made = make(); db.Add(made); return made;
    }

    private static object View(PresenceChoice? c, bool inCall, DateTimeOffset now)
    {
        var on = c is not null && c.Mode != PresenceMode.Auto && (c.ModeUntil is null || c.ModeUntil > now);
        var said = c is not null && (c.TextUntil is null || c.TextUntil > now);
        return new { mode = (on ? c!.Mode : PresenceMode.Auto).ToString(), until = on ? c!.ModeUntil : null, emoji = said ? c!.Emoji : "", text = said ? c!.Text : "", textUntil = said ? c!.TextUntil : null, hidden = c?.Hidden ?? false, inCall };
    }

    private static AlertChoiceDto View(AlertChoice a) => new(a.Quiet.ToString(), a.QuietFrom, a.QuietTo, a.CallsThrough, a.MentionsThrough,
        a.AppOff.Split(',', StringSplitOptions.RemoveEmptyEntries), a.DesktopOff.Split(',', StringSplitOptions.RemoveEmptyEntries));

    private static byte[]? Bytes(string? text) { try { return Base64Url.DecodeFromChars(text ?? ""); } catch (FormatException) { return null; } }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- Presence ----------
        g.MapGet("/presence", async (CurrentMember me, AppDbContext db, IPresence presence, TimeProvider clock, CancellationToken ct) =>
        {
            var people = await presence.AllAsync(me.WorkspaceId, ct);
            if (await Viewer.KnownPeopleAsync(db, me, ct) is { } known) people.RemoveAll(p => !known.Contains(p.Id));
            var f = await presence.FactsAsync(me.WorkspaceId, ct);
            return Results.Ok(new
            {
                people, me = View(await db.Set<PresenceChoice>().AsNoTracking().FirstOrDefaultAsync(c => c.MemberId == me.Id, ct), presence.InCall(me.WorkspaceId, me.Id), clock.GetUtcNow()),
                watching = await db.Set<ReturnWatch>().Where(w => w.WatcherMemberId == me.Id).Select(w => w.TargetMemberId).ToListAsync(ct),
                hours = new { start = f.Hours.Start, end = f.Hours.End },
            });
        });

        g.MapPut("/presence/mode", async (PresenceModeRequest req, CurrentMember me, AppDbContext db, IPresence presence, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            if (!Enum.TryParse<PresenceMode>(req.Mode, out var mode) || !Enum.IsDefined(mode)) return Refs.Invalid("mode", "Pick a status.");
            if (req.Until is { } u && (u <= now || u > now.AddDays(31))) return Refs.Invalid("until", "Pick a time in the next month.");
            if (mode == PresenceMode.Focus && req.Until is null) return Refs.Invalid("until", "Pick when to stop.");
            var c = await MineAsync(db, me.Id, () => new PresenceChoice { MemberId = me.Id }, ct);
            c.Mode = mode; c.ModeUntil = mode == PresenceMode.Auto ? null : req.Until?.ToUniversalTime();
            // Choosing Available also says that a call is over.
            if (mode == PresenceMode.Auto) presence.Call(me.WorkspaceId, me.Id, false);
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(c, presence.InCall(me.WorkspaceId, me.Id), now));
        });

        g.MapPut("/presence/status", async (PresenceStatusRequest req, CurrentMember me, AppDbContext db, IPresence presence, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            if (req.Emoji is { Length: > 0 } && !PeopleEndpoints.IsEmoji(req.Emoji)) return Refs.Invalid("emoji", "Pick an emoji.");
            if (req.Until is { } u && u <= now) return Refs.Invalid("until", "Pick a later time.");
            var c = await MineAsync(db, me.Id, () => new PresenceChoice { MemberId = me.Id }, ct);
            c.Emoji = req.Emoji ?? ""; c.Text = Validation.Clean(req.Text ?? "", 80); c.TextUntil = req.Until?.ToUniversalTime();
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(c, presence.InCall(me.WorkspaceId, me.Id), now));
        });

        g.MapPut("/presence/share", async (PresenceOnRequest req, CurrentMember me, AppDbContext db, IPresence presence, TimeProvider clock, CancellationToken ct) =>
        {
            var c = await MineAsync(db, me.Id, () => new PresenceChoice { MemberId = me.Id }, ct);
            c.Hidden = !req.On;
            if (c.Hidden) c.LastSeen = null;
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(c, presence.InCall(me.WorkspaceId, me.Id), clock.GetUtcNow()));
        });

        g.MapPost("/presence/call", (PresenceOnRequest req, CurrentMember me, IPresence presence) => { presence.Call(me.WorkspaceId, me.Id, req.On); return Results.NoContent(); });

        // "Tell me when they're back": works only on what the person already shows.
        g.MapPut("/presence/{id:guid}/watch", async (Guid id, PresenceOnRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (id == me.Id || !await db.Members.AnyAsync(m => m.Id == id && m.Status == MemberStatus.Active, ct)) return Results.NotFound();
            if (await Viewer.KnownPeopleAsync(db, me, ct) is { } known && !known.Contains(id)) return Results.NotFound();
            var had = await db.Set<ReturnWatch>().FindAsync([me.Id, id], ct);
            if (req.On && had is null) db.Add(new ReturnWatch { WatcherMemberId = me.Id, TargetMemberId = id });
            if (!req.On && had is not null) db.Remove(had);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPut("/work-hours", async (WorkHoursRequest req, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Settings) is { } no) return no;
            if (req.Start == req.End) return Refs.Invalid("end", "The day can't start and end at the same time.");
            var h = await MineAsync(db, me.WorkspaceId, () => new WorkHours { WorkspaceId = me.WorkspaceId }, ct);
            h.Start = req.Start; h.End = req.End;
            audit.Log(me.UserId, "workspace.work-hours", "Workspace", me.WorkspaceId);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { start = h.Start, end = h.End });
        });

        // ---------- Alerts ----------
        g.MapGet("/alerts", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
            Results.Ok(View(await db.Set<AlertChoice>().AsNoTracking().FirstOrDefaultAsync(a => a.MemberId == me.Id, ct) ?? new AlertChoice())));

        g.MapPut("/alerts", async (AlertChoiceDto req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (!Enum.TryParse<QuietMode>(req.Quiet, out var quiet) || !Enum.IsDefined(quiet)) return Refs.Invalid("quiet", "Pick when to stay quiet.");
            var a = await MineAsync(db, me.Id, () => new AlertChoice { MemberId = me.Id }, ct);
            static string Known(string[]? l) => string.Join(',', AlertRules.Groups.Where(x => l?.Contains(x) == true));
            (a.Quiet, a.QuietFrom, a.QuietTo, a.CallsThrough, a.MentionsThrough, a.AppOff, a.DesktopOff) =
                (quiet, req.QuietFrom, req.QuietTo, req.CallsThrough, req.MentionsThrough, Known(req.AppOff), Known(req.DesktopOff));
            await db.SaveChangesAsync(ct);
            return Results.Ok(View(a));
        });

        // ---------- Browsers that are told when the app is closed ----------
        g.MapGet("/push/key", async (WebPush push, CancellationToken ct) => Results.Ok(new { key = await push.PublicKeyAsync(ct) }));

        g.MapPost("/push", async (PushRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (req.Endpoint is not { Length: <= 1000 } || !WebPush.Allowed(req.Endpoint) || req.Device is not { Length: > 0 and <= 40 }
                || Bytes(req.P256dh) is not { } key || Bytes(req.Auth) is not { } auth || !WebPush.KeysAreValid(key, auth)) return Refs.Invalid("endpoint", "This browser can't get notifications.");
            // One browser belongs to whoever signed in on it last, in any workspace.
            await db.Set<PushDevice>().IgnoreQueryFilters().Where(d => d.Endpoint == req.Endpoint || d.Device == req.Device && d.MemberId == me.Id).ExecuteDeleteAsync(ct);
            // Old ones are dropped, so nobody collects them without end.
            var extra = await db.Set<PushDevice>().Where(d => d.MemberId == me.Id).OrderByDescending(d => d.LastUsedAt).Skip(9).Select(d => d.Id).ToListAsync(ct);
            await db.Set<PushDevice>().Where(d => extra.Contains(d.Id)).ExecuteDeleteAsync(ct);
            db.Add(new PushDevice { MemberId = me.Id, Device = req.Device, Endpoint = req.Endpoint, PublicKey = key, Auth = auth, SessionId = me.SessionId });
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { /* two tabs at the same moment: the other one saved it */ }
            return Results.NoContent();
        }).RequireRateLimiting("chat");

        g.MapDelete("/push/{device}", async (string device, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            await db.Set<PushDevice>().Where(d => d.MemberId == me.Id && d.Device == device).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // Sends a real push, even though the app is open, to show that the whole way works. sent is false when this browser has none.
        g.MapPost("/push/test", async (DeviceRequest req, CurrentMember me, AppDbContext db, WebPush push, CancellationToken ct) =>
        {
            var d = await db.Set<PushDevice>().AsNoTracking().FirstOrDefaultAsync(x => x.MemberId == me.Id && x.Device == req.Device, ct);
            var sent = d is not null && await push.SendAsync(d, new { id = Guid.NewGuid(), kind = "test", group = "other", title = "Notifications work", body = "You'll hear from Project Tracker like this.", link = "/settings/emails", tag = "test" }, "test", false, ct);
            return Results.Ok(new { sent });
        }).RequireRateLimiting("heavy");
    }
}
