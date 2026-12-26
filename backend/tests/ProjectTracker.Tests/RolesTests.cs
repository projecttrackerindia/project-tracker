using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Tests;

/// <summary>
/// Who may do what: every route of the API, called as every kind of person. A new route fails the first test until it has a row here.
/// O owner, A admin, L lead (by role), J member who leads both projects, B boss of M, M manager of D, D works on both projects,
/// P colleague outside that line, G guest on the open project.
/// </summary>
public sealed class RolesTests(ApiFactory baseFactory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string Everyone = "OALJBMDPG", Staff = "OALJBMDP", Admins = "OA";
    private const string Secret = "ZEBRASECRET";
    private static readonly DateOnly Today = WorkCalendar.Today(new Workspace { Name = "" }, TimeProvider.System);
    private static readonly DateOnly Week = WorkCalendar.WeekStart(Today);

    private WebApplicationFactory<Program> factory = null!;
    private readonly Dictionary<char, HttpClient> http = [];
    private readonly Dictionary<char, Guid> id = [];
    private Guid ws, open, closed, openChat, closedChat;
    private int n;

    public async Task InitializeAsync()
    {
        await baseFactory.ResetDatabaseAsync();
        factory = baseFactory.WithWebHostBuilder(b => { foreach (var k in new[] { "Heavy", "Ai", "Chat", "Files", "Requests", "Search" }) b.UseSetting($"RateLimits:{k}PerMinute", "100000"); });
        var first = factory.CreateClient();
        await first.PostAsJsonAsync("/api/auth/start", new { email = "o@roles.test" });
        var s = await Json(await first.VerifyAsync(new { email = "o@roles.test", code = await baseFactory.LatestCodeAsync("o@roles.test"), name = "Omar Owner", workspaceName = "Roles", acceptTerms = true }));
        ws = s.GetProperty("me").GetProperty("workspaceId").GetGuid(); id['O'] = s.GetProperty("me").GetProperty("memberId").GetGuid();
        await Db(async db =>
        {
            void Add(char c, string name, MemberRole role, char? boss)
            {
                var u = new User { Email = $"{char.ToLower(c)}@roles.test", Name = name };
                var m = new Member { UserId = u.Id, Role = role, Status = MemberStatus.Active, ReportsToMemberId = boss is { } b ? id[b] : null };
                db.Users.Add(u); db.Members.Add(m); id[c] = m.Id;
            }
            Add('A', "Anu Admin", MemberRole.Admin, 'O'); Add('L', "Lata Lead", MemberRole.Lead, 'O'); Add('J', "Jai Projectlead", MemberRole.Member, 'O');
            Add('B', "Bose Boss", MemberRole.Member, 'O'); Add('M', "Mira Manager", MemberRole.Member, 'B'); Add('D', "Dev Worker", MemberRole.Member, 'M');
            Add('P', "Pia Peer", MemberRole.Member, 'O'); Add('G', "Gita Guest", MemberRole.Guest, null);
            Guid Make(string name, string key, ProjectVisibility v, string team, string chat, out Guid chatId)
            {
                var p = new Project { Name = name, Key = key, Visibility = v, LeadMemberId = id['J'], Members = [.. team.Select(c => new ProjectMember { MemberId = id[c] })] };
                var conv = new Conversation { Kind = ConversationKind.Project, ProjectId = p.Id, Title = name, Members = [.. chat.Select(c => new ConversationMember { MemberId = id[c] })] };
                db.Projects.Add(p); db.Conversations.Add(conv); chatId = conv.Id; return p.Id;
            }
            open = Make("Website", "OPN", ProjectVisibility.Everyone, "JDG", "OJDGP", out openChat);
            closed = Make(Secret + " merger", "ZEB", ProjectVisibility.Team, "JD", "OJDLPG", out closedChat); // L, P and G once were in its chat
            await db.SaveChangesAsync();
            foreach (var m in await db.Members.Include(m => m.User).ToListAsync())
            {
                var c = factory.CreateClient();
                c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TestAuth.TokenAsync(factory.Services, m));
                http[id.First(x => x.Value == m.Id).Key] = c;
            }
        });
    }
    public async Task DisposeAsync() => await factory.DisposeAsync();

    private async Task Db(Func<AppDbContext, Task> work)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(ws);
        await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
    private async Task<Guid> Add<T>(T row, Func<T, Guid> key) where T : class { await Db(async db => { db.Add(row); await db.SaveChangesAsync(); }); return key(row); }
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var t = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{r.RequestMessage?.Method} {r.RequestMessage?.RequestUri}: {(int)r.StatusCode} {t}");
        return t.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(t);
    }

    // ---------- Fresh things to act on, so one call never spoils the next ----------
    private Task<Guid> NewTask(Guid project, char creator = 'O', char? to = 'D', string title = "Paint the door") =>
        Add(new TaskItem { ProjectId = project, Number = 1000 + ++n, Title = title, CreatedByMemberId = id[creator], AssigneeMemberId = to is { } t ? id[t] : null, DueDate = Today }, t => t.Id);
    private async Task<Guid> Binned(Guid project) { var t = await NewTask(project); await Db(db => db.Tasks.Where(x => x.Id == t).ExecuteUpdateAsync(s => s.SetProperty(x => x.DeletedAt, DateTimeOffset.UtcNow))); return t; }
    private async Task<Guid> NewComment(Guid project, char by) => await Add(new Comment { TaskId = await NewTask(project), AuthorMemberId = id[by], BodyCipher = await factory.Services.GetRequiredService<IFieldCipher>().EncryptAsync(ws, "Good", default) }, c => c.Id);
    private Task<Guid> NewSheet() => Add(new Timesheet { MemberId = id['D'], WeekStart = Week.AddDays(-700 - 7 * ++n), Status = TimesheetStatus.Submitted }, t => t.Id);
    private Task<Guid> NewLeave() { var d = Today.AddDays(-2000 - ++n); return Add(new LeaveRequest { MemberId = id['D'], StartDate = d, EndDate = d, Type = LeaveType.Leave }, l => l.Id); }
    private async Task<Guid> NewMessage(Guid chat, char by, string text = "Hello") => await Add(new Message { ConversationId = chat, AuthorMemberId = id[by], BodyCipher = await factory.Services.GetRequiredService<IFieldCipher>().EncryptAsync(ws, text, default) }, m => m.Id);
    private async Task<Guid> Unpinned(Guid chat) { await Db(db => db.Messages.Where(m => m.ConversationId == chat).ExecuteUpdateAsync(s => s.SetProperty(m => m.PinnedAt, (DateTimeOffset?)null))); return await NewMessage(chat, 'D'); }
    private async Task<Guid> NewFile(bool sent)
    {
        var a = (await Json(await http['D'].PostAsync($"/api/conversations/{openChat}/attachments?name=a.txt&type=text/plain", new ByteArrayContent("hi"u8.ToArray())))).GetProperty("id").GetGuid();
        if (sent) await Json(await http['D'].PostAsJsonAsync($"/api/conversations/{openChat}/messages", new { body = "file", attachmentIds = new[] { a } }));
        return a;
    }
    /// <summary>D's own group with P, G and O. O runs the workspace, so O may also take people out.</summary>
    private Task<Guid> NewGroup() => Add(new Conversation { Kind = ConversationKind.Project, Title = "Lunch", CreatedByMemberId = id['D'],
        Members = [.. "DPGO".Select(c => new ConversationMember { MemberId = id[c], IsAdmin = c == 'D' })] }, c => c.Id);
    private Task<Guid> NewErasure() => Add(new ErasureRequest { MemberId = Guid.NewGuid(), UserId = Guid.NewGuid() }, r => r.Id);
    private async Task<Guid> NewPerson(MemberStatus status = MemberStatus.Active) { var u = new User { Email = $"x{++n}@roles.test", Name = $"Extra {n}" }; await Add(u, x => x.Id); return await Add(new Member { UserId = u.Id, Status = status }, m => m.Id); }
    /// <summary>An upload D has started and not finished.</summary>
    private async Task<Guid> NewUpload()
    {
        using (var scope = factory.Services.CreateScope()) // at most 20 unfinished each, so the earlier ones go
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Attachments.IgnoreQueryFilters().Where(x => x.State == FileState.Uploading).ExecuteDeleteAsync();
        return (await Json(await http['D'].PostAsJsonAsync("/api/uploads", new { name = "a.txt", size = 2, conversationId = openChat }))).GetProperty("id").GetGuid();
    }
    private async Task<Guid> NewPicture()
    {
        var a = await NewFile(true);
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Attachments.IgnoreQueryFilters().FirstAsync(x => x.Id == a);
        await scope.ServiceProvider.GetRequiredService<ProjectTracker.Api.Services.Files.FileVault>().PutThumbAsync(row, [0xFF, 0xD8, 0xFF], default);
        await db.Attachments.IgnoreQueryFilters().Where(x => x.Id == a).ExecuteUpdateAsync(s => s.SetProperty(x => x.HasThumb, true));
        return a;
    }
    private Task<Guid> NewStep(Guid task) => Add(new ChecklistItem { TaskId = task, Text = "Step" }, c => c.Id);

    /// <summary>Route: as registered, plus an optional note after #. Who: everyone who may. Call: address and body for one try by that person.</summary>
    private sealed record Row(string Route, string Who, Func<char, Task<(string Url, object? Body)>> Call);
    private static Row R(string route, string who, Func<char, Task<(string, object?)>> call) => new(route, who, call);
    private static Row R(string route, string who, string? url = null, object? body = null) => new(route, who, _ => Task.FromResult((url ?? route.Split(' ')[1], body)));

    private List<Row> Table()
    {
        const string task = "/api/tasks/{id:guid}", edits = "OALJD", inChat = "OJDPG", line = "OABMD", approves = "OABM", sees = "OAJBMD";
        async Task<(string, object?)> T(Guid project, string tail, object? body = null) => ($"/api/tasks/{await NewTask(project)}{tail}", body);
        var note = new { note = "Please fix Tuesday" };
        return
        [
            // Projects
            R("GET /api/projects", Everyone),
            R("POST /api/projects", "OAL", _ => Task.FromResult<(string, object?)>(("/api/projects", new { name = $"New {++n}" }))),
            R("PUT /api/projects/{id:guid}", "OAJ", $"/api/projects/{open}", new { name = "Website", leadMemberId = id['J'], visibility = "Everyone" }),
            R("PUT /api/projects/{id:guid} #team-only", "OAJ", $"/api/projects/{closed}", new { name = Secret + " merger", leadMemberId = id['J'] }),
            R("POST /api/projects/{id:guid}/archive", "OAJ", $"/api/projects/{open}/archive?restore=true"),
            R("POST /api/projects/{id:guid}/archive #team-only", "OAJ", $"/api/projects/{closed}/archive?restore=true"),
            R("POST /api/projects/{id:guid}/import", "OALJ", $"/api/projects/{open}/import", new { csv = "Title\nOne,d@roles.test\n" }),
            R("POST /api/projects/{id:guid}/import #team-only", "OAJ", $"/api/projects/{closed}/import", new { csv = "Title\nOne\n" }),
            R("POST /api/sample-project", "OAL"),
            // Own statuses, phases and templates
            R("GET /api/work-style", Admins), R("PUT /api/work-style/priorities", Admins, body: new { urgent = "Urgent" }), R("PUT /api/work-style/statuses", Admins, _ => Task.FromResult<(string, object?)>(("/api/work-style/statuses", new { statuses = WorkStyle.BuiltIn().Select(s => new { key = s.Key, name = s.Name, color = s.Color }) }))),
            R("GET /api/projects/{id:guid}/phases", Everyone, $"/api/projects/{open}/phases"), R("GET /api/projects/{id:guid}/phases #team-only", sees, $"/api/projects/{closed}/phases"),
            R("PUT /api/projects/{id:guid}/phases", "OAJ", $"/api/projects/{open}/phases", new { phases = Array.Empty<object>() }), R("PUT /api/projects/{id:guid}/phases #team-only", "OAJ", $"/api/projects/{closed}/phases", new { phases = Array.Empty<object>() }),
            R("POST /api/projects/{id:guid}/phases/from-task/{taskId:guid}", "OAJ", async _ => ($"/api/projects/{open}/phases/from-task/{await NewTask(open)}", null)),
            R("PUT /api/projects/{id:guid}/board-columns", "OAJ", $"/api/projects/{open}/board-columns", new { hidden = Array.Empty<string>() }),
            R("GET /api/templates", "OAL"), R("POST /api/projects/{id:guid}/template", "OAJ", $"/api/projects/{open}/template", new { name = "Kept" }), R("POST /api/projects/{id:guid}/template #team-only", "OAJ", $"/api/projects/{closed}/template", new { name = "Kept" }),
            R("DELETE /api/templates/{id:guid}", Admins, async _ => ($"/api/templates/{await Add(new ProjectTemplate { Name = "Gone", Body = "{}" }, t => t.Id)}", null)),
            // Tasks
            R("GET /api/tasks", Everyone), R("GET /api/tasks/groups", Everyone), R("GET /api/tasks/calendar", Everyone, $"/api/tasks/calendar?from={Week:yyyy-MM-dd}&to={Week.AddDays(6):yyyy-MM-dd}"),
            R("POST /api/tasks", Everyone, body: new { projectId = open, title = "Mine" }),
            R("POST /api/tasks #for someone else", Staff, body: new { projectId = open, title = "Yours", assigneeMemberId = id['D'] }),
            R("POST /api/tasks #team-only", sees, body: new { projectId = closed, title = "Mine" }),
            R("POST /api/tasks/batch", Everyone, body: new { projectId = open, tasks = new[] { new { title = "One" } } }),
            R("POST /api/tasks/batch #team-only", sees, body: new { projectId = closed, tasks = new[] { new { title = "One" } } }),
            R("GET " + task, Everyone, _ => T(open, "")),
            R("GET " + task + " #team-only", sees, _ => T(closed, "")),
            R("PATCH " + task, edits, _ => T(open, "", new { title = "Better" })),
            R("PATCH " + task + " #give to someone else", edits, _ => T(open, "", new { assigneeMemberId = id['P'] })),
            R("PATCH " + task + " #team-only", "OAJD", _ => T(closed, "", new { title = "Better" })),
            R("DELETE " + task, "OALJ", _ => T(open, "")),
            R("DELETE " + task + " #team-only", "OAJ", _ => T(closed, "")),
            R("POST " + task + "/checklist", edits, _ => T(open, "/checklist", new { text = "Step" })),
            R("PATCH /api/checklist/{id:guid}", edits, async _ => ($"/api/checklist/{await NewStep(await NewTask(open))}", new { done = true })),
            R("PATCH /api/checklist/{id:guid} #team-only", "OAJD", async _ => ($"/api/checklist/{await NewStep(await NewTask(closed))}", new { done = true })),
            R("DELETE /api/checklist/{id:guid}", edits, async _ => ($"/api/checklist/{await NewStep(await NewTask(open))}", null)),
            R("POST " + task + "/comments", Everyone, _ => T(open, "/comments", new { body = "Good" })),
            R("POST " + task + "/comments #team-only", sees, _ => T(closed, "/comments", new { body = "Good" })),
            R("POST " + task + "/dependencies/{dependsOn:guid}", edits, async _ => ($"/api/tasks/{await NewTask(open)}/dependencies/{await NewTask(open)}", null)),
            R("POST " + task + "/dependencies/{dependsOn:guid} #on a team-only task", "OAJD", async _ => ($"/api/tasks/{await NewTask(open)}/dependencies/{await NewTask(closed)}", null)),
            R("DELETE " + task + "/dependencies/{dependsOn:guid}", edits, async _ => ($"/api/tasks/{await NewTask(open)}/dependencies/{Guid.NewGuid()}", null)),
            // History, deleted tasks, comments, many at once, copies, moves, repeats, labels, spreadsheets
            R("GET " + task + "/history", Everyone, _ => T(open, "/history")), R("GET " + task + "/history #team-only", sees, _ => T(closed, "/history")),
            R("GET /api/projects/{id:guid}/deleted-tasks", Everyone, $"/api/projects/{open}/deleted-tasks"), R("GET /api/projects/{id:guid}/deleted-tasks #team-only", sees, $"/api/projects/{closed}/deleted-tasks"),
            R("POST " + task + "/restore", "OALJ", async _ => ($"/api/tasks/{await Binned(open)}/restore", null)), R("POST " + task + "/restore #team-only", "OAJ", async _ => ($"/api/tasks/{await Binned(closed)}/restore", null)),
            R("PATCH /api/comments/{id:guid}", "D", async _ => ($"/api/comments/{await NewComment(open, 'D')}", new { body = "Better" })), R("PATCH /api/comments/{id:guid} #own, in a project since closed to them", "OAJBMD", async c => ($"/api/comments/{await NewComment(closed, c)}", new { body = "Better" })),
            R("DELETE /api/comments/{id:guid}", "OAJD", async _ => ($"/api/comments/{await NewComment(open, 'D')}", null)), R("DELETE /api/comments/{id:guid} #team-only", "OAJD", async _ => ($"/api/comments/{await NewComment(closed, 'D')}", null)),
            R("POST /api/tasks/bulk", Everyone, async _ => ("/api/tasks/bulk", new { ids = new[] { await NewTask(open) }, priority = "High" })), // each task has its own answer: see TaskTests
            R("POST /api/tasks/bulk #into a team-only project", sees, async _ => ("/api/tasks/bulk", new { ids = new[] { await NewTask(open) }, projectId = closed })),
            R("POST " + task + "/duplicate", Everyone, _ => T(open, "/duplicate")), R("POST " + task + "/duplicate #team-only", sees, _ => T(closed, "/duplicate")),
            R("POST " + task + "/move", "OAJD", _ => T(open, "/move", new { projectId = closed })), R("POST " + task + "/move #out of a team-only project", "OAJ", _ => T(closed, "/move", new { projectId = open })),
            R("PUT " + task + "/repeat", edits, _ => T(open, "/repeat", new { every = "Week", days = 1 })), R("PUT " + task + "/repeat #team-only", "OAJD", _ => T(closed, "/repeat", new { every = "Week", days = 1 })),
            R("DELETE " + task + "/repeat", edits, _ => T(open, "/repeat")), R("DELETE " + task + "/repeat #team-only", "OAJD", _ => T(closed, "/repeat")),
            R("GET /api/labels", Everyone), R("POST /api/labels", Staff, body: new { name = "Bug" }),
            R("PUT /api/labels/{id:guid}", "OAL", async _ => ($"/api/labels/{await Add(new Label { Name = $"L{++n}" }, l => l.Id)}", new { color = "#FFD54A" })), R("DELETE /api/labels/{id:guid}", "OAL", $"/api/labels/{Guid.NewGuid()}"),
            R("PUT " + task + "/labels", edits, _ => T(open, "/labels", new { ids = Array.Empty<Guid>() })), R("PUT " + task + "/labels #team-only", "OAJD", _ => T(closed, "/labels", new { ids = Array.Empty<Guid>() })),
            R("GET /api/tasks/export.csv", Everyone), R("GET /api/tasks/export.xlsx", Everyone),
            // Time
            R("GET /api/timer", Everyone),
            R("POST /api/timer/start", Everyone, async _ => ("/api/timer/start", new { taskId = await NewTask(open) })),
            R("POST /api/timer/start #team-only", sees, async _ => ("/api/timer/start", new { taskId = await NewTask(closed) })),
            R("POST /api/timer/stop", Everyone),
            R("POST /api/time", Everyone, body: new { projectId = open, date = Week.AddDays(-7), hours = 1 }),
            R("POST /api/time #team-only", sees, body: new { projectId = closed, date = Week.AddDays(-7), hours = 1 }),
            R("DELETE /api/time/{id:guid}", "D", async _ => ($"/api/time/{await Add(new TimeEntry { MemberId = id['D'], Date = Week.AddDays(-7), Minutes = 5 }, e => e.Id)}", null)),
            R("GET /api/time/week-check", Everyone), R("POST /api/time/week-send", Staff, body: new { weekStart = Week.AddDays(-70), logged = 0, days = Array.Empty<object>() }),
            R("GET /api/time/today", Everyone), R("POST /api/time/today", Everyone, body: new { date = Today, items = Array.Empty<object>() }),
            R("GET /api/time/week", line, $"/api/time/week?memberId={id['D']}"),
            R("GET /api/time/team", Everyone),
            R("GET /api/time/history/{memberId:guid}", line, $"/api/time/history/{id['D']}"),
            R("GET /api/time/export.csv", Staff, $"/api/time/export.csv?from={Week:yyyy-MM-dd}&to={Today:yyyy-MM-dd}"),
            R("POST /api/timesheets/submit", Everyone, body: new { weekStart = Week.AddDays(-70) }),
            R("POST /api/timesheets/remind", approves, body: new { weekStart = Week, memberIds = Array.Empty<Guid>() }),
            R("GET /api/timesheets/review", Everyone),
            R("GET /api/timesheets/{id:guid}", line, async _ => ($"/api/timesheets/{await NewSheet()}", null)),
            R("POST /api/timesheets/{id:guid}/approve", approves, async _ => ($"/api/timesheets/{await NewSheet()}/approve", note)),
            R("POST /api/timesheets/{id:guid}/return", approves, async _ => ($"/api/timesheets/{await NewSheet()}/return", note)),
            // Time off
            R("GET /api/leave", Everyone, $"/api/leave?year={Today.Year}&month={Today.Month}"),
            R("POST /api/leave", Everyone, body: new { type = "Leave", startDate = Today.AddDays(300), endDate = Today.AddDays(300) }),
            R("POST /api/leave/{id:guid}/approve", approves, async _ => ($"/api/leave/{await NewLeave()}/approve", note)),
            R("POST /api/leave/{id:guid}/decline", approves, async _ => ($"/api/leave/{await NewLeave()}/decline", note)),
            R("POST /api/leave/{id:guid}/cancel", "D", async _ => ($"/api/leave/{await NewLeave()}/cancel", null)),
            R("GET /api/leave/rules", Staff), R("PUT /api/leave/rules", Admins, body: new { on = false, yearStartMonth = 1 }), R("POST /api/leave/adjust", Admins, body: new { memberId = id['D'], kind = "Paid", days = 1, note = "x" }),
            R("GET /api/leave/balances", Everyone), R("GET /api/leave/balances #of someone", line, $"/api/leave/balances?memberId={id['D']}"), R("GET /api/leave/team", Everyone),
            R("GET /api/leave/export.csv", Admins, $"/api/leave/export.csv?from={Week:yyyy-MM-dd}&to={Today:yyyy-MM-dd}"),
            R("POST /api/leave #for someone else", Admins, async _ => ("/api/leave", new { type = "Leave", startDate = Today.AddDays(400), endDate = Today.AddDays(400), onBehalfOf = await NewPerson() })),
            // Chats, files, calls
            R("GET /api/conversations", Everyone),
            R("POST /api/conversations/direct", Everyone, body: new { memberId = id['D'] }),
            R("POST /api/conversations/direct #someone a guest doesn't work with", Staff, async _ => ("/api/conversations/direct", new { memberId = await NewPerson() })),
            R("GET /api/conversations/{id:guid}/messages", inChat, $"/api/conversations/{openChat}/messages"),
            R("GET /api/conversations/{id:guid}/messages #team-only", "OJD", $"/api/conversations/{closedChat}/messages"),
            R("POST /api/conversations/{id:guid}/messages", inChat, $"/api/conversations/{openChat}/messages", new { body = "Hi" }),
            R("POST /api/conversations/{id:guid}/messages #team-only", "OJD", $"/api/conversations/{closedChat}/messages", new { body = "Hi" }),
            R("GET /api/messages/{id:guid}/thread", inChat, async _ => ($"/api/messages/{await NewMessage(openChat, 'D')}/thread", null)),
            R("GET /api/messages/{id:guid}/thread #team-only", "OJD", async _ => ($"/api/messages/{await NewMessage(closedChat, 'D')}/thread", null)),
            R("PATCH /api/messages/{id:guid}", "D", async _ => ($"/api/messages/{await NewMessage(openChat, 'D')}", new { body = "Hey" })),
            R("PATCH /api/messages/{id:guid} #own, in a chat since closed to them", "JD", async c => ($"/api/messages/{await NewMessage(closedChat, c == 'J' ? 'J' : c == 'P' ? 'P' : 'D')}", new { body = "Hey" })),
            R("DELETE /api/messages/{id:guid}", "D", async _ => ($"/api/messages/{await NewMessage(openChat, 'D')}", null)),
            R("POST /api/messages/{id:guid}/reactions", inChat, async _ => ($"/api/messages/{await NewMessage(openChat, 'D')}/reactions", new { emoji = "👍" })),
            R("POST /api/messages/{id:guid}/reactions #team-only", "OJD", async _ => ($"/api/messages/{await NewMessage(closedChat, 'D')}/reactions", new { emoji = "👍" })),
            R("POST /api/conversations/{id:guid}/attachments", inChat, $"/api/conversations/{openChat}/attachments?name=a.txt", "file"),
            R("POST /api/conversations/{id:guid}/attachments #team-only", "OJD", $"/api/conversations/{closedChat}/attachments?name=a.txt", "file"),
            // An upload belongs to whoever started it, and to nobody else until it is sent
            R("POST /api/uploads", inChat, "/api/uploads", new { name = "a.txt", size = 2, conversationId = openChat }), R("POST /api/uploads #team-only", "OJD", "/api/uploads", new { name = "a.txt", size = 2, conversationId = closedChat }),
            R("GET /api/uploads/{id:guid}", "D", async _ => ($"/api/uploads/{await NewUpload()}", null)), R("PUT /api/uploads/{id:guid}/parts/{n:int}", "D", async _ => ($"/api/uploads/{await NewUpload()}/parts/0", "file")),
            R("PUT /api/uploads/{id:guid}/thumb", "D", async _ => ($"/api/uploads/{await NewUpload()}/thumb", "file")), R("POST /api/uploads/{id:guid}/finish", "D", async _ => ($"/api/uploads/{await NewUpload()}/finish", new { sha256 = "" })),
            R("DELETE /api/uploads/{id:guid}", "D", async _ => ($"/api/uploads/{await NewUpload()}", null)),
            R("GET /api/attachments/{id:guid}/thumb", inChat, async _ => ($"/api/attachments/{await NewPicture()}/thumb", null)), R("GET /api/files", Everyone), R("GET /api/files/space", Everyone),
            R("GET /api/attachments/{id:guid}", inChat, async _ => ($"/api/attachments/{await NewFile(true)}", null)),
            R("DELETE /api/attachments/{id:guid}", "D", async _ => ($"/api/attachments/{await NewFile(false)}", null)),
            R("POST /api/conversations/{id:guid}/call", "OJDP", $"/api/conversations/{openChat}/call", new { url = "https://meet.google.com/abc-defg-hij" }),
            R("POST /api/conversations/{id:guid}/call #team-only", "OJD", $"/api/conversations/{closedChat}/call", new { url = "https://meet.google.com/abc-defg-hij" }),
            R("GET /api/meet", Everyone), R("POST /api/meet/start", Everyone), R("DELETE /api/meet", Everyone),
            R("POST /api/meet/connect", Everyone, body: new { code = "x", state = "y" }),
            // Read, delivered and seen: yours in chats you are in, and who has seen a message only for whoever wrote it
            R("GET /api/conversations/unread", Everyone), R("GET /api/me/receipts", Everyone), R("PUT /api/me/receipts", Everyone, body: new { on = true }),
            R("GET /api/conversations/{id:guid}/receipts", inChat, $"/api/conversations/{openChat}/receipts"), R("GET /api/conversations/{id:guid}/receipts #team-only", "OJD", $"/api/conversations/{closedChat}/receipts"),
            R("POST /api/conversations/{id:guid}/read", inChat, $"/api/conversations/{openChat}/read"), R("POST /api/conversations/{id:guid}/read #team-only", "OJD", $"/api/conversations/{closedChat}/read"),
            R("POST /api/conversations/{id:guid}/unread", inChat, $"/api/conversations/{openChat}/unread"), R("POST /api/conversations/{id:guid}/unread #team-only", "OJD", $"/api/conversations/{closedChat}/unread"),
            R("GET /api/messages/{id:guid}/receipts", "D", async _ => ($"/api/messages/{await NewMessage(openChat, 'D')}/receipts", null)),
            R("GET /api/messages/{id:guid}/receipts #own", inChat, async c => ($"/api/messages/{await NewMessage(openChat, inChat.Contains(c) ? c : 'D')}/receipts", null)),
            R("GET /api/messages/{id:guid}/receipts #own, in a chat since closed to them", "OJD", async c => ($"/api/messages/{await NewMessage(closedChat, "OJLPG".Contains(c) ? c : 'D')}/receipts", null)),
            R("POST /api/messages/{id:guid}/thread/seen", inChat, async _ => ($"/api/messages/{await NewMessage(openChat, 'D')}/thread/seen", new { })), R("POST /api/messages/{id:guid}/thread/seen #team-only", "OJD", async _ => ($"/api/messages/{await NewMessage(closedChat, 'D')}/thread/seen", new { })),
            // Groups: made by whoever may start calls, changed by staff in them, people taken out by the group's admins and workspace admins in it
            R("POST /api/conversations/group", Staff, body: new { title = "Lunch", memberIds = new[] { id['D'], id['P'] } }),
            R("PATCH /api/conversations/{id:guid}", "DPO", async _ => ($"/api/conversations/{await NewGroup()}", new { title = "Tea" })),
            R("POST /api/conversations/{id:guid}/members", "DPO", async _ => ($"/api/conversations/{await NewGroup()}/members", new { memberIds = Array.Empty<Guid>() })),
            R("DELETE /api/conversations/{id:guid}/members/{memberId:guid}", "DPO", async _ => ($"/api/conversations/{await NewGroup()}/members/{id['P']}", null)), // P leaves
            R("DELETE /api/conversations/{id:guid}/members/{memberId:guid} #someone else", "DO", async c => ($"/api/conversations/{await NewGroup()}/members/{(c is 'O' ? id['D'] : id['O'])}", null)),
            R("PUT /api/conversations/{id:guid}/members/{memberId:guid}/admin", "DO", async _ => ($"/api/conversations/{await NewGroup()}/members/{id['P']}/admin", new { on = true })),
            R("PUT /api/conversations/{id:guid}/alerts", inChat, $"/api/conversations/{openChat}/alerts", new { alerts = "Mentions" }), R("PUT /api/conversations/{id:guid}/alerts #team-only", "OJD", $"/api/conversations/{closedChat}/alerts", new { alerts = "Mentions" }),
            R("GET /api/conversations/{id:guid}/pins", inChat, $"/api/conversations/{openChat}/pins"), R("GET /api/conversations/{id:guid}/pins #team-only", "OJD", $"/api/conversations/{closedChat}/pins"),
            R("PUT /api/messages/{id:guid}/pin", inChat, async _ => ($"/api/messages/{await Unpinned(openChat)}/pin", null)), R("PUT /api/messages/{id:guid}/pin #team-only", "OJD", async _ => ($"/api/messages/{await Unpinned(closedChat)}/pin", null)),
            R("DELETE /api/messages/{id:guid}/pin", inChat, async _ => ($"/api/messages/{await NewMessage(openChat, 'D')}/pin", null)), R("DELETE /api/messages/{id:guid}/pin #team-only", "OJD", async _ => ($"/api/messages/{await NewMessage(closedChat, 'D')}/pin", null)),
            R("PUT /api/messages/{id:guid}/task", inChat, async c => ($"/api/messages/{await NewMessage(openChat, 'D')}/task", new { taskId = await NewTask(open, c) })),
            R("PUT /api/messages/{id:guid}/task #team-only", "OJD", async c => ($"/api/messages/{await NewMessage(closedChat, 'D')}/task", new { taskId = await NewTask(closed, c) })),
            R("POST /api/messages/search", Everyone, body: new { q = "hello" }),
            // Who is here, and what reaches you
            R("GET /api/presence", Everyone), R("PUT /api/presence/mode", Everyone, body: new { mode = "Auto" }), R("PUT /api/presence/status", Everyone, body: new { emoji = "", text = "" }),
            R("PUT /api/presence/share", Everyone, body: new { on = true }), R("POST /api/presence/call", Everyone, body: new { on = false }),
            R("PUT /api/presence/{id:guid}/watch", "OALJBMPG", $"/api/presence/{id['D']}/watch", new { on = false }), // D can't watch D
            R("PUT /api/presence/{id:guid}/watch #someone a guest doesn't work with", Staff, async _ => ($"/api/presence/{await NewPerson()}/watch", new { on = false })),
            R("PUT /api/work-hours", Admins, body: new { start = "09:30", end = "18:30" }),
            R("GET /api/alerts", Everyone), R("PUT /api/alerts", Everyone, body: new { quiet = "Never", quietFrom = "19:00", quietTo = "09:00", callsThrough = false, mentionsThrough = false, appOff = Array.Empty<string>(), desktopOff = Array.Empty<string>() }),
            R("GET /api/push/phone", Everyone), R("POST /api/push/phone", Everyone, body: new { token = "", key = "", device = "x" }),
            R("GET /api/push/key", Everyone), R("POST /api/push", Everyone, body: new { endpoint = "https://example.test", p256dh = "", auth = "", device = "x" }),
            R("DELETE /api/push/{device}", Everyone, "/api/push/none"), R("POST /api/push/test", Everyone, body: new { device = "none" }),
            // Yourself
            R("GET /api/me/emails", Everyone), R("PUT /api/me/emails", Everyone, body: new { tasks = true, comments = true, projects = true, digest = true, weekly = true, time = true }), R("GET /api/me/first-steps", Everyone),
            R("GET /api/me", Everyone), R("GET /api/my-work", Everyone), R("GET /api/dashboard", Everyone), R("GET /api/theme", Everyone), R("GET /api/festivals", Everyone),
            R("GET /api/search", Everyone, "/api/search?q=web"),
            R("PUT /api/me/profile", Everyone, body: new { themeOptOut = false }),
            R("GET /api/me/export", Everyone), R("GET /api/me/delete-request", Everyone), R("POST /api/me/delete-request", Everyone), R("DELETE /api/me/delete-request", Everyone),
            R("POST /api/me/email/start", Everyone, body: new { email = "not an address" }), R("POST /api/me/email/verify", Everyone, body: new { email = "q@roles.test", currentCode = "", newCode = "" }),
            R("GET /api/me/second-step", Everyone), R("POST /api/me/second-step/email-code", Everyone), R("POST /api/me/second-step/start", Everyone, body: new { code = "" }), R("POST /api/me/second-step/confirm", Everyone, body: new { code = "" }),
            R("POST /api/me/second-step/codes", Everyone, body: new { code = "" }), R("POST /api/me/second-step/off", Everyone, body: new { code = "" }),
            R("GET /api/me/invitations", Everyone), R("POST /api/me/invitations/{id:guid}/join", Everyone, $"/api/me/invitations/{Guid.NewGuid()}/join"), R("POST /api/me/invitations/{id:guid}/decline", Everyone, $"/api/me/invitations/{Guid.NewGuid()}/decline"),
            // The company's security rules
            R("GET /api/workspace/security", "O"), R("PUT /api/workspace/security", "O", body: new { inviteDomains = Array.Empty<string>(), secondStep = "Nobody", sessionLength = "Standard" }),
            // What can't be undone: owners only, each time with a fresh code
            R("POST /api/me/confirm-code", "O", body: new { @for = "nothing" }), R("GET /api/privacy/requests", "O"),
            R("POST /api/privacy/requests/{id:guid}/approve", "O", async _ => ($"/api/privacy/requests/{await NewErasure()}/approve", new { code = "" })),
            R("POST /api/privacy/requests/{id:guid}/undo", "O", async _ => ($"/api/privacy/requests/{await NewErasure()}/undo", null)),
            R("GET /api/workspace/closure", Everyone), R("POST /api/workspace/close", "O", body: new { name = "", code = "" }), R("POST /api/workspace/reopen", "O"), R("GET /api/workspace/export", "O"),
            R("GET /api/notifications", Everyone), R("POST /api/notifications/read-all", Everyone), R("POST /api/notifications/clear", Everyone, body: new { id = Guid.NewGuid() }), R("POST /api/notifications/bring-back", Everyone, body: new { at = DateTimeOffset.UtcNow }),
            R("POST /api/notifications/{id:guid}/read", Everyone, $"/api/notifications/{Guid.NewGuid()}/read"),
            // Reports and the assistant (not set up here, so whoever may use it is told so)
            R("GET /api/reports/weekly", Staff), R("POST /api/reports/weekly/test", Admins), R("GET /api/audit", Admins),
            R("GET /api/ai/status", Everyone), R("PUT /api/ai/enabled", Admins, body: new { enabled = false }),
            R("POST /api/ai/plan", Staff, body: new { projectId = open, text = "Launch" }), R("POST /api/ai/notes", Staff, body: new { projectId = open, text = "Launch" }),
            R("POST /api/ai/plan #team-only", sees, body: new { projectId = closed, text = "Launch" }),
            R("POST /api/ai/day", Staff), R("POST /api/ai/ask", Staff, body: new { question = "What is late?" }), R("POST /api/ai/week", "OAL"),
            R("GET /api/ai/suggestions", Everyone), R("POST /api/ai/hours", Staff, body: new { }), R("POST /api/ai/risks", Staff, body: new { projectId = open }), R("POST /api/ai/risks #team-only", sees, body: new { projectId = closed }),
            R("POST /api/ai/tasks/{id:guid}/checklist", edits, async _ => ($"/api/ai/tasks/{await NewTask(open)}/checklist", null)),
            R("POST /api/ai/tasks/{id:guid}/description", edits, async _ => ($"/api/ai/tasks/{await NewTask(open)}/description", null)),
            R("POST /api/ai/tasks/{id:guid}/summary", Staff, async _ => ($"/api/ai/tasks/{await NewTask(open)}/summary", null)),
            R("POST /api/ai/tasks/{id:guid}/summary #team-only", sees, async _ => ($"/api/ai/tasks/{await NewTask(closed)}/summary", null)),
            // The workspace and its people
            R("GET /api/workspace", Everyone),
            R("PUT /api/workspace", Admins, async _ => ("/api/workspace", await Json(await http['O'].GetAsync("/api/workspace")))),
            R("GET /api/members", Everyone),
            R("POST /api/members/invite", Admins, _ => Task.FromResult<(string, object?)>(("/api/members/invite", new { emails = new[] { $"new{++n}@roles.test" }, role = "Guest" }))),
            R("PUT /api/members/{id:guid}", Admins, $"/api/members/{id['D']}", new { title = "Designer" }),
            R("PUT /api/members/{id:guid} #the owner", "O", $"/api/members/{id['O']}", new { title = "Founder" }),
            R("DELETE /api/members/{id:guid}", Admins, async _ => ($"/api/members/{await NewPerson()}", null)),
            R("GET /api/members/{id:guid}/handover", Admins, $"/api/members/{id['D']}/handover"), R("GET /api/members/{id:guid}/handover #the owner", "O", $"/api/members/{id['O']}/handover"),
            R("POST /api/members/{id:guid}/invite-again", Admins, async _ => ($"/api/members/{await NewPerson(MemberStatus.Invited)}/invite-again", null)),
            R("GET /api/members/former", Admins), R("POST /api/members/{id:guid}/restore", Admins, async _ => ($"/api/members/{await NewPerson(MemberStatus.Removed)}/restore", null)),
            R("GET /api/members/{id:guid}/access", line, $"/api/members/{id['D']}/access"),
            R("GET /api/teams", Everyone), R("GET /api/offices", Everyone), R("GET /api/holidays", Everyone),
            R("POST /api/teams", Admins, body: new { name = "Design" }),
            R("PUT /api/teams/{id:guid}", Admins, async _ => ($"/api/teams/{await Add(new Team { Name = "T" }, t => t.Id)}", new { name = "U" })),
            R("DELETE /api/teams/{id:guid}", Admins, $"/api/teams/{Guid.NewGuid()}"),
            R("POST /api/offices", Admins, body: new { city = "Chennai", stateCode = "TN" }), R("DELETE /api/offices/{id:guid}", Admins, $"/api/offices/{Guid.NewGuid()}"),
            R("POST /api/holidays", Admins, body: new { name = "Pongal", date = "2027-01-15", isDayOff = true }), R("DELETE /api/holidays/{id:guid}", Admins, $"/api/holidays/{Guid.NewGuid()}"),
            R("GET /api/holidays/lists", Admins), R("POST /api/holidays/many", Admins, body: new { days = new[] { new { name = "Pongal", date = "2027-01-15" } } }),
            R("GET /api/roles", Admins), R("PUT /api/roles", Admins, body: new { }), R("PUT /api/roles/projects", Admins, body: new { visibility = "" }),
            R("POST /api/roles/transfer-ownership", "O", body: new { memberId = id['A'], confirmName = "wrong on purpose" }),
            // Money
            R("GET /api/billing", Admins), R("POST /api/billing/refresh", Admins), R("PUT /api/billing/details", Admins, body: new { name = "Roles Ltd" }),
            R("POST /api/billing/quote", Admins, body: new { plan = "team", period = "monthly", seats = 20 }), R("POST /api/billing/checkout", Admins, body: new { plan = "team", period = "monthly", seats = 20 }),
            R("POST /api/billing/cancel", Admins),
            // Reporting and blocking. A guest only knows the people they work with.
            R("POST /api/me/press", "", body: new { d = 3, o = Guid.NewGuid(), once = Guid.NewGuid() }), // a task that isn't there: each act has its own check, see EverydayFiveTests
            R("GET /api/reports", Admins), R("POST /api/reports", inChat, async _ => ("/api/reports", new { messageId = await NewMessage(openChat, 'D'), reason = "Other" })),
            R("POST /api/reports #someone a guest doesn't work with", Staff, async _ => ("/api/reports", new { memberId = await NewPerson(), reason = "Other" })),
            R("POST /api/reports/{id:guid}/close", Admins, async _ => ($"/api/reports/{await Add(new ChatReport { ReporterMemberId = id['D'], AboutMemberId = id['M'], Reason = "Other" }, r => r.Id)}/close", new { })),
            R("GET /api/blocks", Everyone), R("PUT /api/blocks/{memberId:guid}", Staff, async _ => ($"/api/blocks/{await NewPerson()}", null)), R("DELETE /api/blocks/{memberId:guid}", Everyone, $"/api/blocks/{Guid.NewGuid()}"),
        ];
    }

    private async Task<HttpResponseMessage> Try(Row row, char who)
    {
        var (url, body) = await row.Call(who);
        using var req = new HttpRequestMessage(new HttpMethod(row.Route.Split(' ')[0]), url);
        if (body is "file") req.Content = new ByteArrayContent("hi"u8.ToArray());
        else if (body is not null) req.Content = JsonContent.Create(body);
        else if (req.Method != HttpMethod.Get) req.Content = JsonContent.Create(new { });
        return await http[who].SendAsync(req);
    }
    private static bool? Got(HttpStatusCode s) => (int)s switch { 403 or 404 => false, 401 or >= 500 => null, _ => true }; // 400 and 409: allowed in, but the request itself was turned down

    [Fact]
    public async Task Every_route_lets_in_exactly_the_people_it_should()
    {
        var table = Table();
        var routes = factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => $"{m} /{e.RoutePattern.RawText!.Trim('/')}")).Distinct()
            // Signing in, the product owner's own panel (its own check, in BillingTests), Razorpay's signed notices, the public announcement, the signed links under emails, the signed buttons under notifications (EverydayFiveTests), and signing everyone out, which would end the rest of this test (VaptAuthTests has it).
            .Where(r => !new[] { " /api/auth/", " /api/platform", " /api/webhooks/", " /api/announcement", " /health", " /api/email/", " /api/press", " /api/workspace/security/sign-out-everyone" }.Any(r.Contains)).ToList();
        Assert.Empty(routes.Except(table.Select(t => t.Route.Split(" #")[0])).Select(r => r + " has no row in the permissions table"));
        Assert.Empty(table.Select(t => t.Route.Split(" #")[0]).Except(routes));

        var wrong = new List<string>();
        foreach (var row in table)
            foreach (var who in Everyone)
            {
                var res = await Try(row, who);
                if (Got(res.StatusCode) != row.Who.Contains(who)) wrong.Add($"{row.Route} as {who}: {(int)res.StatusCode}, expected {(row.Who.Contains(who) ? "in" : "out")}. {(await res.Content.ReadAsStringAsync() is { Length: > 160 } t ? t[..160] : await res.Content.ReadAsStringAsync())}");
            }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public async Task Every_switch_works_both_ways_and_keeps_its_floor()
    {
        var table = Table().ToDictionary(r => r.Route);
        var probe = new Dictionary<string, string>
        {
            [Perm.CreateProjects] = "POST /api/projects", [Perm.EditProjects] = "PUT /api/projects/{id:guid}", [Perm.ArchiveProjects] = "POST /api/projects/{id:guid}/archive",
            [Perm.CreateTasks] = "POST /api/tasks", [Perm.Assign] = "POST /api/tasks #for someone else", [Perm.EditTasks] = "PATCH /api/tasks/{id:guid}", [Perm.DeleteTasks] = "DELETE /api/tasks/{id:guid}",
            [Perm.SeeHours] = "GET /api/time/week", [Perm.ApproveTimesheets] = "POST /api/timesheets/{id:guid}/approve", [Perm.ApproveLeave] = "POST /api/leave/{id:guid}/approve",
            [Perm.Invite] = "POST /api/members/invite", [Perm.ManagePeople] = "PUT /api/members/{id:guid}", [Perm.ManagePlaces] = "POST /api/teams", [Perm.SeeReport] = "GET /api/reports/weekly",
            [Perm.Export] = "GET /api/time/export.csv", [Perm.Calls] = "POST /api/conversations/{id:guid}/call", [Perm.UseAi] = "POST /api/ai/ask", [Perm.Settings] = "POST /api/reports/weekly/test",
        };
        Assert.DoesNotContain(Perm.All, p => !p.Fixed && !probe.ContainsKey(p.Key));
        var all = Perm.All.Select(p => p.Key).ToArray();
        foreach (var on in new[] { true, false })
        {
            var some = on ? all : [];
            await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Member = some, Guest = some } }));
            Assert.Equal("ManagersSeeTeam", (await Json(await http['O'].GetAsync("/api/workspace"))).GetProperty("hoursVisibility").GetString()); // leads weren't switched
            foreach (var p in Perm.All.Where(p => !p.Fixed))
            {
                Assert.True(Got((await Try(table[probe[p.Key]], 'P')).StatusCode) == on, $"{p.Key} {(on ? "on" : "off")} for a member");
                if (p.Key is not (Perm.CreateTasks or Perm.Assign or Perm.EditTasks or Perm.Calls)) Assert.False(Got((await Try(table[probe[p.Key]], 'G')).StatusCode), $"{p.Key} must stay off for guests");
            }
            Assert.False(Got((await http['P'].GetAsync("/api/billing")).StatusCode)); // never a switch
        }
        // A project's lead still runs their own project, and a manager still approves their team, with every switch off.
        foreach (var r in new[] { "PUT /api/projects/{id:guid}", "DELETE /api/tasks/{id:guid}", "POST /api/tasks #for someone else" }) Assert.True(Got((await Try(table[r], 'J')).StatusCode), r);
        foreach (var r in new[] { "GET /api/time/week", "POST /api/timesheets/{id:guid}/approve", "POST /api/leave/{id:guid}/approve" }) Assert.True(Got((await Try(table[r], 'B')).StatusCode), r);
    }

    [Fact]
    public async Task A_team_only_project_shows_up_nowhere_for_people_outside_it()
    {
        // Something about it in every place that could give it away.
        var task = await NewTask(closed, 'P', 'D', $"{Secret} task"); // P made it and has since left the team
        await NewTask(closed, 'O', 'P', $"{Secret} late"); await Db(async db => await db.Tasks.Where(t => t.Title == $"{Secret} late").ExecuteUpdateAsync(s => s.SetProperty(t => t.DueDate, Today.AddDays(-3)).SetProperty(t => t.Status, TaskStatus.InProgress)));
        var opened = await NewTask(open, 'O', 'P', "Open one");
        await Json(await http['O'].PostAsync($"/api/tasks/{opened}/dependencies/{task}", null));
        await Json(await http['O'].PostAsJsonAsync($"/api/tasks/{task}/comments", new { body = $"{Secret} @Lata @Pia @Dev @Gita look" }));
        await Json(await http['O'].PostAsJsonAsync($"/api/conversations/{closedChat}/messages", new { body = $"{Secret} chat @Lata @Dev" }));
        await Json(await http['O'].PostAsJsonAsync($"/api/conversations/{closedChat}/call", new { url = "https://meet.google.com/abc-defg-hij" }));
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Lead = Perm.All.Select(p => p.Key), Member = Perm.All.Select(p => p.Key) } })); // even with every switch on, and hours open
        await Db(async db =>
        {
            db.TimeEntries.Add(new TimeEntry { MemberId = id['D'], TaskId = task, ProjectId = closed, Date = Week, Minutes = 90, Note = $"{Secret} note" });
            db.RunningTimers.Add(new RunningTimer { MemberId = id['D'], TaskId = task, StartedAt = DateTimeOffset.UtcNow });
            foreach (var c in "LPG") // notices from before the project was closed to them
                foreach (var (link, kind) in new[] { ($"/tasks/{task}", "comment"), ($"/messages?c={closedChat}", "mention"), ($"/tasks?project={closed}&assignee={id[c]}", "assigned") })
                    db.Notifications.Add(new Notification { RecipientMemberId = id[c], Kind = kind, Title = $"{Secret} notice", Link = link });
            await db.SaveChangesAsync();
        });
        string[] places =
        [
            "/api/projects", "/api/projects?archived=true", "/api/tasks", $"/api/tasks?projectId={closed}", $"/api/tasks?assigneeId={id['D']}", "/api/tasks?overdue=true", $"/api/tasks/{opened}", "/api/search?q=zebra", "/api/search?q=ZEB-",
            "/api/tasks/groups", "/api/tasks/groups?by=project", "/api/tasks/groups?by=person", "/api/tasks/groups?by=due", "/api/tasks/groups?board=true", "/api/tasks/groups?q=zebra", "/api/tasks?take=100", "/api/tasks/export.csv", "/api/labels", "/api/tasks/groups?sizes=InProgress:500",
            $"/api/tasks/calendar?from={Today.AddDays(-20):yyyy-MM-dd}&to={Today.AddDays(20):yyyy-MM-dd}&withLate=true", "/api/me/first-steps", "/api/ai/suggestions",
            "/api/dashboard", "/api/my-work", "/api/reports/weekly", $"/api/time/week?memberId={id['D']}", "/api/time/team", $"/api/time/export.csv?from={Week:yyyy-MM-dd}&to={Week.AddDays(6):yyyy-MM-dd}",
            "/api/conversations", "/api/files", "/api/files?q=zebra", $"/api/files?projectId={closed}", "/api/notifications", "/api/timer", "/api/members", "/api/me/export", $"/api/leave?year={Today.Year}&month={Today.Month}",
        ];
        foreach (var who in "LPG")
        {
            foreach (var url in places)
            {
                var text = await (await http[who].GetAsync(url)).Content.ReadAsStringAsync();
                foreach (var bad in new[] { Secret, closed.ToString(), task.ToString(), closedChat.ToString() }) Assert.False(text.Contains(bad, StringComparison.OrdinalIgnoreCase), $"{url} as {who} shows {bad}: {text[..Math.Min(400, text.Length)]}");
            }
            foreach (var url in new[] { $"/api/tasks/{task}", $"/api/conversations/{closedChat}/messages" }) Assert.Equal(HttpStatusCode.NotFound, (await http[who].GetAsync(url)).StatusCode);
            Assert.Equal(0, (await Json(await http[who].GetAsync("/api/notifications"))).GetProperty("unread").GetInt32());

            // Numbers give it away too: one open task they can see, none of them late, and nothing else counted anywhere.
            var groups = await Json(await http[who].GetAsync("/api/tasks/groups"));
            Assert.Equal((1, 1, 0), (groups.GetProperty("total").GetInt32(), groups.GetProperty("open").GetInt32(), groups.GetProperty("late").GetInt32()));
            var days = await Json(await http[who].GetAsync($"/api/tasks/calendar?from={Today.AddDays(-20):yyyy-MM-dd}&to={Today.AddDays(20):yyyy-MM-dd}"));
            Assert.Equal((1, 0), (days.GetProperty("items").GetArrayLength(), days.GetProperty("late").GetInt32()));
            var totals = (await Json(await http[who].GetAsync("/api/search?q=zebra"))).GetProperty("totals");
            Assert.Equal((0, 0), (totals.GetProperty("tasks").GetInt32(), totals.GetProperty("projects").GetInt32()));
            Assert.Equal(0, (await Json(await http[who].GetAsync("/api/conversations/unread"))).GetProperty("unread").GetInt32());
            Assert.Equal(0, (await Json(await http[who].GetAsync("/api/dashboard"))).GetProperty("overdueCount").GetInt32());

            // What the assistant could read, whichever tool it reaches for.
            using var scope = factory.Services.CreateScope(); var sp = scope.ServiceProvider;
            var (tenant, db, me) = (sp.GetRequiredService<TenantContext>(), sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<CurrentMember>());
            tenant.Set(ws); me.Member = await db.Members.AsNoTracking().FirstAsync(m => m.Id == id[who]); me.Workspace = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == ws);
            await Viewer.LoadAsync(db, tenant, me.Member, me.Workspace, TimeProvider.System, default);
            var facts = sp.GetRequiredService<AiFacts>();
            var number = await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(t => t.Id == task).Select(t => t.Number).FirstAsync();
            foreach (var (tool, input) in new (string, JsonObject)[] { ("find_tasks", new()), ("find_tasks", new() { ["status"] = "Open", ["project"] = "ZEB" }), ("get_task", new() { ["key"] = $"ZEB-{number}" }), ("list_projects", new()), ("workload", new()), ("what_changed", new()) })
                Assert.DoesNotContain(Secret, await facts.RunToolAsync(tool, input, default));
        }

        // The hours still count, without saying on what. Its own people and the managers above them see all of it.
        Assert.Contains("Private project", await (await http['L'].GetAsync(places.First(p => p.Contains("time/export.csv")))).Content.ReadAsStringAsync());
        Assert.Contains("Private project", await (await http['L'].GetAsync(places.First(p => p.Contains("/time/week")))).Content.ReadAsStringAsync());
        Assert.True((await Json(await http['P'].GetAsync($"/api/tasks/{opened}"))).GetProperty("blocked").GetBoolean()); // that it waits, and nothing about for what
        var blocked = await http['P'].PatchAsJsonAsync($"/api/tasks/{opened}", new { status = "Done" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode); Assert.Contains("Blocked. This task can't start yet.", await blocked.Content.ReadAsStringAsync()); Assert.DoesNotContain("project", await blocked.Content.ReadAsStringAsync());
        foreach (var who in "OAJDMB") Assert.Contains(Secret, await (await http[who].GetAsync("/api/projects")).Content.ReadAsStringAsync());

        // No new notices went to people outside, and one of its tasks can't be passed on in a chat where not everyone may see it.
        await Db(async db => Assert.Equal([id['D']], await db.Notifications.Where(x => x.Kind == "mention" && x.Link == $"/tasks/{task}").Select(x => x.RecipientMemberId).Distinct().ToListAsync()));
        await Db(async db => Assert.Equal(0, await db.Notifications.CountAsync(x => (x.RecipientMemberId == id['L'] || x.RecipientMemberId == id['P'] || x.RecipientMemberId == id['G']) && x.Link == $"/messages?c={closedChat}" && !x.Title.EndsWith("notice"))));
        Assert.Equal(HttpStatusCode.Conflict, (await http['D'].PostAsJsonAsync($"/api/conversations/{openChat}/messages", new { body = "See", sharedTaskId = task })).StatusCode);

        // The weekly email is written for each reader.
        await Db(db => db.Workspaces.ExecuteUpdateAsync(s => s.SetProperty(w => w.WeeklyReportDay, Today.DayOfWeek).SetProperty(w => w.WeeklyReportTime, TimeOnly.MinValue)));
        await Db(db => db.Tasks.Where(t => t.Id == task).ExecuteUpdateAsync(s => s.SetProperty(t => t.DueDate, Week.AddDays(8))));
        await new SchedulerWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<SchedulerWorker>.Instance, factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()).RunOnceAsync(default);
        await Db(async db =>
        {
            var mail = await db.OutboxEmails.Where(e => e.Subject.Contains("eek") && e.HtmlBody.Contains("Weekly report")).ToDictionaryAsync(e => e.To, e => e.HtmlBody);
            Assert.Contains(Secret, mail["d@roles.test"]);
            foreach (var who in "lpg") Assert.DoesNotContain(Secret, mail[$"{who}@roles.test"]);
        });
    }

    /// <summary>P still has a task in a project that was closed to them since. Emails are written later, from how things are then.</summary>
    [Fact]
    public async Task Emails_written_later_leave_out_what_was_closed_meanwhile()
    {
        await Db(db => db.OutboxEmails.ExecuteDeleteAsync());
        var hidden = await NewTask(closed, 'O', 'P', $"{Secret} task"); await NewTask(open, 'O', 'P', "Open one"); await NewTask(closed, 'O', 'D', $"{Secret} for Dev"); await NewTask(closed, 'O', 'L', $"{Secret} for Lata");
        await Db(db => db.Workspaces.ExecuteUpdateAsync(s => s.SetProperty(w => w.WorkDays, 127))); await Db(db => db.Holidays.ExecuteDeleteAsync()); // no mail goes out on a day off
        var morning = new DateTimeOffset(Today.ToDateTime(new TimeOnly(9, 0)), TimeSpan.FromHours(5.5)).ToUniversalTime();
        await new SchedulerWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), new Fixed(morning), Microsoft.Extensions.Logging.Abstractions.NullLogger<SchedulerWorker>.Instance, factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()).RunOnceAsync(default);
        await Db(async db =>
        {
            var mail = (await db.OutboxEmails.ToListAsync()).Where(e => e.HtmlBody.Contains("/tasks/")).ToDictionary(e => e.To, e => e.HtmlBody);
            Assert.Contains(Secret, mail["d@roles.test"]);
            Assert.Contains("Open one", mail["p@roles.test"]); Assert.DoesNotContain(Secret, mail["p@roles.test"]);
            Assert.False(mail.ContainsKey("l@roles.test")); // nothing left to say
        });
        using var scope = factory.Services.CreateScope();
        var groups = scope.ServiceProvider.GetRequiredService<MailGroups>();
        foreach (var (kind, key) in new[] { (MailGroups.Tasks, MailGroups.Tasks), (MailGroups.Comments, $"{MailGroups.Comments}:{hidden}") })
        {
            var note = await Add(new Notification { RecipientMemberId = id['P'], Kind = "comment", Title = "x", Link = $"/tasks/{hidden}" }, x => x.Id);
            var row = new OutboxEmail { To = "p@roles.test", Subject = "", HtmlBody = "", GroupKey = $"{key}:{id['P']}", Data = JsonSerializer.Serialize(new[] { new MailItem(hidden, "Omar", note) }) };
            Assert.True(await groups.ComposeAsync(row.GroupKey, [row], default) is null, kind);
        }
    }
    private sealed class Fixed(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    [Fact]
    public async Task Closing_every_project_at_once_and_taking_someone_off_a_team()
    {
        Assert.Contains("Website", await (await http['P'].GetAsync("/api/projects")).Content.ReadAsStringAsync());
        var view = await Json(await http['A'].PutAsJsonAsync("/api/roles/projects", new { visibility = "Team" }));
        Assert.Equal(2, view.GetProperty("projects").GetProperty("team").GetInt32());
        Assert.Equal("[]", await (await http['P'].GetAsync("/api/projects")).Content.ReadAsStringAsync());
        // New projects follow, and the one who makes it chooses otherwise if they like.
        Assert.Equal("Team", (await Json(await http['L'].PostAsJsonAsync("/api/projects", new { name = "Quiet" }))).GetProperty("visibility").GetString());
        Assert.Equal("Everyone", (await Json(await http['L'].PostAsJsonAsync("/api/projects", new { name = "Loud", visibility = "Everyone" }))).GetProperty("visibility").GetString());

        // Off the team means out of the project, its chat and its tasks.
        Assert.Equal(HttpStatusCode.OK, (await http['D'].GetAsync($"/api/conversations/{closedChat}/messages")).StatusCode);
        await Json(await http['J'].PutAsJsonAsync($"/api/projects/{closed}", new { name = Secret, memberIds = new[] { id['J'] } }));
        Assert.Equal(HttpStatusCode.NotFound, (await http['D'].GetAsync($"/api/conversations/{closedChat}/messages")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http['D'].PostAsJsonAsync($"/api/conversations/{closedChat}/messages", new { body = "Still here?" })).StatusCode);
        // Bringing someone in is for whoever runs the project: not by handing them a task.
        var mine = await NewTask(closed, 'J', 'B');
        Assert.Equal(HttpStatusCode.NotFound, (await http['B'].PatchAsJsonAsync($"/api/tasks/{mine}", new { assigneeMemberId = id['P'] })).StatusCode); // B is above D, who has left
        await Json(await http['J'].PutAsJsonAsync($"/api/projects/{closed}", new { name = Secret, memberIds = new[] { id['J'], id['D'] } }));
        Assert.Equal(HttpStatusCode.BadRequest, (await http['B'].PatchAsJsonAsync($"/api/tasks/{mine}", new { assigneeMemberId = id['P'] })).StatusCode);
        await Json(await http['J'].PatchAsJsonAsync($"/api/tasks/{mine}", new { assigneeMemberId = id['P'] }));
        Assert.Contains(Secret, await (await http['P'].GetAsync("/api/projects")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Nobody_reaches_above_themselves()
    {
        Task<HttpResponseMessage> Put(char by, Guid who, object body) => http[by].PutAsJsonAsync($"/api/members/{who}", body);
        async Task No(Task<HttpResponseMessage> call, int status = 403) => Assert.Equal(status, (int)(await call).StatusCode);
        await No(Put('A', id['O'], new { title = "Former" })); await No(Put('A', id['O'], new { role = "Member" })); await No(http['A'].DeleteAsync($"/api/members/{id['O']}"));
        await No(Put('A', id['L'], new { role = "Owner" })); await No(Put('O', id['O'], new { role = "Admin" }), 409); // the last owner
        await No(http['A'].PostAsJsonAsync("/api/members/invite", new { emails = new[] { "q@roles.test" }, role = "Owner" }));
        await Json(await Put('A', id['P'], new { role = "99" })); // a number that is no role changes nothing
        Assert.Equal("Member", (await Json(await http['P'].GetAsync("/api/me"))).GetProperty("role").GetString());

        // Admins shape the roles below them; only an owner shapes admins.
        await No(http['A'].PutAsJsonAsync("/api/roles", new { roles = new { Admin = new[] { Perm.CreateTasks } } }));
        await No(http['A'].PutAsJsonAsync("/api/roles", new { roles = new { Owner = Array.Empty<string>() } }));
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Admin = new[] { Perm.CreateTasks } } }));
        await No(http['A'].PostAsJsonAsync("/api/members/invite", new { emails = new[] { "q@roles.test" } }));
        Assert.Equal(HttpStatusCode.OK, (await http['A'].GetAsync("/api/billing")).StatusCode); // fixed

        // Someone lower who was given people and settings still can't promote themselves, touch an admin, or open everyone's hours.
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Lead = new[] { Perm.ManagePeople, Perm.Settings, Perm.Invite } } }));
        await No(Put('L', id['L'], new { role = "Admin" })); await No(Put('L', id['A'], new { title = "x" })); await No(http['L'].DeleteAsync($"/api/members/{id['A']}"));
        await No(http['L'].PostAsJsonAsync("/api/members/invite", new { emails = new[] { "q@roles.test" }, role = "Admin" }));
        await Json(await Put('L', id['P'], new { title = "Tester" }));
        var s = JsonNode.Parse(await (await http['O'].GetAsync("/api/workspace")).Content.ReadAsStringAsync())!; s["hoursVisibility"] = "Everyone";
        await No(http['L'].PutAsJsonAsync("/api/workspace", s)); await Json(await http['O'].PutAsJsonAsync("/api/workspace", s));
        Assert.Contains(Perm.SeeHours, (await Json(await http['P'].GetAsync("/api/me"))).GetProperty("can").EnumerateArray().Select(x => x.GetString())); // one truth, two pages

        // Managers: title and hours of their own line, only when the workspace says so.
        await No(Put('B', id['D'], new { title = "Senior" }));
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { managersEditTeam = true }));
        await Json(await Put('B', id['D'], new { title = "Senior", weeklyHours = 32 }));
        await No(Put('B', id['D'], new { role = "Lead" })); await No(Put('B', id['D'], new { reportsToMemberId = id['B'] })); await No(Put('B', id['P'], new { title = "x" }));

        // Handing over.
        await No(http['A'].PostAsJsonAsync("/api/roles/transfer-ownership", new { memberId = id['A'], confirmName = "Roles" }));
        await No(http['O'].PostAsJsonAsync("/api/roles/transfer-ownership", new { memberId = id['G'], confirmName = "Roles" }), 400);
        await Json(await http['O'].PostAsJsonAsync("/api/roles/transfer-ownership", new { memberId = id['P'], confirmName = "roles" }));
        Assert.Equal("Owner", (await Json(await http['P'].GetAsync("/api/me"))).GetProperty("role").GetString());
        Assert.Equal("Admin", (await Json(await http['O'].GetAsync("/api/me"))).GetProperty("role").GetString());
        var log = (await Json(await http['P'].GetAsync("/api/roles"))).GetProperty("log").EnumerateArray().Select(x => x.GetProperty("detail").GetString()).ToList();
        Assert.Contains("Omar Owner to Pia Peer", log); Assert.Contains(log, l => l!.StartsWith("Lead: can now"));
    }

    [Fact]
    public async Task A_backup_stands_in_only_while_the_manager_is_away_and_guests_know_only_their_own()
    {
        await Json(await http['O'].PutAsJsonAsync($"/api/members/{id['M']}", new { backupApproverMemberId = id['P'] }));
        var url = $"/api/time/week?memberId={id['D']}";
        Assert.Equal(HttpStatusCode.Forbidden, (await http['P'].GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http['P'].PostAsJsonAsync($"/api/timesheets/{await NewSheet()}/approve", new { })).StatusCode);
        var away = await Add(new LeaveRequest { MemberId = id['M'], StartDate = Today, EndDate = Today, Type = LeaveType.Sick, Status = LeaveStatus.Approved }, l => l.Id);
        Assert.Equal(HttpStatusCode.OK, (await http['P'].GetAsync(url)).StatusCode);
        await Json(await http['P'].PostAsJsonAsync($"/api/timesheets/{await NewSheet()}/approve", new { }));

        // Why someone is away is for them and whoever decides.
        async Task<string> Type(char who) => (await Json(await http[who].GetAsync($"/api/leave?year={Today.Year}&month={Today.Month}"))).GetProperty("leave").EnumerateArray().Where(l => l.GetProperty("id").GetGuid() == away).Select(l => l.GetProperty("type").GetString()!).FirstOrDefault("hidden");
        Assert.Equal("Sick", await Type('M')); Assert.Equal("Sick", await Type('B')); Assert.Equal("Leave", await Type('L')); Assert.Equal("hidden", await Type('G'));

        // On an open project, who logged what follows the hours setting, and so does the total.
        var task = await NewTask(open);
        await Add(new TimeEntry { MemberId = id['D'], TaskId = task, ProjectId = open, Date = Today, Minutes = 60, Note = "x" }, e => e.Id);
        var seen = await Json(await http['L'].GetAsync($"/api/tasks/{task}"));
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("task").GetProperty("loggedHours").ValueKind); Assert.Equal(JsonValueKind.Null, seen.GetProperty("hoursWithSubtasks").ValueKind); Assert.Empty(seen.GetProperty("timeLog").EnumerateArray());
        var boss = await Json(await http['B'].GetAsync($"/api/tasks/{task}")); Assert.Single(boss.GetProperty("timeLog").EnumerateArray()); Assert.Equal(1, boss.GetProperty("task").GetProperty("loggedHours").GetDecimal());

        var people = await (await http['G'].GetAsync("/api/members")).Content.ReadAsStringAsync();
        Assert.Contains("Dev Worker", people); Assert.DoesNotContain("Mira Manager", people); Assert.DoesNotContain("d@roles.test", people);
        Assert.DoesNotContain("Mira", await (await http['G'].GetAsync("/api/search?q=mira")).Content.ReadAsStringAsync());
        Assert.Single((await Json(await http['G'].GetAsync("/api/dashboard"))).GetProperty("team").EnumerateArray());
        var here = (await Json(await http['G'].GetAsync("/api/presence"))).GetProperty("people").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(id['D'], here); Assert.DoesNotContain(id['M'], here); Assert.DoesNotContain(id['A'], here);
        Assert.Equal(0, (await Json(await http['G'].GetAsync("/api/search?q=mira"))).GetProperty("totals").GetProperty("people").GetInt32());
        // An open project the guest isn't on is not theirs to see either.
        await Json(await http['O'].PostAsJsonAsync("/api/projects", new { name = "Internal tools" }));
        Assert.DoesNotContain("Internal", await (await http['G'].GetAsync("/api/projects")).Content.ReadAsStringAsync());
    }
}
