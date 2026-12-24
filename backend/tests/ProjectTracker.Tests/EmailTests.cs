using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>Who is emailed, about what, how often, and how they stop it.</summary>
public sealed class EmailTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> f)
    {
        using var scope = factory.Services.CreateScope();
        return await f(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private async Task<(HttpClient Client, Guid Member, string? Welcome)> SignIn(string email, string? name = null, string? workspace = null)
    {
        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var b = await Ok(client.VerifyAsync(new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", b.GetProperty("accessToken").GetString());
        return (client, b.GetProperty("me").GetProperty("memberId").GetGuid(), b.GetProperty("welcome").GetString());
    }

    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> call)
    {
        var res = await call;
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task<List<string>> Subjects(string to) => Db(db => db.OutboxEmails.Where(e => e.To == to).OrderBy(e => e.CreatedAt).Select(e => e.Subject).ToListAsync());

    private sealed class Post : IEmailSender
    {
        public List<(string To, string Subject, string Html, string Stop)> Sent { get; } = [];
        public bool Down { get; set; }
        public Task SendAsync(string to, string subject, string html, string unsubscribe, CancellationToken ct)
        {
            if (Down) throw new InvalidOperationException("no answer");
            Sent.Add((to, subject, html, unsubscribe)); return Task.CompletedTask;
        }
    }

    private async Task<Post> Deliver(Post? post = null)
    {
        post ??= new Post();
        await Db(db => db.OutboxEmails.Where(e => e.SentAt == null).ExecuteUpdateAsync(s => s.SetProperty(e => e.SendAfter, (DateTimeOffset?)null)));
        await new OutboxWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), post, NullLogger<OutboxWorker>.Instance).RunOnceAsync(default);
        return post;
    }

    private async Task<(HttpClient Owner, HttpClient Dev, Guid DevId, Guid OwnerId)> Team()
    {
        var (owner, ownerId, _) = await SignIn("own@mail.test", "Asha Rao", "Mailers");
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "dev@mail.test" }, role = "Member", reportsToMemberId = ownerId }));
        var (dev, devId, _) = await SignIn("dev@mail.test", "Meera Nair");
        await Db(db => db.OutboxEmails.ExecuteDeleteAsync());
        return (owner, dev, devId, ownerId);
    }

    [Fact]
    public async Task Each_way_in_has_its_own_code_and_welcome()
    {
        var (owner, ownerId, created) = await SignIn("own@mail.test", "Asha Rao", "Mailers");
        Assert.Equal("created", created);
        Assert.Equal(["Your code to create your Project Tracker account", "Mailers is ready on Project Tracker"], await Subjects("own@mail.test"));
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "dev@mail.test" }, role = "Member", reportsToMemberId = ownerId }));
        var id = await Db(db => db.Members.IgnoreQueryFilters().Where(m => m.User!.Email == "dev@mail.test").Select(m => m.Id).SingleAsync());
        // Not joined yet: a project and a task bring no email, only the invitation did.
        var project = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Website launch", memberIds = new[] { id } }))).GetProperty("id").GetGuid();
        await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "First task", assigneeMemberId = id }));
        Assert.Equal(["You are invited to a team on Project Tracker"], await Subjects("dev@mail.test"));

        var (dev, _, joined) = await SignIn("dev@mail.test", "Meera Nair");
        Assert.Equal("joined", joined);
        Assert.Equal(["You are invited to a team on Project Tracker", "Your code to join your team", "Welcome to Mailers, Meera"], await Subjects("dev@mail.test"));
        Assert.Contains("Meera Nair joined Mailers", await Subjects("own@mail.test"));
        var steps = await Ok(dev.GetAsync("/api/me/first-steps"));
        Assert.Equal("Asha Rao", steps.GetProperty("manager").GetProperty("name").GetString());
        Assert.Equal(1, steps.GetProperty("tasks").GetInt32());

        Assert.Null((await SignIn("dev@mail.test")).Welcome);
        Assert.Equal(["Your Project Tracker sign-in code", "New sign-in: Unknown browser"], (await Subjects("dev@mail.test"))[^2..]); // another browser
    }

    [Fact]
    public async Task Tasks_given_close_together_come_as_one_email_that_is_right_when_it_is_sent()
    {
        var (owner, _, devId, ownerId) = await Team();
        var project = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Website launch", goal = "Sell online", memberIds = new[] { devId }, endDate = "2027-03-01" }))).GetProperty("id").GetGuid();
        Assert.Equal(["You're on the Website launch project"], await Subjects("dev@mail.test"));
        Assert.Empty(await Subjects("own@mail.test"));
        await Db(db => db.OutboxEmails.ExecuteDeleteAsync());

        var ids = new List<Guid>();
        foreach (var t in new[] { "Alpha", "Beta", "Gamma" })
            ids.Add((await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = t, description = "secret words", assigneeMemberId = devId, dueDate = "2027-01-05" }))).GetProperty("id").GetGuid());
        // Held back for a few minutes.
        var early = new Post();
        await new OutboxWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), early, NullLogger<OutboxWorker>.Instance).RunOnceAsync(default);
        Assert.Empty(early.Sent);
        // Gamma goes to someone else and Alpha is renamed before it leaves.
        await Ok(owner.PatchAsJsonAsync($"/api/tasks/{ids[2]}", new { assigneeMemberId = ownerId }));
        await Ok(owner.PatchAsJsonAsync($"/api/tasks/{ids[0]}", new { title = "Alpha two" }));
        var mail = Assert.Single((await Deliver()).Sent);
        Assert.Equal("2 new tasks in Website launch", mail.Subject);
        Assert.Contains("Alpha two", mail.Html); Assert.DoesNotContain("Gamma", mail.Html); Assert.DoesNotContain("secret words", mail.Html);
        Assert.Contains("Asha Rao", mail.Html); Assert.Contains("/api/email/unsubscribe?t=", mail.Stop);
        Assert.Empty((await Deliver()).Sent);

        // Taken back at once: no email at all.
        await Ok(owner.PatchAsJsonAsync($"/api/tasks/{ids[2]}", new { assigneeMemberId = devId }));
        await Ok(owner.PatchAsJsonAsync($"/api/tasks/{ids[2]}", new { clearAssignee = true }));
        Assert.Empty((await Deliver()).Sent);
        Assert.Equal(0, await Db(db => db.OutboxEmails.CountAsync(e => e.SentAt == null)));
    }

    [Fact]
    public async Task Comments_never_carry_the_words_and_are_skipped_once_read()
    {
        var (owner, dev, devId, _) = await Team();
        var project = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Website launch" }))).GetProperty("id").GetGuid();
        var task = (await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Alpha", assigneeMemberId = devId }))).GetProperty("id").GetGuid();
        await Db(db => db.OutboxEmails.ExecuteDeleteAsync());
        await Ok(owner.PostAsJsonAsync($"/api/tasks/{task}/comments", new { body = "private words one" }));
        await Ok(owner.PostAsJsonAsync($"/api/tasks/{task}/comments", new { body = "private words two" }));
        var mail = Assert.Single((await Deliver()).Sent);
        Assert.Equal("Asha Rao left 2 comments on Alpha", mail.Subject);
        Assert.DoesNotContain("private words", mail.Html);

        await Ok(owner.PostAsJsonAsync($"/api/tasks/{task}/comments", new { body = "@Meera look" }));
        await Db(db => db.Notifications.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow)));
        Assert.Empty((await Deliver()).Sent);
        _ = dev;
    }

    [Fact]
    public async Task Choices_are_kept_and_the_link_in_the_email_works_signed_out()
    {
        var (owner, dev, devId, _) = await Team();
        var project = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Website launch", memberIds = new[] { devId } }))).GetProperty("id").GetGuid();
        var stop = new Uri(Assert.Single((await Deliver()).Sent).Stop).PathAndQuery;
        var anyone = factory.CreateClient(new() { AllowAutoRedirect = false });
        // Opening it changes nothing; the mail app's one-click POST does.
        Assert.Equal(HttpStatusCode.Redirect, (await anyone.GetAsync(stop)).StatusCode);
        Assert.True((await Ok(dev.GetAsync("/api/me/emails"))).GetProperty("projects").GetBoolean());
        await Ok(anyone.PostAsync(stop, new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")])));
        var now = await Ok(dev.GetAsync("/api/me/emails"));
        Assert.False(now.GetProperty("projects").GetBoolean()); Assert.True(now.GetProperty("tasks").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await anyone.PostAsync(stop[..^2] + "AA", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anyone.PostAsync("/api/email/unsubscribe", null)).StatusCode);

        await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Second", memberIds = new[] { devId } }));
        await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Alpha", assigneeMemberId = devId }));
        // Turned off while the email is still waiting: it isn't sent.
        await Ok(dev.PutAsJsonAsync("/api/me/emails", new { tasks = false, comments = true, projects = false, digest = true, weekly = false, time = true }));
        Assert.Empty((await Deliver()).Sent);
        await Ok(anyone.PostAsync(stop + "&on=true", null));
        Assert.True((await Ok(dev.GetAsync("/api/me/emails"))).GetProperty("projects").GetBoolean());
    }

    private SchedulerWorker Scheduler(string india) => new(factory.Services.GetRequiredService<IServiceScopeFactory>(), new Fixed(DateTimeOffset.Parse(india + "+05:30")),
        NullLogger<SchedulerWorker>.Instance, factory.Services.GetRequiredService<IConfiguration>());
    private sealed class Fixed(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now.ToUniversalTime(); }

    [Fact]
    public async Task Daily_list_comes_once_on_work_mornings_to_people_with_something_due()
    {
        var (owner, _, devId, _) = await Team();
        var project = (await Ok(owner.PostAsJsonAsync("/api/projects", new { name = "Website launch" }))).GetProperty("id").GetGuid();
        foreach (var (title, due) in new[] { ("Old one", "2027-03-02"), ("For Friday", "2027-03-05"), ("For Monday", "2027-03-08"), ("Far away", "2027-03-20") })
            await Ok(owner.PostAsJsonAsync("/api/tasks", new { projectId = project, title, assigneeMemberId = devId, dueDate = due }));
        await Db(db => db.OutboxEmails.ExecuteDeleteAsync());
        await Scheduler("2027-03-05T07:00:00").RunOnceAsync(default);
        await Scheduler("2027-03-06T09:00:00").RunOnceAsync(default); // Saturday
        Assert.Empty(await Subjects("dev@mail.test"));
        await Scheduler("2027-03-05T08:31:00").RunOnceAsync(default);
        await Scheduler("2027-03-05T08:32:00").RunOnceAsync(default);
        Assert.Equal("Your day: 1 late, 1 due today, 1 due by Monday", Assert.Single(await Subjects("dev@mail.test")));
        Assert.Empty(await Subjects("own@mail.test"));
        Assert.DoesNotContain("Far away", await Db(db => db.OutboxEmails.Select(e => e.HtmlBody).SingleAsync()));
        // On leave: no list.
        await Db(async db =>
        {
            var m = await db.Members.IgnoreQueryFilters().SingleAsync(x => x.Id == devId);
            return await db.Database.ExecuteSqlAsync($"""insert into "LeaveRequests" ("Id","WorkspaceId","MemberId","Type","StartDate","EndDate","Status","DecisionNote","CreatedAt") values ({Guid.NewGuid()},{m.WorkspaceId},{devId},0,'2027-03-08','2027-03-08',1,'',now())""");
        });
        await Scheduler("2027-03-08T08:31:00").RunOnceAsync(default);
        Assert.Single(await Subjects("dev@mail.test"));
    }

    [Fact]
    public async Task Invitation_is_followed_up_once_after_three_days()
    {
        var (owner, _, _) = await SignIn("own@mail.test", "Asha Rao", "Mailers");
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "late@mail.test" }, role = "Member" }));
        await Scheduler("2027-03-05T10:00:00").RunOnceAsync(default);
        Assert.Single(await Subjects("late@mail.test"));
        await Db(db => db.Members.IgnoreQueryFilters().Where(m => m.InvitedAt != null).ExecuteUpdateAsync(s => s.SetProperty(m => m.InvitedAt, DateTimeOffset.UtcNow.AddDays(-4))));
        await Scheduler("2027-03-05T10:01:00").RunOnceAsync(default);
        await Scheduler("2027-03-05T10:02:00").RunOnceAsync(default);
        Assert.Equal(["You are invited to a team on Project Tracker", "Your invitation to Project Tracker is still open"], await Subjects("late@mail.test"));
    }

    [Fact]
    public async Task Leave_and_timesheet_emails_leave_out_reasons_and_notes()
    {
        var (owner, dev, _, _) = await Team();
        var leave = (await Ok(dev.PostAsJsonAsync("/api/leave", new { type = "Sick", startDate = "2027-03-03", endDate = "2027-03-04", reason = "migraine" }))).GetProperty("id").GetGuid();
        await Ok(owner.PostAsJsonAsync($"/api/leave/{leave}/decline", new { note = "clinic paper please" }));
        var sheet = (await Ok(dev.PostAsJsonAsync("/api/timesheets/submit", new { weekStart = "2027-03-01" }))).GetProperty("id").GetGuid();
        await Ok(owner.PostAsJsonAsync($"/api/timesheets/{sheet}/approve", new { note = "clinic paper please" }));
        var mails = await Db(db => db.OutboxEmails.ToListAsync());
        Assert.Contains(mails, m => m.Subject == "Meera Nair asked for time off"); Assert.Contains(mails, m => m.To == "dev@mail.test" && m.Subject.EndsWith("is approved"));
        Assert.All(mails, m => { Assert.DoesNotContain("sick", m.HtmlBody, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("migraine", m.HtmlBody); Assert.DoesNotContain("clinic", m.HtmlBody); });
    }

    [Fact]
    public async Task A_mail_server_that_is_down_is_tried_again_later()
    {
        await SignIn("own@mail.test", "Asha Rao", "Mailers");
        var post = new Post { Down = true };
        await Deliver(post);
        Assert.All(await Db(db => db.OutboxEmails.ToListAsync()), e => { Assert.Equal(1, e.Attempts); Assert.True(e.SendAfter > DateTimeOffset.UtcNow); Assert.NotEmpty(e.HtmlBody); });
        post.Down = false;
        await Deliver(post);
        Assert.Equal(2, post.Sent.Count);
        Assert.All(post.Sent, s => Assert.Equal("", s.Stop)); // always sent, so nothing to unsubscribe from
        Assert.All(await Db(db => db.OutboxEmails.ToListAsync()), e => Assert.Equal("", e.HtmlBody));
    }
}
