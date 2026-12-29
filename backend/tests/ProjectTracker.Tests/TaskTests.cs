using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Tests;

/// <summary>History, deleted tasks, fixing comments, sub-tasks, repeating tasks, many at once, copying, moving, labels and spreadsheets.</summary>
public sealed class TaskTests(ApiFactory baseFactory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private WebApplicationFactory<Program> factory = null!;
    private HttpClient owner = null!, dev = null!, qa = null!;
    private Guid ownerId, devId, qaId, project;

    public async Task InitializeAsync()
    {
        await baseFactory.ResetDatabaseAsync();
        factory = baseFactory.WithWebHostBuilder(b => { foreach (var k in new[] { "Heavy", "Chat" }) b.UseSetting($"RateLimits:{k}PerMinute", "100000"); });
        (owner, ownerId) = await SignIn("owner@tasks.test", "Asha Rao", "Tasks");
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "dev@tasks.test", "qa@tasks.test" }, role = "Member" }));
        (dev, devId) = await SignIn("dev@tasks.test", "Bala Iyer"); (qa, qaId) = await SignIn("qa@tasks.test", "Chitra Das");
        project = await Project("Launch");
    }
    public async Task DisposeAsync() => await factory.DisposeAsync();

    private async Task<(HttpClient, Guid)> SignIn(string email, string name, string? workspace = null)
    {
        var c = factory.CreateClient();
        (await c.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var b = await Ok(c.VerifyAsync(new { email, code = await baseFactory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", b.GetProperty("accessToken").GetString());
        return (c, b.GetProperty("me").GetProperty("memberId").GetGuid());
    }
    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> call)
    {
        var res = await call; var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }
    private static async Task<string> Refused(Task<HttpResponseMessage> call, HttpStatusCode code) { var r = await call; var t = await r.Content.ReadAsStringAsync(); Assert.True(code == r.StatusCode, $"{r.StatusCode}: {t}"); return t; }
    private async Task<Guid> Project(string name, string visibility = "Everyone") => Id(await Ok(owner.PostAsJsonAsync("/api/projects", new { name, visibility, memberIds = new[] { devId } })));
    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();
    private async Task<Guid> New(string title, Guid? parent = null, Guid? to = null, HttpClient? by = null, string? due = null) => Id(await Ok((by ?? owner).PostAsJsonAsync("/api/tasks", new { projectId = project, title, parentTaskId = parent, assigneeMemberId = to, dueDate = due })));
    private Task<JsonElement> Get(string path, HttpClient? by = null) => Ok((by ?? owner).GetAsync("/api" + path));
    private Task<JsonElement> Patch(Guid task, object body, HttpClient? by = null) => Ok((by ?? owner).PatchAsJsonAsync($"/api/tasks/{task}", body));
    private Task<JsonElement> Bulk(object body, HttpClient? by = null) => Ok((by ?? owner).PostAsJsonAsync("/api/tasks/bulk", body));
    private async Task<string[]> Titles(string path = "/tasks", HttpClient? by = null) => [.. (await Get(path, by)).EnumerateArray().Select(t => t.GetProperty("title").GetString()!).Order()];
    private async Task<string[]> History(Guid task) => [.. (await Get($"/tasks/{task}/history")).GetProperty("items").EnumerateArray().Select(e => $"{e.GetProperty("field")}:{e.GetProperty("old")}>{e.GetProperty("new")}").Reverse()];
    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> work) { using var s = factory.Services.CreateScope(); return await work(s.ServiceProvider.GetRequiredService<AppDbContext>()); }

    [Fact]
    public async Task Each_change_is_one_line_of_history_and_no_change_is_none()
    {
        var t = await New("Plan", due: "2027-01-12"); var other = await Project("Other");
        await Patch(t, new { title = "Plan", dueDate = "2027-01-12", priority = "Normal", description = "" });
        Assert.Empty(await History(t));
        await Patch(t, new { title = "Plan it", description = "Long words", priority = "High", assigneeMemberId = devId, dueDate = "2027-01-19", startDate = "2027-01-10", estimateHours = 2.5 });
        await Patch(t, new { status = "InReview" }, dev);
        Assert.Equal(new[] { "title:Plan>Plan it", "description:>yes", "priority:Normal>High", $"assignee:>{devId}", "startDate:>2027-01-10", "dueDate:2027-01-12>2027-01-19", "estimate:>2.5", "status:ToDo>InReview" }.Order(), (await History(t)).Order());
        await Ok(owner.PostAsJsonAsync($"/api/tasks/{t}/move", new { projectId = other }));
        Assert.Equal("project:Launch>Other", (await History(t))[^1]);
        Assert.Equal(devId, (await Get($"/tasks/{t}/history")).GetProperty("items").EnumerateArray().Single(e => e.GetProperty("field").GetString() == "status").GetProperty("memberId").GetGuid());
        // Who can't see the project it came from isn't told its name.
        var secret = await Project("Merger", "Team"); var s = Id(await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = secret, title = "Was quiet" })));
        await Ok(owner.PostAsJsonAsync($"/api/tasks/{s}/move", new { projectId = project }));
        var seen = (await Get($"/tasks/{s}/history", qa)).ToString(); Assert.Contains("another project", seen); Assert.DoesNotContain("Merger", seen);
    }

    [Fact]
    public async Task A_deleted_task_leaves_every_list_and_comes_back_whole()
    {
        var t = await New("Zebra", to: devId, due: "2020-01-01"); var part = await New("Zebra part", t); var gone = await New("Zebra part deleted before", t);
        await Ok(owner.DeleteAsync($"/api/tasks/{gone}"));
        await Ok(dev.PostAsJsonAsync($"/api/tasks/{t}/checklist", new { text = "Step" })); await Ok(dev.PostAsJsonAsync($"/api/tasks/{t}/comments", new { body = "Note" }));
        await Ok(dev.PostAsJsonAsync("/api/time", new { taskId = t, date = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd"), hours = 2 }));
        var waits = await New("Waits"); await Ok(owner.PostAsync($"/api/tasks/{waits}/dependencies/{t}", null));
        await Refused(qa.DeleteAsync($"/api/tasks/{t}"), HttpStatusCode.Forbidden);
        await Ok(owner.DeleteAsync($"/api/tasks/{t}"));
        foreach (var path in new[] { "/tasks", "/tasks/groups", "/search?q=zebra", "/dashboard", "/my-work", "/reports/weekly", $"/tasks/{waits}", "/tasks/calendar?from=2019-12-30&to=2020-01-05", "/time/week" }) Assert.DoesNotContain("Zebra", (await Get(path, path == "/my-work" ? dev : owner)).ToString());
        await Refused(owner.GetAsync($"/api/tasks/{t}"), HttpStatusCode.NotFound); await Refused(owner.PostAsJsonAsync($"/api/tasks/{t}/comments", new { body = "x" }), HttpStatusCode.NotFound);
        await Patch(waits, new { status = "Done" }); // nothing left to wait for
        var bin = await Get($"/projects/{project}/deleted-tasks");
        Assert.Equal(["Zebra", "Zebra part deleted before"], bin.EnumerateArray().Select(x => x.GetProperty("title").GetString()!));
        Assert.Equal((1, 30), (bin[0].GetProperty("subtasks").GetInt32(), bin[0].GetProperty("daysLeft").GetInt32()));
        await Refused(qa.PostAsync($"/api/tasks/{t}/restore", null), HttpStatusCode.Forbidden);
        await Ok(owner.PostAsync($"/api/tasks/{t}/restore", null));
        var d = await Get($"/tasks/{t}");
        Assert.Equal((1, 1, 1, 2m), (d.GetProperty("checklist").GetArrayLength(), d.GetProperty("comments").GetArrayLength(), d.GetProperty("subtasks").GetArrayLength(), d.GetProperty("task").GetProperty("loggedHours").GetDecimal()));
        await Ok(owner.PostAsync($"/api/tasks/{gone}/restore", null)); Assert.Equal(t, (await Get($"/tasks/{gone}")).GetProperty("task").GetProperty("parentTaskId").GetGuid());

        // After 30 days it goes for good, its hours stay on the project.
        await Ok(owner.DeleteAsync($"/api/tasks/{t}"));
        var clock = new Clock(DateTimeOffset.UtcNow.AddDays(29)); var clean = new RetentionWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<RetentionWorker>.Instance);
        await clean.RunOnceAsync(default); Assert.Equal(4, await Db(db => db.Tasks.IgnoreQueryFilters().CountAsync()));
        clock.Now = clock.Now.AddDays(2); await clean.RunOnceAsync(default);
        Assert.Equal((1, 0, 0, 0), await Db(async db => (await db.Tasks.IgnoreQueryFilters().CountAsync(), await db.Comments.IgnoreQueryFilters().CountAsync(), await db.ChecklistItems.IgnoreQueryFilters().CountAsync(), await db.TaskDependencies.IgnoreQueryFilters().CountAsync())));
        Assert.Equal((null, project), await Db(async db => { var e = await db.TimeEntries.IgnoreQueryFilters().SingleAsync(); return (e.TaskId, e.ProjectId!.Value); }));
    }

    [Fact]
    public async Task Deleting_your_task_never_takes_someone_elses_sub_task_with_it()
    {
        var theirs = await New("Not yours", to: devId); await Refused(dev.DeleteAsync($"/api/tasks/{theirs}"), HttpStatusCode.Forbidden);
        var mine = Id(await Ok(dev.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Mine" }))); var part = Id(await Ok(dev.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "My part", parentTaskId = mine })));
        await Patch(theirs, new { parentTaskId = mine }, dev);
        await Ok(dev.DeleteAsync($"/api/tasks/{mine}"));
        Assert.Equal(JsonValueKind.Null, (await Get($"/tasks/{theirs}")).GetProperty("task").GetProperty("parentTaskId").ValueKind);
        await Refused(owner.GetAsync($"/api/tasks/{part}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Comments_can_be_fixed_by_who_wrote_them_and_removed_by_the_lead()
    {
        var t = await New("Talk"); var c = Id(await Ok(dev.PostAsJsonAsync($"/api/tasks/{t}/comments", new { body = "Tpyo" })));
        await Refused(owner.PatchAsJsonAsync($"/api/comments/{c}", new { body = "Mine" }), HttpStatusCode.Forbidden);
        await Refused(dev.PatchAsJsonAsync($"/api/comments/{c}", new { body = " " }), HttpStatusCode.BadRequest);
        await Ok(dev.PatchAsJsonAsync($"/api/comments/{c}", new { body = "Typo" }));
        var seen = (await Get($"/tasks/{t}", qa)).GetProperty("comments")[0];
        Assert.Equal(("Typo", JsonValueKind.String, false), (seen.GetProperty("body").GetString(), seen.GetProperty("editedAt").ValueKind, seen.GetProperty("canDelete").GetBoolean()));
        await Refused(qa.DeleteAsync($"/api/comments/{c}"), HttpStatusCode.Forbidden); await Ok(owner.DeleteAsync($"/api/comments/{c}"));
        Assert.Equal(0, (await Get($"/tasks/{t}")).GetProperty("comments").GetArrayLength());
    }

    [Fact]
    public async Task Sub_tasks_go_one_level_deep_in_one_project_and_hold_the_bigger_one_open()
    {
        var big = await New("Big"); var a = await New("A", big, devId); var b = await New("B", big); var free = await New("Free");
        var elsewhere = Id(await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = await Project("Other"), title = "Elsewhere" })));
        async Task No(Guid task, Guid parent) => await Refused(owner.PatchAsJsonAsync($"/api/tasks/{task}", new { parentTaskId = parent }), HttpStatusCode.BadRequest);
        await No(free, a); await No(big, free); await No(free, free); await No(free, elsewhere); await No(big, a);
        await Refused(owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Deep", parentTaskId = a }), HttpStatusCode.BadRequest);
        Assert.Equal(["A", "B"], await Titles($"/tasks?parentId={big}"));

        await Ok(dev.PostAsJsonAsync("/api/time", new { taskId = a, date = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd"), hours = 3 })); await Patch(a, new { status = "Done" });
        var d = await Get($"/tasks/{big}");
        Assert.Equal((0m, 3m, 1, 2), (d.GetProperty("task").GetProperty("loggedHours").GetDecimal(), d.GetProperty("hoursWithSubtasks").GetDecimal(), d.GetProperty("task").GetProperty("subtasksDone").GetInt32(), d.GetProperty("task").GetProperty("subtasksTotal").GetInt32()));
        Assert.Contains("OPEN_SUBTASKS", await Refused(owner.PatchAsJsonAsync($"/api/tasks/{big}", new { status = "Done" }), HttpStatusCode.Conflict));
        await Patch(big, new { status = "Done", finishAnyway = true });
        Assert.Equal("ToDo", (await Get($"/tasks/{b}")).GetProperty("task").GetProperty("status").GetString()); // never closed silently
        Assert.Equal("Big", (await Get($"/tasks/{b}")).GetProperty("task").GetProperty("parentTitle").GetString());
        await Patch(b, new { clearParent = true }); await Patch(b, new { parentTaskId = free }); Assert.Equal(["B"], await Titles($"/tasks?parentId={free}"));
    }

    [Theory] // the rule; the day before; what is expected, one after the other. Saturday, Sunday and 26 January 2027 are off.
    [InlineData(RepeatEvery.Month, 0, 31, "2027-01-31", "2027-02-28 2027-03-31 2027-04-30")]
    [InlineData(RepeatEvery.Month, 0, 0, "2027-01-29", "2027-02-26 2027-03-31 2027-04-30")]
    [InlineData(RepeatEvery.Month, 0, 20, "2027-01-19", "2027-01-20 2027-02-20 2027-03-20")]
    [InlineData(RepeatEvery.Week, 1 | 8, 1, "2027-01-04", "2027-01-07 2027-01-11 2027-01-14")]
    [InlineData(RepeatEvery.Day, 0, 1, "2027-01-08", "2027-01-09 2027-01-10 2027-01-11")]
    public void The_next_dates(RepeatEvery every, int days, int monthDay, string from, string want)
    {
        var r = new TaskRepeat { Title = "", Every = every, Days = days, MonthDay = monthDay }; var got = new List<string>(); var d = DateOnly.Parse(from);
        for (var i = 0; i < 3; i++) got.Add((d = Repeats.After(r, d, Works)).ToString("yyyy-MM-dd"));
        Assert.Equal(want, string.Join(' ', got));
    }
    private static bool Works(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && d != new DateOnly(2027, 1, 26);

    [Fact]
    public void What_is_due_moves_past_days_off_and_a_long_stop_makes_one()
    {
        static DateOnly D(string s) => DateOnly.Parse(s);
        var gst = new TaskRepeat { Title = "GST", Every = RepeatEvery.Month, MonthDay = 20, Next = D("2027-02-20") }; // a Saturday
        Assert.Null(Repeats.Ready(gst, D("2027-02-20"), Works));
        Assert.Equal((D("2027-02-22"), D("2027-03-20")), Repeats.Ready(gst, D("2027-02-22"), Works));
        gst.LeadDays = 5; Assert.Equal((D("2027-02-22"), D("2027-03-20")), Repeats.Ready(gst, D("2027-02-17"), Works));
        var daily = new TaskRepeat { Title = "Backup", Every = RepeatEvery.Day, Next = D("2027-01-05") };
        Assert.Equal((D("2027-01-15"), D("2027-01-16")), Repeats.Ready(daily, D("2027-01-15"), Works)); // ten days off: the newest one
        daily.Next = D("2027-01-16"); Assert.Null(Repeats.Ready(daily, D("2027-01-17"), Works));
        Assert.Equal((D("2027-01-18"), D("2027-01-19")), Repeats.Ready(daily, D("2027-01-18"), Works)); // Saturday, Sunday and Monday are one
    }

    [Fact]
    public async Task A_repeating_task_comes_back_once_with_its_steps()
    {
        var t = await New("File GST", to: devId, due: "2027-01-20");
        await Ok(owner.PostAsJsonAsync($"/api/tasks/{t}/checklist", new { text = "Collect bills" }));
        var label = Id(await Ok(owner.PostAsJsonAsync("/api/labels", new { name = "Tax" }))); await Ok(owner.PutAsJsonAsync($"/api/tasks/{t}/labels", new { ids = new[] { label } }));
        await Refused(owner.PutAsJsonAsync($"/api/tasks/{t}/repeat", new { every = "Week", days = 0 }), HttpStatusCode.BadRequest);
        Assert.Equal("2027-02-20", (await Ok(owner.PutAsJsonAsync($"/api/tasks/{t}/repeat", new { every = "Month", monthDay = 20 }))).GetProperty("next").GetString());
        await Refused(owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Part", parentTaskId = Guid.NewGuid() }), HttpStatusCode.BadRequest);
        await Patch(t, new { title = "File GST for January" }); // only this one
        await Patch(t, new { title = "File GST again", alsoLater = true });

        var clock = new Clock(new DateTimeOffset(2027, 2, 22, 0, 0, 0, TimeSpan.Zero)); // 5:30 in India, a Monday
        SchedulerWorker Worker() => new(factory.Services.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<SchedulerWorker>.Instance, factory.Services.GetRequiredService<IConfiguration>());
        await Worker().RunOnceAsync(default); Assert.Single(await Titles("/tasks"));
        clock.Now = clock.Now.AddHours(4);
        await Task.WhenAll(Worker().RunOnceAsync(default), Worker().RunOnceAsync(default)); // two servers
        await Worker().RunOnceAsync(default);
        var made = Assert.Single((await Get("/tasks")).EnumerateArray(), x => Id(x) != t);
        Assert.Equal(("File GST again", "2027-02-22", devId, 1, 0, true, 1), (made.GetProperty("title").GetString(), made.GetProperty("dueDate").GetString(), made.GetProperty("assigneeMemberId").GetGuid(), made.GetProperty("checklistTotal").GetInt32(), made.GetProperty("checklistDone").GetInt32(), made.GetProperty("repeats").GetBoolean(), made.GetProperty("labels").GetArrayLength()));
        Assert.Contains("Time for File GST again again", (await Get("/notifications", dev)).ToString());

        // Not while the project is archived, and nobody who left.
        await Ok(owner.PostAsync($"/api/projects/{project}/archive", null)); clock.Now = clock.Now.AddDays(60);
        await Worker().RunOnceAsync(default); Assert.Equal(2, await Db(db => db.Tasks.IgnoreQueryFilters().CountAsync()));
        await Ok(owner.PostAsync($"/api/projects/{project}/archive?restore=true", null)); await Ok(owner.DeleteAsync($"/api/members/{devId}"));
        await Worker().RunOnceAsync(default);
        var third = await Db(db => db.Tasks.IgnoreQueryFilters().OrderByDescending(x => x.Number).FirstAsync()); Assert.Null(third.AssigneeMemberId); Assert.Equal(3, third.Number);
        await Ok(owner.DeleteAsync($"/api/tasks/{third.Id}?later=true")); clock.Now = clock.Now.AddDays(60);
        await Worker().RunOnceAsync(default); Assert.Equal((3, 0), await Db(async db => (await db.Tasks.IgnoreQueryFilters().CountAsync(), await db.TaskRepeats.IgnoreQueryFilters().CountAsync())));
    }

    [Fact]
    public async Task Many_at_once_keeps_each_tasks_own_rules_and_sends_one_notice()
    {
        var mine = await New("Mine", by: dev); var given = await New("Given", to: devId); var other = await New("Other");
        var r = await Bulk(new { ids = new[] { mine, given, other }, priority = "High" }, dev);
        Assert.Equal(2, r.GetProperty("changed").GetArrayLength()); Assert.Equal("Other", r.GetProperty("skipped")[0].GetProperty("title").GetString());
        Assert.Equal("Normal", (await Get($"/tasks/{other}")).GetProperty("task").GetProperty("priority").GetString());
        await Refused(owner.PostAsJsonAsync("/api/tasks/bulk", new { ids = new[] { mine }, priority = "High", status = "Done" }), HttpStatusCode.BadRequest);
        await Refused(owner.PostAsJsonAsync("/api/tasks/bulk", new { ids = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()), priority = "High" }), HttpStatusCode.BadRequest);

        var many = new List<Guid>(); for (var i = 0; i < 6; i++) many.Add(await New($"T{i}"));
        await Bulk(new { ids = many, assigneeMemberId = qaId });
        Assert.Equal("You have 6 new tasks", Assert.Single((await Get("/notifications", qa)).GetProperty("items").EnumerateArray(), n => n.GetProperty("kind").GetString() == "assigned").GetProperty("title").GetString());
        // Wrong for one of them only: a due date before its start.
        await Patch(many[0], new { startDate = "2027-03-10" }); r = await Bulk(new { ids = many, dueDate = "2027-03-01" });
        Assert.Equal((5, 1), (r.GetProperty("changed").GetArrayLength(), r.GetProperty("skipped").GetArrayLength())); Assert.Equal(JsonValueKind.Null, (await Get($"/tasks/{many[0]}")).GetProperty("task").GetProperty("dueDate").ValueKind);
        // One waits for the other, whatever the order; one waits for something outside.
        await Ok(owner.PostAsync($"/api/tasks/{many[1]}/dependencies/{many[2]}", null)); await Ok(owner.PostAsync($"/api/tasks/{many[3]}/dependencies/{other}", null));
        r = await Bulk(new { ids = many, status = "Done" }, qa);
        Assert.Equal((5, "BLOCKED"), (r.GetProperty("changed").GetArrayLength(), r.GetProperty("skipped")[0].GetProperty("code").GetString()));
        Assert.Equal("5 tasks you made are done", Assert.Single((await Get("/notifications")).GetProperty("items").EnumerateArray(), n => n.GetProperty("kind").GetString() == "done").GetProperty("title").GetString());

        var part = await New("Part", other); r = await Bulk(new { ids = new[] { part, other, mine }, delete = true }); Assert.Equal(3, r.GetProperty("changed").GetArrayLength());
        Assert.DoesNotContain("Part", await Titles()); await Bulk(new { ids = new[] { part, other, mine }, restore = true });
        Assert.Equal(other, (await Get($"/tasks/{part}")).GetProperty("task").GetProperty("parentTaskId").GetGuid());
        await Refused(qa.PostAsJsonAsync("/api/tasks/bulk", new { ids = new[] { mine }, projectId = await Project("Closed", "Team") }), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Moving_takes_sub_tasks_hours_and_links_along_and_hides_at_once()
    {
        var closed = await Project("Merger", "Team"); var t = await New("Pay", to: qaId); var part = await New("Pay part", t); var first = await New("First"); await Ok(owner.PostAsync($"/api/tasks/{t}/dependencies/{first}", null));
        await Ok(qa.PostAsJsonAsync("/api/time", new { taskId = t, date = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd"), hours = 12 }));
        await Refused(dev.PostAsJsonAsync($"/api/tasks/{t}/move", new { projectId = closed }), HttpStatusCode.Forbidden);
        // Qa isn't let into the closed project by someone who doesn't run it, and the owner does.
        var moved = await Ok(owner.PostAsJsonAsync($"/api/tasks/{t}/move", new { projectId = closed }));
        Assert.Equal("M-1", "M-" + moved.GetProperty("task").GetProperty("key").GetString()!.Split('-')[1]);
        Assert.Equal((12m, 1), ((await Get("/projects")).EnumerateArray().Single(p => Id(p) == closed).GetProperty("loggedHours").GetDecimal(), (await Get($"/tasks/{t}")).GetProperty("dependencies").GetArrayLength()));
        Assert.Equal(t, (await Get($"/tasks/{part}")).GetProperty("task").GetProperty("parentTaskId").GetGuid());
        Assert.Equal(["First"], await Titles($"/tasks?projectId={project}"));
        var x = await New("Quiet"); await Refused(owner.PostAsJsonAsync($"/api/tasks/{x}/move", new { projectId = project }), HttpStatusCode.Conflict);
        var closed2 = await Project("Second", "Team"); await Bulk(new { ids = new[] { x }, projectId = closed2 });
        await Refused(qa.GetAsync($"/api/tasks/{x}"), HttpStatusCode.NotFound); Assert.DoesNotContain("Quiet", await Titles(by: qa));
    }

    [Fact]
    public async Task A_copy_starts_fresh_and_a_spreadsheet_is_harmless()
    {
        var t = await New("=1+1", to: devId, due: "2027-01-12"); await New("Part 😀", t); var step = Id(await Ok(owner.PostAsJsonAsync($"/api/tasks/{t}/checklist", new { text = "Step" }))); await Ok(owner.PatchAsJsonAsync($"/api/checklist/{step}", new { done = true }));
        var bug = Id(await Ok(owner.PostAsJsonAsync("/api/labels", new { name = "Bug" }))); Assert.Equal(bug, Id(await Ok(dev.PostAsJsonAsync("/api/labels", new { name = "bug" }))));
        await Ok(owner.PutAsJsonAsync($"/api/tasks/{t}/labels", new { ids = new[] { bug, Guid.NewGuid() } })); await Patch(t, new { status = "InReview" });
        var copy = await Ok(owner.PostAsync($"/api/tasks/{t}/duplicate", null));
        Assert.Equal(("=1+1 (copy)", "ToDo", 0, 1, 1, 1), (copy.GetProperty("title").GetString(), copy.GetProperty("status").GetString(), copy.GetProperty("checklistDone").GetInt32(), copy.GetProperty("checklistTotal").GetInt32(), copy.GetProperty("subtasksTotal").GetInt32(), copy.GetProperty("labels").GetArrayLength()));
        Assert.Equal(["=1+1", "=1+1 (copy)"], await Titles($"/tasks?label={bug}")); Assert.Contains("labels:>Bug", await History(t));

        var csv = await (await owner.GetAsync($"/api/tasks/export.csv?label={bug}")).Content.ReadAsStringAsync();
        Assert.Contains("\"'=1+1\"", csv); Assert.DoesNotContain("Part", csv.Split("\r\n")[1].Split(',')[1]); Assert.Contains("Logged (hours)", csv); Assert.Equal(4, csv.Split("\r\n").Length);
        await Ok(owner.PutAsJsonAsync("/api/roles", new { roles = new { Member = Perm.For(new Workspace { Name = "" }, MemberRole.Member).Where(p => p != Perm.Export) } }));
        Assert.DoesNotContain("Logged", await (await dev.GetAsync("/api/tasks/export.csv")).Content.ReadAsStringAsync());
        using var zip = new ZipArchive(new MemoryStream(await owner.GetByteArrayAsync("/api/tasks/export.xlsx")));
        foreach (var e in zip.Entries) { using var s = e.Open(); System.Xml.Linq.XDocument.Load(s); }
        using var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open()); var xml = await sheet.ReadToEndAsync();
        Assert.Contains(">=1+1</t>", xml); Assert.Contains("😀", xml); Assert.DoesNotContain("<f>", xml);

        await Ok(owner.PutAsJsonAsync($"/api/labels/{bug}", new { name = "Defect", color = "#8DE5BE" })); await Ok(owner.DeleteAsync($"/api/labels/{bug}"));
        Assert.Equal(0, (await Get($"/tasks/{t}")).GetProperty("task").GetProperty("labels").GetArrayLength());
    }

    [Fact]
    public async Task People_who_add_tasks_at_the_same_moment_each_get_a_number()
    {
        var up = await New("Launch"); var other = await Project("Website"); var there = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => New($"Moves {i}")));
        var made = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() => New($"At once {i}", i % 2 == 0 ? up : null, by: i % 3 == 0 ? dev : owner))));
        Assert.Equal(24, made.Distinct().Count());
        // Copies, an import and moves into one project, all together.
        await Task.WhenAll([
            .. Enumerable.Range(0, 4).Select(_ => Ok(owner.PostAsync($"/api/tasks/{made[1]}/duplicate", null))),
            .. there.Select(t => Ok(owner.PostAsJsonAsync($"/api/tasks/{t}/move", new { projectId = other }))),
            Ok(owner.PostAsJsonAsync($"/api/projects/{other}/import", new { csv = "Title\nA\nB\nC" })),
            Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = other, title = "D" })),
        ]);
        var numbers = await Db(db => db.Tasks.IgnoreQueryFilters().Where(t => t.ProjectId == other).Select(t => t.Number).OrderBy(n => n).ToListAsync());
        Assert.Equal(Enumerable.Range(1, 8), numbers);
        Assert.Equal(9, await Db(db => db.Projects.IgnoreQueryFilters().Where(p => p.Id == other).Select(p => p.NextTaskNumber).SingleAsync()));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now = now; public override DateTimeOffset GetUtcNow() => Now; }
}
