using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Tests;

/// <summary>Own statuses, Waiting and Cancelled, Urgent, phases and templates.</summary>
public sealed class WorkStyleTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;
    private static readonly DateOnly Today = WorkCalendar.Today(new Workspace { Name = "" }, TimeProvider.System);

    private async Task<(HttpClient C, JsonElement Me)> SignIn(string email, string name, string? workspace = null)
    {
        var c = factory.CreateClient();
        (await c.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var b = await Ok(c.VerifyAsync(new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", b.GetProperty("accessToken").GetString());
        return (c, b.GetProperty("me"));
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
    private static Task<JsonElement> Get(HttpClient c, string url) => Ok(c.GetAsync(url));
    private static async Task<Guid> Project(HttpClient c, object body) => (await Ok(c.PostAsJsonAsync("/api/projects", body))).GetProperty("id").GetGuid();
    private static Task<JsonElement> NewTask(HttpClient c, Guid p, string title, object? more = null)
    {
        var body = JsonSerializer.SerializeToNode(more ?? new { })!.AsObject(); body["projectId"] = p; body["title"] = title;
        return Ok(c.PostAsJsonAsync("/api/tasks", body));
    }
    private static Task<HttpResponseMessage> Change(HttpClient c, JsonElement t, object body) => c.PatchAsJsonAsync($"/api/tasks/{t.GetProperty("id").GetGuid()}", body);
    private static string S(JsonElement e, string name) => e.GetProperty(name).ToString();
    private static List<Dictionary<string, string?>> List(JsonElement style) => [.. style.GetProperty("statuses").EnumerateArray().Select(s => new Dictionary<string, string?> { ["key"] = S(s, "key"), ["name"] = S(s, "name"), ["color"] = S(s, "color"), ["group"] = S(s, "group") })];
    private static string Key(JsonElement style, string name) => S(style.GetProperty("statuses").EnumerateArray().First(s => S(s, "name") == name), "key");
    private static Dictionary<string, string?> New(string name, string group) => new() { ["key"] = null, ["name"] = name, ["color"] = "#7AB8F5", ["group"] = group };

    [Fact]
    public async Task Own_statuses_keep_their_group_and_moving_them_away_loses_nothing()
    {
        var (owner, me) = await SignIn("o@style.test", "Asha Rao", "Style");
        Assert.Equal("ToDo,InProgress,InReview,Waiting,Done,Cancelled", string.Join(',', me.GetProperty("work").GetProperty("statuses").EnumerateArray().Select(s => S(s, "key"))));
        var p = await Project(owner, new { name = "Payments API" });
        var old = await NewTask(owner, p, "From before", new { status = "ToDo" });

        var list = List(await Get(owner, "/api/work-style"));
        list[0]["name"] = "Backlog"; list.Insert(1, New("Ready", "ToDo")); list.Insert(4, New("UAT", "InReview")); list.Find(s => s["key"] == "Done")!["name"] = "Deployed";
        var style = await Ok(owner.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list }));
        string ready = Key(style, "Ready"), uat = Key(style, "UAT");
        Assert.Equal("ToDo", Key(style, "Backlog")); Assert.True(Guid.TryParse(ready, out _));
        Assert.Equal("Backlog", S((await Get(owner, "/api/me")).GetProperty("work").GetProperty("statuses")[0], "name"));

        // Into one of its own statuses: the group is what everything else sees.
        var t = await Ok(Change(owner, old, new { status = uat }));
        Assert.Equal(("InReview", uat), (S(t, "status"), S(t, "statusKey")));
        t = await Ok(Change(owner, old, new { status = ready })); Assert.Equal("ToDo", S(t, "status"));
        await No(HttpStatusCode.BadRequest, Change(owner, old, new { status = Guid.NewGuid().ToString() }));
        // The timer only knows groups: the task goes to the base status of "in progress".
        await Ok(Change(owner, old, new { assigneeMemberId = me.GetProperty("memberId").GetGuid() }));
        await Ok(owner.PostAsJsonAsync("/api/timer/start", new { taskId = old.GetProperty("id").GetGuid() }));
        Assert.Equal("InProgress", S((await Get(owner, $"/api/tasks/{old.GetProperty("id").GetGuid()}")).GetProperty("task"), "statusKey"));
        await Ok(Change(owner, old, new { status = uat }));

        // Lists and filters by key, in board order, named.
        await NewTask(owner, p, "Next", new { status = ready });
        var groups = (await Get(owner, "/api/tasks/groups?board=true")).GetProperty("groups").EnumerateArray().Select(g => (S(g, "key"), S(g, "name"))).ToArray();
        Assert.Equal([(ready, "Ready"), (uat, "UAT")], groups);
        Assert.Equal(1, (await Get(owner, $"/api/tasks/groups?status={uat}")).GetProperty("total").GetInt32());
        var history = await owner.GetStringAsync($"/api/tasks/{old.GetProperty("id").GetGuid()}/history");
        Assert.Contains("\"UAT\"", history); Assert.Contains("\"InProgress\"", history);
        Assert.Contains("\"UAT\"", await owner.GetStringAsync("/api/tasks/export.csv"));

        // Taking one away asks where its tasks go. A base one hands its place to the next.
        list = List(style); list.RemoveAll(s => s["name"] is "UAT");
        Assert.Contains("HAS_TASKS", await No(HttpStatusCode.Conflict, owner.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list })));
        style = await Ok(owner.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list, moves = new Dictionary<string, string> { [uat] = "Done" } }));
        t = (await Get(owner, $"/api/tasks/{old.GetProperty("id").GetGuid()}")).GetProperty("task");
        Assert.Equal("Done", S(t, "statusKey")); Assert.NotEqual(JsonValueKind.Null, t.GetProperty("completedAt").ValueKind);
        list = List(style); list.RemoveAll(s => s["name"] is "Backlog");
        style = await Ok(owner.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list }));
        Assert.Equal("ToDo", Key(style, "Ready"));
        Assert.Equal("ToDo", S((await Get(owner, "/api/tasks/groups")).GetProperty("groups")[0], "key"));

        // What it won't take.
        list = List(style); list.RemoveAll(s => s["group"] == "InProgress"); await No(HttpStatusCode.BadRequest, owner.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list }));
        list = List(style); list.Add(New("ready", "Waiting")); await No(HttpStatusCode.BadRequest, owner.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list }));
        list = List(style); for (var i = 0; i < 4; i++) list.Add(New($"More {i}", "InReview")); await No(HttpStatusCode.BadRequest, owner.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list }));
        // Waiting isn't needed.
        list = List(style); list.RemoveAll(s => s["group"] == "Waiting"); await Ok(owner.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list }));
        await No(HttpStatusCode.BadRequest, Change(owner, old, new { status = "Waiting" }));
    }

    [Fact]
    public async Task Waiting_is_never_late_and_cancelled_is_not_done()
    {
        var (owner, _) = await SignIn("o@style.test", "Asha Rao", "Style");
        var p = await Project(owner, new { name = "Payments API" });
        var due = Today.AddDays(-3);
        var late = await NewTask(owner, p, "Late", new { dueDate = due }); var held = await NewTask(owner, p, "Held", new { dueDate = due }); var off = await NewTask(owner, p, "Off", new { dueDate = due });
        Assert.Equal(3, (await Get(owner, "/api/tasks/groups")).GetProperty("late").GetInt32());
        Assert.False((await Ok(Change(owner, held, new { status = "Waiting" }))).GetProperty("isLate").GetBoolean());
        await Ok(Change(owner, off, new { status = "Cancelled" }));
        var all = await Get(owner, "/api/tasks/groups?by=due");
        Assert.Equal((1, 2), (all.GetProperty("late").GetInt32(), all.GetProperty("open").GetInt32()));
        Assert.Equal(["late", "waiting", "Done"], all.GetProperty("groups").EnumerateArray().Select(g => S(g, "key")));
        Assert.Equal(1, (await Get(owner, "/api/dashboard")).GetProperty("overdueCount").GetInt32());
        // Half of what counts is done: the cancelled one is out of the sum.
        await Ok(Change(owner, late, new { status = "Done" }));
        var project = (await Get(owner, "/api/projects"))[0];
        Assert.Equal((50, 1, 1), (project.GetProperty("progress").GetInt32(), project.GetProperty("openTasks").GetInt32(), project.GetProperty("doneTasks").GetInt32()));
        // A cancelled task doesn't hold up another.
        var next = await NewTask(owner, p, "Next"); var gone = await NewTask(owner, p, "Gone");
        await Ok(owner.PostAsync($"/api/tasks/{next.GetProperty("id").GetGuid()}/dependencies/{gone.GetProperty("id").GetGuid()}", null));
        await No(HttpStatusCode.Conflict, Change(owner, next, new { status = "InProgress" }));
        await Ok(Change(owner, gone, new { status = "Cancelled" })); await Ok(Change(owner, next, new { status = "InProgress" }));
    }

    [Fact]
    public async Task Urgent_is_told_at_once_and_priorities_have_own_names()
    {
        var (owner, me) = await SignIn("o@style.test", "Asha Rao", "Style");
        await Ok(owner.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "d@style.test" }, role = "Member" }));
        var (dev, dme) = await SignIn("d@style.test", "Bala Iyer");
        var p = await Project(owner, new { name = "Payments API" });
        var t = await NewTask(owner, p, "Pay page", new { assigneeMemberId = dme.GetProperty("memberId").GetGuid() });
        Assert.Equal("Urgent", S(await Ok(Change(owner, t, new { priority = "Urgent" })), "priority"));
        await Ok(Change(owner, t, new { priority = "Urgent" }));
        var bell = await dev.GetStringAsync("/api/notifications");
        Assert.Equal(2, bell.Split("Urgent now: Pay page").Length);
        await No(HttpStatusCode.Forbidden, dev.PutAsJsonAsync("/api/work-style/priorities", new { urgent = "P1" }));
        await No(HttpStatusCode.BadRequest, owner.PutAsJsonAsync("/api/work-style/priorities", new { urgent = "P1", high = "p1", normal = "P3", low = "P4" }));
        await Ok(owner.PutAsJsonAsync("/api/work-style/priorities", new { urgent = "P1", high = "P2", normal = "P3", low = "P4" }));
        Assert.Equal("P1", S((await Get(dev, "/api/me")).GetProperty("work").GetProperty("priorities"), "Urgent"));
        Assert.Contains("\"P1\"", await owner.GetStringAsync("/api/tasks/export.csv"));
        Assert.Equal(1, (await Get(owner, "/api/tasks/groups?priority=Urgent")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Phases_hold_tasks_and_a_template_starts_the_next_project()
    {
        var (owner, me) = await SignIn("o@style.test", "Asha Rao", "Style");
        var start = Today.AddDays(-20);
        var p = await Project(owner, new { name = "Payments API", startDate = start, endDate = Today.AddDays(20) });
        // An imported plan becomes phases.
        var plan = await NewTask(owner, p, "Project stages");
        string D(DateOnly d) => d.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var s in new[] { $"Design ({D(start)} to {D(start.AddDays(4))}), Asha", $"Build ({D(start.AddDays(5))} to {D(Today.AddDays(-2))})" }) await Ok(owner.PostAsJsonAsync($"/api/tasks/{plan.GetProperty("id").GetGuid()}/checklist", new { text = s }));
        Assert.Equal(2, (await Get(owner, $"/api/projects/{p}/phases")).GetProperty("plan").GetProperty("steps").GetInt32());
        var phases = (await Ok(owner.PostAsync($"/api/projects/{p}/phases/from-task/{plan.GetProperty("id").GetGuid()}", null))).GetProperty("phases");
        Assert.Equal(["Design", "Build"], phases.EnumerateArray().Select(x => S(x, "name")));
        await No(HttpStatusCode.Conflict, owner.PostAsync($"/api/projects/{p}/phases/from-task/{plan.GetProperty("id").GetGuid()}", null));
        Guid design = phases[0].GetProperty("id").GetGuid(), build = phases[1].GetProperty("id").GetGuid();
        Assert.Equal(2, phases[1].GetProperty("daysLate").GetInt32());

        var a = await NewTask(owner, p, "Screens", new { phaseId = design, description = "All of them", priority = "Urgent", dueDate = start.AddDays(4), assigneeMemberId = me.GetProperty("memberId").GetGuid() });
        var b = await NewTask(owner, p, "Refund API", new { phaseId = build, estimateHours = 6 });
        var part = await NewTask(owner, p, "Refund in parts", new { parentTaskId = b.GetProperty("id").GetGuid() });
        await Ok(owner.PostAsync($"/api/tasks/{b.GetProperty("id").GetGuid()}/dependencies/{a.GetProperty("id").GetGuid()}", null));
        await Ok(Change(owner, a, new { status = "Done" }));
        var now = (await Get(owner, $"/api/projects/{p}/phases")).GetProperty("phases");
        Assert.True(now[0].GetProperty("finished").GetBoolean()); Assert.Equal((0, 1), (now[1].GetProperty("done").GetInt32(), now[1].GetProperty("total").GetInt32()));
        var board = await Get(owner, $"/api/tasks/groups?board=true&by=phase&projectId={p}");
        Assert.Equal(["Design", "Build", "No phase"], board.GetProperty("groups").EnumerateArray().Select(g => S(g, "name")));

        // Phases stay in their project.
        var other = await Project(owner, new { name = "Other" });
        await No(HttpStatusCode.BadRequest, owner.PostAsJsonAsync("/api/tasks", new { projectId = other, title = "x", phaseId = design }));
        await Ok(owner.PostAsJsonAsync($"/api/tasks/{plan.GetProperty("id").GetGuid()}/move", new { projectId = other }));
        await No(HttpStatusCode.BadRequest, Change(owner, plan, new { phaseId = design }));

        // A template: dates move with the start, people and hours stay behind.
        var made = await Ok(owner.PostAsJsonAsync($"/api/projects/{p}/template", new { name = "API project" }));
        Assert.Equal((2, 3, 40), (made.GetProperty("phases").GetInt32(), made.GetProperty("tasks").GetInt32(), made.GetProperty("days").GetInt32()));
        var next = await Project(owner, new { name = "Refunds API", startDate = Today, templateId = made.GetProperty("id").GetGuid() });
        var fresh = (await Get(owner, $"/api/projects/{next}/phases")).GetProperty("phases");
        Assert.Equal((S(fresh[0], "name"), Today.ToString("yyyy-MM-dd"), false), ("Design", S(fresh[0], "startDate"), fresh[0].GetProperty("finished").GetBoolean()));
        var tasks = (await Get(owner, $"/api/tasks?projectId={next}")).EnumerateArray().ToDictionary(t => S(t, "title"));
        Assert.Equal(3, tasks.Count); Assert.All(tasks.Values, t => { Assert.Equal("ToDo", S(t, "status")); Assert.Equal(JsonValueKind.Null, t.GetProperty("assigneeMemberId").ValueKind); });
        Assert.Equal((Today.AddDays(4).ToString("yyyy-MM-dd"), "Urgent"), (S(tasks["Screens"], "dueDate"), S(tasks["Screens"], "priority")));
        Assert.Equal("Refund API", S(tasks["Refund in parts"], "parentTitle"));
        await No(HttpStatusCode.Conflict, Change(owner, tasks["Refund API"], new { status = "InProgress" })); // still waits for Screens
        await No(HttpStatusCode.BadRequest, owner.PostAsJsonAsync("/api/projects", new { name = "Nope", templateId = Guid.NewGuid() }));

        // A phase that goes leaves its tasks.
        await Ok(owner.PutAsJsonAsync($"/api/projects/{p}/phases", new { phases = new[] { new { id = design, name = "Design" } } }));
        Assert.Equal(JsonValueKind.Null, (await Get(owner, $"/api/tasks/{b.GetProperty("id").GetGuid()}")).GetProperty("task").GetProperty("phaseId").ValueKind);
        var hidden = await Ok(owner.PutAsJsonAsync($"/api/projects/{p}/board-columns", new { hidden = new[] { "InReview", "Done", "nonsense" } }));
        Assert.Equal(["InReview"], hidden.GetProperty("hidden").EnumerateArray().Select(x => x.GetString()));
        await No(HttpStatusCode.NoContent, owner.DeleteAsync($"/api/templates/{made.GetProperty("id").GetGuid()}"));
    }

    [Fact]
    public async Task Another_workspace_sees_and_touches_none_of_it()
    {
        var (a, _) = await SignIn("a@style.test", "Asha Rao", "One"); var (b, _) = await SignIn("b@style.test", "Bala Iyer", "Two");
        var list = List(await Get(a, "/api/work-style")); list.Add(New("Secret stage", "Waiting"));
        var stage = Key(await Ok(a.PutAsJsonAsync("/api/work-style/statuses", new { statuses = list })), "Secret stage");
        var p = await Project(a, new { name = "Hidden" });
        var phase = (await Ok(a.PutAsJsonAsync($"/api/projects/{p}/phases", new { phases = new[] { new { name = "Design" } } }))).GetProperty("phases")[0].GetProperty("id").GetGuid();
        var template = (await Ok(a.PostAsJsonAsync($"/api/projects/{p}/template", new { name = "Ours" }))).GetProperty("id").GetGuid();
        Assert.DoesNotContain("Secret", await b.GetStringAsync("/api/me")); Assert.DoesNotContain("Secret", await b.GetStringAsync("/api/work-style"));
        Assert.Equal("[]", await b.GetStringAsync("/api/templates"));
        var q = await Project(b, new { name = "Mine" }); var t = await NewTask(b, q, "One");
        await No(HttpStatusCode.BadRequest, Change(b, t, new { status = stage })); await No(HttpStatusCode.BadRequest, Change(b, t, new { phaseId = phase }));
        await No(HttpStatusCode.BadRequest, b.PostAsJsonAsync("/api/projects", new { name = "Steal", templateId = template }));
        await No(HttpStatusCode.NotFound, b.DeleteAsync($"/api/templates/{template}")); await No(HttpStatusCode.NotFound, b.GetAsync($"/api/projects/{p}/phases"));
        // Not even past the app: the database refuses.
        using var s = factory.Services.CreateScope(); var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"""update "Tasks" set "StatusId" = {Guid.Parse(stage)} where "Id" = {t.GetProperty("id").GetGuid()}"""));
    }
}
