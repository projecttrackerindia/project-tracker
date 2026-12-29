using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Tests;

/// <summary>Hours in one press, buttons under notifications, inviting again, projects with the same name, reporting and blocking.</summary>
public sealed class EverydayFiveTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly DateOnly Today = WorkCalendar.Today(new Workspace { Name = "" }, TimeProvider.System);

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
        return text.Length > 0 && JsonSerializer.Deserialize<JsonElement>(text).TryGetProperty("title", out var t) ? t.GetString()! : "";
    }
    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> work) {
        using var s = factory.Services.CreateScope(); var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.Workspaces.Select(w => w.Id).SingleOrDefaultAsync() is var ws && ws != Guid.Empty) s.ServiceProvider.GetRequiredService<TenantContext>().Set(ws);
        return await work(db);
    }

    private sealed record Team(HttpClient Owner, Guid OwnerId, HttpClient Lead, Guid LeadId, HttpClient Dev, Guid DevId);
    /// <summary>Every day is a work day here, and the day ends soon after it began, so it is always time to ask.</summary>
    private async Task<Team> TeamAsync()
    {
        var (owner, ownerId) = await SignIn("owner@five.test", "Asha Rao", "Five");
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "lead@five.test" }, role = "Lead", reportsToMemberId = ownerId }));
        var (lead, leadId) = await SignIn("lead@five.test", "Karan Mehta");
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "dev@five.test" }, role = "Member", reportsToMemberId = leadId }));
        var (dev, devId) = await SignIn("dev@five.test", "Bala Iyer");
        await Db(async db =>
        {
            var ws = await db.Workspaces.SingleAsync(); ws.WorkDays = 127;
            db.Add(new WorkHours { WorkspaceId = ws.Id, Start = new(0, 0), End = new(0, 1) });
            foreach (var m in await db.Members.IgnoreQueryFilters().ToListAsync()) m.WeeklyHours = 56; // 8 hours a day
            return await db.SaveChangesAsync();
        });
        return new(owner, ownerId, lead, leadId, dev, devId);
    }
    private static async Task<Guid> Project(HttpClient c, string name = "Launch", object? more = null) => (await Ok(c.PostAsJsonAsync("/api/projects", new { name, sameNameOk = true }))).GetProperty("id").GetGuid();
    private static async Task<Guid> NewTask(HttpClient c, Guid project, Guid who, string title = "Pay page", string status = "InProgress") =>
        (await Ok(c.PostAsJsonAsync("/api/tasks", new { projectId = project, title, assigneeMemberId = who, status }))).GetProperty("id").GetGuid();
    private async Task<PushDevice> Device(Guid member) => await Db(async db =>
    {
        var m = await db.Members.IgnoreQueryFilters().SingleAsync(x => x.Id == member);
        var s = await db.SignInSessions.Where(x => x.UserId == m.UserId && x.RevokedAt == null).OrderByDescending(x => x.CreatedAt).FirstAsync();
        var d = new PushDevice { WorkspaceId = m.WorkspaceId, MemberId = member, Device = "pc", Endpoint = "https://fcm.googleapis.com/" + Guid.NewGuid(), PublicKey = [], Auth = [], SessionId = s.Id };
        db.Add(d); await db.SaveChangesAsync(); return d;
    });
    private PressKeys Keys => factory.Services.GetRequiredService<PressKeys>();
    private async Task<Notification> Note(Guid who, string kind) => await Db(db => db.Notifications.IgnoreQueryFilters().Where(n => n.RecipientMemberId == who && n.Kind == kind).OrderByDescending(n => n.CreatedAt).FirstAsync());
    private static PressButton? Button(Notification n) => PressKeys.For(new(n.WorkspaceId, n.Id, n.RecipientMemberId, n.Kind, n.Title, n.Body, n.Link, n.TaskId, n.ConversationId, n.TargetId));
    /// <summary>What a phone does with it: no sign-in of its own, only the key.</summary>
    private Task<HttpResponseMessage> Press(string? k, string? text = null) => factory.CreateClient().PostAsJsonAsync("/api/press", new { k, text });
    private async Task<string> KeyFor(Guid who, string kind) { var b = Button(await Note(who, kind))!; return Keys.Make((PressKind)b.D, (await Device(who)).Id, b.O); }

    // ---------- Hours ----------
    [Fact]
    public async Task The_day_is_suggested_and_saved_once_in_one_press()
    {
        var t = await TeamAsync(); var p = await Project(t.Lead);
        Assert.Equal("", await t.Dev.GetStringAsync("/api/time/today")); // nothing worked on: no question
        await NewTask(t.Lead, p, t.DevId, "Not begun", "ToDo"); await NewTask(t.Lead, p, t.LeadId, "Someone else's");
        Guid a = await NewTask(t.Lead, p, t.DevId, "Pay page"), b = await NewTask(t.Lead, p, t.DevId, "Logo"), c = await NewTask(t.Lead, p, t.DevId, "Emails", "ToDo");
        await Ok(t.Dev.PatchAsJsonAsync($"/api/tasks/{c}", new { status = "Done" }));
        var day = await Ok(t.Dev.GetAsync("/api/time/today"));
        Assert.True(day.GetProperty("ask").GetBoolean());
        var items = day.GetProperty("items").EnumerateArray().Select(i => (Id: i.GetProperty("taskId").GetGuid(), H: i.GetProperty("hours").GetDecimal())).ToList();
        Assert.Equal(c, items[0].Id); // really touched today comes first
        Assert.Equal(new[] { a, b, c }.Order(), items.Select(i => i.Id).Order()); Assert.Equal(8m, items.Sum(i => i.H)); Assert.All(items, i => Assert.Equal(0, i.H * 4 % 1));

        object Say(params (Guid, decimal)[] xs) => new { date = Today, items = xs.Select(x => new { taskId = x.Item1, hours = x.Item2 }) };
        await No(HttpStatusCode.BadRequest, t.Dev.PostAsJsonAsync("/api/time/today", Say((a, 17)))); await No(HttpStatusCode.BadRequest, t.Dev.PostAsJsonAsync("/api/time/today", Say((a, 0)))); await No(HttpStatusCode.BadRequest, t.Dev.PostAsJsonAsync("/api/time/today", Say()));
        await No(HttpStatusCode.Conflict, t.Dev.PostAsJsonAsync("/api/time/today", Say((a, 2), (Guid.NewGuid(), 1))));
        Assert.Equal(0, await Db(db => db.TimeEntries.IgnoreQueryFilters().CountAsync())); // all or nothing
        var twice = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => t.Dev.PostAsJsonAsync("/api/time/today", Say((a, 5), (b, 1.5m), (c, 1.5m)))));
        Assert.Single(twice, r => r.IsSuccessStatusCode);
        Assert.Equal([300, 90, 90], (await Db(db => db.TimeEntries.IgnoreQueryFilters().Select(e => e.Minutes).ToListAsync())).OrderDescending());
        Assert.Equal("", await t.Dev.GetStringAsync("/api/time/today"));
    }

    [Fact]
    public async Task Hours_already_there_a_running_timer_leave_and_a_sent_week_are_respected()
    {
        var t = await TeamAsync(); var p = await Project(t.Lead);
        Guid a = await NewTask(t.Lead, p, t.DevId, "Pay page"), b = await NewTask(t.Lead, p, t.DevId, "Logo"), c = await NewTask(t.Lead, p, t.DevId, "Emails");
        await Ok(t.Dev.PostAsJsonAsync("/api/time", new { taskId = a, date = Today, hours = 3 }));
        await Ok(t.Dev.PostAsJsonAsync("/api/timer/start", new { taskId = b }));
        var day = await Ok(t.Dev.GetAsync("/api/time/today"));
        Assert.Equal(c, day.GetProperty("items").EnumerateArray().Single().GetProperty("taskId").GetGuid());
        Assert.InRange(day.GetProperty("items")[0].GetProperty("hours").GetDecimal(), 4.75m, 5m);
        async Task Away(LeaveType type) => await Db(async db =>
        {
            await db.LeaveRequests.IgnoreQueryFilters().ExecuteDeleteAsync(); var m = await db.Members.IgnoreQueryFilters().SingleAsync(x => x.Id == t.DevId);
            db.LeaveRequests.Add(new LeaveRequest { WorkspaceId = m.WorkspaceId, MemberId = m.Id, Type = type, Status = LeaveStatus.Approved, StartDate = Today, EndDate = Today }); return await db.SaveChangesAsync();
        });
        await Away(LeaveType.HalfDay); Assert.InRange((await Ok(t.Dev.GetAsync("/api/time/today"))).GetProperty("items")[0].GetProperty("hours").GetDecimal(), .75m, 1m);
        await Away(LeaveType.Leave); Assert.Equal("", await t.Dev.GetStringAsync("/api/time/today"));
        await Away(LeaveType.WorkFromHome); Assert.NotEqual("", await t.Dev.GetStringAsync("/api/time/today"));
        await Ok(t.Dev.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = Today }));
        Assert.Equal("SENT", await No(HttpStatusCode.Conflict, t.Dev.PostAsJsonAsync("/api/time/today", new { date = Today, items = new[] { new { taskId = c, hours = 1 } } })));
    }

    [Fact]
    public async Task Everyone_with_something_to_answer_is_asked_once_and_the_button_saves_what_it_said()
    {
        var t = await TeamAsync(); var p = await Project(t.Lead);
        await NewTask(t.Lead, p, t.DevId, "Pay page"); await NewTask(t.Lead, p, t.DevId, "Logo");
        var end = TimeOnly.FromDateTime(WorkCalendar.LocalNow(new Workspace { Name = "" }, TimeProvider.System).DateTime); // the day is ending now
        async Task Ask()
        {
            using var s = factory.Services.CreateScope(); var db = s.ServiceProvider.GetRequiredService<AppDbContext>(); var tenant = s.ServiceProvider.GetRequiredService<TenantContext>();
            var ws = await db.Workspaces.SingleAsync(); tenant.Set(ws.Id);
            (await db.Set<WorkHours>().SingleAsync()).End = end; await db.SaveChangesAsync();
            await s.ServiceProvider.GetRequiredService<HoursToday>().AskAsync(ws, tenant, s.ServiceProvider.GetRequiredService<Notifier>(), default);
        }
        await Ask(); await Ask();
        var note = await Db(db => db.Notifications.IgnoreQueryFilters().SingleAsync(n => n.Kind == "hours")); // only Bala worked on something, and only once
        Assert.Equal((t.DevId, "Today you worked on 2 tasks. Right?"), (note.RecipientMemberId, note.Title));
        Assert.Contains("Pay page 4h", note.Body); Assert.Contains("Logo 4h", note.Body);
        Assert.Equal("time", AlertRules.Group("hours", note.Title));

        var old = await KeyFor(t.DevId, "hours");
        await NewTask(t.Lead, p, t.DevId, "One more"); // the day is another one now: what was shown isn't what would be saved
        Assert.Equal("CHANGED", await No(HttpStatusCode.Conflict, Press(old)));
        Assert.Equal(0, await Db(db => db.TimeEntries.IgnoreQueryFilters().CountAsync()));
        await Db(db => db.Tasks.IgnoreQueryFilters().Where(x => x.Title == "One more").ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, TaskStatus.ToDo)));
        await Db(db => db.TaskEvents.IgnoreQueryFilters().ExecuteDeleteAsync());
        Assert.Equal("Hours saved", (await Ok(Press(old))).GetProperty("says").GetString());
        Assert.Equal([240, 240], await Db(db => db.TimeEntries.IgnoreQueryFilters().Where(e => e.MemberId == t.DevId).Select(e => e.Minutes).ToListAsync()));
        Assert.Equal("SAVED", await No(HttpStatusCode.Conflict, Press(old)));
        Assert.NotNull((await Note(t.DevId, "hours")).ReadAt);
    }

    // ---------- Buttons ----------
    [Fact]
    public async Task Buttons_approve_finish_and_answer_as_the_person()
    {
        var t = await TeamAsync(); var p = await Project(t.Lead);
        await Ok(t.Dev.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = Today }));
        var key = await KeyFor(t.LeadId, "approve-timesheet");
        Assert.Equal("Timesheet approved", (await Ok(Press(key))).GetProperty("says").GetString());
        await No(HttpStatusCode.Conflict, Press(key));
        Assert.Equal((TimesheetStatus.Approved, (Guid?)t.LeadId), await Db(async db => { var s = await db.Timesheets.IgnoreQueryFilters().SingleAsync(); return (s.Status, s.ReviewerMemberId); }));

        await Ok(t.Dev.PostAsJsonAsync("/api/leave", new { type = "Sick", startDate = Today.AddDays(5), endDate = Today.AddDays(5), reason = "Fever" }));
        var ask = await Note(t.LeadId, "approve-leave");
        var (title, body) = AlertRules.Outside(ask.Kind, ask.Title, ask.Body);
        Assert.Equal(("Bala Iyer asked for time off", $"{Today.AddDays(5):ddd d MMM}"), (title, body)); // the days, never the kind or the reason
        Assert.Equal("Time off approved", (await Ok(Press(await KeyFor(t.LeadId, "approve-leave")))).GetProperty("says").GetString());

        var task = await NewTask(t.Lead, p, t.DevId, "Pay page", "ToDo");
        Assert.Equal("Marked done", (await Ok(Press(await KeyFor(t.DevId, "assigned")))).GetProperty("says").GetString());
        Assert.Equal("Pay page is done", (await Note(t.LeadId, "done")).Title); Assert.NotNull((await Note(t.DevId, "assigned")).ReadAt);
        Assert.Equal(t.DevId, await Db(db => db.TaskEvents.IgnoreQueryFilters().Where(e => e.TaskId == task && e.Field == "status").Select(e => e.MemberId).SingleAsync())); // in the history as theirs

        var chat = (await Ok(t.Lead.PostAsJsonAsync("/api/conversations/direct", new { memberId = t.DevId }))).GetProperty("id").GetGuid();
        await Ok(t.Lead.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "Lunch?" }));
        key = await KeyFor(t.DevId, "message");
        await No(HttpStatusCode.BadRequest, Press(key, " "));
        await Ok(Press(key, "Yes, 1 pm")); await Ok(Press(key, "Yes, 1 pm")); // sent again because the answer got lost
        var all = (await Ok(t.Lead.GetAsync($"/api/conversations/{chat}/messages"))).EnumerateArray().Select(m => (m.GetProperty("authorMemberId").GetGuid(), m.GetProperty("body").GetString())).ToList();
        Assert.Equal([(t.LeadId, "Lunch?"), (t.DevId, "Yes, 1 pm")], all);
        Assert.Equal(0, (await Ok(t.Dev.GetAsync("/api/conversations"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == chat).GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task A_button_gives_no_rights_of_its_own_and_dies_with_the_sign_in()
    {
        var t = await TeamAsync(); var p = await Project(t.Lead);
        await Ok(t.Dev.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = Today }));
        var sheet = (await Note(t.LeadId, "approve-timesheet")).TargetId!.Value;
        PushDevice lead = await Device(t.LeadId), dev = await Device(t.DevId);
        Assert.Equal("NOT_ALLOWED", await No(HttpStatusCode.Forbidden, Press(Keys.Make(PressKind.ApproveTimesheet, dev.Id, sheet)))); // not one's own
        await No(HttpStatusCode.Forbidden, t.Dev.PostAsJsonAsync("/api/me/press", new { d = 1, o = sheet, once = Guid.NewGuid() }));
        // Bent, cut short, made up, or for a device that isn't there
        var good = Keys.Make(PressKind.ApproveTimesheet, lead.Id, sheet);
        foreach (var bad in new[] { (good[0] == 'A' ? 'B' : 'A') + good[1..], good[..^1], good + "A", "", null, new string('A', 71), Keys.Make(PressKind.ApproveTimesheet, Guid.NewGuid(), sheet) })
            await No(HttpStatusCode.Unauthorized, Press(bad));
        // Someone else's chat, and a task in a project closed to them
        var chat = (await Ok(t.Owner.PostAsJsonAsync("/api/conversations/direct", new { memberId = t.LeadId }))).GetProperty("id").GetGuid();
        await No(HttpStatusCode.NotFound, Press(Keys.Make(PressKind.Reply, dev.Id, chat), "Hello"));
        var secret = (await Ok(t.Lead.PostAsJsonAsync("/api/projects", new { name = "Secret", visibility = "Team" }))).GetProperty("id").GetGuid();
        await No(HttpStatusCode.NotFound, Press(Keys.Make(PressKind.Done, dev.Id, await NewTask(t.Lead, secret, t.LeadId))));
        // Paused workspace, ended sign-in, removed person
        async Task Pause(DateTimeOffset? at) => await Db(db => db.Workspaces.ExecuteUpdateAsync(s => s.SetProperty(w => w.SuspendedAt, at)));
        await Pause(DateTimeOffset.UtcNow); await No(HttpStatusCode.Unauthorized, Press(good)); await Pause(null);
        await Db(db => db.SignInSessions.Where(s => s.Id == lead.SessionId).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow)));
        await No(HttpStatusCode.Unauthorized, Press(good));
        Assert.Equal(TimesheetStatus.Submitted, await Db(db => db.Timesheets.IgnoreQueryFilters().Select(s => s.Status).SingleAsync()));
        await Ok(t.Owner.DeleteAsync($"/api/members/{t.DevId}"));
        await No(HttpStatusCode.Unauthorized, Press(Keys.Make(PressKind.Reply, dev.Id, chat), "Hello"));
        // No key without a sign-in behind the device, and none for a call
        Assert.Empty(Keys.On(new PushDevice { Device = "x", Endpoint = "x", PublicKey = [], Auth = [] }, new("done", "Mark done", 3, Guid.NewGuid())));
        Assert.Null(PressKeys.For(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "message", "Karan started a call", "", "", Chat: Guid.NewGuid())));
    }

    private sealed class At(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    [Fact]
    public void A_key_ends_after_a_day()
    {
        var auth = new AuthOptions { CodePepper = Convert.ToBase64String(new byte[32]) }; var now = DateTimeOffset.UtcNow; var (d, o) = (Guid.NewGuid(), Guid.NewGuid());
        var k = new PressKeys(auth, new At(now)).Make(PressKind.Done, d, o);
        Assert.Equal((PressKind.Done, d, o), new PressKeys(auth, new At(now.AddHours(23))).Read(k)); Assert.Null(new PressKeys(auth, new At(now.AddHours(25))).Read(k));
    }

    [Fact]
    public async Task Notifications_can_be_cleared_and_brought_back()
    {
        var t = await TeamAsync(); var p = await Project(t.Lead);
        await NewTask(t.Lead, p, t.DevId, "One"); await NewTask(t.Lead, p, t.DevId, "Two");
        var chat = (await Ok(t.Lead.PostAsJsonAsync("/api/conversations/group", new { title = "Launch", memberIds = new[] { t.DevId } }))).GetProperty("id").GetGuid();
        await Ok(t.Lead.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "Hi" }));
        async Task<(int Unread, string[] Titles)> List(HttpClient c) { var l = await Ok(c.GetAsync("/api/notifications")); return (l.GetProperty("unread").GetInt32(), [.. l.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()!)]); }
        var before = await List(t.Dev); Assert.Contains("You have a new task: One", before.Titles); Assert.Equal(before.Titles.Length, before.Unread);
        var one = (await Db(db => db.Notifications.IgnoreQueryFilters().SingleAsync(n => n.Title == "You have a new task: One"))).Id;
        Assert.Equal(0, (await Ok(t.Lead.PostAsJsonAsync("/api/notifications/clear", new { id = one }))).GetProperty("cleared").GetInt32()); // not theirs
        await Ok(t.Dev.PostAsJsonAsync("/api/notifications/clear", new { id = one })); Assert.Equal(before.Unread - 1, (await List(t.Dev)).Unread);
        await Task.Delay(5); await Ok(t.Dev.PostAsJsonAsync("/api/notifications/clear", new { group = "tasks" })); Assert.DoesNotContain((await List(t.Dev)).Titles, x => x.Contains("new task")); Assert.NotEmpty((await List(t.Dev)).Titles);
        await Task.Delay(5); var at = (await Ok(t.Dev.PostAsJsonAsync("/api/notifications/clear", new { }))).GetProperty("at").GetDateTimeOffset();
        Assert.Equal(0, (await List(t.Dev)).Unread); Assert.Empty((await List(t.Dev)).Titles);
        await Ok(t.Dev.PostAsJsonAsync("/api/notifications/bring-back", new { at })); Assert.Contains((await List(t.Dev)).Titles, x => x.EndsWith("in Launch"));
        // A chat has one line: cleared, it comes back when someone writes again
        await Ok(t.Dev.PostAsJsonAsync("/api/notifications/clear", new { })); await Ok(t.Lead.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "Again" }));
        Assert.Equal((1, "Karan Mehta wrote in Launch"), ((await List(t.Dev)).Unread, (await List(t.Dev)).Titles.Single()));
    }

    // ---------- Not joined, same name ----------
    [Fact]
    public async Task An_invitation_can_be_sent_again_but_not_all_the_time()
    {
        var t = await TeamAsync();
        await Ok(t.Owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "new@five.test" }, role = "Member" }));
        var who = await Db(db => db.Members.IgnoreQueryFilters().Where(m => m.User!.Email == "new@five.test").Select(m => m.Id).SingleAsync());
        Assert.Equal("JUST_SENT", await No(HttpStatusCode.Conflict, t.Owner.PostAsync($"/api/members/{who}/invite-again", null)));
        await Db(db => db.Members.IgnoreQueryFilters().Where(m => m.Id == who).ExecuteUpdateAsync(s => s.SetProperty(m => m.InvitedAt, DateTimeOffset.UtcNow.AddDays(-2))));
        await No(HttpStatusCode.Forbidden, t.Dev.PostAsync($"/api/members/{who}/invite-again", null));
        await Ok(t.Owner.PostAsync($"/api/members/{who}/invite-again", null));
        Assert.Equal(2, await Db(db => db.OutboxEmails.CountAsync(e => e.To == "new@five.test" && e.Kind == "invite")));
        Assert.Equal("JUST_SENT", await No(HttpStatusCode.Conflict, t.Owner.PostAsync($"/api/members/{who}/invite-again", null)));
        Assert.Equal("JOINED", await No(HttpStatusCode.Conflict, t.Owner.PostAsync($"/api/members/{t.DevId}/invite-again", null)));
    }

    [Fact]
    public async Task A_second_project_with_the_same_name_is_asked_about()
    {
        var t = await TeamAsync();
        var first = (await Ok(t.Lead.PostAsJsonAsync("/api/projects", new { name = "Phone Pay api" }))).GetProperty("id").GetGuid();
        Assert.Equal("SAME_NAME", await No(HttpStatusCode.Conflict, t.Owner.PostAsJsonAsync("/api/projects", new { name = "PhonePay-API" })));
        await Ok(t.Owner.PostAsJsonAsync("/api/projects", new { name = "Phone Pay API 2" }));
        var other = (await Ok(t.Owner.PostAsJsonAsync("/api/projects", new { name = "Phone Pay API", sameNameOk = true }))).GetProperty("id").GetGuid();
        await Ok(t.Owner.PutAsJsonAsync($"/api/projects/{other}", new { name = "Phone pay API", goal = "Pay" })); // it is called that already
        await Ok(t.Owner.PutAsJsonAsync($"/api/projects/{other}", new { name = "Wallet" }));
        Assert.Equal("SAME_NAME", await No(HttpStatusCode.Conflict, t.Owner.PutAsJsonAsync($"/api/projects/{other}", new { name = "phone pay api" })));
        // A project someone can't see isn't given away, and an archived one doesn't count
        await Ok(t.Owner.PutAsJsonAsync($"/api/projects/{first}", new { name = "Phone Pay api", visibility = "Team", leadMemberId = t.LeadId, memberIds = new[] { t.LeadId } }));
        await Ok(t.Owner.PutAsJsonAsync($"/api/projects/{other}", new { name = "Wallet", visibility = "Everyone", leadMemberId = t.OwnerId }));
        await Ok(t.Lead.PostAsync($"/api/projects/{first}/archive", null));
        await Ok(t.Owner.PostAsJsonAsync("/api/projects", new { name = "Phone Pay API" }));
    }

    // ---------- Reporting and blocking ----------
    [Fact]
    public async Task Blocking_ends_private_messages_both_ways_and_nothing_else()
    {
        var t = await TeamAsync();
        var chat = (await Ok(t.Lead.PostAsJsonAsync("/api/conversations/direct", new { memberId = t.DevId }))).GetProperty("id").GetGuid();
        Task<HttpResponseMessage> Say(HttpClient c, Guid to) => c.PostAsJsonAsync($"/api/conversations/{to}/messages", new { body = "Hi @everyone", mentionAll = true });
        await Ok(Say(t.Lead, chat));
        await Ok(t.Dev.PutAsync($"/api/blocks/{t.LeadId}", null)); await Ok(t.Dev.PutAsync($"/api/blocks/{t.LeadId}", null));
        Assert.Equal(t.LeadId, (await Ok(t.Dev.GetAsync("/api/blocks"))).EnumerateArray().Single().GetGuid());
        Assert.Empty((await Ok(t.Lead.GetAsync("/api/blocks"))).EnumerateArray()); // isn't told by the list
        Assert.Equal("BLOCKED", await No(HttpStatusCode.Forbidden, Say(t.Lead, chat))); Assert.Equal("BLOCKED", await No(HttpStatusCode.Forbidden, Say(t.Dev, chat)));
        Assert.Equal("BLOCKED", await No(HttpStatusCode.Forbidden, t.Lead.PostAsJsonAsync($"/api/conversations/{chat}/call", new { url = "https://meet.google.com/abc-defg-hij" })));
        // In a group they still write, and the person who blocked them isn't rung for it. Tasks go on as before.
        var group = (await Ok(t.Lead.PostAsJsonAsync("/api/conversations/group", new { title = "Launch", memberIds = new[] { t.DevId, t.OwnerId } }))).GetProperty("id").GetGuid();
        await Ok(Say(t.Lead, group));
        Assert.Equal([t.OwnerId], await Db(db => db.Notifications.IgnoreQueryFilters().Where(n => n.ConversationId == group && n.Kind == "mention").Select(n => n.RecipientMemberId).ToListAsync()));
        Assert.DoesNotContain("Karan: Hi", await t.Dev.GetStringAsync("/api/conversations"));
        await NewTask(t.Lead, await Project(t.Lead), t.DevId); Assert.NotNull(await Note(t.DevId, "assigned"));
        await Ok(t.Dev.DeleteAsync($"/api/blocks/{t.LeadId}")); await Ok(Say(t.Lead, chat));
        await No(HttpStatusCode.BadRequest, t.Dev.PutAsync($"/api/blocks/{t.DevId}", null)); await No(HttpStatusCode.NotFound, t.Dev.PutAsync($"/api/blocks/{Guid.NewGuid()}", null));
    }

    [Fact]
    public async Task A_report_reaches_the_admins_but_never_whoever_it_is_about()
    {
        var t = await TeamAsync();
        var chat = (await Ok(t.Owner.PostAsJsonAsync("/api/conversations/direct", new { memberId = t.DevId }))).GetProperty("id").GetGuid();
        async Task<Guid> Say(HttpClient c, string body) => (await Ok(c.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body }))).GetProperty("id").GetGuid();
        Guid bad = await Say(t.Owner, "Something rude"), other = await Say(t.Dev, "Please stop");
        await No(HttpStatusCode.NotFound, t.Lead.PostAsJsonAsync("/api/reports", new { messageId = bad, reason = "Harassment" })); // not in that chat
        await No(HttpStatusCode.BadRequest, t.Dev.PostAsJsonAsync("/api/reports", new { messageId = bad, reason = "Because" })); await No(HttpStatusCode.BadRequest, t.Dev.PostAsJsonAsync("/api/reports", new { messageId = other, reason = "Other" }));
        // About the only owner: nobody here may read it, and the person is told so
        Assert.Equal(0, (await Ok(t.Dev.PostAsJsonAsync("/api/reports", new { messageId = bad, reason = "Harassment", note = "Third time" }))).GetProperty("readers").GetInt32());
        Assert.Empty((await Ok(t.Owner.GetAsync("/api/reports"))).EnumerateArray());
        await Ok(t.Owner.PutAsJsonAsync($"/api/members/{t.LeadId}", new { role = "Admin" }));
        Assert.True((await Ok(t.Dev.PostAsJsonAsync("/api/reports", new { messageId = bad, reason = "Harassment" }))).GetProperty("again").GetBoolean());
        // Changing the message afterwards doesn't hide what it said, and in the database it is unreadable
        await Ok(t.Owner.PatchAsJsonAsync($"/api/messages/{bad}", new { body = "Have a nice day" }));
        var r = (await Ok(t.Lead.GetAsync("/api/reports"))).EnumerateArray().Single(); var id = r.GetProperty("id").GetGuid();
        Assert.Equal(("Something rude", "Third time", t.DevId, true), (r.GetProperty("text").GetString(), r.GetProperty("note").GetString(), r.GetProperty("reporterMemberId").GetGuid(), r.GetProperty("canRemove").GetBoolean()));
        Assert.DoesNotContain("rude", await Db(async db => System.Text.Encoding.UTF8.GetString((await db.Set<ChatReport>().IgnoreQueryFilters().SingleAsync()).TextCipher!)));
        await No(HttpStatusCode.NotFound, t.Owner.PostAsJsonAsync($"/api/reports/{id}/close", new { })); await No(HttpStatusCode.Forbidden, t.Dev.GetAsync("/api/reports"));
        await Ok(t.Lead.PostAsJsonAsync($"/api/reports/{id}/close", new { removeMessage = true }));
        await No(HttpStatusCode.Conflict, t.Lead.PostAsJsonAsync($"/api/reports/{id}/close", new { }));
        Assert.True((await Ok(t.Dev.GetAsync($"/api/conversations/{chat}/messages"))).EnumerateArray().Single(m => m.GetProperty("id").GetGuid() == bad).GetProperty("deleted").GetBoolean());
        Assert.Equal("The message was removed.", (await Note(t.DevId, "report")).Body);
        var log = await (await t.Owner.GetAsync("/api/audit")).Content.ReadAsStringAsync(); Assert.Contains("chat.reported", log); Assert.DoesNotContain("Third time", log);
    }
}
