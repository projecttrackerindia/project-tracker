using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ProjectTracker.Tests;

/// <summary>Long lists: pages, groups with counts, the calendar's days, and that none of them leaks another company's work.</summary>
public sealed class ScaleTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpClient> SignInAsync(string email, string? name = null, string? workspace = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var res = await client.PostAsJsonAsync("/api/auth/verify", new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true });
        res.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<JsonElement> Get(HttpClient c, string path) => await Read(await c.GetAsync("/api" + path));
    private static async Task<JsonElement> Post(HttpClient c, string path, object body) => await Read(await c.PostAsJsonAsync("/api" + path, body));
    private static async Task<JsonElement> Read(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static string[] Titles(JsonElement list) => [.. list.EnumerateArray().Select(t => t.GetProperty("title").GetString()!)];
    private static string Day(int fromNow) => DateTime.UtcNow.AddHours(5.5).Date.AddDays(fromNow).ToString("yyyy-MM-dd");

    /// <summary>A project with 120 dated tasks, one a day from tomorrow on, and one that is late.</summary>
    private static async Task<Guid> SeedAsync(HttpClient c)
    {
        var project = (await Post(c, "/projects", new { name = "Long road" })).GetProperty("id").GetGuid();
        foreach (var part in Enumerable.Range(1, 120).Chunk(50))
            await Post(c, "/tasks/batch", new { projectId = project, tasks = part.Select(i => new { title = $"Step {i:000}", dueDate = Day(i) }) });
        await Post(c, "/tasks", new { projectId = project, title = "Forgotten", dueDate = Day(-3) });
        return project;
    }

    [Fact]
    public async Task Tasks_come_in_pages_in_the_same_order()
    {
        var c = await SignInAsync("owner@acme.in", "Priya", "Acme");
        await SeedAsync(c);
        Assert.Equal(121, (await Get(c, "/tasks")).GetArrayLength()); // as before: everything
        var first = Titles(await Get(c, "/tasks?take=50")); var second = Titles(await Get(c, "/tasks?take=50&skip=50"));
        Assert.Equal(50, first.Length); Assert.Equal("Forgotten", first[0]); Assert.Equal("Step 001", first[1]);
        Assert.Equal("Step 050", second[0]); Assert.Empty(first.Intersect(second));
        Assert.Equal(["Step 007"], Titles(await Get(c, "/tasks?take=50&q=step%20007")));
        Assert.Empty(Titles(await Get(c, "/tasks?take=50&q=%25%25"))); // a percent sign is a percent sign
    }

    [Fact]
    public async Task Groups_count_everything_and_send_the_first_rows()
    {
        var c = await SignInAsync("owner@acme.in", "Priya", "Acme");
        await SeedAsync(c);
        var all = await Get(c, "/tasks/groups?by=status");
        Assert.Equal((121, 121, 1), (all.GetProperty("total").GetInt32(), all.GetProperty("open").GetInt32(), all.GetProperty("late").GetInt32()));
        var todo = all.GetProperty("groups").EnumerateArray().Single();
        Assert.Equal(("ToDo", 121, 50), (todo.GetProperty("key").GetString()!, todo.GetProperty("count").GetInt32(), todo.GetProperty("items").GetArrayLength()));
        var more = await Get(c, "/tasks/groups?by=status&sizes=ToDo:110");
        Assert.Equal(110, more.GetProperty("groups")[0].GetProperty("items").GetArrayLength());

        // Finished work is counted, and sent only when asked for.
        foreach (var t in (await Get(c, "/tasks?take=6")).EnumerateArray()) (await c.PatchAsJsonAsync($"/api/tasks/{t.GetProperty("id")}", new { status = "Done" })).EnsureSuccessStatusCode();
        var done = (await Get(c, "/tasks/groups?by=due")).GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("key").GetString() == "Done");
        Assert.Equal((6, 0), (done.GetProperty("count").GetInt32(), done.GetProperty("items").GetArrayLength()));
        done = (await Get(c, "/tasks/groups?by=due&sizes=Done:50")).GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("key").GetString() == "Done");
        Assert.Equal(6, done.GetProperty("items").GetArrayLength());

        var board = (await Get(c, "/tasks/groups?board=true&each=30")).GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("key").GetString()!, g => g.GetProperty("items").GetArrayLength());
        Assert.Equal((30, 6), (board["ToDo"], board["Done"]));
        var people = (await Get(c, "/tasks/groups?by=person")).GetProperty("groups").EnumerateArray().Single();
        Assert.Equal(("none", "No one yet"), (people.GetProperty("key").GetString()!, people.GetProperty("name").GetString()!));
        Assert.Equal("Long road", (await Get(c, "/tasks/groups?by=project")).GetProperty("groups")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Calendar_sends_only_the_days_asked_and_counts_the_rest_of_a_full_day()
    {
        var c = await SignInAsync("owner@acme.in", "Priya", "Acme");
        var project = await SeedAsync(c);
        var week = await Get(c, $"/tasks/calendar?from={Day(1)}&to={Day(7)}&withLate=true");
        Assert.Equal(8, week.GetProperty("items").GetArrayLength()); // seven days and the late one
        Assert.Equal(1, week.GetProperty("late").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/tasks/calendar")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"/api/tasks/calendar?from={Day(0)}&to={Day(300)}")).StatusCode);

        foreach (var part in Enumerable.Range(1, 320).Chunk(50)) await Post(c, "/tasks/batch", new { projectId = project, tasks = part.Select(i => new { title = $"Same day {i}", dueDate = Day(2) }) });
        var full = await Get(c, $"/tasks/calendar?from={Day(0)}&to={Day(30)}");
        var hidden = full.GetProperty("hidden").GetProperty(Day(2)).GetInt32();
        Assert.Equal(321, hidden + full.GetProperty("items").EnumerateArray().Count(t => t.GetProperty("dueDate").GetString() == Day(2)));
        Assert.True(full.GetProperty("items").GetArrayLength() < 60);
    }

    [Fact]
    public async Task Search_ranks_and_counts_and_long_lists_stay_inside_the_company()
    {
        var acme = await SignInAsync("owner@acme.in", "Priya", "Acme"); var other = await SignInAsync("owner@globex.in", "Rahul", "Globex");
        var project = await SeedAsync(acme);
        await Post(acme, "/tasks", new { projectId = project, title = "The last step 001" });
        var found = await Get(acme, "/search?q=step%20001");
        Assert.Equal(["Step 001", "The last step 001"], Titles(found.GetProperty("tasks")));
        found = await Get(acme, "/search?q=step");
        Assert.Equal((8, 121), (found.GetProperty("tasks").GetArrayLength(), found.GetProperty("totals").GetProperty("tasks").GetInt32()));

        Assert.Equal(0, (await Get(other, "/tasks?take=50")).GetArrayLength());
        Assert.Equal(0, (await Get(other, $"/tasks/groups?by=project&projectId={project}&sizes={project}:50")).GetProperty("total").GetInt32());
        Assert.Equal(0, (await Get(other, $"/tasks/calendar?from={Day(0)}&to={Day(30)}&projectId={project}")).GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await Get(other, "/search?q=step")).GetProperty("totals").GetProperty("tasks").GetInt32());
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/tasks/groups")).StatusCode);
    }

    [Fact]
    public async Task Members_see_every_task_but_only_their_own_hours_and_chats()
    {
        var owner = await SignInAsync("owner@acme.in", "Priya", "Acme");
        await SeedAsync(owner);
        await Post(owner, "/members/invite", new { emails = new[] { "dev@acme.in", "qa@acme.in" }, role = "Member" });
        var dev = await SignInAsync("dev@acme.in", "Arjun"); var qa = await SignInAsync("qa@acme.in", "Meera");
        Assert.Equal(121, (await Get(dev, "/tasks/groups?by=status")).GetProperty("total").GetInt32());
        Assert.False((await Get(dev, "/tasks/groups?by=status")).GetProperty("groups")[0].GetProperty("items")[0].GetProperty("canEdit").GetBoolean());
        Assert.Equal(1, (await Get(dev, "/time/team")).GetProperty("rows").GetArrayLength());
        Assert.Equal(3, (await Get(owner, "/time/team")).GetProperty("rows").GetArrayLength());

        var ownerId = (await Get(owner, "/me")).GetProperty("memberId").GetGuid();
        var chat = (await Post(dev, "/conversations/direct", new { memberId = ownerId })).GetProperty("id").GetGuid();
        foreach (var text in new[] { "Morning", "The build is out" }) await Post(dev, $"/conversations/{chat}/messages", new { body = text });
        var row = (await Get(owner, "/conversations")).EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == chat);
        Assert.Equal((2, "Arjun: The build is out"), (row.GetProperty("unread").GetInt32(), row.GetProperty("preview").GetString()!));
        Assert.Equal(2, (await Get(owner, "/conversations/unread")).GetProperty("unread").GetInt32());
        Assert.Equal(0, (await Get(qa, "/conversations/unread")).GetProperty("unread").GetInt32());
        Assert.DoesNotContain((await Get(qa, "/conversations")).EnumerateArray(), x => x.GetProperty("id").GetGuid() == chat);

        var alerts = await Get(owner, "/notifications?group=messages&take=1");
        Assert.Equal((1, true), (alerts.GetProperty("items").GetArrayLength(), alerts.GetProperty("more").GetBoolean()));
        Assert.Equal(0, (await Get(owner, "/notifications?group=leave")).GetProperty("items").GetArrayLength());
    }
}
