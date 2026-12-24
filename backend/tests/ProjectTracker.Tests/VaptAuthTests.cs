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
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using Xunit.Abstractions;

namespace ProjectTracker.Tests;

/// <summary>
/// Security review of sign-in, sessions, sign-up and the owner's panel. Every test says what SHOULD hold.
/// Names that start with Hole_ failed before the fixes; names that start with Sound_ passed.
/// </summary>
public sealed class VaptAuthTests(ApiFactory factory, ITestOutputHelper log) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string Chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36";
    private const string PlatformOwner = "owner@platform.test";
    private static int _ip;

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private sealed record Person(HttpClient Client, string Cookie, string Token, JsonElement Body)
    {
        public JsonElement Me => Body.GetProperty("me");
    }

    private WebApplicationFactory<Program> WithOwner() => factory.WithWebHostBuilder(b => b.UseSetting("Platform:Admins", PlatformOwner));

    /// <summary>A browser somewhere on the internet. Each has its own address, as our proxy reports it.</summary>
    private HttpClient Anyone(WebApplicationFactory<Program>? app = null, string? ip = null)
    {
        var c = (app ?? factory).CreateBrowser();
        c.DefaultRequestHeaders.Add("X-Forwarded-For", ip ?? $"198.51.{Interlocked.Increment(ref _ip) / 250}.{_ip % 250}");
        c.DefaultRequestHeaders.UserAgent.ParseAdd(Chrome);
        return c;
    }

    private static string? CookieOf(HttpResponseMessage res) => res.Headers.TryGetValues("Set-Cookie", out var all)
        ? all.Select(v => Regex.Match(v, $"{TokenService.RefreshCookie}=([^;]+)")).FirstOrDefault(m => m.Success)?.Groups[1].Value : null;

    private static Task<HttpResponseMessage> StartAsync(HttpClient c, string email) => c.PostAsJsonAsync("/api/auth/start", new { email });
    private static Task<HttpResponseMessage> VerifyAsync(HttpClient c, string email, string code, string? name = null, string? team = null) =>
        c.VerifyAsync(new { email, code, name, workspaceName = team, acceptTerms = true });
    /// <summary>The same, stopping at the invitations.</summary>
    private static Task<HttpResponseMessage> AskAsync(HttpClient c, string email, string code) => c.PostAsJsonAsync("/api/auth/verify", new { email, code });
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
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        await WithCookieAsync("/api/auth/refresh", p.Cookie); // a renewal seconds ago
        await DbAsync(db => Sessions.EndAsync(db, p.Me.GetProperty("userId").GetGuid(), null, null, default)); // what the owner's panel calls
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookieAsync("/api/auth/refresh", p.Cookie)).StatusCode);
    }

    [Fact]
    public async Task Hole_A_sign_in_has_an_end_however_often_it_is_renewed()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        await DbAsync(db => db.SignInSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, x => x.CreatedAt.AddDays(-31)).SetProperty(x => x.EndsAt, x => x.EndsAt.AddDays(-31))));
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
        c.DefaultRequestHeaders.Authorization = new("Bearer", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/platform/users")).StatusCode);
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
    public async Task Sound_Nobody_can_change_to_the_owners_address()
    {
        await using var app = WithOwner();
        var p = await SignInAsync("a@acme.in", "Priya", "Acme", app);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Client.PostAsJsonAsync("/api/me/email/start", new { email = PlatformOwner })).StatusCode);
        const string mine = "123456";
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
            last = (await app.CreateBrowser().SendAsync(req)).StatusCode;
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
            last = (await app.CreateBrowser().SendAsync(req)).StatusCode;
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
        var cookie = res.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("pt_refresh")).ToLowerInvariant();
        foreach (var part in new[] { "httponly", "secure", "samesite=strict", "path=/api/auth" }) Assert.Contains(part, cookie);
    }

    [Fact]
    public async Task Sound_A_paused_workspace_stays_shut_after_renewing_and_signing_in_again()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        await DbAsync(db => db.Workspaces.ExecuteUpdateAsync(s => s.SetProperty(w => w.SuspendedAt, DateTimeOffset.UtcNow).SetProperty(w => w.SuspendedReason, "Test")));
        Assert.Equal(HttpStatusCode.Forbidden, (await p.Client.GetAsync("/api/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await p.Client.GetAsync("/api/workspace/export")).StatusCode);
        var again = await SignInAsync("a@acme.in");
        Assert.Equal(HttpStatusCode.Forbidden, (await again.Client.GetAsync("/api/projects")).StatusCode);
    }

    // ---------- What was built for it ----------

    private static Task<HttpResponseMessage> Post(Person p, string path, object? body = null) => p.Client.PostAsJsonAsync("/api" + path, body ?? new { });
    private static async Task<JsonElement> Read(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{res.RequestMessage?.RequestUri}: {(int)res.StatusCode} {text}");
        return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }
    private static byte[] Unbase32(string s)
    {
        var bytes = new List<byte>(); int bits = 0, v = 0;
        foreach (var c in s) { v = v << 5 | "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c); bits += 5; if (bits >= 8) { bytes.Add((byte)(v >> bits - 8)); bits -= 8; v &= (1 << bits) - 1; } }
        return [.. bytes];
    }
    private static string AppCode(byte[] secret, int ahead = 0) => Totp.Code(secret, Totp.Step(DateTimeOffset.UtcNow) + ahead);
    /// <summary>The app's next code is a new one only after 30 seconds: pretend the last one was used long ago.</summary>
    private Task<int> ForgetStepAsync() => DbAsync(db => db.SecondSteps.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastStep, 0)));

    private async Task<(byte[] Secret, string[] Codes)> TurnOnAsync(Person p, string email)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await Post(p, "/me/second-step/email-code")).StatusCode);
        var made = await Read(await Post(p, "/me/second-step/start", new { code = await factory.LatestCodeAsync(email) }));
        var secret = Unbase32(made.GetProperty("key").GetString()!);
        Assert.Contains("secret=" + made.GetProperty("key").GetString(), made.GetProperty("uri").GetString());
        var codes = (await Read(await Post(p, "/me/second-step/confirm", new { code = AppCode(secret) }))).GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        Assert.Equal(10, codes.Distinct().Count());
        return (secret, codes);
    }
    private async Task<(HttpClient Client, string Ticket)> ToSecondStepAsync(string email)
    {
        var c = Anyone(); await StartAsync(c, email);
        var next = await Read(await VerifyAsync(c, email, await factory.LatestCodeAsync(email)));
        Assert.True(next.GetProperty("secondStep").GetBoolean()); Assert.False(next.TryGetProperty("accessToken", out _));
        return (c, next.GetProperty("ticket").GetString()!);
    }

    [Theory] // RFC 6238, appendix B: the last six of the eight digits
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1234567890, "005924")]
    [InlineData(20000000000, "353130")]
    public void The_app_codes_are_the_standard_ones(long time, string code)
    {
        var secret = "12345678901234567890"u8.ToArray();
        Assert.Equal(code, Totp.Code(secret, time / 30));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.Base32(secret));
    }

    [Fact]
    public async Task With_a_second_step_the_mailbox_alone_opens_nothing()
    {
        const string email = "a@acme.in";
        var p = await SignInAsync(email, "Priya", "Acme"); var other = await SignInAsync(email);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(p, "/me/second-step/start", new { code = "000000" })).StatusCode);
        var (secret, codes) = await TurnOnAsync(p, email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.Client.GetAsync("/api/me")).StatusCode); // it never did the second step
        Assert.Equal(HttpStatusCode.OK, (await p.Client.GetAsync("/api/me")).StatusCode);
        Assert.True(await DbAsync(db => db.OutboxEmails.AnyAsync(e => e.To == email && e.Subject == "Your second step is on")));

        // The code that turned it on doesn't work again; the next one does, once.
        var (c, ticket) = await ToSecondStepAsync(email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/auth/second", new { ticket, code = AppCode(secret, -1) })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anyone().PostAsJsonAsync("/api/auth/second", new { ticket, code = AppCode(secret, 1) })).StatusCode); // another browser
        var code = AppCode(secret, 1);
        await Read(await c.PostAsJsonAsync("/api/auth/second", new { ticket, code }));
        var (again, second) = await ToSecondStepAsync(email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await again.PostAsJsonAsync("/api/auth/second", new { ticket = second, code })).StatusCode);
        // A recovery code, however it is typed, works once and is reported.
        await Read(await again.PostAsJsonAsync("/api/auth/second", new { ticket = second, code = codes[3].ToLowerInvariant().Replace("-", " ") }));
        var (last, third) = await ToSecondStepAsync(email);
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await last.PostAsJsonAsync("/api/auth/second", new { ticket = third, code = codes[3] })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await last.PostAsJsonAsync("/api/auth/second", new { ticket = third, code = codes[4] })).StatusCode); // this ticket is used up
        Assert.Equal(1, await DbAsync(db => db.OutboxEmails.CountAsync(e => e.To == email && e.Subject == "Someone couldn't finish signing in to your account")));

        // Nothing readable is stored, and the download of my data has no secret in it.
        var row = await DbAsync(db => db.SecondSteps.SingleAsync());
        Assert.DoesNotContain(Convert.ToHexString(secret), Convert.ToHexString(row.SecretWrapped));
        var mine = await p.Client.GetStringAsync("/api/me/export");
        Assert.Contains("recoveryCodesLeft", mine); Assert.DoesNotContain(Totp.Base32(secret), mine);

        // Off again only with a code from the app or a recovery code.
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(p, "/me/second-step/off", new { code = "000000" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(p, "/me/second-step/off", new { code = codes[5] })).StatusCode);
        await SignInAsync(email);
    }

    [Fact]
    public async Task One_app_code_sent_many_times_at_once_opens_one_session()
    {
        const string email = "a@acme.in";
        var (secret, _) = await TurnOnAsync(await SignInAsync(email, "Priya", "Acme"), email); await ForgetStepAsync();
        var many = new List<(HttpClient Client, string Ticket)>(); for (var i = 0; i < 4; i++) many.Add(await ToSecondStepAsync(email));
        var code = AppCode(secret);
        var all = await Task.WhenAll(many.Select(m => Task.Run(() => m.Client.PostAsJsonAsync("/api/auth/second", new { ticket = m.Ticket, code }))));
        Assert.Equal(1, all.Count(r => r.IsSuccessStatusCode));
    }

    [Fact]
    public async Task A_workspace_can_ask_for_a_second_step_also_after_moving_to_it()
    {
        const string email = "a@acme.in";
        var boss = await SignInAsync("boss@big.in", "Bose", "Big"); var p = await SignInAsync(email, "Priya", "Acme");
        (await Post(boss, "/members/invite", new { emails = new[] { email } })).EnsureSuccessStatusCode();
        var invited = Assert.Single((await Read(await p.Client.GetAsync("/api/me/invitations"))).EnumerateArray()).GetProperty("id").GetGuid();
        var big = (await Read(await Post(p, $"/me/invitations/{invited}/join"))).GetProperty("workspaceId").GetGuid();
        object Rules(string step) => new { inviteDomains = Array.Empty<string>(), secondStep = step, sessionLength = "Standard" };
        await Read(await boss.Client.PutAsJsonAsync("/api/workspace/security", Rules("Everyone")));

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/switch") { Content = JsonContent.Create(new { workspaceId = big }) }; req.Headers.Add("Cookie", $"{TokenService.RefreshCookie}={p.Cookie}");
        var there = await Read(await p.Client.SendAsync(req));
        Assert.Equal(HttpStatusCode.Unauthorized, (await p.Client.GetAsync("/api/projects")).StatusCode); // the token for the workspace that was left
        p.Client.DefaultRequestHeaders.Authorization = new("Bearer", there.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await p.Client.GetAsync("/api/projects")).StatusCode); // seven days to set it up
        Assert.NotEqual(JsonValueKind.Null, there.GetProperty("me").GetProperty("secondStepBy").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await p.Client.PutAsJsonAsync("/api/workspace/security", Rules("Nobody"))).StatusCode); // a member there
        await DbAsync(db => db.Workspaces.Where(w => w.Id == big).ExecuteUpdateAsync(s => s.SetProperty(w => w.SecondStepSince, DateTimeOffset.UtcNow.AddDays(-8))));
        var shut = await p.Client.GetAsync("/api/projects");
        Assert.Equal((HttpStatusCode.Forbidden, "SECOND_STEP"), (shut.StatusCode, (await shut.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString()));
        Assert.Equal(HttpStatusCode.OK, (await p.Client.GetAsync("/api/me")).StatusCode);
        var (_, codes) = await TurnOnAsync(p, email);
        Assert.Equal(HttpStatusCode.OK, (await p.Client.GetAsync("/api/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(p, "/me/second-step/off", new { code = codes[0] })).StatusCode);
    }

    [Fact]
    public async Task Company_rules_for_domains_session_length_and_signing_everyone_out()
    {
        var boss = await SignInAsync("boss@big.in", "Bose", "Big");
        (await Post(boss, "/members/invite", new { emails = new[] { "dev@big.in" } })).EnsureSuccessStatusCode();
        var c = Anyone(); await StartAsync(c, "dev@big.in");
        var res = await c.VerifyAsync(new { email = "dev@big.in", code = await factory.LatestCodeAsync("dev@big.in"), name = "Dev" }); var dev = await Read(res);
        c.DefaultRequestHeaders.Authorization = new("Bearer", dev.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/workspace/security")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsync("/api/workspace/security/sign-out-everyone", null)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await boss.Client.PutAsJsonAsync("/api/workspace/security", new { inviteDomains = new[] { "not a domain" }, secondStep = "Nobody", sessionLength = "Standard" })).StatusCode);
        await Read(await boss.Client.PutAsJsonAsync("/api/workspace/security", new { inviteDomains = new[] { "@Big.in " }, secondStep = "Nobody", sessionLength = "Day" }));
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(boss, "/members/invite", new { emails = new[] { "x@notbig.in" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(boss, "/members/invite", new { emails = new[] { "x@sub.big.in" } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(boss, "/members/invite", new { emails = new[] { "x@big.in" } })).StatusCode);

        // A day is over for a sign-in that is 25 hours old, at once.
        var member = dev.GetProperty("me").GetProperty("userId").GetGuid();
        await DbAsync(db => db.SignInSessions.Where(s => s.UserId == member).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndsAt, x => x.EndsAt.AddHours(-25))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/projects")).StatusCode);

        await StartAsync(c, "dev@big.in"); dev = await Read(await VerifyAsync(c, "dev@big.in", await factory.LatestCodeAsync("dev@big.in")));
        c.DefaultRequestHeaders.Authorization = new("Bearer", dev.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/projects")).StatusCode);
        await Read(await Post(boss, "/workspace/security/sign-out-everyone"));
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), ((await c.GetAsync("/api/projects")).StatusCode, (await boss.Client.GetAsync("/api/projects")).StatusCode));
        Assert.Equal(3, await DbAsync(db => db.AuditLogs.CountAsync(a => a.Action.StartsWith("security."))));
    }

    [Fact]
    public async Task The_owners_address_is_never_a_member_anywhere()
    {
        await using var app = WithOwner();
        var c = Anyone(app); await StartAsync(c, PlatformOwner);
        var res = await VerifyAsync(c, PlatformOwner, await factory.LatestCodeAsync(PlatformOwner), "Owner", "Mine");
        Assert.Equal((HttpStatusCode.Forbidden, "OWNER_ACCOUNT"), (res.StatusCode, (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString()));
        Assert.Null(CookieOf(res));
        var p = await SignInAsync("a@acme.in", "Priya", "Acme", app);
        var no = await Post(p, "/members/invite", new { emails = new[] { "fine@acme.in", " Owner@Platform.test " } });
        Assert.Equal(HttpStatusCode.BadRequest, no.StatusCode); Assert.Equal("This address can't be used here.", (await no.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("emails")[0].GetString());
        // Someone who was a member before the address became the owner's.
        var old = await SignInAsync(PlatformOwner, "Owner", "Mine");
        Assert.Equal(HttpStatusCode.OK, (await old.Client.GetAsync("/api/me")).StatusCode);
        var now = Anyone(app); now.DefaultRequestHeaders.Authorization = new("Bearer", old.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await now.GetAsync("/api/me")).StatusCode);
        var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh"); refresh.Headers.Add("Cookie", $"{TokenService.RefreshCookie}={old.Cookie}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await now.SendAsync(refresh)).StatusCode);
    }

    [Fact]
    public async Task An_invitation_can_be_joined_or_turned_down_only_by_the_person()
    {
        var boss = await SignInAsync("boss@big.in", "Bose", "Big"); var stranger = await SignInAsync("x@evil.test", "X", "X");
        (await Post(boss, "/members/invite", new { emails = new[] { "dev@acme.in", "no@acme.in" } })).EnsureSuccessStatusCode();
        var c = Anyone(); await StartAsync(c, "dev@acme.in");
        var next = await Read(await AskAsync(c, "dev@acme.in", await factory.LatestCodeAsync("dev@acme.in")));
        Assert.False(next.TryGetProperty("accessToken", out _));
        var asked = Assert.Single(next.GetProperty("invitations").EnumerateArray()); var id = asked.GetProperty("id").GetGuid(); var ticket = next.GetProperty("ticket").GetString();
        Assert.Equal(("Big", "Bose"), (asked.GetProperty("workspace").GetString(), asked.GetProperty("invitedBy").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, (await Post(stranger, $"/me/invitations/{id}/join")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anyone().PostAsJsonAsync("/api/auth/join", new { ticket, id })).StatusCode); // a stolen ticket, elsewhere
        var both = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => c.PostAsJsonAsync("/api/auth/join", new { ticket, id, name = "Dev" }))));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));

        var n = Anyone(); await StartAsync(n, "no@acme.in");
        next = await Read(await AskAsync(n, "no@acme.in", await factory.LatestCodeAsync("no@acme.in")));
        Assert.Equal(HttpStatusCode.NoContent, (await n.PostAsJsonAsync("/api/auth/decline", new { ticket = next.GetProperty("ticket").GetString(), id = next.GetProperty("invitations")[0].GetProperty("id").GetGuid() })).StatusCode);
        await StartAsync(n, "no@acme.in"); Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(n, "no@acme.in", await factory.LatestCodeAsync("no@acme.in"))).StatusCode); // no account, as before
        Assert.True(await DbAsync(db => db.Notifications.IgnoreQueryFilters().AnyAsync(x => x.Title == "no@acme.in said no to your invitation")));
    }

    [Fact]
    public async Task A_tab_of_another_workspace_is_told_and_nothing_is_renewed()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        Task<HttpResponseMessage> Refresh(Guid expect) { var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh") { Content = JsonContent.Create(new { memberId = expect }) }; req.Headers.Add("Cookie", $"{TokenService.RefreshCookie}={p.Cookie}"); return Anyone().SendAsync(req); }
        var no = await Refresh(Guid.NewGuid());
        Assert.Equal((HttpStatusCode.Conflict, "WORKSPACE_CHANGED"), (no.StatusCode, (await no.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString())); Assert.Null(CookieOf(no));
        Assert.Equal(HttpStatusCode.OK, (await Refresh(p.Me.GetProperty("memberId").GetGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WithCookieAsync("/api/auth/refresh", p.Cookie)).StatusCode); // a page that was opened just now expects nobody
    }

    [Fact]
    public async Task Time_of_use_is_written_now_and_then_and_an_unused_sign_in_ends()
    {
        var p = await SignInAsync("a@acme.in", "Priya", "Acme");
        Task<DateTimeOffset> Used() => DbAsync(db => db.SignInSessions.Select(s => s.LastUsedAt).SingleAsync());
        Task<int> Back(TimeSpan by) => DbAsync(db => db.SignInSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedAt, DateTimeOffset.UtcNow - by)));
        var at = await Used(); await p.Client.GetAsync("/api/projects"); Assert.Equal(at, await Used());
        await Back(TimeSpan.FromMinutes(6)); await p.Client.GetAsync("/api/projects"); Assert.True(await Used() > DateTimeOffset.UtcNow.AddMinutes(-1));
        await Back(TimeSpan.FromDays(6.9)); Assert.Equal(HttpStatusCode.OK, (await p.Client.GetAsync("/api/projects")).StatusCode);
        await Back(TimeSpan.FromDays(7.1)); Assert.Equal(HttpStatusCode.Unauthorized, (await p.Client.GetAsync("/api/projects")).StatusCode); // an owner; others have 14 days
        Assert.Equal((TimeSpan.FromDays(14), TimeSpan.FromDays(60)), Sessions.Limits(MemberRole.Member, SessionLength.Standard));
    }

    [Theory]
    [InlineData("Some.One+news@gmail.com", "someone@gmail.com")]
    [InlineData("some.one@googlemail.com", "someone@gmail.com")]
    [InlineData("some.one+x@acme.in", "some.one@acme.in")]
    [InlineData("+x@acme.in", "+x@acme.in")]
    public void Mailboxes_are_told_apart(string email, string inbox) => Assert.Equal(inbox, SignUpRules.Inbox(LoginCodeService.Normalize(email)));

    [Theory]
    [InlineData("priya@gmail.com", true)]
    [InlineData("priya.rao@sales.acme.co.in", true)]
    [InlineData("o'neil@acme.in", true)]
    [InlineData("x@deep.mailinator.com", false)]
    [InlineData("x@acme.local", false)]
    [InlineData("x@acme", false)]
    [InlineData("x@xn--p1b6ci4b4b3a.xn--h2brj9c", true)]
    public void Ordinary_addresses_are_fine(string email, bool ok) => Assert.Equal(ok, SignUpRules.Problem(email) is null);

    /// <summary>People who are signed in when this is released. The migration is run on a database as the release before left it.</summary>
    [Fact]
    public async Task Whoever_is_signed_in_stays_signed_in_through_the_update()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var p = await SignInAsync("some.one+a@gmail.com", "Priya", "Acme");
        var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db.Database);
        await migrator.MigrateAsync("SecContent");
        await db.Database.ExecuteSqlRawAsync("update \"RefreshTokens\" set \"SessionId\" = '00000000-0000-0000-0000-000000000000', \"Device\" = 'Chrome on Windows', \"ExpiresAt\" = now() + interval '3 days', \"CreatedAt\" = now() - interval '27 days'");
        await migrator.MigrateAsync();
        var res = await WithCookieAsync("/api/auth/refresh", p.Cookie);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        p.Client.DefaultRequestHeaders.Authorization = new("Bearer", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        var device = Assert.Single((await Read(await p.Client.GetAsync("/api/auth/sessions"))).EnumerateArray());
        Assert.Equal("Chrome on Windows", device.GetProperty("device").GetString());
        Assert.True(device.GetProperty("signedInAt").GetDateTimeOffset() < DateTimeOffset.UtcNow.AddDays(-26));
        Assert.Equal("someone@gmail.com", await DbAsync(d => d.Users.Select(u => u.Inbox).SingleAsync()));
    }
}
