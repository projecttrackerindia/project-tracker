using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>The whole week on one card, and sending it in one press.</summary>
public sealed class WeekSendTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;
    private sealed class At(string india) : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse(india + "+05:30").ToUniversalTime(); }
    private static readonly DateOnly Monday = new(2027, 3, 1);
    private static DateTimeOffset On(DateOnly d, int hour) => new DateTimeOffset(d.ToDateTime(new(hour, 0)), TimeSpan.FromMinutes(330)).ToUniversalTime();

    private async Task<(HttpClient C, Guid Id)> SignIn(string email, string name, string? workspace = null)
    {
        var c = factory.CreateClient();
        (await c.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var b = await Ok(c.VerifyAsync(new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", b.GetProperty("accessToken").GetString());
        return (c, b.GetProperty("me").GetProperty("memberId").GetGuid());
    }
    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> call)
    {
        var res = await call; var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }
    private static async Task<string> No(HttpStatusCode status, Task<HttpResponseMessage> call)
    {
        var res = await call; var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == status, $"{(int)res.StatusCode}: {text}");
        return text;
    }
    private async Task<T> Db<T>(Func<AppDbContext, IServiceProvider, Task<T>> work)
    {
        using var s = factory.Services.CreateScope(); var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.Workspaces.Select(w => w.Id).SingleOrDefaultAsync() is var ws && ws != Guid.Empty) s.ServiceProvider.GetRequiredService<TenantContext>().Set(ws);
        return await work(db, s.ServiceProvider);
    }
    /// <summary>The card as this person would see it at that moment in India.</summary>
    private Task<WeekCheck?> Look(Guid who, string at, bool asked = false) => Db(async (db, sp) =>
    {
        var clock = new At(at); var today = ActivatorUtilities.CreateInstance<HoursToday>(sp, (TimeProvider)clock);
        return await ActivatorUtilities.CreateInstance<WeekSend>(sp, today, (TimeProvider)clock).LookAsync(await db.Workspaces.SingleAsync(), await db.Members.SingleAsync(m => m.Id == who), asked, default);
    });

    [Fact]
    public async Task The_card_comes_when_it_is_due_and_empty_days_carry_what_was_really_done()
    {
        var (owner, _) = await SignIn("o@week.test", "Asha Rao", "Week");
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "d@week.test" }, role = "Member" }));
        var (dev, devId) = await SignIn("d@week.test", "Bala Iyer");
        var p = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Payments" }))).GetProperty("id").GetGuid();
        async Task<Guid> New(string title, string status) => (await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = p, title, status, assigneeMemberId = devId }))).GetProperty("id").GetGuid();
        Guid refund = await New("Refund API", "InReview"), page = await New("Pay page", "ToDo");
        await Db(async (db, _) =>
        {
            foreach (var d in new[] { 0, 1 }) db.TimeEntries.Add(new TimeEntry { MemberId = devId, TaskId = refund, ProjectId = p, Date = Monday.AddDays(d), Minutes = 480 });
            db.TaskEvents.Add(new TaskEvent { TaskId = page, MemberId = devId, Field = "status", Old = "ToDo", New = "ToDo", At = On(Monday.AddDays(2), 11) }); // worked on it on Wednesday
            db.Holidays.Add(new Holiday { Name = "Holi", Date = Monday.AddDays(3) });
            return await db.SaveChangesAsync();
        });

        Assert.Null(await Look(devId, "2027-03-04T18:00:00")); // Thursday
        Assert.Null(await Look(devId, "2027-03-05T13:59:00")); Assert.NotNull(await Look(devId, "2027-03-04T18:00:00", asked: true));
        var week = (await Look(devId, "2027-03-05T14:00:00"))!; // two hours before it is due
        Assert.Equal((Monday, 16m, 32m, false), (week.WeekStart, week.Logged, week.Expected, week.Last));
        Assert.Equal([false, false, true, false, true], week.Days.Select(d => d.Missing));
        Assert.Equal(("Holi", 0m), (week.Days[3].Note, week.Days[3].Target));
        var wednesday = Assert.Single(week.Days[2].Items); Assert.Equal(("Pay page", 8m), (wednesday.Title, wednesday.Hours));
        Assert.Empty(week.Days[4].Items); // nothing happened on Friday: nothing is made up
        // Monday morning it is still open, and it is about last week. After that week's own due time it isn't asked any more.
        var later = (await Look(devId, "2027-03-08T09:00:00"))!; Assert.True(later.Last); Assert.Equal(Monday, later.WeekStart);
        Assert.Equal(Monday.AddDays(7), (await Look(devId, "2027-03-12T15:00:00"))!.WeekStart);
        // Asked for time off, not answered yet: not a missing day.
        await Db(async (db, _) => { db.LeaveRequests.Add(new LeaveRequest { MemberId = devId, Type = LeaveType.Leave, StartDate = Monday.AddDays(4), EndDate = Monday.AddDays(4) }); return await db.SaveChangesAsync(); });
        week = (await Look(devId, "2027-03-05T14:00:00"))!; Assert.False(week.Days[4].Missing); Assert.Equal("Time off, not approved yet", week.Days[4].Note);
        await Ok(dev.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = Monday }));
        Assert.Null(await Look(devId, "2027-03-05T14:00:00", asked: true));
    }

    [Fact]
    public async Task The_week_somebody_joins_only_counts_from_their_first_day_everywhere()
    {
        var (owner, id) = await SignIn("o@week.test", "Asha Rao", "Week");
        var p = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Payments" }))).GetProperty("id").GetGuid();
        async Task Joined(DateOnly d) => await Db((db, _) => db.Members.ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, On(d, 10))));
        async Task<decimal> Expected(DateOnly week) => (await Ok(owner.GetAsync($"/api/time/week?weekStart={week:yyyy-MM-dd}"))).GetProperty("expected").GetDecimal();
        Assert.Equal(40, await Expected(Monday));
        await Joined(Monday.AddDays(2)); // Wednesday
        Assert.Equal((24m, 40m, 40m), (await Expected(Monday), await Expected(Monday.AddDays(7)), await Expected(Monday.AddDays(-7))));
        await Db(async (db, _) => { db.Holidays.Add(new Holiday { Name = "Holi", Date = Monday }); db.Holidays.Add(new Holiday { Name = "Fair", Date = Monday.AddDays(4) }); return await db.SaveChangesAsync(); });
        Assert.Equal(16, await Expected(Monday)); // the holiday before the first day isn't taken off twice
        var week = (await Look(id, "2027-03-05T14:00:00"))!; Assert.Equal((16m, 3), (week.Expected, week.Days.Count));
        // Working a normal day in that week is no overtime.
        await Db(async (db, _) => { db.TimeEntries.Add(new TimeEntry { MemberId = id, ProjectId = p, Date = Monday.AddDays(2), Minutes = 540 }); return await db.SaveChangesAsync(); });
        Assert.False((await Ok(owner.GetAsync($"/api/time/team?weekStart={Monday:yyyy-MM-dd}"))).GetProperty("rows")[0].GetProperty("overtime").GetBoolean());

        Assert.Equal("Project stages (CIBIL) 2h · Pay page 1.5h · Project stages (Razor pay) 2h",
            HoursToday.Words([new(Guid.NewGuid(), "Project stages", "CIBIL", "", 2), new(Guid.NewGuid(), "Pay page", "CIBIL", "", 1.5m), new(Guid.NewGuid(), "Project stages", "Razor pay", "", 2)]));
    }

    [Fact]
    public async Task Sending_saves_the_days_taken_once_and_all_or_nothing()
    {
        var (owner, ownerId) = await SignIn("o@week.test", "Asha Rao", "Week");
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "d@week.test" }, role = "Member", reportsToMemberId = ownerId }));
        var (dev, devId) = await SignIn("d@week.test", "Bala Iyer");
        var p = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Payments" }))).GetProperty("id").GetGuid();
        var secret = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Secret", visibility = "Team" }))).GetProperty("id").GetGuid();
        async Task<Guid> New(Guid project) => (await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Refund API" }))).GetProperty("id").GetGuid();
        Guid task = await New(p), hidden = await New(secret);
        var today = WorkCalendar.Today(new Workspace { Name = "" }, TimeProvider.System); var start = WorkCalendar.WeekStart(today).AddDays(-7);
        await Ok(dev.PostAsJsonAsync("/api/time", new { taskId = task, date = start, hours = 8 }));
        // A timer that runs now belongs to this week, and isn't touched by sending the last one.
        await Ok(dev.PostAsJsonAsync("/api/timer/start", new { taskId = task }));
        object Say(decimal logged, params (int Day, Guid Task, decimal Hours)[] x) => new { weekStart = start, logged, days = x.GroupBy(i => i.Day).Select(g => new { date = start.AddDays(g.Key), items = g.Select(i => new { taskId = i.Task, hours = i.Hours }) }) };
        Task<HttpResponseMessage> Send(object body) => dev.PostAsJsonAsync("/api/time/week-send", body);
        Assert.Contains("CHANGED", await No(HttpStatusCode.Conflict, Send(Say(4))));
        await No(HttpStatusCode.BadRequest, Send(Say(8, (1, task, 17)))); await No(HttpStatusCode.BadRequest, Send(Say(8, (0, task, 9)))); await No(HttpStatusCode.BadRequest, Send(Say(8, (7, task, 1)))); await No(HttpStatusCode.BadRequest, Send(Say(8, (1, task, 0))));
        Assert.Contains("CHANGED", await No(HttpStatusCode.Conflict, Send(Say(8, (1, task, 4), (2, hidden, 4)))));
        Assert.Equal(1, await Db((db, _) => db.TimeEntries.CountAsync()));

        var all = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send(Say(8, (1, task, 7.5m), (2, task, 8)))));
        Assert.Single(all, r => r.IsSuccessStatusCode); Assert.All(all.Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal((3, 1410, 1), await Db(async (db, _) => (await db.TimeEntries.CountAsync(), await db.TimeEntries.SumAsync(e => e.Minutes), await db.RunningTimers.CountAsync())));
        Assert.Equal(TimesheetStatus.Submitted, await Db((db, _) => db.Timesheets.Where(s => s.MemberId == devId).Select(s => s.Status).SingleAsync()));
        Assert.Contains("Bala Iyer sent their timesheet", await owner.GetStringAsync("/api/notifications"));
        Assert.Contains("SENT", await No(HttpStatusCode.Conflict, Send(Say(23.5m))));
    }
}
