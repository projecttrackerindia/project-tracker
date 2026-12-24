using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Tests;

/// <summary>A passkey in software: does what a phone or Windows Hello does.</summary>
public sealed class SoftKey(string origin = "http://localhost:5173", string host = "localhost")
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public byte[] Id { get; } = RandomNumberGenerator.GetBytes(32);
    public uint Count { get; set; }
    public bool Verified { get; set; } = true;
    private byte Flags => (byte)(0x01 | (Verified ? 0x04 : 0));
    private static string B(byte[] b) => Base64UrlEncoder.Encode(b);
    private byte[] Client(string type, JsonElement asked) => JsonSerializer.SerializeToUtf8Bytes(new { type, challenge = asked.GetProperty("challenge").GetString(), origin, crossOrigin = false });
    private byte[] Head(byte flags) { var b = new byte[37]; SHA256.HashData(Encoding.UTF8.GetBytes(host)).CopyTo(b, 0); b[32] = flags; BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(33), ++Count); return b; }

    public object Make(JsonElement asked)
    {
        var p = _key.ExportParameters(false).Q; var cose = new CborWriter(CborConformanceMode.Ctap2Canonical);
        cose.WriteStartMap(5); cose.WriteInt32(1); cose.WriteInt32(2); cose.WriteInt32(3); cose.WriteInt32(-7); cose.WriteInt32(-1); cose.WriteInt32(1); cose.WriteInt32(-2); cose.WriteByteString(p.X!); cose.WriteInt32(-3); cose.WriteByteString(p.Y!); cose.WriteEndMap();
        byte[] data = [.. Head((byte)(Flags | 0x40)), .. new byte[16], 0, (byte)Id.Length, .. Id, .. cose.Encode()];
        var a = new CborWriter(CborConformanceMode.Ctap2Canonical);
        a.WriteStartMap(3); a.WriteTextString("fmt"); a.WriteTextString("none"); a.WriteTextString("attStmt"); a.WriteStartMap(0); a.WriteEndMap(); a.WriteTextString("authData"); a.WriteByteString(data); a.WriteEndMap();
        return new { id = B(Id), rawId = B(Id), type = "public-key", clientExtensionResults = new { }, response = new { attestationObject = B(a.Encode()), clientDataJSON = B(Client("webauthn.create", asked)), transports = new[] { "internal" } } };
    }
    public object Sign(JsonElement asked)
    {
        var head = Head(Flags); var client = Client("webauthn.get", asked);
        var sig = _key.SignData([.. head, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return new { id = B(Id), rawId = B(Id), type = "public-key", clientExtensionResults = new { }, response = new { authenticatorData = B(head), clientDataJSON = B(client), signature = B(sig), userHandle = (string?)null } };
    }
}

public static class OwnerSignIn
{
    /// <summary>The emailed code only.</summary>
    public static async Task<HttpClient> CodeAsync(WebApplicationFactory<Program> app, string email)
    {
        var http = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        http.DefaultRequestHeaders.Add("X-Owner", "1");
        (await http.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        using var scope = app.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var html = await db.OutboxEmails.Where(e => e.To == email && e.Subject.Contains("code") && e.HtmlBody.Contains("letter-spacing:8px")).OrderByDescending(e => e.CreatedAt).Select(e => e.HtmlBody).FirstAsync();
        var res = await http.PostAsJsonAsync("/api/auth/verify", new { email, code = Regex.Match(html, @"letter-spacing:8px"">([^<]+)<").Groups[1].Value });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode); Assert.Contains("OWNER_ACCOUNT", await res.Content.ReadAsStringAsync());
        return http;
    }
    public static async Task<string> KeyAsync(WebApplicationFactory<Program> app, bool reset = false) { using var s = app.Services.CreateScope(); return await s.ServiceProvider.GetRequiredService<OwnerAuth>().MakeSetupKeyAsync(reset, default); }
    public static async Task<JsonElement> Body(HttpResponseMessage r) { var t = await r.Content.ReadAsStringAsync(); Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {t}"); return t.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(t); }
    public static async Task<string> StateAsync(HttpClient h) => (await Body(await h.GetAsync("/api/platform/session"))).GetProperty("state").GetString()!;
    public static async Task<HttpResponseMessage> UseAsync(HttpClient h, SoftKey k) => await h.PostAsJsonAsync("/api/platform/session/use", new { answer = k.Sign(await Body(await h.PostAsync("/api/platform/session/ask", null))) });
    public static async Task<HttpResponseMessage> AddAsync(HttpClient h, SoftKey k) => await h.PostAsJsonAsync("/api/platform/session/passkeys", new { answer = k.Make(await Body(await h.PostAsync("/api/platform/session/passkeys/ask", null))), name = "Test" });

    /// <summary>All the way in. The first time it sets up the passkey, with a key from the server.</summary>
    public static async Task<HttpClient> InAsync(WebApplicationFactory<Program> app, string email, SoftKey? key = null)
    {
        var http = await CodeAsync(app, email);
        if (key is { Count: > 0 }) { await Body(await UseAsync(http, key)); return http; }
        await Body(await http.PostAsJsonAsync("/api/platform/session/setup", new { code = await KeyAsync(app) }));
        await Body(await AddAsync(http, key ?? new SoftKey()));
        return http;
    }
}

/// <summary>The owner's console: who gets in, and who doesn't.</summary>
public sealed class OwnerTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string Boss = "boss@pt.in";
    private sealed class Ahead : TimeProvider { public TimeSpan By; public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + By; }
    private readonly Ahead clock = new();
    private WebApplicationFactory<Program> app = null!;
    public async Task InitializeAsync()
    {
        app = factory.WithWebHostBuilder(b => { b.UseSetting("Platform:Admins", Boss); b.UseSetting("Auth:CodesPerWindow", "100"); b.ConfigureServices(s => s.AddSingleton<TimeProvider>(clock)); });
        await factory.ResetDatabaseAsync();
    }
    public Task DisposeAsync() => Task.CompletedTask;
    private static async Task Is(HttpStatusCode want, Task<HttpResponseMessage> res) { var r = await res; Assert.True(want == r.StatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}"); }
    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> f) { using var s = app.Services.CreateScope(); return await f(s.ServiceProvider.GetRequiredService<AppDbContext>()); }

    [Fact]
    public async Task The_mailbox_alone_opens_nothing_and_cannot_add_a_passkey()
    {
        var thief = await OwnerSignIn.CodeAsync(app, Boss);
        Assert.Equal("key", await OwnerSignIn.StateAsync(thief));
        foreach (var path in new[] { "overview", "workspaces", "users", "payments", "payments.csv", "audit", "settings", "meet", "security", "privacy-requests" }) await Is(HttpStatusCode.Unauthorized, thief.GetAsync("/api/platform/" + path));
        await Is(HttpStatusCode.Unauthorized, thief.PutAsJsonAsync("/api/platform/settings", new { signUpsOpen = false }));
        await Is(HttpStatusCode.NotFound, thief.PostAsync("/api/platform/session/passkeys/ask", null));
        await Is(HttpStatusCode.NotFound, thief.PostAsJsonAsync("/api/platform/session/passkeys", new { answer = new { }, name = "x" }));
        await Is(HttpStatusCode.BadRequest, thief.PostAsJsonAsync("/api/platform/session/setup", new { code = "AAAA-BBBB-CCCC-DDDD-EEEE" }));
        await Is(HttpStatusCode.BadRequest, thief.PostAsJsonAsync("/api/platform/session/recover", new { code = "AAAA-BBBB-CCCC-DDDD" }));
        await Is(HttpStatusCode.BadRequest, thief.PostAsync("/api/platform/session/ask", null));
        await Is(HttpStatusCode.Unauthorized, thief.GetAsync("/api/me")); // and it is no member either
        Assert.Equal(0, await Db(db => db.Workspaces.CountAsync()));
    }

    [Fact]
    public async Task With_a_passkey_it_opens_and_only_that_passkey_does()
    {
        var key = new SoftKey(); var a = await OwnerSignIn.InAsync(app, Boss, key);
        await Is(HttpStatusCode.OK, a.GetAsync("/api/platform/overview"));
        var b = await OwnerSignIn.CodeAsync(app, Boss);
        Assert.Equal("passkey", await OwnerSignIn.StateAsync(b));
        await Is(HttpStatusCode.BadRequest, OwnerSignIn.UseAsync(b, new SoftKey()));                       // someone else's
        await Is(HttpStatusCode.Unauthorized, b.GetAsync("/api/platform/overview"));
        key.Verified = false; await Is(HttpStatusCode.BadRequest, OwnerSignIn.UseAsync(b, key)); key.Verified = true; // touched, but no finger, face or PIN
        var asked = await OwnerSignIn.Body(await b.PostAsync("/api/platform/session/ask", null)); var answer = new { answer = key.Sign(asked) };
        await Is(HttpStatusCode.NoContent, b.PostAsJsonAsync("/api/platform/session/use", answer));
        await Is(HttpStatusCode.BadRequest, b.PostAsJsonAsync("/api/platform/session/use", answer));       // the same answer again
        await Is(HttpStatusCode.OK, b.GetAsync("/api/platform/overview"));
        // A page that only looks like ours gets an answer that is worth nothing here.
        var c = await OwnerSignIn.CodeAsync(app, Boss); var asked2 = await OwnerSignIn.Body(await c.PostAsync("/api/platform/session/ask", null));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/platform/session/use", new { answer = new SoftKey("https://project-tracker.example", "project-tracker.example").Sign(asked2) })).StatusCode);
    }

    [Fact]
    public async Task Nobody_else_learns_that_it_exists()
    {
        var c = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await Is(HttpStatusCode.NotFound, c.GetAsync("/api/platform/overview"));
        c.DefaultRequestHeaders.Add("X-Owner", "1"); await Is(HttpStatusCode.NotFound, c.GetAsync("/api/platform/overview")); await Is(HttpStatusCode.NotFound, c.GetAsync("/api/platform/session"));
        c.DefaultRequestHeaders.Add("Cookie", "pt_owner=" + new string('A', 43)); await Is(HttpStatusCode.Unauthorized, c.GetAsync("/api/platform/overview"));
        // Another site can make the browser send a request, but not this header.
        var boss = await OwnerSignIn.InAsync(app, Boss); boss.DefaultRequestHeaders.Remove("X-Owner");
        await Is(HttpStatusCode.NotFound, boss.PutAsJsonAsync("/api/platform/settings", new { signUpsOpen = false }));
    }

    [Fact]
    public async Task It_ends_by_itself_and_changes_need_a_fresh_passkey()
    {
        var key = new SoftKey(); var a = await OwnerSignIn.InAsync(app, Boss, key); var settings = new { signUpsOpen = true, announcement = "" };
        await Is(HttpStatusCode.NoContent, a.PutAsJsonAsync("/api/platform/settings", settings));
        clock.By = TimeSpan.FromMinutes(11);
        await Is(HttpStatusCode.OK, a.GetAsync("/api/platform/overview"));
        await Is(HttpStatusCode.Forbidden, a.PutAsJsonAsync("/api/platform/settings", settings)); await Is(HttpStatusCode.Forbidden, a.GetAsync("/api/platform/payments.csv")); await Is(HttpStatusCode.Forbidden, a.PostAsync("/api/platform/session/passkeys/ask", null));
        await Is(HttpStatusCode.NoContent, OwnerSignIn.UseAsync(a, key)); await Is(HttpStatusCode.NoContent, a.PutAsJsonAsync("/api/platform/settings", settings));
        clock.By = TimeSpan.FromMinutes(45); await Is(HttpStatusCode.Unauthorized, a.GetAsync("/api/platform/overview")); // half an hour without use
        var b = await OwnerSignIn.InAsync(app, Boss, key);
        for (var i = 1; i <= 24; i++) { clock.By = TimeSpan.FromMinutes(45 + i * 29); Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/api/platform/settings")).StatusCode); }
        clock.By = TimeSpan.FromMinutes(45 + 12 * 60 + 1); await Is(HttpStatusCode.Unauthorized, b.GetAsync("/api/platform/settings")); // twelve hours at most
    }

    [Fact]
    public async Task Signing_out_works_at_once_and_an_early_cookie_is_worth_nothing()
    {
        var key = new SoftKey(); var a = await OwnerSignIn.InAsync(app, Boss, key); var b = await OwnerSignIn.InAsync(app, Boss, key);
        await Is(HttpStatusCode.NoContent, a.PostAsync("/api/platform/security/end-others", null));
        await Is(HttpStatusCode.Unauthorized, b.GetAsync("/api/platform/overview")); await Is(HttpStatusCode.OK, a.GetAsync("/api/platform/overview"));
        await Is(HttpStatusCode.NoContent, a.PostAsync("/api/platform/session/sign-out", null)); await Is(HttpStatusCode.NotFound, a.GetAsync("/api/platform/overview"));
        // The cookie from before the passkey doesn't become a key to the console.
        var raw = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var c = await OwnerSignIn.CodeAsync(app, Boss); var before = await Db(db => db.Set<OwnerSession>().OrderByDescending(s => s.CreatedAt).Select(s => s.TokenHash).FirstAsync());
        await Is(HttpStatusCode.NoContent, OwnerSignIn.UseAsync(c, key));
        Assert.False(await Db(db => db.Set<OwnerSession>().AnyAsync(s => s.TokenHash == before)));
    }

    [Fact]
    public async Task Recovery_codes_and_the_servers_key_work_once()
    {
        var http = await OwnerSignIn.CodeAsync(app, Boss); var setup = await OwnerSignIn.KeyAsync(app);
        await Is(HttpStatusCode.NoContent, http.PostAsJsonAsync("/api/platform/session/setup", new { code = setup.ToLowerInvariant() }));
        var codes = (await OwnerSignIn.Body(await OwnerSignIn.AddAsync(http, new SoftKey()))).GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(10, codes.Distinct().Count());
        var b = await OwnerSignIn.CodeAsync(app, Boss);
        await Is(HttpStatusCode.BadRequest, b.PostAsJsonAsync("/api/platform/session/setup", new { code = setup }));
        await Is(HttpStatusCode.NoContent, b.PostAsJsonAsync("/api/platform/session/recover", new { code = codes[3] })); await Is(HttpStatusCode.OK, b.GetAsync("/api/platform/overview"));
        var c = await OwnerSignIn.CodeAsync(app, Boss); await Is(HttpStatusCode.BadRequest, c.PostAsJsonAsync("/api/platform/session/recover", new { code = codes[3] }));
        Assert.True(await Db(db => db.OutboxEmails.AnyAsync(e => e.To == Boss && e.Subject.Contains("recovery code was used"))));
        // Too late: a key from the server lasts a quarter of an hour.
        var late = await OwnerSignIn.KeyAsync(app); clock.By = TimeSpan.FromMinutes(14); var d = await OwnerSignIn.CodeAsync(app, Boss); clock.By = TimeSpan.FromMinutes(16);
        await Is(HttpStatusCode.BadRequest, d.PostAsJsonAsync("/api/platform/session/setup", new { code = late }));
        // A reset from the server ends everything there was.
        await OwnerSignIn.KeyAsync(app, reset: true); await Is(HttpStatusCode.Unauthorized, b.GetAsync("/api/platform/overview"));
        Assert.Equal(0, await Db(db => db.Set<OwnerPasskey>().CountAsync()));
    }

    [Fact]
    public async Task The_last_passkey_stays_and_the_page_names_who_may_open_it()
    {
        var a = await OwnerSignIn.InAsync(app, Boss); var s = await OwnerSignIn.Body(await a.GetAsync("/api/platform/security"));
        Assert.Equal([Boss], s.GetProperty("admins").EnumerateArray().Select(x => x.GetString()!).ToArray()); Assert.Equal(10, s.GetProperty("recoveryCodesLeft").GetInt32());
        var first = s.GetProperty("passkeys")[0].GetProperty("id").GetGuid();
        await Is(HttpStatusCode.Conflict, a.DeleteAsync($"/api/platform/security/passkeys/{first}"));
        Assert.Empty((await OwnerSignIn.Body(await OwnerSignIn.AddAsync(a, new SoftKey()))).GetProperty("recoveryCodes").EnumerateArray());
        await Is(HttpStatusCode.NoContent, a.DeleteAsync($"/api/platform/security/passkeys/{first}"));
    }

    [Fact]
    public async Task Support_can_free_someone_who_lost_the_phone_and_they_are_told()
    {
        var a = await OwnerSignIn.InAsync(app, Boss); var id = Guid.NewGuid();
        await Db(async db => { db.Users.Add(new User { Id = id, Email = "p@acme.in", Name = "Priya" }); db.SecondSteps.Add(new SecondStep { UserId = id, SecretWrapped = [1], ConfirmedAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow }); return await db.SaveChangesAsync(); });
        Assert.True((await OwnerSignIn.Body(await a.GetAsync("/api/platform/users?q=priya")))[0].GetProperty("secondStep").GetBoolean());
        await Is(HttpStatusCode.NoContent, a.PostAsync($"/api/platform/users/{id}/second-step/remove", null)); await Is(HttpStatusCode.NotFound, a.PostAsync($"/api/platform/users/{id}/second-step/remove", null));
        Assert.True(await Db(db => db.OutboxEmails.AnyAsync(e => e.To == "p@acme.in" && e.Subject.Contains("Support removed"))));
    }

    [Fact]
    public void Christmas_and_the_national_festivals_are_known_without_a_list_of_ones_own()
    {
        DateOnly D(string s) => DateOnly.Parse(s);
        Assert.Equal("christmas", Assert.Single(ProjectTracker.Api.Services.HolidayLists.Festivals(D("2026-12-24"), D("2026-12-31"))).FestivalKey);
        Assert.Equal("christmas", Assert.Single(ProjectTracker.Api.Services.HolidayLists.Festivals(D("2027-12-24"), D("2027-12-31"))).FestivalKey);
        Assert.Equal("diwali", Assert.Single(ProjectTracker.Api.Services.HolidayLists.Festivals(D("2027-10-28"), D("2027-11-04"))).FestivalKey);
    }

    [Theory]
    [InlineData("2026-12-25", "2026-12-24", true)]  // Friday: Thursday is a working day
    [InlineData("2026-12-25", "2026-12-23", false)]
    [InlineData("2026-12-25", "2026-12-26", false)]
    [InlineData("2027-08-16", "2027-08-13", true)]  // Monday: people were last at work on Friday
    [InlineData("2027-08-16", "2027-08-12", false)]
    public void A_festival_shows_from_the_last_working_day_before_it(string festival, string today, bool shows) =>
        Assert.Equal(shows, ProjectTracker.Api.Services.WorkCalendar.FestivalShows(0b0011111, DateOnly.Parse(festival), new HashSet<DateOnly>(), DateOnly.Parse(today)));
}
