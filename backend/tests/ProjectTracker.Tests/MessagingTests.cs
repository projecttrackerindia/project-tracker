using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

public sealed class MessagingTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(HttpClient Client, Guid Member)> SignIn(string email, string? name = null, string? workspace = null, WebApplicationFactory<Program>? app = null)
    {
        var client = (app ?? factory).CreateClient();
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var res = await client.PostAsJsonAsync("/api/auth/verify", new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true });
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
        var stored = await blobs.GetAsync(FileEndpoints.BlobName(row));
        Assert.DoesNotContain("top secret", Encoding.UTF8.GetString(stored!));

        // Deleting the message erases the file itself.
        (await a.DeleteAsync($"/api/messages/{msg.GetProperty("id").GetGuid()}")).EnsureSuccessStatusCode();
        Assert.Null(await blobs.GetAsync(FileEndpoints.BlobName(row)));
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

        var id = (await Ok(Upload(a, conv, "a.txt", [1, 2, 3], "&expiresInDays=1&locked=true"))).GetProperty("id").GetGuid();
        await Ok(a.PostAsJsonAsync($"/api/conversations/{conv}/messages", new { body = "one day only", attachmentIds = new[] { id } }));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Attachments.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Equal(HttpStatusCode.Gone, (await b.GetAsync($"/api/attachments/{id}")).StatusCode);

        var row = await db.Attachments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id);
        await new RetentionWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<RetentionWorker>.Instance).RunOnceAsync(default);
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IBlobStore>().GetAsync(FileEndpoints.BlobName(row)));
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

    /// <summary>Stands in for Google and records what was asked.</summary>
    private sealed class FakeGoogle : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
            Calls.Add($"{req.RequestUri} {body}");
            object reply = req.RequestUri!.Host == "meet.googleapis.com" ? new { meetingUri = "https://meet.google.com/abc-mnop-xyz" }
                : body.Contains("authorization_code") ? new { refresh_token = "refresh-secret", access_token = "x" } : new { access_token = "access-1" };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reply) };
        }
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
        var google = new FakeGoogle();
        using var app = factory.WithWebHostBuilder(w =>
        {
            w.UseSetting("Google:ClientId", "client"); w.UseSetting("Google:ClientSecret", "secret");
            w.ConfigureTestServices(s => s.AddHttpClient("google").ConfigurePrimaryHttpMessageHandler(() => google));
        });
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
            Assert.DoesNotContain("refresh-secret", Encoding.UTF8.GetString(row.RefreshTokenCipher));
        }
        (await a.DeleteAsync("/api/meet")).EnsureSuccessStatusCode();
        Assert.Contains(google.Calls, c => c.Contains("revoke"));
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync($"/api/conversations/{conv}/call", new { })).StatusCode);
    }
}
