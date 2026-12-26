using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record CallRequest(string? Url);
public record MeetConnectRequest(string Code, string State);

/// <summary>Talks to Google. The only permission asked for is creating meeting links; never calendars, contacts or mail.</summary>
public sealed class GoogleMeet(IHttpClientFactory http, IConfiguration config, AuthOptions auth, IHostEnvironment env)
{
    // Another address is accepted only on a developer's machine, for the tests' stand-in for Google.
    private string Base(string key, string real) => env.IsDevelopment() && config[$"Google:{key}"] is { Length: > 0 } fake ? fake.TrimEnd('/') : real;
    private string AuthBase => Base("AuthBase", "https://accounts.google.com");
    private string TokenBase => Base("TokenBase", "https://oauth2.googleapis.com");
    private string MeetBase => Base("MeetBase", "https://meet.googleapis.com");

    public const string Scope = "https://www.googleapis.com/auth/meetings.space.created";
    private string? ClientId => config["Google:ClientId"];
    private string? ClientSecret => config["Google:ClientSecret"];
    private string Redirect => (config["App:PublicUrl"] ?? "http://localhost:5173").TrimEnd('/') + "/meet/connected";
    public bool Configured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    private string Sign(string text) => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("meet:" + auth.JwtKey), Encoding.UTF8.GetBytes(text)));

    /// <summary>The state names who started and what for, so nobody can connect their Google account to someone else.</summary>
    public string State(string who) { var t = $"{who}.{DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds()}"; return $"{t}.{Sign(t)}"; }
    public bool StateIsValid(string? state, string who)
    {
        var p = (state ?? "").Split('.');
        return p.Length == 3 && p[0] == who && long.TryParse(p[1], out var exp) && exp > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign($"{p[0]}.{p[1]}")), Encoding.UTF8.GetBytes(p[2]));
    }

    public string ConsentUrl(string who) => AuthBase + "/o/oauth2/v2/auth?" + string.Join('&', new Dictionary<string, string>
    {
        ["client_id"] = ClientId!, ["redirect_uri"] = Redirect, ["response_type"] = "code", ["scope"] = Scope,
        ["access_type"] = "offline", ["prompt"] = "consent", ["state"] = State(who),
    }.Select(x => $"{x.Key}={Uri.EscapeDataString(x.Value)}"));

    private async Task<(JsonElement? Body, HttpStatusCode Status)> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        form["client_id"] = ClientId!; form["client_secret"] = ClientSecret!;
        using var res = await http.CreateClient("google").PostAsync(TokenBase + "/token", new FormUrlEncodedContent(form), ct);
        return (res.StatusCode < HttpStatusCode.InternalServerError ? await res.Content.ReadFromJsonAsync<JsonElement>(ct) : null, res.StatusCode);
    }

    private static string? Text(JsonElement? e, string name) => e is { } x && x.TryGetProperty(name, out var v) ? v.GetString() : null;

    private static bool Trouble(Exception ex, CancellationToken ct) => ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    public async Task<string?> RefreshTokenForAsync(string code, CancellationToken ct)
    {
        try { return Text((await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect }, ct)).Body, "refresh_token"); }
        catch (Exception ex) when (Trouble(ex, ct)) { return null; }
    }

    /// <summary>A new meeting that anyone with the link can enter without waiting to be let in.</summary>
    public async Task<NewMeeting> CreateAsync(string refreshToken, CancellationToken ct)
    {
        try
        {
            var (token, status) = await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, ct);
            if (Text(token, "access_token") is not { } access)
                return new(null, false, Text(token, "error") == "invalid_grant" ? MeetProblem.Reconnect : status is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError ? MeetProblem.Busy : MeetProblem.Refused);
            using var req = new HttpRequestMessage(HttpMethod.Post, MeetBase + "/v2/spaces") { Content = JsonContent.Create(new { config = new { accessType = "OPEN" } }) };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var res = await http.CreateClient("google").SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return new(null, false, res.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError ? MeetProblem.Busy : MeetProblem.Refused);
            var space = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
            // Only a real Meet link, so a "Join" button can never lead anywhere else.
            return Text(space, "meetingUri") is { } url && MeetLinks.Real().IsMatch(url)
                ? new(url, space.TryGetProperty("config", out var c) && Text(c, "accessType") == "OPEN", MeetProblem.None) : new(null, false, MeetProblem.Refused);
        }
        catch (Exception ex) when (Trouble(ex, ct)) { return new(null, false, MeetProblem.Busy); }
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken ct)
    {
        try { using var _ = await http.CreateClient("google").PostAsync(TokenBase + "/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken }), ct); }
        catch (Exception ex) when (Trouble(ex, ct)) { /* the token is deleted on our side either way */ }
    }
}

public enum MeetProblem { None, Reconnect, Refused, Busy }
public sealed record NewMeeting(string? Url, bool Open, MeetProblem Problem);

public static partial class MeetLinks
{
    [GeneratedRegex("^https://meet\\.google\\.com/[a-z]{3}-[a-z]{4}-[a-z]{3}\\z")]
    public static partial Regex Real();
}

/// <summary>
/// The one Google account that hosts everybody's calls. It is connected in the owner admin panel (its key is kept encrypted among
/// the platform settings) or given to the server as Google:HostRefreshToken.
/// </summary>
public sealed class MeetHost(AppDbContext db, IKeyWrapper keys, GoogleMeet meet, IConfiguration config)
{
    private const string Key = "meet.host";
    private static readonly byte[] Aad = Encoding.UTF8.GetBytes("platform:" + Key);
    /// <summary>Problem is "" while it works, else Reconnect or Refused.</summary>
    public sealed record Saved(string Cipher, Guid ByUserId, DateTimeOffset At, string Problem = "");

    private string? FromConfig => config["Google:HostRefreshToken"] is { Length: > 0 } t ? t : null;
    public async Task<Saved?> SavedAsync(CancellationToken ct) =>
        await db.PlatformSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } v ? JsonSerializer.Deserialize<Saved>(v) : null;

    public async Task<bool> ReadyAsync(CancellationToken ct) => meet.Configured && (await SavedAsync(ct) is { } s ? s.Problem == "" : FromConfig is not null);

    public async Task<object> ViewAsync(CancellationToken ct)
    {
        var s = await SavedAsync(ct);
        return new
        {
            configured = meet.Configured, source = s is not null ? "panel" : FromConfig is not null ? "server" : "none", ready = await ReadyAsync(ct), problem = s?.Problem ?? "",
            connectedAt = s?.At, connectedBy = s is null ? null : await db.Users.Where(u => u.Id == s.ByUserId).Select(u => u.Email).FirstOrDefaultAsync(ct),
        };
    }

    private async Task WriteAsync(string value, CancellationToken ct)
    {
        if (await db.PlatformSettings.FindAsync([Key], ct) is { } row) row.Value = value; else db.PlatformSettings.Add(new PlatformSetting { Key = Key, Value = value });
    }
    private async Task<string> OpenAsync(Saved s, CancellationToken ct) => Encoding.UTF8.GetString(await keys.UnwrapAsync(Convert.FromBase64String(s.Cipher), Aad, ct));

    /// <summary>Caller saves changes.</summary>
    public async Task ConnectAsync(string refreshToken, Guid byUserId, CancellationToken ct) =>
        await WriteAsync(JsonSerializer.Serialize(new Saved(Convert.ToBase64String(await keys.WrapAsync(Encoding.UTF8.GetBytes(refreshToken), Aad, ct)), byUserId, DateTimeOffset.UtcNow)), ct);

    /// <summary>Caller saves changes.</summary>
    public async Task DisconnectAsync(CancellationToken ct)
    {
        if (await SavedAsync(ct) is not { } s) return;
        await meet.RevokeAsync(await OpenAsync(s, ct), ct);
        await WriteAsync("", ct);
    }

    /// <summary>Null when no host is connected. A lasting problem is remembered, so the admin panel can say so. Caller saves changes.</summary>
    public async Task<NewMeeting?> CreateAsync(CancellationToken ct)
    {
        if (!meet.Configured) return null;
        var s = await SavedAsync(ct);
        if ((s is null ? FromConfig : await OpenAsync(s, ct)) is not { } token) return null;
        var made = await meet.CreateAsync(token, ct);
        var problem = made.Problem is MeetProblem.Reconnect or MeetProblem.Refused ? made.Problem.ToString() : "";
        if (s is not null && made.Problem != MeetProblem.Busy && s.Problem != problem) await WriteAsync(JsonSerializer.Serialize(s with { Problem = problem }), ct);
        return made;
    }
}

public static class CallEndpoints
{
    private static string Who(CurrentMember me) => me.Id.ToString("N");
    private static string HostWho(CurrentOwner me) => "host-" + me.UserId.ToString("N");
    /// <summary>A second press within this time joins the call that has just begun, instead of starting another.</summary>
    private static readonly TimeSpan JustStarted = TimeSpan.FromMinutes(2);
    public const string GroupPrefix = "member:";

    /// <summary>The account that hosts calls. <paramref name="g"/> already lets in only the people who run the product.</summary>
    public static void MapHost(RouteGroupBuilder g)
    {
        g.MapGet("/meet", async (MeetHost host, CancellationToken ct) => Results.Ok(await host.ViewAsync(ct)));
        g.MapPost("/meet/start", (CurrentOwner me, GoogleMeet meet) =>
            meet.Configured ? Results.Ok(new { url = meet.ConsentUrl(HostWho(me)) }) : Results.Problem("The Google client isn't on the server yet.", statusCode: 409)).RequireRateLimiting("heavy");
        g.MapPost("/meet/connect", async (MeetConnectRequest req, CurrentOwner me, AppDbContext db, GoogleMeet meet, MeetHost host, CancellationToken ct) =>
        {
            if (!meet.Configured || !meet.StateIsValid(req.State, HostWho(me))) return Results.Problem("That link has expired. Please connect Google again.", statusCode: 400);
            if (await meet.RefreshTokenForAsync(req.Code, ct) is not { } token) return Results.Problem("Google didn't confirm the connection. Please try again.", statusCode: 400);
            await host.ConnectAsync(token, me.UserId, ct);
            PlatformEndpoints.Log(db, me, "platform.meet_connected", null, "");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");
        g.MapPost("/meet/test", async (AppDbContext db, MeetHost host, CancellationToken ct) =>
        {
            var made = await host.CreateAsync(ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { url = made?.Url, open = made?.Open ?? false, problem = made is null ? "NotConnected" : made.Problem == MeetProblem.None ? "" : made.Problem.ToString() });
        }).RequireRateLimiting("heavy");
        g.MapDelete("/meet", async (CurrentOwner me, AppDbContext db, MeetHost host, CancellationToken ct) =>
        {
            await host.DisconnectAsync(ct);
            PlatformEndpoints.Log(db, me, "platform.meet_disconnected", null, "");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        g.MapGet("/meet", async (CurrentMember me, AppDbContext db, GoogleMeet meet, MeetHost host, CancellationToken ct) =>
        {
            var connected = meet.Configured && await db.MeetConnections.AnyAsync(c => c.MemberId == me.Id, ct);
            // ready: one press starts a call. connected: through the person's own Google account.
            return Results.Ok(new { configured = meet.Configured, connected, ready = connected || await host.ReadyAsync(ct) });
        });

        g.MapPost("/meet/start", (CurrentMember me, GoogleMeet meet) =>
            meet.Configured ? Results.Ok(new { url = meet.ConsentUrl(Who(me)) }) : Results.Problem("Google Meet isn't set up yet.", statusCode: 409));

        g.MapPost("/meet/connect", async (MeetConnectRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, GoogleMeet meet, Audit audit, CancellationToken ct) =>
        {
            if (!meet.Configured || !meet.StateIsValid(req.State, Who(me))) return Results.Problem("That link has expired. Please connect Google again.", statusCode: 400);
            if (await meet.RefreshTokenForAsync(req.Code, ct) is not { } token) return Results.Problem("Google didn't confirm the connection. Please try again.", statusCode: 400);
            var box = await cipher.EncryptAsync(me.WorkspaceId, token, ct);
            if (await db.MeetConnections.FirstOrDefaultAsync(c => c.MemberId == me.Id, ct) is { } old) old.RefreshTokenCipher = box;
            else db.MeetConnections.Add(new MeetConnection { MemberId = me.Id, RefreshTokenCipher = box });
            audit.Log(me.UserId, "meet.connected", "Member", me.Id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        g.MapDelete("/meet", async (CurrentMember me, AppDbContext db, IFieldCipher cipher, GoogleMeet meet, MeetHost host, Audit audit, CancellationToken ct) =>
        {
            if (await db.MeetConnections.FirstOrDefaultAsync(c => c.MemberId == me.Id, ct) is { } c)
            {
                // Google revokes everything the account gave this app. The host may be the same Google account, and we can't tell: then ours is only erased here.
                if (await host.SavedAsync(ct) is null) await meet.RevokeAsync(await cipher.DecryptAsync(c.WorkspaceId, c.RefreshTokenCipher, ct), ct);
                db.MeetConnections.Remove(c);
                audit.Log(me.UserId, "meet.disconnected", "Member", me.Id);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });

        // Starts a call in a direct or project chat: with a pasted Meet link, or a new meeting made by the caller's own Google account, else by the platform's host.
        g.MapPost("/conversations/{id:guid}/call", async (Guid id, CallRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, GoogleMeet meet, MeetHost host,
            Notifier notify, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            var conv = await db.Conversations.Include(c => c.Members).FirstOrDefaultAsync(c => c.Id == id, ct);
            if (conv is null || conv.Members.All(m => m.MemberId != me.Id)) return Results.NotFound();
            if (me.Refuse(Perm.Calls) is { } no) return no;
            if (await SafetyEndpoints.RefuseAsync(db, conv, me, ct) is { } shut) return shut;
            string? url;
            if (req.Url is { Length: > 0 } given)
            {
                url = given.Trim().Split('?')[0].TrimEnd('/');
                if (!url.Contains("://")) url = "https://" + url;
                if (!MeetLinks.Real().IsMatch(url)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["url"] = ["Paste a Google Meet link, like https://meet.google.com/abc-defg-hij."] });
            }
            else
            {
                var own = meet.Configured ? await db.MeetConnections.FirstOrDefaultAsync(x => x.MemberId == me.Id, ct) : null;
                if (own is not null || await host.ReadyAsync(ct))
                {
                    var since = DateTimeOffset.UtcNow - JustStarted;
                    if (await db.Messages.AsNoTracking().Where(m => m.ConversationId == id && m.CallUrlCipher != null && m.DeletedAt == null && m.CreatedAt > since).OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct) is { } begun)
                        return Results.Ok((await PeopleEndpoints.ToDtos([begun], db, cipher, ct))[0]);
                }
                var made = own is null ? null : await meet.CreateAsync(await cipher.DecryptAsync(own.WorkspaceId, own.RefreshTokenCipher, ct), ct);
                if (made?.Url is null) { made = await host.CreateAsync(ct) ?? made; await db.SaveChangesAsync(ct); }
                url = made?.Url;
                if (url is null) return Results.Problem(made?.Problem == MeetProblem.Busy ? "Google is busy right now. Try again in a minute, or paste a Meet link." : "Start in Google Meet and paste the link.", statusCode: 409, title: "MEET_CONNECT");
            }

            var msg = new Message { ConversationId = id, AuthorMemberId = me.Id, BodyCipher = await cipher.EncryptAsync(me.WorkspaceId, "", ct),
                CallUrlCipher = await cipher.EncryptAsync(me.WorkspaceId, url, ct) };
            db.Messages.Add(msg);
            var author = await db.Members.Where(m => m.Id == me.Id).Select(m => m.User!.Name).FirstAsync(ct);
            var where = conv.Kind == ConversationKind.Project ? " in " + (await db.Projects.Where(p => p.Id == conv.ProjectId).Select(p => p.Name).FirstOrDefaultAsync(ct) ?? PeopleEndpoints.GroupName(conv)) : "";
            var sees = conv.ProjectId is { } cp ? await ProjectAccess.WhoSeesAsync(db, cp, ct) : null;
            var off = conv.Members.Where(m => ChatRules.Level(m, conv, DateTimeOffset.UtcNow) == ChatAlerts.Off).Select(m => m.MemberId).Union(await SafetyEndpoints.DeafToAsync(db, me.Id, ct)).ToHashSet(); // muted: the call is in the chat, and rings nobody
            foreach (var m in conv.Members.Where(m => m.MemberId != me.Id && !off.Contains(m.MemberId) && sees?.Contains(m.MemberId) != false))
                await notify.NotifyAsync(m.MemberId, "message", $"{author} started a call{where}", "", $"/messages?c={id}", about: new(Chat: id), ct: ct);
            await db.SaveChangesAsync(ct);
            var dto = (await PeopleEndpoints.ToDtos([msg], db, cipher, ct))[0];
            await hub.Clients.Group(id.ToString()).SendAsync("message", dto, ct);
            // Rings on whatever page the others have open.
            var others = conv.Members.Where(m => m.MemberId != me.Id && sees?.Contains(m.MemberId) != false).Select(m => m.MemberId).ToList();
            var loud = others.Except(off).ToList();
            var ring = await db.Members.Where(m => loud.Contains(m.Id) && m.Status == MemberStatus.Active).Select(m => GroupPrefix + m.Id).ToListAsync(ct);
            await hub.Clients.Groups(ring).SendAsync("call", new { id = msg.Id, conversationId = id, from = author, chat = conv.Kind == ConversationKind.Project ? where[4..] : "", url }, ct);
            await Receipts.AnnounceAsync(hub, msg, others, ct);
            return Results.Ok(dto);
        }).RequireRateLimiting("heavy");
    }
}
