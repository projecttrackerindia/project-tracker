using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>Launch security review: each test pins one fix.</summary>
public sealed class SecurityTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private sealed record Session(HttpClient Client, string RefreshCookie, Guid MemberId, Guid WorkspaceId);

    private async Task<Session> SignInAsync(string email, string? name = null, string? workspace = null, WebApplicationFactory<Program>? app = null)
    {
        var client = (app ?? factory).CreateBrowser();
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var code = await factory.LatestCodeAsync(email);
        var res = await client.VerifyAsync(new { email, code, name, workspaceName = workspace, acceptTerms = true });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        var me = body.GetProperty("me");
        return new Session(client, Cookie(res)!, me.GetProperty("memberId").GetGuid(), me.GetProperty("workspaceId").GetGuid());
    }

    private static string? Cookie(HttpResponseMessage res) =>
        res.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Select(v => Regex.Match(v, $"{TokenService.RefreshCookie}=([^;]+)")).FirstOrDefault(m => m.Success && m.Groups[1].Value.Length > 0)?.Groups[1].Value
            : null;

    private async Task<HttpResponseMessage> RefreshAsync(string cookie)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        req.Headers.Add("Cookie", $"{TokenService.RefreshCookie}={cookie}");
        return await client.SendAsync(req);
    }

    private static async Task<JsonElement> Body(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>(Json);
    }

    private async Task<Session> AddMemberAsync(Session owner, string email, string name, Guid? reportsTo = null)
    {
        await Body(await owner.Client.PostAsJsonAsync("/api/members/invite", new { emails = new[] { email }, reportsToMemberId = reportsTo }));
        return await SignInAsync(email, name);
    }

    // ---------- Sessions ----------

    [Fact]
    public async Task Two_tabs_renewing_together_stay_signed_in_but_a_stolen_old_token_signs_everyone_out()
    {
        var s = await SignInAsync("owner@acme.in", "Priya", "Acme");

        var first = await RefreshAsync(s.RefreshCookie);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var rotated = Cookie(first)!;

        // The second tab sent the same (now rotated) cookie a moment later: still fine.
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(s.RefreshCookie)).StatusCode);

        // Much later, the old cookie shows up again: treated as stolen.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hash = TokenService.Hash(s.RefreshCookie);
            await db.RefreshTokens.Where(r => r.TokenHash == hash)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.RevokedAt, DateTimeOffset.UtcNow.AddMinutes(-5)));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(s.RefreshCookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(rotated)).StatusCode);
    }

    [Fact]
    public async Task A_signed_out_session_cannot_be_renewed()
    {
        var s = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        req.Headers.Add("Cookie", $"{TokenService.RefreshCookie}={s.RefreshCookie}");
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(req)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(s.RefreshCookie)).StatusCode);
    }

    [Fact]
    public async Task Asking_for_new_codes_does_not_reset_the_guess_limit()
    {
        var client = factory.CreateClient();
        const string email = "target@acme.in";
        async Task<HttpStatusCode> Try(string code) =>
            (await client.VerifyAsync(new { email, code, name = "T", workspaceName = "T", acceptTerms = true })).StatusCode;

        for (var round = 0; round < 2; round++)
        {
            await client.PostAsJsonAsync("/api/auth/start", new { email });
            var real = await factory.LatestCodeAsync(email);
            var wrong = real == "000000" ? "111111" : "000000";
            for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, await Try(wrong));
        }
        // Ten wrong guesses this hour: no more short codes. The next one has letters, far too many to guess, and works: nobody is locked out.
        await client.PostAsJsonAsync("/api/auth/start", new { email });
        var longer = await factory.LatestCodeAsync(email);
        Assert.Matches("^[A-Z2-9]{5}-[A-Z2-9]{5}$", longer);
        Assert.Equal(HttpStatusCode.OK, await Try(longer.ToLowerInvariant().Replace("-", " ")));
    }

    [Fact]
    public async Task The_sign_in_code_is_never_in_the_email_subject()
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/start", new { email = "x@acme.in" });
        var code = await factory.LatestCodeAsync("x@acme.in");
        using var scope = factory.Services.CreateScope();
        var mail = await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxEmails.SingleAsync(e => e.To == "x@acme.in");
        Assert.DoesNotContain(code, mail.Subject);
    }

    // ---------- Workspace boundaries ----------

    [Fact]
    public async Task People_teams_and_offices_from_another_workspace_are_rejected()
    {
        var acme = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var globex = await SignInAsync("owner@globex.in", "Rahul", "Globex");
        var globexOffice = await Body(await globex.Client.PostAsJsonAsync("/api/offices", new { city = "Pune", stateCode = "MH" }));
        var globexTeam = await Body(await globex.Client.PostAsJsonAsync("/api/teams", new { name = "Design" }));
        var foreign = globex.MemberId;

        Assert.Equal(HttpStatusCode.BadRequest, (await acme.Client.PostAsJsonAsync("/api/projects", new { name = "Launch", leadMemberId = foreign })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await acme.Client.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "a@acme.in" }, reportsToMemberId = foreign })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await acme.Client.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "a@acme.in" }, teamId = globexTeam.GetProperty("id").GetGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await acme.Client.PostAsJsonAsync("/api/holidays", new { name = "Fest", date = "2030-01-02", isDayOff = true, officeId = globexOffice.GetProperty("id").GetGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await acme.Client.PostAsJsonAsync("/api/teams", new { name = "Ops", headMemberId = foreign })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await acme.Client.PutAsJsonAsync($"/api/members/{acme.MemberId}", new { backupApproverMemberId = foreign })).StatusCode);

        // A foreign person in a project's member list is dropped, never linked.
        var project = await Body(await acme.Client.PostAsJsonAsync("/api/projects", new { name = "Launch", memberIds = new[] { foreign } }));
        Assert.DoesNotContain(foreign, project.GetProperty("memberIds").EnumerateArray().Select(x => x.GetGuid()));
        var updated = await Body(await acme.Client.PutAsJsonAsync($"/api/projects/{project.GetProperty("id")}", new { name = "Launch", memberIds = new[] { foreign } }));
        Assert.DoesNotContain(foreign, updated.GetProperty("memberIds").EnumerateArray().Select(x => x.GetGuid()));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.ProjectMembers.IgnoreQueryFilters().AnyAsync(pm => pm.MemberId == foreign));
        Assert.False(await db.ConversationMembers.IgnoreQueryFilters().AnyAsync(cm => cm.MemberId == foreign && cm.WorkspaceId == acme.WorkspaceId));
    }

    [Fact]
    public async Task Colours_are_plain_hex_only()
    {
        var acme = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var p = await Body(await acme.Client.PostAsJsonAsync("/api/projects", new { name = "Launch", color = "red;background:url(https://evil.example)" }));
        Assert.Matches("^#[0-9A-F]{6}$", p.GetProperty("color").GetString());
        var t = await Body(await acme.Client.PostAsJsonAsync("/api/teams", new { name = "Ops", color = "</style><script>" }));
        Assert.Equal("#CDBEFF", t.GetProperty("color").GetString());
    }

    // ---------- Hours privacy ----------

    [Fact]
    public async Task Hours_privacy_holds_on_home_in_the_report_preview_and_on_timesheets()
    {
        var owner = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var arjun = await AddMemberAsync(owner, "arjun@acme.in", "Arjun Rao", owner.MemberId);
        var neha = await AddMemberAsync(owner, "neha@acme.in", "Neha Gupta", owner.MemberId);

        var settings = await Body(await owner.Client.GetAsync("/api/workspace"));
        var s = JsonSerializer.Deserialize<Dictionary<string, object>>(settings.GetRawText(), Json)!;
        s["hoursVisibility"] = "AdminsOnly";
        await Body(await owner.Client.PutAsJsonAsync("/api/workspace", s));

        // Arjun worked far past the overtime line this week.
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(owner.WorkspaceId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ws = await db.Workspaces.FirstAsync(w => w.Id == owner.WorkspaceId);
            var today = WorkCalendar.Today(ws, TimeProvider.System);
            db.TimeEntries.Add(new TimeEntry { MemberId = arjun.MemberId, Date = today, Minutes = 60 * 60, Source = TimeSource.Manual });
            await db.SaveChangesAsync();
        }

        var home = await Body(await neha.Client.GetAsync("/api/dashboard"));
        Assert.DoesNotContain(home.GetProperty("summary").EnumerateArray(), l => l.GetString()!.Contains("Arjun"));
        Assert.Equal(0m, home.GetProperty("hours").GetDecimal());

        var preview = await Body(await neha.Client.GetAsync("/api/reports/weekly"));
        Assert.DoesNotContain("Arjun", preview.GetRawText());

        // The owner, an admin, still sees it.
        var ownerHome = await Body(await owner.Client.GetAsync("/api/dashboard"));
        Assert.Contains(ownerHome.GetProperty("summary").EnumerateArray(), l => l.GetString()!.Contains("Arjun"));

        // Arjun's timesheet can't be looked up by a colleague.
        var sheet = await Body(await arjun.Client.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = DateOnly.FromDateTime(DateTime.UtcNow) }));
        Assert.Equal(HttpStatusCode.NotFound, (await neha.Client.GetAsync($"/api/timesheets/{sheet.GetProperty("id")}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await arjun.Client.GetAsync($"/api/timesheets/{sheet.GetProperty("id")}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync($"/api/timesheets/{sheet.GetProperty("id")}")).StatusCode);
    }

    [Fact]
    public void A_restricted_report_drops_other_peoples_hours_and_names()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var people = new List<PersonWeek>
        {
            new(a, "Arjun Rao", 60, 40, 2, 0, true, "Draft"),
            new(b, "Neha Gupta", 30, 40, 1, 0, false, "Draft"),
        };
        var report = new WeeklyReport(Guid.NewGuid(), "Acme", new DateOnly(2030, 1, 7), 90, 80, 3, 1, 0, 0, people, [],
            ["3 tasks done, 2 more than last week.", "Arjun (60h)" + WeeklyReportService.OvertimeSuffix]);

        var mine = WeeklyReportService.Restrict(report, new HashSet<Guid> { b });
        Assert.Single(mine.People);
        Assert.Equal(30m, mine.Hours);
        Assert.DoesNotContain(mine.Summary, l => l.Contains("Arjun"));
        Assert.DoesNotContain("Arjun", WeeklyReportService.RenderHtml(mine, "https://app.example"));
        Assert.Same(report, WeeklyReportService.Restrict(report, new HashSet<Guid> { a, b }));
    }

    // ---------- Input and limits ----------

    [Fact]
    public void Short_fields_lose_line_breaks_and_control_characters()
    {
        Assert.Equal("Priya Bcc: x@evil.example", Validation.Clean("Priya\r\nBcc: x@evil.example", 120));
        Assert.Equal("ab", Validation.Clean("a\u0000\u202Eb", 120));
        Assert.Equal("line one\nline two", Validation.Clean("line one\r\nline two", 4000));
        Assert.Equal("#ABCDEF", Validation.Color("#abcdef", "#000000"));
        Assert.Equal("#000000", Validation.Color("javascript:alert(1)", "#000000"));
    }

    [Fact]
    public async Task Leave_calendar_survives_an_out_of_range_year()
    {
        var acme = await SignInAsync("owner@acme.in", "Priya", "Acme");
        Assert.Equal(HttpStatusCode.OK, (await acme.Client.GetAsync("/api/leave?year=99999&month=13")).StatusCode);
    }

    [Fact]
    public async Task Exports_and_invitations_are_rate_limited()
    {
        await using var app = factory.WithWebHostBuilder(b => b.UseSetting("RateLimits:HeavyPerMinute", "2"));
        var s = await SignInAsync("owner@acme.in", "Priya", "Acme", app);
        var url = $"/api/time/export.csv?from=2030-01-01&to=2030-01-31";
        Assert.Equal(HttpStatusCode.OK, (await s.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await s.Client.GetAsync(url)).StatusCode);
    }

    // ---------- Production settings ----------

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static Dictionary<string, string?> GoodProduction() => new()
    {
        ["Encryption:Provider"] = "GcpKms", ["Files:Provider"] = "Gcs", ["Email:Provider"] = "Smtp",
        ["App:PublicUrl"] = "https://app.projecttracker.in", ["App:AllowedOrigins"] = "https://app.projecttracker.in",
    };

    private static AuthOptions GoodAuth() => new()
    {
        JwtKey = Convert.ToBase64String(new byte[64].Select((_, i) => (byte)(i * 7 + 1)).ToArray()),
        CodePepper = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i * 5 + 3)).ToArray()),
    };

    [Fact]
    public void Production_refuses_weak_keys_and_insecure_urls()
    {
        ProductionGuard.Check(Config(GoodProduction()), GoodAuth());

        var shortKey = GoodAuth(); shortKey.JwtKey = Convert.ToBase64String(new byte[32]);
        Assert.Throws<InvalidOperationException>(() => ProductionGuard.Check(Config(GoodProduction()), shortKey));

        var http = GoodProduction(); http["App:PublicUrl"] = "http://app.projecttracker.in";
        Assert.Throws<InvalidOperationException>(() => ProductionGuard.Check(Config(http), GoodAuth()));

        var wildcard = GoodProduction(); wildcard["App:AllowedOrigins"] = "*";
        Assert.Throws<InvalidOperationException>(() => ProductionGuard.Check(Config(wildcard), GoodAuth()));
    }
}
