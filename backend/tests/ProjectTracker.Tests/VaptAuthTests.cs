using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Security;
using Xunit.Abstractions;

namespace ProjectTracker.Tests;

/// <summary>
/// Security review of sign-in, sessions, sign-up and the owner's panel. Every test says what SHOULD hold.
/// Names that start with Hole_ failed when this was written; names that start with Sound_ passed.
/// </summary>
public sealed class VaptAuthTests(ApiFactory factory, ITestOutputHelper log) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string Chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36";
    private const string PlatformOwner = "owner@platform.test";

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private sealed record Person(HttpClient Client, string Cookie, string Token, JsonElement Body)
    {
        public JsonElement Me => Body.GetProperty("me");
    }

    private WebApplicationFactory<Program> WithOwner() => factory.WithWebHostBuilder(b => b.UseSetting("Platform:Admins", PlatformOwner));

    private HttpClient Anyone(WebApplicationFactory<Program>? app = null)
    {
        var c = (app ?? factory).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        c.DefaultRequestHeaders.UserAgent.ParseAdd(Chrome);
        return c;
    }

    private static string? CookieOf(HttpResponseMessage res) => res.Headers.TryGetValues("Set-Cookie", out var all)
        ? all.Select(v => Regex.Match(v, $"{TokenService.RefreshCookie}=([^;]+)")).FirstOrDefault(m => m.Success)?.Groups[1].Value : null;

    private static Task<HttpResponseMessage> StartAsync(HttpClient c, string email) => c.PostAsJsonAsync("/api/auth/start", new { email });
    private static Task<HttpResponseMessage> VerifyAsync(HttpClient c, string email, string code, string? name = null, string? team = null) =>
        c.PostAsJsonAsync("/api/auth/verify", new { email, code, name, workspaceName = team, acceptTerms = true });
    private static string WrongFor(string real) => real == "000000" ? "111111" : "000000";

    private async Task<Person> SignInAsync(string email, string? name = null, string? team = null, WebApplicationFactory<Program>? app = null)
    {
        var c = Anyone(app);
        (await StartAsync(c, email)).EnsureSuccessStatusCode();
        var res = await VerifyAsync(c, email, await factory.LatestCodeAsync(email), name, team);
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var token = body.GetProperty("accessToken").GetString()!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new Person(c, CookieOf(res)!, token, body);
    }

    private async Task<HttpResponseMessage> WithCookieAsync(string path, string cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path);
        req.Headers.Add("Cookie", $"{TokenService.RefreshCookie}={cookie}");
        return await Anyone().SendAsync(req);
    }

    private async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> f)
    {
        using var scope = factory.Services.CreateScope();
        return await f(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    // ---------- Codes ----------

    /// <summary>Holds the row of a code, so that every request has looked at it before the first one may write. No product code is changed for this.</summary>
    private async Task<HttpResponseMessage[]> AllAtOnceAsync(string email, int n, Func<Task<HttpResponseMessage>> send)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var hold = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"""select 1 from "LoginCodes" where "Email" = {email} for update""");
        var all = Enumerable.Range(0, n).Select(_ => Task.Run(send)).ToArray();
        await Task.Delay(2500);
        await hold.CommitAsync();
        return await Task.WhenAll(all);
    }

    [Fact]
    public async Task Hole_Wrong_codes_sent_at_the_same_moment_all_count()
    {
        await SignInAsync("victim@acme.in", "Priya", "Acme");
        var c = Anyone();
        await StartAsync(c, "victim@acme.in");
        var real = await factory.LatestCodeAsync("victim@acme.in");
        await AllAtOnceAsync("victim@acme.in", 20, () => VerifyAsync(c, "victim@acme.in", WrongFor(real)));
        var counted = await DbAsync(db => db.LoginCodes.Where(x => x.Email == "victim@acme.in" && x.ConsumedAt == null).SumAsync(x => x.Attempts));
        var after = (await VerifyAsync(c, "victim@acme.in", real)).StatusCode;
        log.WriteLine($"20 wrong codes at once were counted as {counted}; the right code afterwards: {after}");
        Assert.True(counted >= 5, $"20 wrong codes were counted as {counted}.");
        Assert.Equal(HttpStatusCode.Unauthorized, after);
    }

    /// <summary>The same without any help: how often it happens by itself on this machine.</summary>
    [Fact]
    public async Task Hole_Four_wrong_codes_at_once_count_as_four()
    {
        var c = Anyone();
        for (var i = 0; i < 20; i++) await StartAsync(c, $"r{i}@acme.in");
        for (var i = 0; i < 20; i++)
        {
            var email = $"r{i}@acme.in"; var wrong = WrongFor(await factory.LatestCodeAsync(email));
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => VerifyAsync(c, email, wrong))));
        }
        var counted = await DbAsync(db => db.LoginCodes.SumAsync(x => x.Attempts));
        Assert.True(counted == 80, $"80 wrong codes, four at a time, were counted as {counted}.");
    }

    [Fact]
    public async Task Hole_A_right_code_sent_many_times_at_once_opens_one_session()
    {
        await SignInAsync("victim@acme.in", "Priya", "Acme");
        var c = Anyone();
        await StartAsync(c, "victim@acme.in");
        var real = await factory.LatestCodeAsync("victim@acme.in");
        var all = await AllAtOnceAsync("victim@acme.in", 5, () => VerifyAsync(c, "victim@acme.in", real));
        Assert.Equal(1, all.Count(r => r.StatusCode == HttpStatusCode.OK));
    }

    [Fact]
    public async Task Hole_A_stranger_cannot_lock_someone_out_by_guessing_wrong()
    {
        await SignInAsync("victim@acme.in", "Priya", "Acme");
        var stranger = Anyone();
        for (var round = 0; round < 2; round++)
        {
            await StartAsync(stranger, "victim@acme.in");
            var wrong = WrongFor(await factory.LatestCodeAsync("victim@acme.in"));
            for (var i = 0; i < 5; i++) await VerifyAsync(stranger, "victim@acme.in", wrong);
        }
        var victim = Anyone();
        await StartAsync(victim, "victim@acme.in");
        Assert.Equal(HttpStatusCode.OK, (await VerifyAsync(victim, "victim@acme.in", await factory.LatestCodeAsync("victim@acme.in"))).StatusCode);
    }

    [Fact]
    public async Task Hole_A_stranger_cannot_use_up_the_codes_someone_may_ask_for()
    {
        var stranger = Anyone();
        for (var i = 0; i < 5; i++) await StartAsync(stranger, "victim@acme.in");
        var before = await DbAsync(db => db.OutboxEmails.CountAsync(e => e.To == "victim@acme.in"));
        await StartAsync(Anyone(), "victim@acme.in");
        Assert.Equal(before + 1, await DbAsync(db => db.OutboxEmails.CountAsync(e => e.To == "victim@acme.in")));
    }

    [Fact]
    public async Task Hole_A_code_only_works_in_the_browser_that_asked_for_it()
    {
        await SignInAsync("victim@acme.in", "Priya", "Acme");
        await StartAsync(Anyone(), "victim@acme.in"); // the victim's browser
        var phisher = Anyone(); // got the code over the phone; never asked for one itself
        Assert.Equal(HttpStatusCode.Unauthorized, (await VerifyAsync(phisher, "victim@acme.in", await factory.LatestCodeAsync("victim@acme.in"))).StatusCode);
    }

    [Fact]
    public async Task Sound_Asking_for_a_code_answers_the_same_for_everyone()
    {
        await SignInAsync("known@acme.in", "Priya", "Acme");
        await using var app = factory.WithWebHostBuilder(b => b.UseSetting("Auth:CodesPerWindow", "1000"));
        var c = Anyone(app);
        await StartAsync(c, "warm@acme.in"); await StartAsync(c, "known@acme.in");
        var times = new Dictionary<string, List<double>> { ["known"] = [], ["nobody"] = [] };
        for (var i = 0; i < 60; i++)
            foreach (var who in new[] { "known", "nobody" })
            {
                var t = Stopwatch.StartNew();
                var res = await StartAsync(c, who + "@acme.in");
                times[who].Add(t.Elapsed.TotalMilliseconds);
                Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
                Assert.Equal("", await res.Content.ReadAsStringAsync());
            }
        foreach (var (who, t) in times) { t.Sort(); log.WriteLine($"{who}: median {t[t.Count / 2]:0.00} ms, 90th {t[t.Count * 9 / 10]:0.00} ms"); }
    }

    // ---------- Sessions ----------

    [Fact]
    public async Task Hole_Signing_out_ends_the_access_token_too()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        Assert.Equal(HttpStatusCode.NoContent, (await WithCookieAsync("/api/auth/logout", p.Cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await p.Client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Hole_Ending_another_device_ends_its_access_token_too()
    {
        var thief = await SignInAsync("a@acme.in", "Priya", "Acme");
        var mine = await SignInAsync("a@acme.in");
        (await mine.Client.PostAsync("/api/auth/sessions/end-others", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.Client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Hole_A_live_connection_closes_when_its_session_is_ended()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        var server = factory.Server;
        await using var hub = new HubConnectionBuilder().WithUrl(new Uri(server.BaseAddress, "/hubs/chat?access_token=" + p.Token), o =>
        {
            o.HttpMessageHandlerFactory = _ => server.CreateHandler();
            o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
        }).Build();
        await hub.StartAsync();
        await WithCookieAsync("/api/auth/logout", p.Cookie);
        for (var i = 0; i < 50 && hub.State == HubConnectionState.Connected; i++) await Task.Delay(100);
        Assert.NotEqual(HubConnectionState.Connected, hub.State);
    }

    /// <summary>Signing out stamps a new time on a token that was replaced long ago, and the "two tabs" rule then lets that token in.</summary>
    [Fact]
    public async Task Hole_An_old_stolen_token_cannot_be_revived_by_signing_out_with_it()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        Assert.Equal(HttpStatusCode.OK, (await WithCookieAsync("/api/auth/refresh", p.Cookie)).StatusCode);
        var hash = TokenService.Hash(p.Cookie);
        await DbAsync(db => db.RefreshTokens.Where(r => r.TokenHash == hash).ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTimeOffset.UtcNow.AddDays(-3))));
        // Three days later someone finds the old cookie.
        await WithCookieAsync("/api/auth/logout", p.Cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookieAsync("/api/auth/refresh", p.Cookie)).StatusCode);
    }

    [Fact]
    public async Task Hole_After_signing_out_the_token_before_the_last_one_is_dead_as_well()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        var newer = CookieOf(await WithCookieAsync("/api/auth/refresh", p.Cookie))!;
        await WithCookieAsync("/api/auth/logout", newer);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookieAsync("/api/auth/refresh", p.Cookie)).StatusCode);
    }

    [Fact]
    public async Task Hole_The_platform_signing_someone_out_leaves_no_way_back()
    {
        await using var app = WithOwner();
        var boss = await SignInAsync(PlatformOwner, "Owner", "Platform", app);
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        await WithCookieAsync("/api/auth/refresh", p.Cookie); // a renewal seconds ago
        (await boss.Client.PostAsync($"/api/platform/users/{p.Me.GetProperty("userId").GetGuid()}/sign-out", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookieAsync("/api/auth/refresh", p.Cookie)).StatusCode);
    }

    [Fact]
    public async Task Hole_A_sign_in_has_an_end_however_often_it_is_renewed()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        await DbAsync(db => db.RefreshTokens.ExecuteUpdateAsync(s => s.SetProperty(r => r.SignedInAt, DateTimeOffset.UtcNow.AddYears(-2))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookieAsync("/api/auth/refresh", p.Cookie)).StatusCode);
    }

    [Fact]
    public async Task Hole_A_new_browser_of_the_same_kind_is_still_reported()
    {
        await SignInAsync("a@acme.in", "Priya", "Acme");
        await SignInAsync("a@acme.in"); // another computer, no cookie of ours, also Chrome on Windows
        Assert.True(await DbAsync(db => db.OutboxEmails.AnyAsync(e => e.To == "a@acme.in" && e.HtmlBody.Contains("Chrome on Windows"))));
    }

    // ---------- The owner's panel ----------

    [Fact]
    public async Task Hole_The_owners_panel_needs_more_than_a_code_from_the_inbox()
    {
        await using var app = WithOwner();
        var boss = await SignInAsync(PlatformOwner, "Owner", "Platform", app);
        Assert.NotEqual(HttpStatusCode.OK, (await boss.Client.GetAsync("/api/platform/users")).StatusCode);
    }

    [Theory]
    [InlineData("OWNER+x@platform.test")]
    [InlineData("owner@platform.test.")]
    [InlineData("\"owner\"@platform.test")]
    [InlineData("\u043Ewner@platform.test")] // Cyrillic o
    [InlineData("owner@pl\u0430tform.test")] // Cyrillic a
    [InlineData("owner@platform.te\u017Ft")] // long s
    [InlineData("\uFF4Fwner@platform.test")] // full width
    [InlineData("owner@platform.test\u200B")]
    public async Task Sound_No_lookalike_address_becomes_the_owner(string address)
    {
        await using var app = WithOwner();
        var c = Anyone(app);
        if ((await StartAsync(c, address)).StatusCode == HttpStatusCode.BadRequest) return; // refused outright
        var to = await DbAsync(db => db.OutboxEmails.OrderByDescending(e => e.CreatedAt).Select(e => e.To).FirstAsync());
        if (to == PlatformOwner) return; // the code went to the real owner's inbox, so the sender gained nothing
        var res = await VerifyAsync(c, address, await factory.LatestCodeAsync(to), "X", "X");
        Assert.True(res.IsSuccessStatusCode);
        Assert.False((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("me").GetProperty("isPlatformAdmin").GetBoolean());
    }

    [Fact]
    public async Task Sound_Others_get_404_from_the_owners_panel()
    {
        await using var app = WithOwner();
        var p = await SignInAsync("a@acme.in", "Priya", "Acme", app);
        foreach (var path in new[] { "overview", "users", "workspaces", "payments", "settings", "audit", "privacy-requests" })
            Assert.Equal(HttpStatusCode.NotFound, (await p.Client.GetAsync("/api/platform/" + path)).StatusCode);
    }

    [Fact]
    public async Task Sound_Changing_to_the_owners_address_needs_that_inbox()
    {
        await using var app = WithOwner();
        var p = await SignInAsync("a@acme.in", "Priya", "Acme", app);
        await p.Client.PostAsJsonAsync("/api/me/email/start", new { email = PlatformOwner });
        var mine = await factory.LatestCodeAsync("a@acme.in");
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Client.PostAsJsonAsync("/api/me/email/verify", new { email = PlatformOwner, currentCode = mine, newCode = mine })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await p.Client.GetAsync("/api/platform/users")).StatusCode);
    }

    // ---------- Sign-up and invitations ----------

    [Fact]
    public async Task Hole_Someone_who_signs_up_is_not_put_into_a_strangers_workspace()
    {
        var stranger = await SignInAsync("stranger@evil.test", "Stranger", "Trap");
        (await stranger.Client.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "victim@acme.in" } })).EnsureSuccessStatusCode();
        var victim = await SignInAsync("victim@acme.in", "Priya", "Acme");
        Assert.Equal("Acme", victim.Me.GetProperty("workspaceName").GetString());
    }

    [Fact]
    public async Task Hole_An_invitation_is_joined_only_after_saying_yes()
    {
        await SignInAsync("victim@acme.in", "Priya", "Acme");
        var stranger = await SignInAsync("stranger@evil.test", "Stranger", "Trap");
        (await stranger.Client.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "victim@acme.in" } })).EnsureSuccessStatusCode();
        var again = await SignInAsync("victim@acme.in");
        Assert.DoesNotContain(again.Body.GetProperty("workspaces").EnumerateArray(), w => w.GetProperty("name").GetString() == "Trap");
    }

    [Fact]
    public async Task Hole_Inviting_an_address_does_not_tell_whether_it_has_an_account_or_whose_it_is()
    {
        await SignInAsync("victim@acme.in", "Priya Confidential", "Acme");
        var stranger = await SignInAsync("stranger@evil.test", "Stranger", "Trap");
        var res = await stranger.Client.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "victim@acme.in" } });
        Assert.DoesNotContain("Priya Confidential", await res.Content.ReadAsStringAsync());
        Assert.DoesNotContain("Priya Confidential", await stranger.Client.GetStringAsync("/api/members"));
    }

    [Theory]
    [InlineData("someone@mailinator.com")]
    [InlineData("someone@localhost")]
    [InlineData("someone@[127.0.0.1]")]
    public async Task Hole_Throwaway_and_unreachable_addresses_cannot_ask_for_a_code(string address) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await StartAsync(Anyone(), address)).StatusCode);

    [Fact]
    public async Task Hole_One_inbox_cannot_open_many_workspaces_with_plus_addresses()
    {
        var opened = 0;
        for (var i = 0; i < 6; i++)
        {
            var c = Anyone(); var email = $"spam+{i}@gmail.com";
            await StartAsync(c, email);
            if (!await DbAsync(db => db.OutboxEmails.AnyAsync(e => e.To == email))) continue;
            if ((await VerifyAsync(c, email, await factory.LatestCodeAsync(email), "S", "S" + i)).IsSuccessStatusCode) opened++;
        }
        Assert.True(opened <= 3, $"{opened} workspaces were opened from one inbox.");
    }

    // ---------- The web around it ----------

    [Fact]
    public async Task Sound_A_made_up_forwarded_address_does_not_reset_the_limit()
    {
        await using var app = factory.WithWebHostBuilder(b => b.UseSetting("Auth:RateLimitPerMinute", "3"));
        var last = HttpStatusCode.OK;
        for (var i = 0; i < 8; i++)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/start") { Content = JsonContent.Create(new { email = $"x{i}@acme.in" }) };
            req.Headers.Add("X-Forwarded-For", $"10.0.0.{i}, 203.0.113.7"); // what our own proxy adds is the last one
            last = (await Anyone(app).SendAsync(req)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task Hole_One_IPv6_network_counts_as_one_visitor()
    {
        await using var app = factory.WithWebHostBuilder(b => b.UseSetting("Auth:RateLimitPerMinute", "3"));
        var last = HttpStatusCode.OK;
        for (var i = 1; i < 9; i++)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/start") { Content = JsonContent.Create(new { email = $"x{i}@acme.in" }) };
            req.Headers.Add("X-Forwarded-For", $"2001:db8:1:2::{i}");
            last = (await Anyone(app).SendAsync(req)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task Sound_Other_sites_get_no_permission_and_cannot_post_a_form()
    {
        var req = new HttpRequestMessage(HttpMethod.Options, "/api/auth/refresh");
        req.Headers.Add("Origin", "https://evil.example"); req.Headers.Add("Access-Control-Request-Method", "POST");
        Assert.False((await Anyone().SendAsync(req)).Headers.Contains("Access-Control-Allow-Origin"));
        var form = new StringContent("{\"email\":\"x@acme.in\"}", System.Text.Encoding.UTF8, "text/plain");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Anyone().PostAsync("/api/auth/start", form)).StatusCode);
    }

    [Fact]
    public async Task Sound_The_session_cookie_is_strict_httponly_and_only_for_sign_in()
    {
        await using var app = factory.WithWebHostBuilder(b => b.UseSetting("Auth:SecureCookies", "true"));
        var c = Anyone(app);
        await StartAsync(c, "a@acme.in");
        var res = await VerifyAsync(c, "a@acme.in", await factory.LatestCodeAsync("a@acme.in"), "A", "A");
        var cookie = res.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
        foreach (var part in new[] { "httponly", "secure", "samesite=strict", "path=/api/auth" }) Assert.Contains(part, cookie);
    }

    [Fact]
    public async Task Sound_A_paused_workspace_stays_shut_after_renewing_and_signing_in_again()
    {
        await using var app = WithOwner();
        var boss = await SignInAsync(PlatformOwner, "Owner", "Platform", app);
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        (await boss.Client.PostAsJsonAsync($"/api/platform/workspaces/{p.Me.GetProperty("workspaceId").GetGuid()}/suspend", new { reason = "Test" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await p.Client.GetAsync("/api/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await p.Client.GetAsync("/api/workspace/export")).StatusCode);
        var again = await SignInAsync("a@acme.in");
        Assert.Equal(HttpStatusCode.Forbidden, (await again.Client.GetAsync("/api/projects")).StatusCode);
    }
}
