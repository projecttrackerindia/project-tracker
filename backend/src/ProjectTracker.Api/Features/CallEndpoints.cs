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
public sealed class GoogleMeet(IHttpClientFactory http, IConfiguration config, AuthOptions auth)
{
    public const string Scope = "https://www.googleapis.com/auth/meetings.space.created";
    private string? ClientId => config["Google:ClientId"];
    private string? ClientSecret => config["Google:ClientSecret"];
    private string Redirect => (config["App:PublicUrl"] ?? "http://localhost:5173").TrimEnd('/') + "/meet/connected";
    public bool Configured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    private string Sign(string text) => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("meet:" + auth.JwtKey), Encoding.UTF8.GetBytes(text)));

    /// <summary>The state names the person who started, so nobody can connect their Google account to someone else.</summary>
    public string State(Guid memberId) { var t = $"{memberId:N}.{DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds()}"; return $"{t}.{Sign(t)}"; }
    public bool StateIsValid(string? state, Guid memberId)
    {
        var p = (state ?? "").Split('.');
        return p.Length == 3 && p[0] == memberId.ToString("N") && long.TryParse(p[1], out var exp) && exp > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign($"{p[0]}.{p[1]}")), Encoding.UTF8.GetBytes(p[2]));
    }

    public string ConsentUrl(Guid memberId) => "https://accounts.google.com/o/oauth2/v2/auth?" + string.Join('&', new Dictionary<string, string>
    {
        ["client_id"] = ClientId!, ["redirect_uri"] = Redirect, ["response_type"] = "code", ["scope"] = Scope,
        ["access_type"] = "offline", ["prompt"] = "consent", ["state"] = State(memberId),
    }.Select(x => $"{x.Key}={Uri.EscapeDataString(x.Value)}"));

    private async Task<JsonElement?> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        form["client_id"] = ClientId!; form["client_secret"] = ClientSecret!;
        using var res = await http.CreateClient("google").PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<JsonElement>(ct) : null;
    }

    private static string? Text(JsonElement? e, string name) => e is { } x && x.TryGetProperty(name, out var v) ? v.GetString() : null;

    public async Task<string?> RefreshTokenForAsync(string code, CancellationToken ct) =>
        Text(await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect }, ct), "refresh_token");

    /// <summary>A new meeting link, or null when the person needs to connect Google again.</summary>
    public async Task<string?> CreateAsync(string refreshToken, CancellationToken ct)
    {
        if (Text(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, ct), "access_token") is not { } access) return null;
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://meet.googleapis.com/v2/spaces") { Content = JsonContent.Create(new { }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var res = await http.CreateClient("google").SendAsync(req, ct);
        return res.IsSuccessStatusCode ? Text(await res.Content.ReadFromJsonAsync<JsonElement>(ct), "meetingUri") : null;
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken ct)
    {
        try { using var _ = await http.CreateClient("google").PostAsync("https://oauth2.googleapis.com/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken }), ct); }
        catch (HttpRequestException) { /* the token is deleted on our side either way */ }
    }
}

public static partial class CallEndpoints
{
    // Only real Meet links, so a "Join" button can never lead anywhere else.
    [GeneratedRegex("^https://meet\\.google\\.com/[a-z]{3}-[a-z]{4}-[a-z]{3}$")]
    private static partial Regex MeetLink();

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        g.MapGet("/meet", async (CurrentMember me, AppDbContext db, GoogleMeet meet, CancellationToken ct) =>
            Results.Ok(new { configured = meet.Configured, connected = meet.Configured && await db.MeetConnections.AnyAsync(c => c.MemberId == me.Id, ct) }));

        g.MapPost("/meet/start", (CurrentMember me, GoogleMeet meet) =>
            meet.Configured ? Results.Ok(new { url = meet.ConsentUrl(me.Id) }) : Results.Problem("Google Meet isn't set up yet.", statusCode: 409));

        g.MapPost("/meet/connect", async (MeetConnectRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, GoogleMeet meet, Audit audit, CancellationToken ct) =>
        {
            if (!meet.Configured || !meet.StateIsValid(req.State, me.Id)) return Results.Problem("That link has expired. Please connect Google again.", statusCode: 400);
            if (await meet.RefreshTokenForAsync(req.Code, ct) is not { } token) return Results.Problem("Google didn't confirm the connection. Please try again.", statusCode: 400);
            var box = await cipher.EncryptAsync(me.WorkspaceId, token, ct);
            if (await db.MeetConnections.FirstOrDefaultAsync(c => c.MemberId == me.Id, ct) is { } old) old.RefreshTokenCipher = box;
            else db.MeetConnections.Add(new MeetConnection { MemberId = me.Id, RefreshTokenCipher = box });
            audit.Log(me.UserId, "meet.connected", "Member", me.Id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        g.MapDelete("/meet", async (CurrentMember me, AppDbContext db, IFieldCipher cipher, GoogleMeet meet, Audit audit, CancellationToken ct) =>
        {
            if (await db.MeetConnections.FirstOrDefaultAsync(c => c.MemberId == me.Id, ct) is { } c)
            {
                await meet.RevokeAsync(await cipher.DecryptAsync(c.WorkspaceId, c.RefreshTokenCipher, ct), ct);
                db.MeetConnections.Remove(c);
                audit.Log(me.UserId, "meet.disconnected", "Member", me.Id);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });

        // Starts a call in a direct or project chat: with a pasted Meet link, or a new one made through the caller's Google account.
        g.MapPost("/conversations/{id:guid}/call", async (Guid id, CallRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, GoogleMeet meet,
            Notifier notify, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            var conv = await db.Conversations.Include(c => c.Members).FirstOrDefaultAsync(c => c.Id == id, ct);
            if (conv is null || conv.Members.All(m => m.MemberId != me.Id)) return Results.NotFound();
            if (me.Refuse(Perm.Calls) is { } no) return no;
            string? url;
            if (req.Url is { Length: > 0 } given)
            {
                url = given.Trim().Split('?')[0].TrimEnd('/');
                if (!url.Contains("://")) url = "https://" + url;
                if (!MeetLink().IsMatch(url)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["url"] = ["Paste a Google Meet link, like https://meet.google.com/abc-defg-hij."] });
            }
            else
            {
                var c = meet.Configured ? await db.MeetConnections.FirstOrDefaultAsync(x => x.MemberId == me.Id, ct) : null;
                if (c is null) return Results.Problem("Connect Google first, or paste a Meet link.", statusCode: 409, title: "MEET_CONNECT");
                url = await meet.CreateAsync(await cipher.DecryptAsync(c.WorkspaceId, c.RefreshTokenCipher, ct), ct);
                if (url is null || !MeetLink().IsMatch(url)) return Results.Problem("Google couldn't start the call. Connect Google again, or paste a Meet link.", statusCode: 409, title: "MEET_CONNECT");
            }

            var msg = new Message { ConversationId = id, AuthorMemberId = me.Id, BodyCipher = await cipher.EncryptAsync(me.WorkspaceId, "", ct),
                CallUrlCipher = await cipher.EncryptAsync(me.WorkspaceId, url, ct) };
            db.Messages.Add(msg);
            conv.Members.First(m => m.MemberId == me.Id).LastReadAt = DateTimeOffset.UtcNow;
            var author = await db.Members.Where(m => m.Id == me.Id).Select(m => m.User!.Name).FirstAsync(ct);
            var where = conv.Kind == ConversationKind.Project ? " in " + (await db.Projects.Where(p => p.Id == conv.ProjectId).Select(p => p.Name).FirstOrDefaultAsync(ct) ?? PeopleEndpoints.GroupName(conv)) : "";
            var sees = conv.ProjectId is { } cp ? await ProjectAccess.WhoSeesAsync(db, cp, ct) : null;
            foreach (var m in conv.Members.Where(m => m.MemberId != me.Id && sees?.Contains(m.MemberId) != false))
                await notify.NotifyAsync(m.MemberId, "message", $"{author} started a call{where}", "", $"/messages?c={id}", ct: ct);
            await db.SaveChangesAsync(ct);
            var dto = (await PeopleEndpoints.ToDtos([msg], db, cipher, ct))[0];
            await hub.Clients.Group(id.ToString()).SendAsync("message", dto, ct);
            return Results.Ok(dto);
        }).RequireRateLimiting("heavy");
    }
}
