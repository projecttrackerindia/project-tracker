using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;

// API tests share one PostgreSQL test database, so they run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ProjectTracker.Tests;

/// <summary>Runs the real API against a throwaway PostgreSQL database.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public static readonly string ConnectionString =
        Environment.GetEnvironmentVariable("TEST_DATABASE")
        ?? "Host=localhost;Port=5432;Database=project_tracker_test;Username=postgres;Password=postgres";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        // UseSetting applies before Program.cs reads configuration (ConfigureAppConfiguration would be too late).
        builder.UseSetting("ConnectionStrings:Default", ConnectionString);
        builder.UseSetting("Database:AutoMigrate", "false");
        builder.UseSetting("Workers:Enabled", "false");
        builder.UseSetting("Auth:RateLimitPerMinute", "1000");
    }

    public async Task ResetDatabaseAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureDeletedAsync();
        Npgsql.NpgsqlConnection.ClearAllPools(); // presence may have opened one meanwhile, which the drop has cut off
        await db.Database.MigrateAsync();
        // Everyone in the tests has been here for a while: the week somebody joins has a smaller target, which would make numbers depend on the day the tests run.
        await db.Database.ExecuteSqlRawAsync("""
            create function long_here() returns trigger language plpgsql as 'begin new."CreatedAt" := new."CreatedAt" - interval ''60 days''; return new; end';
            create trigger long_here before insert on "Members" for each row execute function long_here();
            """);
    }

    /// <summary>Reads the newest sign-in code from the email outbox (emails are not sent in tests).</summary>
    public async Task<string> LatestCodeAsync(string email)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var mail = await db.OutboxEmails.Where(e => e.To == email && e.Subject.Contains("code"))
            .OrderByDescending(e => e.CreatedAt).FirstAsync();
        return Regex.Match(mail.HtmlBody, @"letter-spacing:8px"">([A-Z0-9-]{6,11})<").Groups[1].Value;
    }
}

public sealed class ApiTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpClient> SignInAsync(string email, string? name = null, string? workspace = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var code = await factory.LatestCodeAsync(email);
        var res = await client.VerifyAsync(
            new { email, code, name, workspaceName = workspace, acceptTerms = true });
        res.EnsureSuccessStatusCode();
        var token = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<JsonElement> Body(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>(Json);
    }

    [Fact]
    public async Task Requests_without_sign_in_are_refused()
    {
        var res = await factory.CreateClient().GetAsync("/api/projects");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Wrong_code_is_refused_and_locks_after_five_tries()
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/start", new { email = "x@acme.in" });
        var real = await factory.LatestCodeAsync("x@acme.in");
        var wrong = real == "000000" ? "111111" : "000000";
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.VerifyAsync(new { email = "x@acme.in", code = wrong, name = "X", workspaceName = "X", acceptTerms = true })).StatusCode);
        // Even the right code no longer works after five wrong tries.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.VerifyAsync(new { email = "x@acme.in", code = real, name = "X", workspaceName = "X", acceptTerms = true })).StatusCode);
    }

    [Fact]
    public async Task One_company_can_never_see_another_companys_data()
    {
        var acme = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var other = await SignInAsync("owner@globex.in", "Rahul", "Globex");

        var project = await Body(await acme.PostAsJsonAsync("/api/projects", new { name = "Secret launch" }));
        var task = await Body(await acme.PostAsJsonAsync("/api/tasks", new { projectId = project.GetProperty("id").GetGuid(), title = "Plan" }));

        Assert.Empty((await Body(await other.GetAsync("/api/projects"))).EnumerateArray());
        Assert.Empty((await Body(await other.GetAsync("/api/tasks"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/tasks/{task.GetProperty("id")}")).StatusCode);
    }

    [Fact]
    public async Task Comments_and_messages_are_stored_encrypted()
    {
        var acme = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var project = await Body(await acme.PostAsJsonAsync("/api/projects", new { name = "Payments" }));
        var task = await Body(await acme.PostAsJsonAsync("/api/tasks", new { projectId = project.GetProperty("id").GetGuid(), title = "Webhook" }));
        var comment = await Body(await acme.PostAsJsonAsync($"/api/tasks/{task.GetProperty("id")}/comments", new { body = "The vendor price is 4 lakh" }));
        Assert.Equal("The vendor price is 4 lakh", comment.GetProperty("body").GetString());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.Comments.IgnoreQueryFilters().SingleAsync();
        Assert.DoesNotContain("lakh", System.Text.Encoding.UTF8.GetString(stored.BodyCipher));
    }

    [Fact]
    public async Task Holiday_lowers_the_weekly_target_and_timesheet_goes_to_the_manager()
    {
        var owner = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var ownerMe = await Body(await owner.GetAsync("/api/me"));
        await Body(await owner.PostAsJsonAsync("/api/members/invite",
            new { emails = new[] { "vikram@acme.in" }, role = "Member", reportsToMemberId = ownerMe.GetProperty("memberId").GetGuid() }));
        var vikram = await SignInAsync("vikram@acme.in", "Vikram");

        // A recent past week with no national holiday in it; the company adds its own day off on Wednesday.
        var monday = PastWeekWithoutNationalHoliday();
        await Body(await owner.PostAsJsonAsync("/api/holidays", new { name = "Team offsite", date = monday.AddDays(2), isDayOff = true }));

        var project = await Body(await owner.PostAsJsonAsync("/api/projects", new { name = "Payments" }));
        var task = await Body(await vikram.PostAsJsonAsync("/api/tasks", new { projectId = project.GetProperty("id").GetGuid(), title = "Refunds" }));
        await Body(await vikram.PostAsJsonAsync("/api/time", new { taskId = task.GetProperty("id").GetGuid(), date = monday, hours = 8 }));

        // One day off, so the week expects 32 hours, not 40.
        var week = await Body(await vikram.GetAsync($"/api/time/week?weekStart={monday:yyyy-MM-dd}"));
        Assert.Equal(32m, week.GetProperty("expected").GetDecimal());
        Assert.Equal(8m, week.GetProperty("total").GetDecimal());

        await Body(await vikram.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = monday }));
        var queue = await Body(await owner.GetAsync("/api/timesheets/review"));
        var sheet = Assert.Single(queue.EnumerateArray());

        // A submitted week is locked: no more edits until it is returned.
        Assert.Equal(HttpStatusCode.Conflict,
            (await vikram.PostAsJsonAsync("/api/time", new { taskId = task.GetProperty("id").GetGuid(), date = monday.AddDays(1), hours = 1 })).StatusCode);

        await Body(await owner.PostAsJsonAsync($"/api/timesheets/{sheet.GetProperty("id")}/approve", new { note = "Thanks" }));
        Assert.Empty((await Body(await owner.GetAsync("/api/timesheets/review"))).EnumerateArray());
    }

    private static DateOnly PastWeekWithoutNationalHoliday()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 7);
        bool National(DateOnly d) => (d.Month, d.Day) is (1, 26) or (8, 15) or (10, 2) or (12, 25);
        while (Enumerable.Range(0, 7).Any(i => National(monday.AddDays(i)))) monday = monday.AddDays(-7);
        return monday;
    }

    [Fact]
    public async Task Members_cannot_do_admin_things()
    {
        var owner = await SignInAsync("owner@acme.in", "Priya", "Acme");
        await Body(await owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "dev@acme.in" } }));
        var dev = await SignInAsync("dev@acme.in", "Dev");
        Assert.Equal(HttpStatusCode.Forbidden, (await dev.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "y@acme.in" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dev.GetAsync("/api/audit")).StatusCode);
    }

    [Fact]
    public async Task People_can_download_all_their_data()
    {
        var acme = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var export = await Body(await acme.GetAsync("/api/me/export"));
        Assert.Equal("owner@acme.in", export.GetProperty("profile").GetProperty("email").GetString());
    }
}

public sealed class ExtrasTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Sample_project_search_import_and_export_work()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await client.PostAsJsonAsync("/api/auth/start", new { email = "owner@acme.in" });
        var code = await factory.LatestCodeAsync("owner@acme.in");
        var session = await (await client.VerifyAsync(new { email = "owner@acme.in", code, name = "Priya", workspaceName = "Acme", acceptTerms = true }))
            .Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());

        var sample = await (await client.PostAsync("/api/sample-project", null)).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = sample.GetProperty("id").GetGuid();
        Assert.Equal(6, (await client.GetFromJsonAsync<JsonElement>($"/api/tasks?projectId={projectId}")).GetArrayLength());

        var found = await client.GetFromJsonAsync<JsonElement>("/api/search?q=contact");
        Assert.Equal("DEMO-3", found.GetProperty("tasks")[0].GetProperty("key").GetString());

        var import = await (await client.PostAsJsonAsync($"/api/projects/{projectId}/import",
            new { csv = "Title,Assignee email,Due date,Estimate,Priority\r\nWrite FAQ,owner@acme.in,31/12/2026,2,High\r\nTranslate,nobody@acme.in,,,\r\n" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, import.GetProperty("added").GetInt32());
        Assert.Single(import.GetProperty("errors").EnumerateArray());

        var csv = await client.GetStringAsync("/api/time/export.csv?from=2026-01-01&to=2026-12-31");
        Assert.StartsWith("Date,Person", csv.TrimStart('\uFEFF'));
    }
}

public sealed class RetentionTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Old_personal_data_is_deleted_and_recent_data_is_kept()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AuditLogs.Add(new ProjectTracker.Api.Domain.AuditLog { Action = "old", CreatedAt = DateTimeOffset.UtcNow.AddYears(-2) });
            db.AuditLogs.Add(new ProjectTracker.Api.Domain.AuditLog { Action = "recent" });
            db.OutboxEmails.Add(new ProjectTracker.Api.Domain.OutboxEmail { To = "a@b.in", Subject = "x", HtmlBody = "", SentAt = DateTimeOffset.UtcNow.AddDays(-40), CreatedAt = DateTimeOffset.UtcNow.AddDays(-40) });
            await db.SaveChangesAsync();
        }
        var worker = new ProjectTracker.Api.Services.RetentionWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ProjectTracker.Api.Services.RetentionWorker>.Instance);
        Assert.Equal(2, await worker.RunOnceAsync(CancellationToken.None));

        using var check = factory.Services.CreateScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(["recent"], await after.AuditLogs.IgnoreQueryFilters().Select(a => a.Action).ToListAsync());
        Assert.Empty(await after.OutboxEmails.IgnoreQueryFilters().ToListAsync());
    }
}
