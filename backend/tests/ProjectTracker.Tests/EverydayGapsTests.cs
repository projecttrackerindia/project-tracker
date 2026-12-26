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

/// <summary>Clearing dates, who may edit, mentions in comments, time off by range, entries behind the week, exact hours, reminders.</summary>
public sealed class EverydayGapsTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly DateOnly Today = WorkCalendar.Today(new Workspace { Name = "" }, TimeProvider.System); // India, as new workspaces are
    private static readonly DateOnly Week = WorkCalendar.WeekStart(Today);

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
        var res = await call;
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    private sealed record Team(HttpClient Owner, Guid OwnerId, HttpClient Lead, Guid LeadId, HttpClient Dev, Guid DevId, HttpClient Other, Guid OtherId);

    /// <summary>Owner, a lead, one person who reports to the lead and one who reports to the owner.</summary>
    private async Task<Team> TeamAsync()
    {
        var (owner, ownerId) = await SignIn("owner@gaps.test", "Asha Rao", "Gaps");
        async Task Invite(string email, string role, Guid to) => await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { email }, role, reportsToMemberId = to }));
        await Invite("lead@gaps.test", "Lead", ownerId);
        var (lead, leadId) = await SignIn("lead@gaps.test", "Karan Mehta");
        await Invite("dev@gaps.test", "Member", leadId);
        var (dev, devId) = await SignIn("dev@gaps.test", "Bala Iyer");
        await Invite("other@gaps.test", "Member", ownerId);
        var (other, otherId) = await SignIn("other@gaps.test", "Chitra Das");
        return new Team(owner, ownerId, lead, leadId, dev, devId, other, otherId);
    }

    private static async Task<Guid> Project(HttpClient c) => (await Ok(c.PostAsJsonAsync("/api/projects", new { name = "Launch", startDate = "2026-01-05", endDate = "2026-02-05", hoursBudget = 40 }))).GetProperty("id").GetGuid();
    private async Task<List<Notification>> Notes(Guid member, string kind)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notifications.IgnoreQueryFilters().Where(n => n.RecipientMemberId == member && n.Kind == kind).ToListAsync();
    }

    [Fact]
    public async Task Home_counts_projects_past_their_finish_date_and_people_who_have_not_joined()
    {
        var (owner, _) = await SignIn("owner@gaps.test", "Asha Rao", "Gaps");
        await Project(owner); // finished in February, nothing in it
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "new@gaps.test" }, role = "Member" }));
        var home = await Ok(owner.GetAsync("/api/dashboard"));
        Assert.Equal(1, home.GetProperty("lateProjectCount").GetInt32());
        Assert.Equal("1 project is past its finish date.", home.GetProperty("headline").GetString());
        Assert.Contains(home.GetProperty("needs").EnumerateArray(), n => n.GetProperty("kind").GetString() == "invited");
    }

    [Fact]
    public async Task Dates_and_budget_can_be_cleared()
    {
        var (c, _) = await SignIn("owner@gaps.test", "Asha Rao", "Gaps");
        var project = await Project(c);
        var task = await Ok(c.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Plan", startDate = "2026-01-06", dueDate = "2026-01-09" }));
        var t = await Ok(c.PatchAsJsonAsync($"/api/tasks/{task.GetProperty("id")}", new { clearStartDate = true }));
        Assert.Equal(JsonValueKind.Null, t.GetProperty("startDate").ValueKind);
        Assert.Equal("2026-01-09", t.GetProperty("dueDate").GetString());

        var p = await Ok(c.PutAsJsonAsync($"/api/projects/{project}", new { name = "Launch", startDate = (string?)null, endDate = (string?)null, hoursBudget = (decimal?)null }));
        foreach (var f in new[] { "startDate", "endDate", "hoursBudget" }) Assert.Equal(JsonValueKind.Null, p.GetProperty(f).ValueKind);
    }

    [Fact]
    public async Task Task_lists_say_who_may_edit_and_the_server_agrees()
    {
        var team = await TeamAsync();
        var project = await Project(team.Lead);
        await Ok(team.Lead.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Assigned", assigneeMemberId = team.DevId }));
        await Ok(team.Dev.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Created" }));
        await Ok(team.Lead.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Neither" }));
        var seen = (await Ok(team.Dev.GetAsync("/api/tasks"))).EnumerateArray().ToDictionary(t => t.GetProperty("title").GetString()!);
        Assert.Equal([true, true, false], new[] { "Assigned", "Created", "Neither" }.Select(k => seen[k].GetProperty("canEdit").GetBoolean()));
        Assert.Equal(team.DevId, seen["Created"].GetProperty("createdByMemberId").GetGuid());
        foreach (var t in seen.Values)
            Assert.Equal(t.GetProperty("canEdit").GetBoolean() ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
                (await team.Dev.PatchAsJsonAsync($"/api/tasks/{t.GetProperty("id")}", new { priority = "High" })).StatusCode);
        Assert.All((await Ok(team.Lead.GetAsync("/api/tasks"))).EnumerateArray(), t => Assert.True(t.GetProperty("canEdit").GetBoolean()));
    }

    [Fact]
    public async Task A_mention_in_a_comment_tells_that_person_once_without_the_text()
    {
        var team = await TeamAsync();
        var task = await Ok(team.Lead.PostAsJsonAsync("/api/tasks", new { projectId = await Project(team.Lead), title = "Webhook", assigneeMemberId = team.DevId }));
        await Ok(team.Lead.PostAsJsonAsync($"/api/tasks/{task.GetProperty("id")}/comments", new { body = "@bala and @Chitra, the price is 4 lakh. @Karan" }));
        foreach (var who in new[] { team.DevId, team.OtherId })
        {
            var n = Assert.Single(await Notes(who, "mention"));
            Assert.Equal("Karan Mehta mentioned you in Webhook", n.Title);
            Assert.DoesNotContain("lakh", n.Title + n.Body);
        }
        Assert.Empty(await Notes(team.LeadId, "mention"));  // not yourself
        Assert.Empty(await Notes(team.DevId, "comment"));   // the assignee isn't told twice
        Assert.Empty(await Notes(team.OwnerId, "mention"));
    }

    [Fact]
    public async Task Time_off_can_be_read_for_a_range_with_your_own_declined_requests()
    {
        var team = await TeamAsync();
        var one = await Ok(team.Dev.PostAsJsonAsync("/api/leave", new { type = "Leave", startDate = "2027-03-01", endDate = "2027-03-02" }));
        await Ok(team.Dev.PostAsJsonAsync("/api/leave", new { type = "Leave", startDate = "2027-09-06", endDate = "2027-09-07" }));
        await Ok(team.Lead.PostAsJsonAsync($"/api/leave/{one.GetProperty("id")}/decline", new { note = "" }));
        const string range = "/api/leave?from=2027-01-01&to=2027-12-31";
        string[] Of(JsonElement e) => e.GetProperty("leave").EnumerateArray().Select(l => l.GetProperty("status").GetString()!).ToArray();
        Assert.Equal(["Declined", "Pending"], Of(await Ok(team.Dev.GetAsync(range))));
        Assert.Equal(["Pending"], Of(await Ok(team.Lead.GetAsync(range))));   // someone else's declined request stays private
        Assert.Empty(Of(await Ok(team.Other.GetAsync(range))));
        Assert.Empty(Of(await Ok(team.Dev.GetAsync("/api/leave?year=2027&month=3")))); // months are as before
        foreach (var bad in new[] { "?from=2027-01-01&to=2028-02-01", "?from=2027-01-01", "?from=2027-02-01&to=2027-01-01", "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await team.Dev.GetAsync("/api/leave" + bad)).StatusCode);
    }

    [Fact]
    public async Task Team_office_and_backup_can_be_emptied_and_leave_requests_read_well()
    {
        var team = await TeamAsync();
        var office = (await Ok(team.Owner.PostAsJsonAsync("/api/offices", new { city = "Pune", stateCode = "MH" }))).GetProperty("id").GetGuid();
        var group = (await Ok(team.Owner.PostAsJsonAsync("/api/teams", new { name = "Design" }))).GetProperty("id").GetGuid();
        var url = $"/api/members/{team.DevId}";
        var m = await Ok(team.Owner.PutAsJsonAsync(url, new { teamId = group, officeId = office, backupApproverMemberId = team.OtherId }));
        Assert.Equal(group, m.GetProperty("teamId").GetGuid());
        m = await Ok(team.Owner.PutAsJsonAsync(url, new { clearTeam = true, clearOffice = true, clearBackupApprover = true }));
        foreach (var f in new[] { "teamId", "officeId", "backupApproverMemberId" }) Assert.Equal(JsonValueKind.Null, m.GetProperty(f).ValueKind);
        Assert.Equal(team.LeadId, m.GetProperty("reportsToMemberId").GetGuid());

        await Ok(team.Dev.PostAsJsonAsync("/api/leave", new { type = "WorkFromHome", startDate = "2027-03-01", endDate = "2027-03-01" }));
        await Ok(team.Dev.PostAsJsonAsync("/api/leave", new { type = "HalfDay", startDate = "2027-03-02", endDate = "2027-03-02" }));
        Assert.Equal(["Bala Iyer asked for time off", "Bala Iyer asked for time off"], (await Notes(team.LeadId, "approve-leave")).Select(n => n.Title).Order());
    }

    [Fact]
    public async Task The_week_lists_the_entries_behind_each_cell_also_without_a_task()
    {
        var team = await TeamAsync();
        var project = await Project(team.Lead);
        await Ok(team.Dev.PostAsJsonAsync("/api/time", new { date = Week, hours = 1.25, note = "Hiring" }));
        await Ok(team.Dev.PostAsJsonAsync("/api/time", new { date = Week, hours = 0.5, projectId = project }));
        var week = await Ok(team.Dev.GetAsync($"/api/time/week?weekStart={Week:yyyy-MM-dd}"));
        var entries = week.GetProperty("rows")[0].GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal([1.25m, 0.5m], entries.Select(e => e.GetProperty("hours").GetDecimal()));
        Assert.All(entries, e => Assert.Equal(0, e.GetProperty("day").GetInt32()));
        Assert.Equal(project, entries[1].GetProperty("projectId").GetGuid());
        await Ok(team.Dev.DeleteAsync($"/api/time/{entries[0].GetProperty("id")}"));
        Assert.Equal(0.5m, (await Ok(team.Dev.GetAsync($"/api/time/week?weekStart={Week:yyyy-MM-dd}"))).GetProperty("total").GetDecimal());
        // Someone else sees the hours, not the entries.
        var seen = await Ok(team.Lead.GetAsync($"/api/time/week?weekStart={Week:yyyy-MM-dd}&memberId={team.DevId}"));
        Assert.Equal(0, seen.GetProperty("rows")[0].GetProperty("entries").GetArrayLength());
    }

    [Fact]
    public async Task Hours_are_exact_in_the_queue_the_notification_and_the_report()
    {
        var team = await TeamAsync();
        await Ok(team.Dev.PostAsJsonAsync("/api/time", new { date = Week, hours = 7.25 }));
        Assert.Contains(">7.25h<", (await Ok(team.Owner.GetAsync("/api/reports/weekly"))).GetProperty("html").GetString());
        await Ok(team.Dev.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = Week }));
        Assert.Equal(7.25m, (await Ok(team.Lead.GetAsync("/api/timesheets/review")))[0].GetProperty("hours").GetDecimal());
        Assert.EndsWith(" sent their timesheet", Assert.Single(await Notes(team.LeadId, "approve-timesheet")).Title);
    }

    /// <summary>The report once left out the work of people who were added but hadn't signed in yet, so it said 2 late where Home said 7.</summary>
    [Fact]
    public async Task The_report_counts_late_work_of_people_who_have_not_joined_and_of_nobody()
    {
        var team = await TeamAsync(); var project = await Project(team.Owner);
        await Ok(team.Owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "later@gaps.test" }, role = "Member" }));
        Guid later;
        using (var scope = factory.Services.CreateScope())
            later = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Members.IgnoreQueryFilters().Where(m => m.User!.Email == "later@gaps.test").Select(m => m.Id).FirstAsync();
        foreach (var who in new Guid?[] { team.DevId, later, null })
            await Ok(team.Owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Late", assigneeMemberId = who, dueDate = Today.AddDays(-2) }));
        await Ok(team.Owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Soon", assigneeMemberId = later, dueDate = Week.AddDays(8) }));
        var report = (await Ok(team.Owner.GetAsync("/api/reports/weekly"))).GetProperty("report");
        Assert.Equal(3, report.GetProperty("late").GetInt32());
        Assert.NotEqual("Unassigned", Assert.Single(report.GetProperty("nextWeek").EnumerateArray()).GetProperty("person").GetString());
    }

    [Fact]
    public async Task A_lead_reminds_only_their_people_once_a_day_for_each_week()
    {
        var team = await TeamAsync();
        var last = Week.AddDays(-7);
        async Task<int> Remind(HttpClient c, DateOnly week, params Guid[]? ids) => (await Ok(c.PostAsJsonAsync("/api/timesheets/remind", new { weekStart = week, memberIds = ids }))).GetProperty("sent").GetInt32();
        async Task<(bool Can, bool Done)> Row(HttpClient c, Guid id)
        {
            var r = (await Ok(c.GetAsync($"/api/time/team?weekStart={last:yyyy-MM-dd}"))).GetProperty("rows").EnumerateArray().First(r => r.GetProperty("memberId").GetGuid() == id);
            return (r.GetProperty("canRemind").GetBoolean(), r.GetProperty("remindedToday").GetBoolean());
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await team.Dev.PostAsJsonAsync("/api/timesheets/remind", new { weekStart = last })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await team.Lead.PostAsJsonAsync("/api/timesheets/remind", new { weekStart = Week.AddDays(-14) })).StatusCode);
        Assert.Equal((true, false), await Row(team.Lead, team.DevId));
        Assert.Equal(0, await Remind(team.Lead, last, team.OtherId, team.OwnerId, team.LeadId)); // not theirs to approve
        // Two clicks at once still make one reminder.
        Assert.Equal(1, (await Task.WhenAll(Remind(team.Lead, last, null), Remind(team.Lead, last, null))).Sum());
        Assert.Equal(0, await Remind(team.Owner, last, team.DevId));
        Assert.Equal((false, true), await Row(team.Lead, team.DevId));
        var n = Assert.Single(await Notes(team.DevId, "timesheet-reminder"));
        Assert.Equal($"/time?week={last:yyyy-MM-dd}", n.Link);
        using (var scope = factory.Services.CreateScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxEmails.CountAsync(e => e.To == "dev@gaps.test" && e.Subject == n.Title));

        // Sent timesheets need no reminder; the lead's own goes to the owner to remind.
        await Ok(team.Other.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = last }));
        Assert.Equal(1, await Remind(team.Owner, last, null));
        Assert.Single(await Notes(team.LeadId, "timesheet-reminder"));
        Assert.Empty(await Notes(team.OtherId, "timesheet-reminder"));
    }
}

public class MentionTests
{
    [Theory]
    [InlineData("Hi @Priya, see this", true)]
    [InlineData("thanks @priya", true)]
    [InlineData("@Priyanka can you look?", false)]
    [InlineData("Priya without the sign", false)]
    public void Only_the_person_named_is_told(string text, bool told) => Assert.Equal(told, ProjectTracker.Api.Features.PeopleEndpoints.Mentions(text, "Priya Nair"));
}
