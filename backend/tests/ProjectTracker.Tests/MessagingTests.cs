using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Services;
using ProjectTracker.Api.Services.Files;

namespace ProjectTracker.Tests;

public sealed class MessagingTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(HttpClient Client, Guid Member)> SignIn(string email, string? name = null, string? workspace = null, WebApplicationFactory<Program>? app = null)
    {
        var client = (app ?? factory).CreateClient();
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var res = await client.VerifyAsync(new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true });
        res.EnsureSuccessStatusCode();
        var b = await res.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", b.GetProperty("accessToken").GetString());
        return (client, b.GetProperty("me").GetProperty("memberId").GetGuid());
    }

    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> call)
    {
        var res = await call;
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient A, HttpClient B, HttpClient Outsider, Guid Conv)> Trio(WebApplicationFactory<Program>? app = null)
    {
        var (a, _) = await SignIn("a@files.test", "Asha Rao", "Files", app);
        foreach (var e in new[] { "b@files.test", "c@files.test" }) (await a.PostAsJsonAsync("/api/members/invite", new { emails = new[] { e }, role = "Member" })).EnsureSuccessStatusCode();
        var (b, bId) = await SignIn("b@files.test", "Bala Iyer", app: app);
        var (c, _) = await SignIn("c@files.test", "Chitra Das", app: app);
        var conv = (await Ok(a.PostAsJsonAsync("/api/conversations/direct", new { memberId = bId }))).GetProperty("id").GetGuid();
        return (a, b, c, conv);
    }

    private static Task<HttpResponseMessage> Upload(HttpClient c, Guid conv, string name, byte[] data, string extra = "") =>
        c.PostAsync($"/api/conversations/{conv}/attachments?name={Uri.EscapeDataString(name)}{extra}", new ByteArrayContent(data));

    [Fact]
    public async Task Files_reach_only_the_conversation_and_are_encrypted_on_disk()
    {
        var (a, b, outsider, conv) = await Trio();
        var secret = Encoding.UTF8.GetBytes("{\"salary\": \"top secret figure\"}");
        var file = await Ok(Upload(a, conv, "..\\..\\pay/data.json", secret, "&type=application/json"));
        var id = file.GetProperty("id").GetGuid();
        Assert.Equal("data.json", file.GetProperty("name").GetString());

        // Not sent yet: only the uploader can see it.
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/api/attachments/{id}")).StatusCode);
        // Someone else can't send it either.
        Assert.Equal(HttpStatusCode.BadRequest, (await b.PostAsJsonAsync($"/api/conversations/{conv}/messages", new { body = "", attachmentIds = new[] { id } })).StatusCode);

        var msg = await Ok(a.PostAsJsonAsync($"/api/conversations/{conv}/messages", new { body = "", attachmentIds = new[] { id } }));
        Assert.Equal("data.json", msg.GetProperty("attachments")[0].GetProperty("name").GetString());
        var got = await b.GetAsync($"/api/attachments/{id}");
        Assert.Equal(secret, await got.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", got.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("application/octet-stream", got.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/attachments/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Upload(outsider, conv, "x.txt", [1])).StatusCode);

        using var scope = factory.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Attachments.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
        var blobs = scope.ServiceProvider.GetRequiredService<IBlobStore>();
        var part = $"{FileVault.Folder(row)}/{(await scope.ServiceProvider.GetRequiredService<AppDbContext>().FileParts.IgnoreQueryFilters().SingleAsync(x => x.AttachmentId == id)).Blob:N}";
        Assert.DoesNotContain("top secret", Encoding.UTF8.GetString((await blobs.GetAsync(part))!));

        // Deleting the message erases the file itself.
        (await a.DeleteAsync($"/api/messages/{msg.GetProperty("id").GetGuid()}")).EnsureSuccessStatusCode();
        Assert.Null(await blobs.GetAsync(part));
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/api/attachments/{id}")).StatusCode);
    }

    [Fact]
    public async Task Programs_empty_and_expired_files_are_refused()
    {
        var (a, b, _, conv) = await Trio();
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(a, conv, "setup.EXE", [1])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(a, conv, "invoice\u202Efdp.exe. ", [1])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(a, conv, "a.txt", [])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(a, conv, "a.txt", [1], "&expiresInDays=9999")).StatusCode);

        // "Locked" is only believed of a file our own lock made.
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(a, conv, "a.txt", new byte[80], "&locked=true")).StatusCode);
        var id = (await Ok(Upload(a, conv, "a.txt", [.. "PTLOCK1"u8, .. new byte[80]], "&expiresInDays=1&locked=true"))).GetProperty("id").GetGuid();
        await Ok(a.PostAsJsonAsync($"/api/conversations/{conv}/messages", new { body = "one day only", attachmentIds = new[] { id } }));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Attachments.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Equal(HttpStatusCode.Gone, (await b.GetAsync($"/api/attachments/{id}")).StatusCode);

        var row = await db.Attachments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id);
        var part = $"{FileVault.Folder(row)}/{(await db.FileParts.IgnoreQueryFilters().SingleAsync(x => x.AttachmentId == id)).Blob:N}";
        await new RetentionWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<RetentionWorker>.Instance).RunOnceAsync(default);
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IBlobStore>().GetAsync(part));
        var shown = (await Ok(b.GetAsync($"/api/conversations/{conv}/messages")))[0].GetProperty("attachments")[0];
        Assert.True(shown.GetProperty("expired").GetBoolean());
        Assert.True(shown.GetProperty("protected").GetBoolean());
    }

    [Fact]
    public async Task Reactions_toggle_stickers_send_and_only_authors_edit()
    {
        var (a, b, outsider, conv) = await Trio();
        var id = (await Ok(a.PostAsJsonAsync($"/api/conversations/{conv}/messages", new { body = "Helo" }))).GetProperty("id").GetGuid();
        var r = await Ok(b.PostAsJsonAsync($"/api/messages/{id}/reactions", new { emoji = "👍🏽" }));
        Assert.Equal("👍🏽", r[0].GetProperty("emoji").GetString());
        Assert.Equal(0, (await Ok(b.PostAsJsonAsync($"/api/messages/{id}/reactions", new { emoji = "👍🏽" }))).GetArrayLength());
        foreach (var bad in new[] { "lol", "<b>", "👍👍", "", "a" }) Assert.Equal(HttpStatusCode.BadRequest, (await b.PostAsJsonAsync($"/api/messages/{id}/reactions", new { emoji = bad })).StatusCode);
        foreach (var good in new[] { "❤️", "👨‍💻", "🇮🇳", "✅" }) await Ok(b.PostAsJsonAsync($"/api/messages/{id}/reactions", new { emoji = good }));
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/messages/{id}/reactions", new { emoji = "👍" })).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await b.PatchAsJsonAsync($"/api/messages/{id}", new { body = "hacked" })).StatusCode);
        var edited = await Ok(a.PatchAsJsonAsync($"/api/messages/{id}", new { body = "Hello" }));
        Assert.Equal("Hello", edited.GetProperty("body").GetString());
        Assert.NotEqual(JsonValueKind.Null, edited.GetProperty("editedAt").ValueKind);

        Assert.Equal("fest-diwali", (await Ok(a.PostAsJsonAsync($"/api/conversations/{conv}/messages", new { sticker = "fest-diwali" }))).GetProperty("sticker").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync($"/api/conversations/{conv}/messages", new { sticker = "https://evil.test/x.svg" })).StatusCode);
        Assert.EndsWith("sent a sticker", (await Ok(b.GetAsync("/api/conversations")))[0].GetProperty("preview").GetString());
    }

    /// <summary>A tiny local server that stands in for Google and records what was asked.</summary>
    private sealed class FakeGoogle : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public System.Collections.Concurrent.ConcurrentQueue<string> Calls { get; } = [];
        /// <summary>Refresh tokens that Google no longer accepts.</summary>
        public HashSet<string> Ended { get; } = [];
        public int MeetStatus { get; set; } = 200;
        public string Link { get; set; } = "https://meet.google.com/abc-mnop-xyz";
        public string Url => _app.Urls.First();

        public FakeGoogle()
        {
            var b = WebApplication.CreateBuilder(); b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders();
            _app = b.Build();
            _app.MapPost("/token", async (HttpRequest r) =>
            {
                var f = await r.ReadFormAsync(); Calls.Enqueue("token " + f["grant_type"] + " " + f["refresh_token"]);
                if (f["grant_type"] == "authorization_code") return Results.Ok(new { refresh_token = "refresh-" + f["code"], access_token = "x" });
                return Ended.Contains(f["refresh_token"]!) ? Results.Json(new { error = "invalid_grant" }, statusCode: 400) : Results.Ok(new { access_token = "access-for-" + f["refresh_token"] });
            });
            _app.MapPost("/revoke", async (HttpRequest r) => { Calls.Enqueue("revoke " + (await r.ReadFormAsync())["token"]); return Results.Ok(new { }); });
            _app.MapPost("/v2/spaces", async (HttpRequest r) =>
            {
                Calls.Enqueue("space " + r.Headers.Authorization + " " + await new StreamReader(r.Body).ReadToEndAsync());
                return MeetStatus == 200 ? Results.Ok(new { meetingUri = Link, config = new { accessType = "OPEN" } }) : Results.StatusCode(MeetStatus);
            });
            _app.StartAsync().GetAwaiter().GetResult();
        }
        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    private WebApplicationFactory<Program> WithGoogle(FakeGoogle google, params (string Key, string Value)[] more) => factory.WithWebHostBuilder(w =>
    {
        w.UseSetting("Google:ClientId", "client"); w.UseSetting("Google:ClientSecret", "secret"); w.UseSetting("RateLimits:HeavyPerMinute", "1000");
        w.UseSetting("Google:TokenBase", google.Url); w.UseSetting("Google:MeetBase", google.Url); w.UseSetting("Platform:Admins", "boss@files.test");
        foreach (var (k, v) in more) w.UseSetting(k, v);
    });
    private static async Task<string> State(HttpClient c, string path) =>
        Uri.UnescapeDataString((await Ok(c.PostAsync(path, null))).GetProperty("url").GetString()!.Split("state=")[1]);
    /// <summary>Calls just begun are joined, not started twice. This makes the next press a new call.</summary>
    private static async Task Later(WebApplicationFactory<Program> app)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Messages.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, m => m.CreatedAt.AddMinutes(-10)));
    }

    [Fact]
    public async Task Calls_work_with_a_pasted_link_or_through_google()
    {
        var (a, b, outsider, conv) = await Trio();
        Assert.False((await Ok(a.GetAsync("/api/meet"))).GetProperty("configured").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync($"/api/conversations/{conv}/call", new { })).StatusCode);
        foreach (var bad in new[] { "https://evil.test/abc-defg-hij", "https://meet.google.com.evil.test/abc-defg-hij", "javascript:alert(1)" })
            Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync($"/api/conversations/{conv}/call", new { url = bad })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/conversations/{conv}/call", new { url = "https://meet.google.com/abc-defg-hij" })).StatusCode);
        var call = await Ok(a.PostAsJsonAsync($"/api/conversations/{conv}/call", new { url = "meet.google.com/abc-defg-hij?authuser=0" }));
        Assert.Equal("https://meet.google.com/abc-defg-hij", call.GetProperty("callUrl").GetString());
        Assert.Contains("started a call", (await Ok(b.GetAsync("/api/notifications"))).GetProperty("items")[0].GetProperty("title").GetString());
    }

    [Fact]
    public async Task Google_connection_is_bound_to_the_person_who_started_it()
    {
        await using var google = new FakeGoogle();
        using var app = WithGoogle(google);
        var (a, b, _, conv) = await Trio(app);
        var url = (await Ok(a.PostAsync("/api/meet/start", null))).GetProperty("url").GetString()!;
        Assert.Contains(Uri.EscapeDataString(GoogleMeet.Scope), url);
        var state = Uri.UnescapeDataString(url.Split("state=")[1]);
        Assert.Equal(HttpStatusCode.BadRequest, (await b.PostAsJsonAsync("/api/meet/connect", new { code = "c", state })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync("/api/meet/connect", new { code = "c", state = state + "0" })).StatusCode);
        (await a.PostAsJsonAsync("/api/meet/connect", new { code = "c", state })).EnsureSuccessStatusCode();

        var call = await Ok(a.PostAsJsonAsync($"/api/conversations/{conv}/call", new { }));
        Assert.Equal("https://meet.google.com/abc-mnop-xyz", call.GetProperty("callUrl").GetString());
        using (var scope = app.Services.CreateScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().MeetConnections.IgnoreQueryFilters().SingleAsync();
            Assert.DoesNotContain("refresh-c", Encoding.UTF8.GetString(row.RefreshTokenCipher));
        }
        (await a.DeleteAsync("/api/meet")).EnsureSuccessStatusCode();
        Assert.Contains(google.Calls, c => c.Contains("revoke"));
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync($"/api/conversations/{conv}/call", new { })).StatusCode);
    }

    [Fact]
    public async Task One_host_account_gives_everyone_one_press_calls()
    {
        await using var google = new FakeGoogle();
        using var app = WithGoogle(google);
        var (a, b, _, conv) = await Trio(app); var boss = await OwnerSignIn.InAsync(app, "boss@files.test");
        // Only the people who run the product see or touch it, and one of them can't finish what another person started.
        foreach (var res in new[] { await b.GetAsync("/api/platform/meet"), await b.PostAsync("/api/platform/meet/start", null), await b.PostAsync("/api/platform/meet/test", null), await b.DeleteAsync("/api/platform/meet") })
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var state = await State(boss, "/api/platform/meet/start");
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync("/api/platform/meet/connect", new { code = "host", state })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.PostAsJsonAsync("/api/platform/meet/connect", new { code = "host", state = await State(a, "/api/meet/start") })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync("/api/meet/connect", new { code = "host", state })).StatusCode);
        Assert.False((await Ok(b.GetAsync("/api/meet"))).GetProperty("ready").GetBoolean());
        (await boss.PostAsJsonAsync("/api/platform/meet/connect", new { code = "host", state })).EnsureSuccessStatusCode();

        // Encrypted at rest, and never handed to a browser.
        using (var scope = app.Services.CreateScope())
            Assert.DoesNotContain("refresh-host", (await scope.ServiceProvider.GetRequiredService<AppDbContext>().PlatformSettings.SingleAsync(s => s.Key == "meet.host")).Value);
        foreach (var path in new[] { "/api/platform/meet", "/api/platform/settings", "/api/platform/overview", "/api/platform/audit" })
        {
            var text = await boss.GetStringAsync(path);
            Assert.DoesNotContain("refresh-", text); Assert.DoesNotContain("cipher", text, StringComparison.OrdinalIgnoreCase);
        }

        var ready = await Ok(b.GetAsync("/api/meet"));
        Assert.True(ready.GetProperty("ready").GetBoolean()); Assert.False(ready.GetProperty("connected").GetBoolean());
        var call = await Ok(b.PostAsJsonAsync($"/api/conversations/{conv}/call", new { }));
        Assert.Equal("https://meet.google.com/abc-mnop-xyz", call.GetProperty("callUrl").GetString());
        Assert.Contains(google.Calls, c => c.StartsWith("space Bearer access-for-refresh-host") && c.Contains("\"accessType\":\"OPEN\""));
        Assert.Contains("started a call", (await Ok(a.GetAsync("/api/notifications"))).GetProperty("items")[0].GetProperty("title").GetString());
        // Two people press Call at once: they meet in one call.
        Assert.Equal(call.GetProperty("id").GetGuid(), (await Ok(a.PostAsJsonAsync($"/api/conversations/{conv}/call", new { }))).GetProperty("id").GetGuid());

        // Someone's own account comes first; when it stops working the host takes over.
        (await b.PostAsJsonAsync("/api/meet/connect", new { code = "bala", state = await State(b, "/api/meet/start") })).EnsureSuccessStatusCode();
        await Later(app);
        await Ok(b.PostAsJsonAsync($"/api/conversations/{conv}/call", new { }));
        Assert.Contains("refresh-bala", google.Calls.Last());
        google.Ended.Add("refresh-bala"); await Later(app);
        await Ok(b.PostAsJsonAsync($"/api/conversations/{conv}/call", new { }));
        Assert.Contains("refresh-host", google.Calls.Last());
        // The admin's own connection may be the same Google account, so removing it must not cut off the host.
        (await a.PostAsJsonAsync("/api/meet/connect", new { code = "asha", state = await State(a, "/api/meet/start") })).EnsureSuccessStatusCode();
        (await a.DeleteAsync("/api/meet")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(google.Calls, c => c.StartsWith("revoke"));
        (await boss.DeleteAsync("/api/platform/meet")).EnsureSuccessStatusCode();
        Assert.Contains("revoke refresh-host", google.Calls);
        Assert.Equal("none", (await Ok(boss.GetAsync("/api/platform/meet"))).GetProperty("source").GetString());
    }

    [Fact]
    public async Task Trouble_with_the_host_is_told_apart_and_shown_to_the_admin()
    {
        await using var google = new FakeGoogle();
        using var app = WithGoogle(google, ("Google:HostRefreshToken", "from-server"));
        var (a, b, _, conv) = await Trio(app); var boss = await OwnerSignIn.InAsync(app, "boss@files.test");
        Assert.Equal("server", (await Ok(boss.GetAsync("/api/platform/meet"))).GetProperty("source").GetString());
        await Ok(b.PostAsJsonAsync($"/api/conversations/{conv}/call", new { }));
        Assert.Contains("from-server", google.Calls.Last());

        (await boss.PostAsJsonAsync("/api/platform/meet/connect", new { code = "host", state = await State(boss, "/api/platform/meet/start") })).EnsureSuccessStatusCode();
        await Later(app);
        // Busy passes by itself, so nothing is marked as broken.
        google.MeetStatus = 429;
        var busy = await b.PostAsJsonAsync($"/api/conversations/{conv}/call", new { });
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode); Assert.Contains("busy", await busy.Content.ReadAsStringAsync());
        Assert.True((await Ok(b.GetAsync("/api/meet"))).GetProperty("ready").GetBoolean());
        // A link that isn't a Meet link is never passed on.
        google.MeetStatus = 200; google.Link = "https://evil.test/abc-mnop-xyz";
        Assert.Equal(HttpStatusCode.Conflict, (await b.PostAsJsonAsync($"/api/conversations/{conv}/call", new { })).StatusCode);
        google.Link = "https://meet.google.com/abc-mnop-xyz"; google.Ended.Add("refresh-host");
        Assert.Equal("Reconnect", (await Ok(boss.PostAsync("/api/platform/meet/test", null))).GetProperty("problem").GetString());
        Assert.Equal("Reconnect", (await Ok(boss.GetAsync("/api/platform/meet"))).GetProperty("problem").GetString());
        Assert.False((await Ok(b.GetAsync("/api/meet"))).GetProperty("ready").GetBoolean());
        google.Ended.Clear();
        Assert.Equal("", (await Ok(boss.PostAsync("/api/platform/meet/test", null))).GetProperty("problem").GetString());
        Assert.True((await Ok(b.GetAsync("/api/meet"))).GetProperty("ready").GetBoolean());
    }
}
