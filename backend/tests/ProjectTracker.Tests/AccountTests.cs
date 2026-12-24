using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
#pragma warning disable EF1002 // table names from our own model
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Tests;

/// <summary>Leave allowances, handing over, devices, another email address, and deleting people and workspaces for good.</summary>
public sealed class AccountTests(ApiFactory baseFactory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string Chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/140.0 Safari/537.36", Phone = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) Version/18.0 Mobile Safari/604.1";
    /// <summary>Runs with the real clock until a test moves it on.</summary>
    private sealed class Clock : TimeProvider { public TimeSpan Ahead; public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead; }
    private readonly Clock clock = new();
    private WebApplicationFactory<Program> factory = null!;
    private static readonly Workspace India = new() { Name = "" };
    private DateOnly Today => WorkCalendar.Today(India, clock);

    public async Task InitializeAsync()
    {
        await baseFactory.ResetDatabaseAsync();
        factory = baseFactory.WithWebHostBuilder(b =>
        {
            foreach (var k in new[] { "Heavy", "Chat", "Files", "Requests" }) b.UseSetting($"RateLimits:{k}PerMinute", "100000");
            b.UseSetting("Auth:CodesPerWindow", "100"); b.UseSetting("Auth:SessionRateLimitPerMinute", "100000"); b.UseSetting("Platform:Admins", "boss@pt.in");
            b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock)));
        });
    }
    public async Task DisposeAsync() => await factory.DisposeAsync();

    private sealed record Person(HttpClient Http, Guid Id, Guid Workspace, string Cookie, string Email);

    private async Task<Person> SignIn(string email, string? name = null, string? workspace = null, string agent = Chrome)
    {
        var c = factory.CreateBrowser();
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", agent);
        (await c.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var res = await c.VerifyAsync(new { email, code = await baseFactory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true });
        var s = await Json(res);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", s.GetProperty("accessToken").GetString());
        return new(c, s.GetProperty("me").GetProperty("memberId").GetGuid(), s.GetProperty("me").GetProperty("workspaceId").GetGuid(), CookieOf(res), email);
    }
    private static string CookieOf(HttpResponseMessage r) => r.Headers.GetValues("Set-Cookie").Select(v => Regex.Match(v, "pt_refresh=([^;]+)").Groups[1].Value).First(v => v.Length > 0);
    private async Task<Person> Join(Person owner, string email, string name, Guid? boss = null, string role = "Member")
    {
        await Json(await owner.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { email }, reportsToMemberId = boss, role }));
        return await SignIn(email, name);
    }
    private async Task<HttpStatusCode> Renew(string cookie) => (await Post("/api/auth/refresh", cookie)).StatusCode;
    private async Task<HttpResponseMessage> Post(string url, string cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url); req.Headers.Add("Cookie", $"pt_refresh={cookie}");
        return await factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }).SendAsync(req);
    }
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var t = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{r.RequestMessage?.Method} {r.RequestMessage?.RequestUri}: {(int)r.StatusCode} {t}");
        return t.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(t);
    }
    private static async Task Is(int status, Task<HttpResponseMessage> call) { var r = await call; Assert.True(status == (int)r.StatusCode, $"{r.RequestMessage?.RequestUri}: {(int)r.StatusCode}, expected {status}. {await r.Content.ReadAsStringAsync()}"); }
    private async Task Db(Guid ws, Func<AppDbContext, Task> work) { using var s = factory.Services.CreateScope(); s.ServiceProvider.GetRequiredService<TenantContext>().Set(ws); await work(s.ServiceProvider.GetRequiredService<AppDbContext>()); }
    private async Task<T> Read<T>(Guid ws, Func<AppDbContext, Task<T>> read) { T v = default!; await Db(ws, async db => v = await read(db)); return v; }
    private Task<int> Daily() => new RetentionWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<RetentionWorker>.Instance).RunOnceAsync(default);
    private async Task<string> Confirm(Person p, string what) { await Is(202, p.Http.PostAsJsonAsync("/api/me/confirm-code", new { @for = what })); return await baseFactory.LatestCodeAsync(p.Email); }
    private DateOnly Monday(int weeks) => WorkCalendar.WeekStart(Today).AddDays(7 * weeks);

    // ---------- Leave ----------
    [Fact]
    public void Allowances_by_the_year_by_the_month_and_for_people_who_join_later()
    {
        var april = new DateOnly(2026, 4, 1);
        static decimal Sum(IEnumerable<(string, decimal Days)> x) => x.Sum(y => y.Days);
        var yearly = new LeaveRule { Kind = LeaveKind.Paid, Active = true, DaysPerYear = 18 }; var monthly = new LeaveRule { Kind = LeaveKind.Casual, Active = true, DaysPerYear = 10, Monthly = true };
        Assert.Equal(18, Sum(LeaveBook.Due(yearly, april, new(2026, 4, 1), null)));
        Assert.Equal(9, Sum(LeaveBook.Due(yearly, april, new(2026, 10, 9), new(2026, 10, 9)))); // October to March
        Assert.Equal(18, Sum(LeaveBook.Due(yearly, april, new(2026, 10, 9), new(2024, 1, 1))));
        Assert.Equal(0.83m, Sum(LeaveBook.Due(monthly, april, new(2026, 4, 30), null)));
        Assert.Equal(10, Sum(LeaveBook.Due(monthly, april, new(2027, 3, 31), null))); // never 9.96
        Assert.Empty(LeaveBook.Due(new LeaveRule { Kind = LeaveKind.Paid, DaysPerYear = 18 }, april, new(2026, 5, 1), null)); // switched off
        var p = new LeavePolicy { YearStartMonth = 4 };
        Assert.Equal(april, LeaveBook.YearOf(p, new(2027, 3, 31))); Assert.Equal(april.AddYears(1), LeaveBook.YearOf(p, new(2027, 4, 1)));
    }

    private static object Rules(int start = 1, decimal paid = 12, decimal carry = 5) => new
    {
        on = true, yearStartMonth = start, rules = new object[]
        {
            new { kind = "Paid", active = true, daysPerYear = paid, monthly = false, carryOver = carry }, new { kind = "Sick", active = true, daysPerYear = 6, monthly = false, carryOver = 0 },
            new { kind = "CompOff", active = true, daysPerYear = 0, monthly = false, carryOver = 0 },
        },
    };
    private static async Task<JsonElement> Balance(Person p, string kind, string query = "") =>
        (await Json(await p.Http.GetAsync("/api/leave/balances" + query))).GetProperty("balances").EnumerateArray().First(b => b.GetProperty("kind").GetString() == kind);
    private static decimal Num(JsonElement e, string n) => e.GetProperty(n).GetDecimal();

    [Fact]
    public async Task Leave_is_counted_from_asking_to_the_next_year()
    {
        var owner = await SignIn("o@acme.in", "Omar Owner", "Acme"); var boss = await Join(owner, "m@acme.in", "Mira Manager", owner.Id); var dev = await Join(owner, "d@acme.in", "Dev Worker", boss.Id); var other = await Join(owner, "p@acme.in", "Pia Peer", owner.Id);
        Assert.False((await Json(await dev.Http.GetAsync("/api/leave/balances"))).GetProperty("on").GetBoolean()); // nothing until someone sets it up
        await Is(403, dev.Http.PutAsJsonAsync("/api/leave/rules", Rules()));
        // A year that is well inside its bounds, whatever day the tests run on.
        var start = Today.Month is >= 4 and <= 12 && Today.Month != 3 ? 4 : 1;
        if (start == 1 && Today.Month == 12) start = 4;
        await Json(await owner.Http.PutAsJsonAsync("/api/leave/rules", Rules(start)));
        Assert.Equal(12, Num(await Balance(dev, "Paid"), "left"));

        // Two people asking at the same moment, and again tomorrow: given once.
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => dev.Http.GetAsync("/api/leave/balances")));
        using (var s = factory.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<TenantContext>().Set(owner.Workspace); var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
            var ws = await db.Workspaces.FirstAsync(w => w.Id == owner.Workspace); var book = s.ServiceProvider.GetRequiredService<LeaveBook>();
            await book.CreditAsync(ws, default, force: true); await book.CreditAsync(ws, default, force: true);
        }
        Assert.Equal(8, await Read(owner.Workspace, db => db.Set<LeaveLine>().CountAsync())); // four people, two kinds

        // Asked for: a whole week, and half a sick day the week after.
        var week = Monday(1);
        var asked = await Json(await dev.Http.PostAsJsonAsync("/api/leave", new { type = "Leave", kind = "Paid", startDate = week, endDate = week.AddDays(4), reason = "Wedding" }));
        await Is(400, dev.Http.PostAsJsonAsync("/api/leave", new { type = "Leave", kind = "Casual", startDate = week.AddDays(7), endDate = week.AddDays(7) })); // not used here
        await Json(await dev.Http.PostAsJsonAsync("/api/leave", new { type = "HalfDay", kind = "Sick", startDate = week.AddDays(7), endDate = week.AddDays(7) }));
        var paid = await Balance(dev, "Paid"); Assert.Equal((12, 5), (Num(paid, "left"), Num(paid, "waiting")));
        async Task<List<JsonElement>> Seen(Person p) => [.. (await Json(await p.Http.GetAsync($"/api/leave?from={week:yyyy-MM-dd}&to={week.AddDays(20):yyyy-MM-dd}"))).GetProperty("leave").EnumerateArray()];
        var request = (await Seen(boss)).First(l => l.GetProperty("startDate").GetString() == $"{week:yyyy-MM-dd}");
        Assert.Equal(7, Num(request, "leftAfter")); // shown before saying yes
        foreach (var l in await Seen(boss)) await Json(await boss.Http.PostAsJsonAsync($"/api/leave/{l.GetProperty("id").GetGuid()}/approve", new { }));
        Assert.Equal(7, Num(await Balance(dev, "Paid"), "left")); Assert.Equal(5.5m, Num(await Balance(dev, "Sick"), "left"));
        Assert.All(await Seen(other), l => { Assert.Equal(JsonValueKind.Null, l.GetProperty("kind").ValueKind); Assert.DoesNotContain("Sick", l.ToString()); }); // which kind is nobody else's business

        // A holiday added later gives the day back.
        await Json(await owner.Http.PostAsJsonAsync("/api/holidays", new { name = "Festival", date = week.AddDays(2), isDayOff = true }));
        Assert.Equal(8, Num(await Balance(dev, "Paid"), "left"));

        // By hand: with a reason, by people who may, not for themselves.
        await Is(400, owner.Http.PostAsJsonAsync("/api/leave/adjust", new { memberId = dev.Id, kind = "CompOff", days = 1 }));
        await Json(await owner.Http.PostAsJsonAsync("/api/leave/adjust", new { memberId = dev.Id, kind = "CompOff", days = 1.5, note = "Worked on Sunday" }));
        Assert.Equal(1.5m, Num(await Balance(dev, "CompOff"), "left"));
        Assert.Contains("Worked on Sunday", (await Json(await dev.Http.GetAsync("/api/leave/balances"))).ToString());
        await Is(403, boss.Http.PostAsJsonAsync("/api/leave/adjust", new { memberId = dev.Id, kind = "Paid", days = 9, note = "x" }));

        // Whose balances someone sees: their own, a manager their line, HR everyone.
        await Is(403, other.Http.GetAsync($"/api/leave/balances?memberId={dev.Id}")); await Is(200, boss.Http.GetAsync($"/api/leave/balances?memberId={dev.Id}"));
        async Task<int> Team(Person p) => (await Json(await p.Http.GetAsync("/api/leave/team"))).GetProperty("people").GetArrayLength();
        Assert.Equal((0, 1, 4), (await Team(other), await Team(boss), await Team(owner)));
        await Is(403, boss.Http.GetAsync($"/api/leave/export.csv?from={week:yyyy-MM-dd}&to={week.AddDays(30):yyyy-MM-dd}"));
        Assert.Contains("\"Dev Worker\",\"d@acme.in\",\"Paid leave\"", await (await owner.Http.GetAsync($"/api/leave/export.csv?from={week:yyyy-MM-dd}&to={week.AddDays(30):yyyy-MM-dd}")).Content.ReadAsStringAsync());

        // A changed rule corrects this year, and leaves the hand-made line alone.
        await Json(await owner.Http.PutAsJsonAsync("/api/leave/rules", Rules(start, paid: 20)));
        Assert.Equal((16, 1.5m), (Num(await Balance(dev, "Paid"), "left"), Num(await Balance(dev, "CompOff"), "left")));

        // Next leave year: a fresh allowance, and only five of the sixteen come along.
        clock.Ahead = new DateTimeOffset(LeaveBook.YearOf(new LeavePolicy { YearStartMonth = start }, Today).AddYears(1).AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) - DateTimeOffset.UtcNow;
        paid = await Balance(dev, "Paid"); Assert.Equal((25, 5), (Num(paid, "left"), Num(paid, "carried")));
        Assert.Equal(6, Num(await Balance(dev, "Sick"), "left")); Assert.Equal(0, Num(await Balance(dev, "CompOff"), "left"));
        clock.Ahead += TimeSpan.FromDays(1); Assert.Equal(25, Num(await Balance(dev, "Paid"), "left"));
        Assert.Equal(asked.GetProperty("approver").GetGuid(), boss.Id);
    }

    [Fact]
    public async Task Cancelling_tells_the_approver_and_never_gives_back_days_that_are_over()
    {
        var owner = await SignIn("o@acme.in", "Omar Owner", "Acme"); var dev = await Join(owner, "d@acme.in", "Dev Worker", owner.Id);
        async Task<Guid> Leave(int from, int to) { var l = new LeaveRequest { MemberId = dev.Id, StartDate = Today.AddDays(from), EndDate = Today.AddDays(to), Status = LeaveStatus.Approved, ApproverMemberId = owner.Id }; await Db(owner.Workspace, async db => { db.Add(l); await db.SaveChangesAsync(); }); return l.Id; }
        await Is(409, dev.Http.PostAsync($"/api/leave/{await Leave(-9, -8)}/cancel", null));
        var begun = await Leave(-2, 3); await Is(204, dev.Http.PostAsync($"/api/leave/{begun}/cancel", null));
        var l = await Read(owner.Workspace, db => db.LeaveRequests.FirstAsync(x => x.Id == begun)); Assert.Equal((LeaveStatus.Approved, Today.AddDays(-1)), (l.Status, l.EndDate));
        await Is(204, dev.Http.PostAsync($"/api/leave/{await Leave(10, 12)}/cancel", null)); await Is(404, owner.Http.PostAsync($"/api/leave/{await Leave(20, 21)}/cancel", null)); // not theirs
        Assert.Equal(2, await Read(owner.Workspace, db => db.Notifications.CountAsync(n => n.RecipientMemberId == owner.Id && n.Kind == "leave-cancelled")));

        // For someone else: only who looks after people, and they are told.
        await Is(403, dev.Http.PostAsJsonAsync("/api/leave", new { type = "Leave", startDate = Today.AddDays(40), endDate = Today.AddDays(40), onBehalfOf = owner.Id }));
        Assert.Equal("Approved", (await Json(await owner.Http.PostAsJsonAsync("/api/leave", new { type = "Sick", startDate = Today.AddDays(40), endDate = Today.AddDays(40), onBehalfOf = dev.Id }))).GetProperty("status").GetString());
        Assert.Equal(1, await Read(owner.Workspace, db => db.Notifications.CountAsync(n => n.RecipientMemberId == dev.Id && n.Title == "Time off was added for you")));
    }

    // ---------- Handing over ----------
    [Fact]
    public async Task Nothing_open_stays_with_someone_who_left_and_they_can_come_back()
    {
        var owner = await SignIn("o@acme.in", "Omar Owner", "Acme"); var boss = await Join(owner, "m@acme.in", "Mira Manager", owner.Id); var dev = await Join(owner, "d@acme.in", "Dev Worker", boss.Id); var pia = await Join(owner, "p@acme.in", "Pia Peer", owner.Id);
        var project = (await Json(await owner.Http.PostAsJsonAsync("/api/projects", new { name = "Website", leadMemberId = boss.Id, memberIds = new[] { boss.Id }, visibility = "Team" }))).GetProperty("id").GetGuid();
        var open = (await Json(await owner.Http.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Open", assigneeMemberId = boss.Id }))).GetProperty("id").GetGuid();
        var done = (await Json(await owner.Http.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Done", assigneeMemberId = boss.Id }))).GetProperty("id").GetGuid();
        await Json(await owner.Http.PatchAsJsonAsync($"/api/tasks/{done}", new { status = "Done" }));
        var leave = (await Json(await dev.Http.PostAsJsonAsync("/api/leave", new { type = "Leave", startDate = Today.AddDays(9), endDate = Today.AddDays(9) }))).GetProperty("id").GetGuid();
        await Db(owner.Workspace, async db =>
        {
            db.RunningTimers.Add(new RunningTimer { MemberId = boss.Id, TaskId = open, StartedAt = DateTimeOffset.UtcNow.AddMinutes(-30) });
            db.Timesheets.Add(new Timesheet { MemberId = dev.Id, WeekStart = Monday(-1), Status = TimesheetStatus.Submitted, ReviewerMemberId = boss.Id });
            (await db.Members.FirstAsync(m => m.Id == pia.Id)).BackupApproverMemberId = boss.Id;
            await db.SaveChangesAsync();
        });

        var look = await Json(await owner.Http.GetAsync($"/api/members/{boss.Id}/handover"));
        Assert.Equal((1, 1, 1, 2, 1, true), (look.GetProperty("tasks").GetInt32(), look.GetProperty("leads").GetArrayLength(), look.GetProperty("reports").GetInt32(), look.GetProperty("approvals").GetInt32(), look.GetProperty("backupFor").GetInt32(), look.GetProperty("timerRunning").GetBoolean()));
        await Is(403, pia.Http.GetAsync($"/api/members/{boss.Id}/handover")); await Is(400, owner.Http.DeleteAsync($"/api/members/{boss.Id}?tasksTo={boss.Id}")); await Is(400, owner.Http.DeleteAsync($"/api/members/{boss.Id}?tasksTo={Guid.NewGuid()}"));
        await Is(403, owner.Http.DeleteAsync($"/api/members/{owner.Id}"));

        await Json(await owner.Http.DeleteAsync($"/api/members/{boss.Id}?tasksTo={pia.Id}&projectsTo={pia.Id}"));
        await Db(owner.Workspace, async db =>
        {
            Assert.Equal(pia.Id, (await db.Tasks.FirstAsync(t => t.Id == open)).AssigneeMemberId); Assert.Equal(boss.Id, (await db.Tasks.FirstAsync(t => t.Id == done)).AssigneeMemberId); // what they finished stays theirs
            Assert.Equal(pia.Id, (await db.Projects.FirstAsync()).LeadMemberId); Assert.True(await db.ProjectMembers.AnyAsync(m => m.MemberId == pia.Id));
            Assert.Equal(owner.Id, (await db.LeaveRequests.FirstAsync(l => l.Id == leave)).ApproverMemberId); Assert.Equal(owner.Id, (await db.Timesheets.FirstAsync()).ReviewerMemberId);
            Assert.Equal(owner.Id, (await db.Members.FirstAsync(m => m.Id == dev.Id)).ReportsToMemberId); Assert.Null((await db.Members.FirstAsync(m => m.Id == pia.Id)).BackupApproverMemberId);
            Assert.False(await db.RunningTimers.AnyAsync()); Assert.Equal(30, (await db.TimeEntries.SingleAsync()).Minutes);
            var notice = await db.Notifications.SingleAsync(n => n.RecipientMemberId == pia.Id && n.Kind == "handover"); Assert.Equal("1 task and 1 project", notice.Body);
            Assert.Equal(1, await db.OutboxEmails.CountAsync(e => e.To == "p@acme.in" && e.Subject.StartsWith("You now look after")));
        });
        await Is(200, pia.Http.GetAsync($"/api/tasks/{open}")); // a closed project opened for the one who takes over
        await Is(403, boss.Http.GetAsync("/api/tasks")); Assert.Equal(HttpStatusCode.Unauthorized, await Renew(boss.Cookie));

        // Back again: needs a free seat, and their own mailbox.
        Assert.Contains("Mira", (await Json(await owner.Http.GetAsync("/api/members/former"))).ToString()); await Is(403, pia.Http.PostAsync($"/api/members/{boss.Id}/restore", null));
        await Db(owner.Workspace, db => db.Workspaces.ExecuteUpdateAsync(s => s.SetProperty(w => w.GrantedPlan, "team").SetProperty(w => w.GrantedSeats, 3))); await Is(409, owner.Http.PostAsync($"/api/members/{boss.Id}/restore", null));
        await Db(owner.Workspace, db => db.Workspaces.ExecuteUpdateAsync(s => s.SetProperty(w => w.GrantedSeats, 4))); await Is(200, owner.Http.PostAsync($"/api/members/{boss.Id}/restore", null));
        Assert.Equal(boss.Id, (await SignIn("m@acme.in")).Id);
    }

    // ---------- Devices ----------
    [Fact]
    public async Task Ending_one_device_leaves_the_others()
    {
        var laptop = await SignIn("o@acme.in", "Omar Owner", "Acme"); var phone = await SignIn("o@acme.in", agent: Phone); var third = await SignIn("o@acme.in"); var stranger = await SignIn("x@globex.in", "Xavier", "Globex");
        async Task<List<JsonElement>> List(Person p) => [.. (await Json(await p.Http.GetAsync("/api/auth/sessions"))).EnumerateArray()];
        Assert.Equal(3, (await List(laptop)).Count); Assert.Single(await List(stranger));
        var other = (await List(laptop)).Single(s => s.GetProperty("device").GetString() == "Safari on iPhone"); Assert.False(other.GetProperty("current").GetBoolean());
        await Db(laptop.Workspace, async db => Assert.Equal(["New sign-in: Safari on iPhone", "New sign-in: Chrome on Windows"], await db.OutboxEmails.Where(e => e.Subject.StartsWith("New sign-in")).OrderBy(e => e.CreatedAt).Select(e => e.Subject).ToListAsync())); // not for the first one; the third is another computer of the same kind

        // Renewed a moment ago: neither the new token nor the one before it opens anything afterwards.
        var renewed = CookieOf(await Post("/api/auth/refresh", phone.Cookie)); Assert.Equal(3, (await List(laptop)).Count);
        await Is(404, stranger.Http.DeleteAsync($"/api/auth/sessions/{other.GetProperty("id").GetGuid()}")); await Is(204, laptop.Http.DeleteAsync($"/api/auth/sessions/{other.GetProperty("id").GetGuid()}"));
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.OK), (await Renew(renewed), await Renew(phone.Cookie), await Renew(third.Cookie)));
        await Is(401, phone.Http.PostAsJsonAsync("/api/auth/switch", new { workspaceId = phone.Workspace })); // its access token lives a few minutes more, but can't grow a new sign-in
        await Is(409, laptop.Http.DeleteAsync($"/api/auth/sessions/{(await List(laptop)).Single(s => s.GetProperty("current").GetBoolean()).GetProperty("id").GetGuid()}"));
        await Json(await laptop.Http.PostAsync("/api/auth/sessions/end-others", null));
        Assert.Single(await List(laptop)); Assert.Equal(HttpStatusCode.OK, await Renew(laptop.Cookie)); Assert.Equal(HttpStatusCode.OK, await Renew(stranger.Cookie));
    }

    // ---------- Another address ----------
    [Fact]
    public async Task A_new_email_address_needs_a_code_from_both_and_gives_nothing_away()
    {
        var me = await SignIn("o@acme.in", "Omar Owner", "Acme"); var other = await SignIn("x@globex.in", "Xavier", "Globex"); var phone = await SignIn("o@acme.in", agent: Phone);
        var free = await me.Http.PostAsJsonAsync("/api/me/email/start", new { email = "New@Acme.in" }); var taken = await me.Http.PostAsJsonAsync("/api/me/email/start", new { email = "x@globex.in" });
        Assert.Equal((free.StatusCode, await free.Content.ReadAsStringAsync()), (taken.StatusCode, await taken.Content.ReadAsStringAsync())); Assert.Equal(HttpStatusCode.Accepted, free.StatusCode);
        Assert.Contains(await Read(me.Workspace, db => db.OutboxEmails.Where(e => e.To == "x@globex.in").Select(e => e.Subject).ToListAsync()), s => s == "Someone wanted to use this email address");
        await Json(await me.Http.PostAsJsonAsync("/api/me/email/start", new { email = "new@acme.in" }));
        string from = await baseFactory.LatestCodeAsync("o@acme.in"), to = await baseFactory.LatestCodeAsync("new@acme.in"), wrong = from == "123456" ? "654321" : "123456";
        await Is(400, me.Http.PostAsJsonAsync("/api/me/email/verify", new { email = "new@acme.in", currentCode = wrong, newCode = to }));
        await Is(400, me.Http.PostAsJsonAsync("/api/me/email/verify", new { email = "new@acme.in", currentCode = from, newCode = wrong }));
        await Is(400, me.Http.PostAsJsonAsync("/api/me/email/verify", new { email = "x@globex.in", currentCode = from, newCode = to })); // codes belong to one address
        await Is(400, other.Http.PostAsJsonAsync("/api/me/email/verify", new { email = "new@acme.in", currentCode = from, newCode = to })); // and to one person
        await Is(204, me.Http.PostAsJsonAsync("/api/me/email/verify", new { email = "new@acme.in", currentCode = from, newCode = to }));
        Assert.Equal(me.Id, (await SignIn("new@acme.in")).Id); Assert.Equal(HttpStatusCode.Unauthorized, await Renew(phone.Cookie));
        Assert.Equal(1, await Read(me.Workspace, db => db.OutboxEmails.CountAsync(e => e.To == "o@acme.in" && e.Subject == "Your sign-in address was changed")));
        Assert.NotEqual(me.Id, (await SignIn("o@acme.in", "Someone Else", "Fresh")).Id); // the old address is free again and opens nothing of theirs
    }

    // ---------- Deleting a person ----------
    /// <summary>Every row of every table as text.</summary>
    private Task<string> Everything(string except = "") => Read(Guid.Empty, async db =>
    {
        var all = new System.Text.StringBuilder();
        foreach (var t in db.Model.GetEntityTypes().Select(t => t.GetTableName()!).Distinct().Where(t => t != except))
            foreach (var row in await db.Database.SqlQueryRaw<string>($"select x::text as \"Value\" from \"{t}\" x").ToListAsync()) all.AppendLine($"{t}: {row}");
        return all.ToString();
    });

    [Fact]
    public async Task A_person_is_erased_after_approval_and_the_waiting_time_and_never_before()
    {
        const string name = "Zebulon Quick", mail = "zeb@acme.in";
        var owner = await SignIn("o@acme.in", "Omar Owner", "Acme"); var zeb = await Join(owner, mail, name, owner.Id); var pia = await Join(owner, "p@acme.in", "Pia Peer", zeb.Id);
        var globex = await SignIn("x@globex.in", "Xavier", "Globex"); await Json(await globex.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { mail } })); await (await SignIn(mail)).Http.JoinAllAsync();
        await Json(await zeb.Http.PutAsJsonAsync("/api/me/profile", new { phone = "+91 98765 43210" })); await Json(await owner.Http.PutAsJsonAsync($"/api/members/{zeb.Id}", new { title = "Zebra keeper", role = "Lead" }));
        await Json(await owner.Http.PutAsJsonAsync("/api/leave/rules", Rules())); await Json(await owner.Http.PostAsJsonAsync("/api/leave/adjust", new { memberId = zeb.Id, kind = "Sick", days = 2, note = "Hospital" }));
        var project = (await Json(await owner.Http.PostAsJsonAsync("/api/projects", new { name = "Website", memberIds = new[] { zeb.Id, pia.Id } }))).GetProperty("id").GetGuid();
        var task = (await Json(await owner.Http.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Paint", assigneeMemberId = zeb.Id }))).GetProperty("id").GetGuid();
        await Json(await zeb.Http.PostAsJsonAsync($"/api/tasks/{task}/comments", new { body = "On it @Pia" }));
        await Json(await zeb.Http.PostAsJsonAsync("/api/time", new { taskId = task, date = Today, hours = 2 }));
        await Json(await zeb.Http.PostAsJsonAsync("/api/leave", new { type = "Sick", startDate = Today, endDate = Today, reason = "Unwell" }));

        await Is(409, owner.Http.PostAsync("/api/me/delete-request", null)); // the only owner can't walk away
        await Is(202, zeb.Http.PostAsync("/api/me/delete-request", null)); await Is(202, zeb.Http.PostAsync("/api/me/delete-request", null));
        await Is(403, zeb.Http.GetAsync("/api/privacy/requests")); await Is(403, pia.Http.GetAsync("/api/privacy/requests"));
        var request = (await Json(await owner.Http.GetAsync("/api/privacy/requests"))).EnumerateArray().Single(); var id = request.GetProperty("id").GetGuid();
        int Count(string side, string what) => request.GetProperty("plan").GetProperty(side).EnumerateArray().First(c => c.GetProperty("what").GetString() == what).GetProperty("count").GetInt32();
        Assert.Equal((1, 1, 1, 1), (Count("goes", "reasons for time off"), Count("goes", "open tasks that lose their owner"), Count("stays", "time entries"), Count("stays", "comments")));

        // Looking, waiting a year without an answer, or a wrong code: nothing happens.
        clock.Ahead = TimeSpan.FromDays(100); await Daily(); Assert.Contains(name, await Everything()); clock.Ahead = default;
        await Is(400, owner.Http.PostAsJsonAsync($"/api/privacy/requests/{id}/approve", new { code = "000000" })); var code = await Confirm(owner, "erase");
        await Is(404, globex.Http.PostAsJsonAsync($"/api/privacy/requests/{id}/approve", new { code })); await Is(403, zeb.Http.PostAsJsonAsync($"/api/privacy/requests/{id}/approve", new { code }));
        await Json(await owner.Http.PostAsJsonAsync($"/api/privacy/requests/{id}/approve", new { code }));
        clock.Ahead = TimeSpan.FromDays(Erasure.GraceDays) - TimeSpan.FromMinutes(5); await Daily();
        Assert.Equal(name, await Read(owner.Workspace, db => db.Members.Where(m => m.Id == zeb.Id).Select(m => m.User!.Name).FirstAsync()));

        // The time is over: gone from Acme, still in Globex, whose owner hasn't answered. No promise is kept too early.
        clock.Ahead = TimeSpan.FromDays(Erasure.GraceDays) + TimeSpan.FromMinutes(5); await Daily();
        Assert.Equal("Former member", await Read(owner.Workspace, db => db.Members.Where(m => m.Id == zeb.Id).Select(m => m.User!.Name).FirstAsync()));
        await Is(403, zeb.Http.GetAsync("/api/tasks")); Assert.Equal(1, await Read(globex.Workspace, db => db.Members.CountAsync(m => m.User!.Email == mail && m.Status == MemberStatus.Active)));
        Assert.Equal(0, await Read(owner.Workspace, db => db.OutboxEmails.CountAsync(e => e.Subject == "Your account is deleted")));
        await Db(owner.Workspace, async db =>
        {
            var l = await db.LeaveRequests.SingleAsync(l => l.MemberId == zeb.Id); Assert.Equal((LeaveType.Leave, null), (l.Type, l.ReasonCipher)); // away, not ill
            Assert.Null((await db.Tasks.FirstAsync(t => t.Id == task)).AssigneeMemberId); Assert.Equal(1, await db.TimeEntries.CountAsync(e => e.MemberId == zeb.Id)); Assert.Equal(owner.Id, (await db.Members.FirstAsync(m => m.Id == pia.Id)).ReportsToMemberId);
        });
        Assert.Contains("Former member", (await Json(await owner.Http.GetAsync("/api/audit"))).ToString()); Assert.Equal("[]", (await Json(await owner.Http.GetAsync("/api/members/former"))).ToString());

        // The second workspace answers, and then the account itself goes.
        var second = (await Json(await globex.Http.GetAsync("/api/privacy/requests"))).EnumerateArray().Single().GetProperty("id").GetGuid();
        await Json(await globex.Http.PostAsJsonAsync($"/api/privacy/requests/{second}/approve", new { code = await Confirm(globex, "erase") }));
        clock.Ahead += TimeSpan.FromDays(8); await Daily(); await Daily();
        Assert.Equal(1, await Read(owner.Workspace, db => db.OutboxEmails.CountAsync(e => e.To == mail && e.Subject == "Your account is deleted"))); // the promised email, once
        var left = (await Everything("OutboxEmails")).Split('\n').Where(l => l.Contains(name, StringComparison.OrdinalIgnoreCase) || l.Contains(mail) || l.Contains("98765") || l.Contains("Zebra keeper")).ToList();
        Assert.True(left.Count == 0, string.Join("\n", left));
        Assert.Equal("Pia Peer", await Read(owner.Workspace, db => db.Members.Where(m => m.Id == pia.Id).Select(m => m.User!.Name).FirstAsync()));
    }

    [Fact]
    public async Task Changing_ones_mind_stops_a_deletion()
    {
        var owner = await SignIn("o@acme.in", "Omar Owner", "Acme"); var dev = await Join(owner, "d@acme.in", "Dev Worker");
        async Task<Guid> Ask() { await Is(202, dev.Http.PostAsync("/api/me/delete-request", null)); return (await Json(await owner.Http.GetAsync("/api/privacy/requests"))).EnumerateArray().Single().GetProperty("id").GetGuid(); }
        async Task Approve(Guid r) => await Json(await owner.Http.PostAsJsonAsync($"/api/privacy/requests/{r}/approve", new { code = await Confirm(owner, "erase") }));
        await Approve(await Ask()); await Is(204, dev.Http.DeleteAsync("/api/me/delete-request")); // the person
        var again = await Ask(); await Approve(again); await Is(204, owner.Http.PostAsync($"/api/privacy/requests/{again}/undo", null)); // the owner
        clock.Ahead = TimeSpan.FromDays(60); await Daily();
        Assert.Equal("Dev Worker", await Read(owner.Workspace, db => db.Members.Where(m => m.Id == dev.Id).Select(m => m.User!.Name).FirstAsync()));

        // Someone who became the last owner meanwhile stays until the workspace has another.
        clock.Ahead = default; await Approve(again); await Db(owner.Workspace, async db => { (await db.Members.FirstAsync(m => m.Id == dev.Id)).Role = MemberRole.Owner; (await db.Members.FirstAsync(m => m.Id == owner.Id)).Role = MemberRole.Admin; await db.SaveChangesAsync(); });
        clock.Ahead = TimeSpan.FromDays(60); await Daily(); Assert.Equal(MemberStatus.Active, await Read(owner.Workspace, db => db.Members.Where(m => m.Id == dev.Id).Select(m => m.Status).FirstAsync()));
    }

    // ---------- Closing a workspace ----------
    [Fact]
    public async Task A_closed_workspace_can_be_opened_again_until_its_last_day_and_then_nothing_of_it_is_left()
    {
        var owner = await SignIn("o@acme.in", "Omar Owner", "Acme"); var dev = await Join(owner, "d@acme.in", "Dev Worker"); var pia = await Join(owner, "p@acme.in", "Pia Peer");
        var globex = await SignIn("x@globex.in", "Xavier", "Globex"); await Json(await globex.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "d@acme.in" } })); await (await SignIn("d@acme.in")).Http.JoinAllAsync();
        async Task<Guid> Fill(Person p, Guid with)
        {
            var project = (await Json(await p.Http.PostAsJsonAsync("/api/projects", new { name = "Website", createChat = true }))).GetProperty("id").GetGuid();
            var task = (await Json(await p.Http.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Paint", assigneeMemberId = p.Id }))).GetProperty("id").GetGuid();
            await Json(await p.Http.PostAsJsonAsync($"/api/tasks/{task}/comments", new { body = "Blue" })); await Json(await p.Http.PostAsJsonAsync($"/api/tasks/{task}/checklist", new { text = "Buy" })); await Json(await p.Http.PostAsJsonAsync("/api/timer/start", new { taskId = task }));
            var chat = (await Json(await p.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = with }))).GetProperty("id").GetGuid();
            var file = (await Json(await p.Http.PostAsync($"/api/conversations/{chat}/attachments?name=plan.txt", new ByteArrayContent("the plan"u8.ToArray())))).GetProperty("id").GetGuid();
            await Json(await p.Http.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "Here it is", attachmentIds = new[] { file } }));
            await Json(await p.Http.PutAsJsonAsync("/api/leave/rules", Rules()));
            return file;
        }
        var mine = await Fill(owner, dev.Id); var theirs = await Fill(globex, await Read(globex.Workspace, db => db.Members.Where(m => m.User!.Email == "d@acme.in").Select(m => m.Id).FirstAsync()));
        var secret = (await Json(await dev.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = pia.Id }))).GetProperty("id").GetGuid(); await Json(await dev.Http.PostAsJsonAsync($"/api/conversations/{secret}/messages", new { body = "Between us" }));
        async Task<Dictionary<string, int>> Rows(Guid ws) => await Read(ws, async db => { var d = new Dictionary<string, int>(); foreach (var t in Erasure.Tables(db.Model)) d[t.GetTableName()!] = await db.Database.SqlQueryRaw<int>($"select count(*)::int as \"Value\" from \"{t.GetTableName()}\" where \"WorkspaceId\" = {{0}}", ws).SingleAsync(); return d; });
        var before = await Rows(owner.Workspace); Assert.True(before.Count(x => x.Value > 0) > 18, string.Join(", ", before.Where(x => x.Value == 0).Select(x => x.Key)));

        // The download: everything in it, and nothing that isn't theirs to read.
        await Is(403, dev.Http.GetAsync("/api/workspace/export"));
        using (var zip = new ZipArchive(await (await owner.Http.GetAsync("/api/workspace/export")).Content.ReadAsStreamAsync()))
        {
            string Text(string n) { using var r = new StreamReader(zip.Entries.Single(e => e.FullName == n || e.FullName.EndsWith(n)).Open()); return r.ReadToEnd(); }
            Assert.Contains("Paint", Text("tasks.csv")); Assert.Contains("Blue", Text("comments.csv")); Assert.Contains("Here it is", Text("messages.csv")); Assert.DoesNotContain("Between us", Text("messages.csv")); Assert.Equal("the plan", Text("plan.txt"));
        }

        // Closing: only an owner, with the name and a fresh code.
        await Is(403, dev.Http.PostAsJsonAsync("/api/workspace/close", new { name = "Acme", code = "000000" })); await Is(400, owner.Http.PostAsJsonAsync("/api/workspace/close", new { name = "Acme", code = "000000" }));
        await Is(400, owner.Http.PostAsJsonAsync("/api/workspace/close", new { name = "Globex", code = await Confirm(owner, "close") }));
        async Task Close() => await Json(await owner.Http.PostAsJsonAsync("/api/workspace/close", new { name = "acme", code = await Confirm(owner, "close") }));
        await Close(); await Is(403, owner.Http.GetAsync("/api/tasks")); await Is(403, dev.Http.GetAsync("/api/tasks")); await Is(403, dev.Http.PostAsync("/api/workspace/reopen", null)); await Is(200, dev.Http.GetAsync("/api/workspace/closure")); await Is(200, owner.Http.GetAsync("/api/workspace/export"));
        clock.Ahead = TimeSpan.FromDays(29); await Daily(); await Daily();
        Assert.Equal(1, await Read(owner.Workspace, db => db.OutboxEmails.CountAsync(e => e.To == "o@acme.in" && e.Subject.StartsWith("Acme will be deleted on"))));
        await Is(204, owner.Http.PostAsync("/api/workspace/reopen", null)); await Is(200, dev.Http.GetAsync("/api/tasks"));
        clock.Ahead = TimeSpan.FromDays(90); await Daily(); await Is(200, dev.Http.GetAsync("/api/tasks")); // opened again means it stays

        // Closed once more, and this time for good.
        await Close(); clock.Ahead += TimeSpan.FromDays(31); var other = await Rows(globex.Workspace); await Is(409, owner.Http.PostAsync("/api/workspace/reopen", null)); await Daily();
        Assert.All(await Rows(owner.Workspace), t => Assert.True(t.Value == 0, $"{t.Key} still has {t.Value}"));
        var now = await Rows(globex.Workspace); foreach (var (table, count) in other.Where(o => o.Key is not ("RefreshTokens" or "Notifications" or "PushDevices"))) Assert.True(count == now[table], $"{table} of the other workspace: {count}, now {now[table]}");
        bool Kept(Guid ws, Guid file) => Directory.Exists(Path.Combine(Path.GetTempPath(), "project-tracker-files", $"{ws:N}", $"{file:N}")); Assert.False(Kept(owner.Workspace, mine)); Assert.True(Kept(globex.Workspace, theirs));
        var people = await Read(globex.Workspace, db => db.Users.Select(u => u.Email).ToListAsync()); Assert.Contains("d@acme.in", people); Assert.DoesNotContain("p@acme.in", people); Assert.DoesNotContain("o@acme.in", people); // Dev also works at Globex
        Assert.Equal(1, await Read(globex.Workspace, db => db.OutboxEmails.CountAsync(e => e.To == "o@acme.in" && e.Subject == "Acme is deleted")));
    }

    [Fact]
    public async Task Support_opening_a_closed_workspace_also_stops_its_deletion_and_answers_late_requests()
    {
        var owner = await SignIn("o@acme.in", "Omar Owner", "Acme"); var dev = await Join(owner, "d@acme.in", "Dev Worker"); var key = new SoftKey(); var boss = await OwnerSignIn.InAsync(factory, "boss@pt.in", key);
        await Is(202, dev.Http.PostAsync("/api/me/delete-request", null));
        var r = (await Json(await boss.GetAsync("/api/platform/privacy-requests"))).EnumerateArray().Single().GetProperty("id").GetGuid();
        await Is(409, boss.PostAsync($"/api/platform/privacy-requests/{r}/approve", null)); clock.Ahead = TimeSpan.FromDays(24); boss = await OwnerSignIn.InAsync(factory, "boss@pt.in", key); await Is(204, boss.PostAsync($"/api/platform/privacy-requests/{r}/approve", null));
        await Json(await owner.Http.PostAsJsonAsync("/api/workspace/close", new { name = "Acme", code = await Confirm(owner, "close") }));
        await Is(204, boss.PostAsync($"/api/platform/workspaces/{owner.Workspace}/reactivate", null)); clock.Ahead = TimeSpan.FromDays(99); await Daily();
        Assert.True(await Read(owner.Workspace, db => db.Workspaces.AnyAsync(w => w.Id == owner.Workspace))); Assert.Equal(1, await Read(owner.Workspace, db => db.OutboxEmails.CountAsync(e => e.To == "d@acme.in" && e.Subject == "Your account is deleted")));
    }

    // ---------- Holidays ----------
    [Fact]
    public async Task Holiday_lists_are_sound_and_adding_one_twice_changes_nothing()
    {
        Assert.All(HolidayLists.All, l => { Assert.All(l.Days, d => { Assert.Equal(l.Year, d.Date.Year); Assert.True(d.FestivalKey is null || FestivalCatalog.Find(d.FestivalKey) is not null); }); Assert.Equal(l.Days.OrderBy(d => d.Date).Select(d => d.Name), l.Days.Select(d => d.Name)); });
        // The movable ones are marked. What isn't marked is on the same day every year.
        string[] still = ["Republic Day", "Independence Day", "Gandhi Jayanti", "Christmas", "May Day", "New Year's Day", "Dr. B.R. Ambedkar Jayanti", "Tamil New Year and Dr. B.R. Ambedkar Jayanti", "Babu Jagjivan Ram Jayanti", "Kannada Rajyotsava", "Day after Christmas"];
        Assert.Empty(HolidayLists.All.SelectMany(l => l.Days).Where(d => !d.Check).Select(d => d.Name).Except(still));
        var owner = await SignIn("o@acme.in", "Omar Owner", "Acme"); var office = (await Json(await owner.Http.PostAsJsonAsync("/api/offices", new { city = "Chennai", stateCode = "TN" }))).GetProperty("id").GetGuid();
        var body = new { officeId = office, days = HolidayLists.All.First(l => l.Code == "TN").Days.Select(d => new { d.Name, d.Date, d.FestivalKey }) };
        var had = await Read(owner.Workspace, db => db.Holidays.CountAsync(h => h.Date.Year == 2027));
        Assert.True((await Json(await owner.Http.PostAsJsonAsync("/api/holidays/many", body))).GetProperty("added").GetInt32() >= 18); Assert.Equal(0, (await Json(await owner.Http.PostAsJsonAsync("/api/holidays/many", body))).GetProperty("added").GetInt32());
        Assert.Equal(1, await Read(owner.Workspace, db => db.Holidays.CountAsync(h => h.Date == new DateOnly(2027, 1, 26)))); Assert.True(had >= 0);
    }
}
