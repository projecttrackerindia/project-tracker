using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Tests;

/// <summary>
/// Security review of who sees and changes what. Every test says what SHOULD hold.
///  held when this was written and guards against new holes;  failed when this was written.
/// Company A: O owner, A admin, L lead, J leads both projects, M manager of D, D on both projects, P and G (guest) only on the open one.
/// Company B: X its owner, Y a member. Everything in B is marked with <see cref="Foreign"/>, everything in A's team-only project with <see cref="Hidden"/>.
/// </summary>
public sealed class VaptAccessTests(ApiFactory baseFactory, Xunit.Abstractions.ITestOutputHelper log) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string Foreign = "BETAMARK", Hidden = "ZEBRAMARK";
    private static readonly DateOnly Today = WorkCalendar.Today(new Workspace { Name = "" }, TimeProvider.System);
    private static readonly DateOnly Week = WorkCalendar.WeekStart(Today);

    private WebApplicationFactory<Program> factory = null!;
    private readonly Dictionary<char, HttpClient> http = [];
    private readonly Dictionary<char, string> token = [];
    private readonly Dictionary<char, Guid> id = [];
    private Guid wsA, wsB;
    private Space open = null!, closed = null!, other = null!;

    /// <summary>One project with one of everything in it.</summary>
    private sealed record Space(Guid Project, Guid Chat, Guid Task, Guid Binned, Guid Step, Guid Comment, Guid Message, Guid ChatFile, Guid TaskFile, Guid Repeat)
    {
        public Guid[] Ids => [Project, Chat, Task, Binned, Step, Comment, Message, ChatFile, TaskFile, Repeat];
    }
    /// <summary>The rest of company B.</summary>
    private readonly List<Guid> foreign = [];

    // ---------- Two companies ----------

    public async Task InitializeAsync()
    {
        await baseFactory.ResetDatabaseAsync();
        factory = baseFactory.WithWebHostBuilder(b =>
        {
            foreach (var k in new[] { "Heavy", "Ai", "Chat", "Files", "Requests", "Search", "FileParts", "Downloads" }) b.UseSetting($"RateLimits:{k}PerMinute", "1000000");
            b.UseSetting("Auth:SessionRateLimitPerMinute", "1000000");
            b.UseSetting("Platform:Admins", "platform@vapt.test");
        });
        (wsA, id['O']) = await SignUpAsync("o@vapt.test", "Omar Owner", "Alpha");
        (wsB, id['X']) = await SignUpAsync("x@vapt.test", $"Xena {Foreign}", $"{Foreign} company");
        await Db(wsA, async db =>
        {
            Person(db, 'A', "Anu Admin", MemberRole.Admin, 'O'); Person(db, 'L', "Lata Lead", MemberRole.Lead, 'O'); Person(db, 'J', "Jai Projectlead", MemberRole.Member, 'O');
            Person(db, 'M', "Mira Manager", MemberRole.Member, 'O'); Person(db, 'D', "Dev Worker", MemberRole.Member, 'M'); Person(db, 'P', "Pia Peer", MemberRole.Member, 'O'); Person(db, 'G', "Gita Guest", MemberRole.Guest, null);
            await db.SaveChangesAsync();
            open = await SpaceAsync(db, wsA, "Website", "OPN", ProjectVisibility.Everyone, 'J', "JDPG", 'D');
            closed = await SpaceAsync(db, wsA, Hidden, "ZEB", ProjectVisibility.Team, 'J', "JD", 'D');
        });
        await Db(wsB, async db =>
        {
            Person(db, 'Y', $"Yusuf {Foreign}", MemberRole.Member, 'X');
            await db.SaveChangesAsync();
            other = await SpaceAsync(db, wsB, Foreign, "BET", ProjectVisibility.Everyone, 'X', "XY", 'Y');
            foreign.AddRange(other.Ids);
            foreign.AddRange([id['X'], id['Y']]);
            var team = new Team { Name = Foreign }; var office = new Office { City = Foreign, StateCode = "TN" };
            var holiday = new Holiday { Name = Foreign, Date = Today.AddDays(3) }; var label = new Label { Name = Foreign };
            var entry = new TimeEntry { MemberId = id['Y'], Date = Today, Minutes = 60, Note = Foreign };
            var sheet = new Timesheet { MemberId = id['Y'], WeekStart = Week, Status = TimesheetStatus.Submitted, ReviewerMemberId = id['X'], ReviewNote = Foreign };
            var leave = new LeaveRequest { MemberId = id['Y'], StartDate = Today, EndDate = Today, Type = LeaveType.Sick, ReasonCipher = await Seal(wsB, Foreign), DecisionNote = Foreign };
            var group = new Conversation { Kind = ConversationKind.Project, Title = Foreign, Members = [new() { MemberId = id['X'], IsAdmin = true }, new() { MemberId = id['Y'] }] };
            var note = new Notification { RecipientMemberId = id['X'], Kind = "comment", Title = Foreign, Link = $"/tasks/{other.Task}" };
            var erase = new ErasureRequest { MemberId = id['Y'], UserId = Guid.NewGuid() };
            db.AddRange(team, office, holiday, label, entry, sheet, leave, group, note, erase);
            db.Add(new PresenceChoice { MemberId = id['Y'], Text = Foreign });
            db.AuditLogs.Add(new AuditLog { WorkspaceId = wsB, Action = "member.role_changed", Details = Foreign });
            await db.SaveChangesAsync();
            foreign.AddRange([team.Id, office.Id, holiday.Id, label.Id, entry.Id, sheet.Id, leave.Id, group.Id, note.Id, erase.Id]);
        });
        await Db(wsA, db => db.Workspaces.Where(w => w.Id == wsA).ExecuteUpdateAsync(s => s.SetProperty(w => w.GrantedPlan, "business"))); // room to invite
        foreach (var c in id.Keys.ToList()) await EnterAsync(c);
    }
    public async Task DisposeAsync() => await factory.DisposeAsync();

    private async Task<(Guid Ws, Guid Member)> SignUpAsync(string email, string? name = null, string? workspace = null)
    {
        var c = factory.CreateClient();
        await c.PostAsJsonAsync("/api/auth/start", new { email });
        var s = await Json(await c.PostAsJsonAsync("/api/auth/verify", new { email, code = await baseFactory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        return (s.GetProperty("me").GetProperty("workspaceId").GetGuid(), s.GetProperty("me").GetProperty("memberId").GetGuid());
    }

    private void Person(AppDbContext db, char c, string name, MemberRole role, char? boss)
    {
        var u = new User { Email = $"{char.ToLower(c)}@vapt.test", Name = name };
        var m = new Member { UserId = u.Id, Role = role, Status = MemberStatus.Active, ReportsToMemberId = boss is { } b ? id[b] : null, Phone = $"+9190000000{(int)c}" };
        db.Users.Add(u); db.Members.Add(m); id[c] = m.Id;
    }

    private Task<byte[]> Seal(Guid ws, string text) => factory.Services.GetRequiredService<IFieldCipher>().EncryptAsync(ws, text, default);

    private async Task<Space> SpaceAsync(AppDbContext db, Guid ws, string mark, string key, ProjectVisibility v, char lead, string team, char worker)
    {
        var p = new Project { Name = $"{mark} project", Goal = $"{mark} goal", Key = key, Visibility = v, LeadMemberId = id[lead], EndDate = Today.AddDays(-2), NextTaskNumber = 100, Members = [.. team.Select(c => new ProjectMember { MemberId = id[c] })] };
        var chat = new Conversation { Kind = ConversationKind.Project, ProjectId = p.Id, Title = $"{mark} chat", Members = [.. team.Select(c => new ConversationMember { MemberId = id[c], LastReadAt = DateTimeOffset.UtcNow.AddDays(-9) })] };
        var repeat = new TaskRepeat { ProjectId = p.Id, Title = $"{mark} repeat", CreatedByMemberId = id[lead], Every = RepeatEvery.Week, Days = 1, Next = Today.AddDays(7) };
        TaskItem Task(int n, string what, DateOnly due, TaskStatus s = TaskStatus.ToDo) => new() { ProjectId = p.Id, Number = n, Title = $"{mark} {what}", Description = $"{mark} words", CreatedByMemberId = id[lead], AssigneeMemberId = id[worker], DueDate = due, Status = s };
        var task = Task(1, "late", Today.AddDays(-1), TaskStatus.InProgress); task.RepeatId = repeat.Id;
        var soon = Task(2, "soon", Today); var bin = Task(3, "binned", Today); (bin.DeletedAt, bin.DeletedByMemberId) = (DateTimeOffset.UtcNow, id[lead]);
        var step = new ChecklistItem { TaskId = task.Id, Text = $"{mark} step" };
        var comment = new Comment { TaskId = task.Id, AuthorMemberId = id[worker], BodyCipher = await Seal(ws, $"{mark} comment") };
        var msg = new Message { ConversationId = chat.Id, AuthorMemberId = id[lead], BodyCipher = await Seal(ws, $"{mark} message"), PinnedAt = DateTimeOffset.UtcNow, SharedTaskId = task.Id };
        async Task<Attachment> File(Guid? c, Guid? t) => new() { ConversationId = c, TaskId = t, MessageId = c is null ? null : msg.Id, UploaderMemberId = id[worker], NameCipher = await Seal(ws, $"{mark}.txt"), Size = 5, State = FileState.Ready, CheckedBy = "test", HasThumb = true };
        var (inChat, onTask) = (await File(chat.Id, null), await File(null, task.Id));
        db.AddRange(p, chat, repeat, task, soon, bin, step, comment, msg, inChat, onTask);
        db.Add(new TimeEntry { MemberId = id[worker], TaskId = task.Id, ProjectId = p.Id, Date = Today, Minutes = 90, Note = $"{mark} note" });
        db.Add(new TaskEvent { WorkspaceId = ws, TaskId = task.Id, Field = "title", Old = $"{mark} old", New = $"{mark} new" });
        await db.SaveChangesAsync();
        return new(p.Id, chat.Id, task.Id, bin.Id, step.Id, comment.Id, msg.Id, inChat.Id, onTask.Id, repeat.Id);
    }

    private async Task EnterAsync(char c)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var m = await db.Members.IgnoreQueryFilters().Include(x => x.User).FirstAsync(x => x.Id == id[c]);
        token[c] = factory.Services.GetRequiredService<TokenService>().CreateAccessToken(m.User!, m);
        http[c] = factory.CreateClient();
        http[c].DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token[c]);
    }

    private async Task Db(Guid ws, Func<AppDbContext, Task> work)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(ws);
        await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var t = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{r.RequestMessage?.Method} {r.RequestMessage?.RequestUri}: {(int)r.StatusCode} {t}");
        return t.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(t);
    }
    private async Task<string> Text(char who, string url) => await ReadAsync(await http[who].GetAsync(url));

    /// <summary>What an answer says, with zip files (Excel, the workspace export) opened.</summary>
    private static async Task<string> ReadAsync(HttpResponseMessage r)
    {
        var bytes = await r.Content.ReadAsByteArrayAsync();
        if (bytes is not [0x50, 0x4B, ..]) return Encoding.UTF8.GetString(bytes);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var all = new StringBuilder();
        foreach (var e in zip.Entries) { using var s = new StreamReader(e.Open()); all.Append(e.FullName).Append('\n').Append(s.ReadToEnd()).Append('\n'); }
        return all.ToString();
    }

    // ---------- Every route there is ----------

    private sealed record Route(string Method, string Path)
    {
        public bool TakesId => Path.Contains('{');
        public string With(string v) => Regex.Replace(Regex.Replace(Path, @"\{n:int\}", "0"), @"\{[^}]+\}", v);
    }
    private List<Route> Routes() => [.. factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
        .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => new Route(m, "/" + e.RoutePattern.RawText!.Trim('/')))).Distinct()
        .Where(r => r.Path.StartsWith("/api/") && !new[] { "/api/auth/", "/api/platform", "/api/webhooks/", "/api/email/" }.Any(r.Path.StartsWith))];

    /// <summary>Everything a list asks for, so no route stops at a missing field.</summary>
    private static string Query(Guid? one = null) => $"?year={Today.Year}&month={Today.Month}&from={Week.AddDays(-7):yyyy-MM-dd}&to={Week.AddDays(13):yyyy-MM-dd}&weekStart={Week:yyyy-MM-dd}&withLate=true&take=200&sizes=InProgress:500,ToDo:500,Done:500"
        + (one is { } g ? $"&projectId={g}&taskId={g}&conversationId={g}&memberId={g}&assigneeId={g}&label={g}&parentId={g}&around={g}" : "");

    /// <summary>One body with every field any route reads. Others are ignored, so nearly every handler gets as far as looking the thing up.</summary>
    private object Body(Guid x) => new
    {
        name = "New name", title = "New title", text = "Text", body = "Body", q = "mark", question = "What?", note = "Note", reason = "Reason", emoji = "👍", key = "k", city = "Pune", stateCode = "MH", color = "#CDBEFF",
        csv = "Title\nOne\n", on = true, every = "Week", priority = "High", hours = 1, date = Today, startDate = Today.AddDays(200), endDate = Today.AddDays(200), dueDate = Today.AddDays(200), weekStart = Week, alerts = "All", sha256 = "", size = 2,
        projectId = x, taskId = x, memberId = x, memberIds = new[] { x }, assigneeMemberId = x, conversationId = (Guid?)null, code = "123456", url = "https://meet.google.com/abc-defg-hij",
    };

    private async Task<HttpResponseMessage> Call(char who, Route r, string url, Guid body)
    {
        using var req = new HttpRequestMessage(new HttpMethod(r.Method), url);
        if (r.Path.EndsWith("/attachments") || r.Path.Contains("/parts/") || r.Path.EndsWith("/thumb")) req.Content = r.Method == "GET" ? null : new ByteArrayContent("hi"u8.ToArray());
        else if (r.Method != "GET") req.Content = JsonContent.Create(Body(body));
        if (r.Path.Contains("/parts/")) req.Headers.Add("X-Part-Sha256", new string('a', 64));
        return await http[who].SendAsync(req);
    }
    private static string Url(Route r, string v) => r.With(v) + (r.Path.EndsWith("/attachments") && r.Method == "POST" ? "?name=a.txt" : "");

    /// <summary>Every row of every table that mentions one of these, as text. What a request must not have changed.</summary>
    private async Task<SortedSet<string>> RowsAsync(IEnumerable<Guid> about, Guid? inside = null)
    {
        var rows = new SortedSet<string>(StringComparer.Ordinal);
        await Db(wsA, async db =>
        {
            var like = string.Join('|', about);
            foreach (var t in db.Model.GetEntityTypes().Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType)).Select(t => t.GetTableName()!).Distinct())
#pragma warning disable EF1002 // names come from the model
                foreach (var row in await db.Database.SqlQueryRaw<string>($"select '{t} ' || x::text as \"Value\" from \"{t}\" x where x::text ~ {{0}}" + (inside is { } ws ? $" and \"WorkspaceId\" = '{ws}'" : ""), like).ToListAsync()) rows.Add(row);
#pragma warning restore EF1002
        });
        return rows;
    }

    // ---------- The sweep ----------

    /// <summary>Every GET there is, as every kind of person: nothing of the other company, and nothing of the team-only project for people outside it.</summary>
    [Fact]
    public async Task No_page_shows_another_company_or_a_hidden_project()
    {
        // Every switch on and hours open for all: only visibility is left to protect the project.
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Lead = Perm.All.Select(p => p.Key), Member = Perm.All.Select(p => p.Key) } }));
        var gets = Routes().Where(r => r.Method == "GET").ToList();
        var wrong = new List<string>(); var calls = 0;
        async Task Look(char who, string url, bool mustFail, string[] never)
        {
            calls++;
            var res = await http[who].GetAsync(url); var text = await ReadAsync(res);
            if ((int)res.StatusCode >= 500) wrong.Add($"{who} {url}: {(int)res.StatusCode}");
            if (mustFail && res.IsSuccessStatusCode) wrong.Add($"{who} {url} answers {(int)res.StatusCode}: {text[..Math.Min(150, text.Length)]}");
            foreach (var bad in never) if (text.Contains(bad, StringComparison.OrdinalIgnoreCase)) wrong.Add($"{who} {url} shows {bad}: …{text.Substring(Math.Max(0, text.IndexOf(bad, StringComparison.OrdinalIgnoreCase) - 80), Math.Min(160, text.Length - Math.Max(0, text.IndexOf(bad, StringComparison.OrdinalIgnoreCase) - 80)))}");
        }
        string[] fromB = [Foreign, .. foreign.Select(x => x.ToString())], secret = [Hidden, .. closed.Ids.Select(x => x.ToString())];
        string[] ofA = ["Website project", "Omar Owner", Hidden, .. open.Ids.Select(x => x.ToString()), .. closed.Ids.Select(x => x.ToString())];
        // An address that names a thing repeats nothing of it; the id that was asked for may come back only in lists' own filters.
        foreach (var r in gets)
            foreach (var who in "OALJMDPGX")
            {
                var outside = "LPG".Contains(who); var never = who == 'X' ? ofA : outside ? [.. fromB, .. secret] : fromB;
                if (!r.TakesId)
                {
                    foreach (var q in new[] { Query() + "&q=mark", Query() + "&q=mark&by=project&board=true&archived=true&group=new" }) await Look(who, r.Path + q, false, never);
                    {
                    Guid[] some(Space s) => [s.Project, s.Chat, s.Task, s.Message];
                    foreach (var x in who == 'X' ? some(closed) : outside ? some(closed) : [.. some(other).Take(who == 'O' ? 4 : 1)]) await Look(who, r.Path + Query(x) + "&q=mark", false, never);
                }
                }
                // Every id once by the owner, by the other company and by a guest; the roles between them take samples.
                else foreach (var x in who == 'X' ? closed.Ids.Append(id['D']) : who == 'G' ? [.. foreign, .. closed.Ids] : who == 'O' ? foreign : outside ? closed.Ids : other.Ids.Take(3)) await Look(who, r.With(x.ToString()) + Query(), true, never);
            }
        // The marks are really there to be found: people inside see them on many of the same pages.
        foreach (var (who, mark) in new[] { ('J', Hidden), ('X', Foreign) })
        {
            var seen = 0;
            foreach (var r in gets.Where(r => !r.TakesId)) if ((await Text(who, r.Path + Query() + "&q=mark")).Contains(mark)) seen++;
            log.WriteLine($"{who} finds {mark} on {seen} of {gets.Count(r => !r.TakesId)} pages");
            Assert.True(seen >= 12, $"{who} finds {mark} on {seen} pages only");
        }
        log.WriteLine($"{gets.Count} GET routes, {calls} calls");
        Assert.True(gets.Count > 60 && calls > 2000, $"{gets.Count} routes, {calls} calls: the sweep lost its routes.");
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {calls}:\n" + string.Join("\n", wrong.Take(40)));
    }

    /// <summary>
    /// A thing that is hidden, or in another company, answers exactly like one that doesn't exist, on every route that takes an id, and nothing happens to it.
    /// </summary>
    [Fact]
    public async Task Changing_something_hidden_or_foreign_does_nothing_and_answers_as_if_it_were_not_there()
    {
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Lead = Perm.All.Select(p => p.Key), Member = Perm.All.Select(p => p.Key) } }));
        var routes = Routes().Where(r => r.TakesId).ToList();
        var (b, z) = (await RowsAsync([wsB]), await RowsAsync(closed.Ids));
        var wrong = new List<string>(); var calls = 0; var stopped = new List<string>();
        foreach (var (who, ids) in new[] { ('O', foreign.ToArray()), ('P', closed.Ids), ('G', closed.Ids) })
            foreach (var r in routes)
            {
                var nobody = Guid.NewGuid();
                var none = await Call(who, r, Url(r, nobody.ToString()), nobody);
                var said = Regex.Replace(await none.Content.ReadAsStringAsync(), "\"traceId\":\"[^\"]*\"", "");
                if (who == 'O' && (int)none.StatusCode is not (403 or 404)) stopped.Add($"{(int)none.StatusCode} {r.Method} {r.Path}");
                foreach (var x in ids)
                {
                    calls++;
                    var res = await Call(who, r, Url(r, x.ToString()), x);
                    var text = Regex.Replace(await res.Content.ReadAsStringAsync(), "\"traceId\":\"[^\"]*\"", "");
                    if ((int)res.StatusCode >= 500 || res.IsSuccessStatusCode && r.Method != "DELETE" && r.Path != "/api/notifications/{id:guid}/read") wrong.Add($"{who} {r.Method} {r.With(x.ToString())}: {(int)res.StatusCode} {text}");
                    if (res.StatusCode != none.StatusCode || text != said) wrong.Add($"{who} {r.Method} {r.Path} can tell {x} from nothing: {(int)res.StatusCode} {text} / {(int)none.StatusCode} {said}");
                }
            }
        Same(b, await RowsAsync([wsB]), wrong); Same(z, await RowsAsync(closed.Ids), wrong);
        log.WriteLine($"{routes.Count} routes with an id, {calls} calls. Not answered with 403 or 404:\n" + string.Join("\n", stopped));
        Assert.True(calls > 1500, $"{calls} calls");
        Assert.True(wrong.Count == 0, $"{wrong.Count}:\n" + string.Join("\n", wrong.Distinct().Take(40)));
    }
    private static void Same(SortedSet<string> before, SortedSet<string> now, List<string> wrong)
    {
        wrong.AddRange(before.Except(now).Select(x => "gone or changed: " + x)); wrong.AddRange(now.Except(before).Select(x => "new: " + x));
    }

    /// <summary>Ids in a body: the owner of A, who may do everything there, names things of B; P names things of the hidden project.</summary>
    [Fact]
    public async Task Ids_in_a_body_never_reach_into_another_company_or_a_hidden_project()
    {
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Member = Perm.All.Select(p => p.Key) } }));
        var (b, z) = (await RowsAsync([wsB]), await RowsAsync(closed.Ids));
        var wrong = new List<string>();
        Guid Of(string what, Space s) => what switch { "project" => s.Project, "chat" => s.Chat, "task" => s.Task, "message" => s.Message, "file" => s.ChatFile, _ => throw new ArgumentException(what) };
        foreach (var (who, s, ws) in new[] { ('O', other, wsB), ('P', closed, wsA) })
        {
            Guid person = id['Y'], project = Of("project", s), task = Of("task", s), chat = Of("chat", s), message = Of("message", s), file = Of("file", s);
            Guid team = foreign[12], office = foreign[13], label = foreign[15];
            var mine = (await Json(await http[who].PostAsJsonAsync("/api/tasks", new { projectId = open.Project, title = "Mine" }))).GetProperty("id").GetGuid();
            var tries = new List<(string Method, string Url, object Body)>
            {
                ("POST", "/api/tasks", new { projectId = project, title = "x" }), ("POST", "/api/tasks", new { projectId = open.Project, title = "x", parentTaskId = task }), ("POST", "/api/tasks/batch", new { projectId = project, tasks = new[] { new { title = "x" } } }),
                ("PATCH", $"/api/tasks/{mine}", new { parentTaskId = task }), ("POST", $"/api/tasks/{mine}/dependencies/{task}", new { }), ("POST", $"/api/tasks/{task}/dependencies/{mine}", new { }), ("POST", $"/api/tasks/{mine}/move", new { projectId = project }),
                ("POST", "/api/tasks/bulk", new { ids = new[] { mine }, projectId = project }), ("POST", "/api/tasks/bulk", new { ids = new[] { task }, priority = "High" }), ("POST", "/api/tasks/bulk", new { ids = new[] { task }, delete = true }), ("POST", "/api/tasks/bulk", new { ids = new[] { s.Binned }, restore = true }),
                ("POST", "/api/timer/start", new { taskId = task }), ("POST", "/api/time", new { taskId = task, date = Today, hours = 1 }), ("POST", "/api/time", new { projectId = project, date = Today, hours = 1 }),
                ("POST", "/api/uploads", new { name = "a.txt", size = 2, conversationId = chat }), ("POST", "/api/uploads", new { name = "a.txt", size = 2, taskId = task }),
                ("POST", "/api/messages/search", new { q = "mark", chat }), ("POST", "/api/ai/plan", new { projectId = project, text = "x" }), ("POST", "/api/ai/risks", new { projectId = project }),
            };
            var room = (await Json(await http[who].PostAsJsonAsync("/api/conversations/direct", new { memberId = id['J'] }))).GetProperty("id").GetGuid();
            foreach (var o in new object[] { new { body = "x", sharedTaskId = task }, new { body = "x", quoteOf = message }, new { body = "x", forwardOf = message }, new { body = "x", parentMessageId = message }, new { body = "x", attachmentIds = new[] { file } } }) tries.Add(("POST", $"/api/conversations/{room}/messages", o));
            if (who == 'O') tries.AddRange(
            [
                ("POST", "/api/projects", new { name = "x", leadMemberId = person }), ("POST", "/api/projects", new { name = "y", memberIds = new[] { person } }), ("PUT", $"/api/projects/{open.Project}", new { name = "Website project", leadMemberId = person }),
                ("PUT", $"/api/projects/{open.Project}", new { name = "Website project", memberIds = new[] { id['J'], id['D'], id['P'], id['G'], person } }), ("POST", "/api/tasks", new { projectId = open.Project, title = "x", assigneeMemberId = person }), ("PATCH", $"/api/tasks/{mine}", new { assigneeMemberId = person }),
                ("PUT", $"/api/tasks/{mine}/labels", new { ids = new[] { label } }), ("POST", "/api/tasks/bulk", new { ids = new[] { mine }, addLabelId = label }), ("POST", $"/api/tasks/{mine}/comments", new { body = "x", mentionIds = new[] { person } }),
                ("POST", "/api/conversations/direct", new { memberId = person }), ("POST", "/api/conversations/group", new { title = "x", memberIds = new[] { person } }), ("POST", $"/api/conversations/{room}/messages", new { body = "x", mentionIds = new[] { person } }),
                ("POST", "/api/members/invite", new { emails = new[] { "n1@vapt.test" }, reportsToMemberId = person }), ("POST", "/api/members/invite", new { emails = new[] { "n2@vapt.test" }, teamId = team }), ("POST", "/api/members/invite", new { emails = new[] { "n3@vapt.test" }, officeId = office }),
                ("PUT", $"/api/members/{id['D']}", new { reportsToMemberId = person }), ("PUT", $"/api/members/{id['D']}", new { backupApproverMemberId = person }), ("PUT", $"/api/members/{id['D']}", new { teamId = team }), ("PUT", $"/api/members/{id['D']}", new { officeId = office }),
                ("DELETE", $"/api/members/{id['A']}?tasksTo={person}", new { }), ("POST", "/api/teams", new { name = "x", headMemberId = person }), ("POST", "/api/holidays", new { name = "x", date = Today, officeId = office }), ("POST", "/api/holidays/many", new { officeId = office, days = new[] { new { name = "x", date = Today } } }),
                ("POST", "/api/leave", new { type = "Leave", startDate = Today.AddDays(90), endDate = Today.AddDays(90), onBehalfOf = person }), ("POST", "/api/leave/adjust", new { memberId = person, kind = "Paid", days = 1, note = "x" }),
                ("POST", "/api/roles/transfer-ownership", new { memberId = person, confirmName = "Alpha" }), ("POST", "/api/timesheets/remind", new { weekStart = Week, memberIds = new[] { person } }),
            ]);
            foreach (var (method, url, body) in tries)
            {
                using var req = new HttpRequestMessage(new HttpMethod(method), url) { Content = JsonContent.Create(body) };
                var res = await http[who].SendAsync(req); var text = await res.Content.ReadAsStringAsync();
                if ((int)res.StatusCode >= 500) wrong.Add($"{who} {method} {url} {JsonSerializer.Serialize(body)}: {(int)res.StatusCode}");
                foreach (var bad in new[] { Foreign, Hidden }) if (text.Contains(bad)) wrong.Add($"{who} {method} {url} shows {bad}: {text}");
            }
        }
        foreach (var row in await RowsAsync(foreign.Append(wsB), inside: wsA)) wrong.Add("A now points into B: " + row);
        Same(b, await RowsAsync([wsB]), wrong); Same(z, await RowsAsync(closed.Ids), wrong);
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(40)));
    }

    // ---------- After access ends ----------

    private async Task PutOnClosed(string team) => await Json(await http['J'].PutAsJsonAsync($"/api/projects/{closed.Project}", new { name = $"{Hidden} project", goal = $"{Hidden} goal", memberIds = team.Select(c => id[c]) }));

    [Fact]
    public async Task The_notice_about_being_added_goes_when_the_project_is_closed_to_someone()
    {
        await PutOnClosed("JDP"); await PutOnClosed("JD");
        Assert.DoesNotContain(Hidden, await Text('P', "/api/projects"));
        Assert.DoesNotContain(Hidden, await Text('P', "/api/notifications"));
    }

    [Fact]
    public async Task The_notice_that_several_tasks_are_done_goes_too()
    {
        await PutOnClosed("JDP");
        var two = await Json(await http['P'].PostAsJsonAsync("/api/tasks/batch", new { projectId = closed.Project, tasks = new[] { new { title = "One" }, new { title = "Two" } } }));
        await Json(await http['J'].PostAsJsonAsync("/api/tasks/bulk", new { ids = two.EnumerateArray().Select(t => t.GetProperty("id").GetGuid()), status = "Done" }));
        await Db(wsA, db => db.Notifications.Where(n => n.Kind == "project").ExecuteDeleteAsync()); // that one is the test above
        await PutOnClosed("JD");
        Assert.DoesNotContain(Hidden, await Text('P', "/api/notifications"));
    }

    [Fact]
    public async Task A_notice_about_a_deleted_task_in_a_hidden_project_stays_hidden()
    {
        await PutOnClosed("JDP");
        var t = (await Json(await http['J'].PostAsJsonAsync("/api/tasks", new { projectId = closed.Project, title = $"{Hidden} for Pia", assigneeMemberId = id['P'] }))).GetProperty("id").GetGuid();
        await Db(wsA, db => db.Notifications.Where(n => n.Kind == "project").ExecuteDeleteAsync());
        await PutOnClosed("JD");
        Assert.DoesNotContain(Hidden, await Text('P', "/api/notifications")); // holds
        (await http['J'].DeleteAsync($"/api/tasks/{t}")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(Hidden, await Text('P', "/api/notifications"));
    }

    [Fact]
    public async Task A_former_manager_no_longer_reads_about_someones_sick_leave_and_hours()
    {
        await Json(await http['D'].PostAsJsonAsync("/api/leave", new { type = "Sick", startDate = Today.AddDays(20), endDate = Today.AddDays(20) }));
        await Json(await http['D'].PostAsJsonAsync("/api/timesheets/submit", new { weekStart = Week.AddDays(-7) }));
        // While it is theirs to decide: who asks, never why or how much.
        var notes = await Text('M', "/api/notifications");
        Assert.Contains("Dev Worker asked for time off", notes); Assert.Contains("Dev Worker sent their timesheet\"", notes); Assert.DoesNotContain("sick", notes);
        await Json(await http['O'].PutAsJsonAsync($"/api/members/{id['D']}", new { reportsToMemberId = id['A'] }));
        Assert.Contains("Dev Worker", await Text('M', "/api/notifications")); // still the one who was asked
        foreach (var x in (await Json(await http['A'].GetAsync("/api/timesheets/review"))).EnumerateArray()) await Json(await http['A'].PostAsJsonAsync($"/api/timesheets/{x.GetProperty("id").GetGuid()}/approve", new { }));
        await Db(wsA, async db => { foreach (var l in await db.LeaveRequests.Where(l => l.MemberId == id['D']).Select(l => l.Id).ToListAsync()) await Json(await http['A'].PostAsJsonAsync($"/api/leave/{l}/approve", new { })); });
        Assert.DoesNotContain("Dev Worker", await Text('M', "/api/notifications"));
    }

    [Fact]
    public async Task A_manager_stops_seeing_a_project_when_their_person_on_it_has_left()
    {
        Assert.Contains(Hidden, await Text('M', "/api/projects")); // D is on it and reports to M
        (await http['O'].DeleteAsync($"/api/members/{id['D']}")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(Hidden, await Text('M', "/api/projects"));
    }

    [Fact]
    public async Task Someone_invited_back_as_a_guest_does_not_get_their_old_chats_and_projects()
    {
        var group = (await Json(await http['O'].PostAsJsonAsync("/api/conversations/group", new { title = "Pay round", memberIds = new[] { id['A'], id['D'] } }))).GetProperty("id").GetGuid();
        (await http['O'].DeleteAsync($"/api/members/{id['D']}")).EnsureSuccessStatusCode();
        await Json(await http['O'].PostAsJsonAsync($"/api/conversations/{group}/messages", new { body = "Written after they left" }));
        await Json(await http['A'].PostAsJsonAsync("/api/members/invite", new { emails = new[] { "d@vapt.test" }, role = "Guest" }));
        await SignUpAsync("d@vapt.test"); await EnterAsync('D');
        Assert.Contains("\"role\":\"Guest\"", await Text('D', "/api/me"));
        var (projects, chats) = (await Text('D', "/api/projects"), await Text('D', $"/api/conversations/{group}/messages"));
        Assert.DoesNotContain("Written after they left", chats); Assert.DoesNotContain(Hidden, projects); Assert.Equal("[]", projects);
        Assert.DoesNotContain("Pay round", await Text('D', "/api/notifications"));
    }

    [Fact]
    public async Task Leaving_ends_every_membership_but_keeps_the_work_and_the_other_side_of_a_direct_chat()
    {
        var chat = (await Json(await http['O'].PostAsJsonAsync("/api/conversations/direct", new { memberId = id['D'] }))).GetProperty("id").GetGuid();
        await Json(await http['D'].PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "See you" }));
        (await http['O'].DeleteAsync($"/api/members/{id['D']}")).EnsureSuccessStatusCode();
        await Db(wsA, async db =>
        {
            Assert.Equal(0, await db.ProjectMembers.CountAsync(m => m.MemberId == id['D'])); Assert.Equal(0, await db.ConversationMembers.CountAsync(m => m.MemberId == id['D']));
            Assert.Equal(2, await db.TimeEntries.CountAsync(e => e.MemberId == id['D']));
        });
        JsonElement Find(JsonElement all) => all.EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == chat);
        var mine = Find(await Json(await http['O'].GetAsync("/api/conversations")));
        Assert.Equal(("Dev Worker", id['D']), (mine.GetProperty("title").GetString(), mine.GetProperty("otherMemberId").GetGuid()));
        Assert.Contains("See you", await Text('O', $"/api/conversations/{chat}/messages"));
        await Json(await http['O'].PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "Nobody hears this" }));
        // Brought back: a new chat, not the old one.
        await Json(await http['O'].PostAsync($"/api/members/{id['D']}/restore", null)); await SignUpAsync("d@vapt.test"); await EnterAsync('D');
        Assert.DoesNotContain(Hidden, await Text('D', "/api/projects")); Assert.Equal(HttpStatusCode.NotFound, (await http['D'].GetAsync($"/api/conversations/{chat}/messages")).StatusCode);
        Assert.NotEqual(chat, (await Json(await http['O'].PostAsJsonAsync("/api/conversations/direct", new { memberId = id['D'] }))).GetProperty("id").GetGuid());
    }

    // ---------- Live ----------

    private async Task<HubConnection> ConnectAsync(char who)
    {
        var server = factory.Server;
        var hub = new HubConnectionBuilder().WithUrl(new Uri(server.BaseAddress, "/hubs/chat?access_token=" + token[who]), o =>
        {
            o.HttpMessageHandlerFactory = _ => server.CreateHandler();
            o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
        }).Build();
        await hub.StartAsync();
        return hub;
    }

    [Fact]
    public async Task Someone_removed_hears_nothing_more_about_who_is_here()
    {
        await using var hub = await ConnectAsync('P');
        var heard = new System.Collections.Concurrent.ConcurrentQueue<string>();
        hub.On<JsonElement>("presence", x => heard.Enqueue(x.GetRawText()));
        await hub.InvokeAsync("Here", "device-p", true);
        await Task.Delay(3000);
        (await http['O'].DeleteAsync($"/api/members/{id['P']}")).EnsureSuccessStatusCode();
        await Task.Delay(3000); heard.Clear();
        await Json(await http['A'].PutAsJsonAsync("/api/presence/status", new { emoji = "", text = "Interviewing for a new lead" }));
        await using var second = await ConnectAsync('A'); await second.InvokeAsync("Here", "device-a", true);
        await Task.Delay(5000);
        Assert.DoesNotContain(heard, x => x.Contains("Interviewing"));
    }

    [Fact]
    public async Task Someone_taken_out_of_a_chat_can_no_longer_send_into_it()
    {
        var group = (await Json(await http['O'].PostAsJsonAsync("/api/conversations/group", new { title = "Plans", memberIds = new[] { id['A'], id['P'] } }))).GetProperty("id").GetGuid();
        await using var inside = await ConnectAsync('A'); await using var outside = await ConnectAsync('P');
        var (typing, messages) = (0, 0);
        inside.On<JsonElement>("typing", _ => Interlocked.Increment(ref typing)); outside.On<JsonElement>("message", _ => Interlocked.Increment(ref messages));
        await inside.InvokeAsync("Join", group); await outside.InvokeAsync("Join", group);
        (await http['O'].DeleteAsync($"/api/conversations/{group}/members/{id['P']}")).EnsureSuccessStatusCode();
        await outside.InvokeAsync("Typing", group);
        await Json(await http['O'].PostAsJsonAsync($"/api/conversations/{group}/messages", new { body = "Now without Pia" }));
        await Task.Delay(1500);
        Assert.Equal(0, messages); // holds: nothing is received any more
        Assert.Equal(0, typing);
    }

    // ---------- Between companies ----------

    /// <summary>Also in the sign-in review. The name comes from the person's account, which other companies fill.</summary>
    [Fact]
    public async Task Inviting_an_address_does_not_give_away_the_name_kept_by_another_company()
    {
        var res = await http['O'].PostAsJsonAsync("/api/members/invite", new { emails = new[] { "y@vapt.test" } });
        Assert.DoesNotContain(Foreign, await res.Content.ReadAsStringAsync());
        var row = Assert.Single(res.Content.ReadFromJsonAsync<JsonElement>().Result.EnumerateArray());
        Assert.Equal(["id", "email", "role"], row.EnumerateObject().Select(p => p.Name));
        // Nor anywhere else until they join, whoever looks.
        await Json(await http['J'].PatchAsJsonAsync($"/api/tasks/{open.Task}", new { assigneeMemberId = row.GetProperty("id").GetGuid() }));
        foreach (var url in new[] { "/api/members", "/api/search?q=Yusuf", "/api/search?q=y@vapt", "/api/tasks/groups?by=person", "/api/tasks/export.csv", "/api/presence", "/api/conversations" })
            foreach (var who in "OG") { var text = await Text(who, url); Assert.False(text.Contains(Foreign), $"{who} {url}: {text}"); if (who == 'G') Assert.DoesNotContain("y@vapt.test", text); }
        Assert.Contains("\"name\":\"y@vapt.test\"", await Text('O', "/api/members")); Assert.Contains(Member.NotJoined, await Text('G', "/api/members"));
        // Taken back before they came: still only the address.
        (await http['O'].DeleteAsync($"/api/members/{row.GetProperty("id").GetGuid()}")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(Foreign, await Text('O', "/api/members/former")); Assert.DoesNotContain(Foreign, await Text('O', "/api/audit"));
    }

    [Fact]
    public async Task What_we_write_down_when_pausing_a_company_is_not_shown_to_it()
    {
        var (_, boss) = await SignUpAsync("platform@vapt.test", "Platform", "Platform");
        id['Z'] = boss; await EnterAsync('Z');
        await Json(await http['Z'].PostAsJsonAsync($"/api/platform/workspaces/{wsA}/suspend", new { reason = "Looks like fraud, see case 12" }));
        await Json(await http['Z'].PostAsync($"/api/platform/workspaces/{wsA}/reactivate", null));
        Assert.DoesNotContain("fraud", await Text('O', "/api/audit"));
    }

    [Fact]
    public async Task The_owners_panel_returns_nothing_customers_wrote()
    {
        var (_, boss) = await SignUpAsync("platform@vapt.test", "Platform", "Platform");
        id['Z'] = boss; await EnterAsync('Z');
        foreach (var url in new[] { "overview", "workspaces", $"workspaces/{wsA}", $"workspaces/{wsB}", "users", "payments", "payments.csv", "privacy-requests", "settings", "audit", "meet" })
        {
            var text = await Text('Z', "/api/platform/" + url);
            foreach (var bad in new[] { "Website", Hidden, $"{Foreign} project", $"{Foreign} goal", $"{Foreign} late", $"{Foreign} chat", $"{Foreign} message", "+91900" }) Assert.False(text.Contains(bad), $"{url} shows {bad}");
        }
        foreach (var url in new[] { "overview", "workspaces", $"workspaces/{wsB}", "users", "payments", "audit", "settings" }) Assert.Equal(HttpStatusCode.NotFound, (await http['O'].GetAsync("/api/platform/" + url)).StatusCode);
    }

    // ---------- Roles ----------

    /// <summary>The hours setting is kept from people with the settings switch for this very reason; the org chart opens the same door.</summary>
    [Fact]
    public async Task A_lead_who_manages_people_cannot_open_a_hidden_project_by_becoming_someones_manager()
    {
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Lead = Perm.For(new Workspace { Name = "" }, MemberRole.Lead).Append(Perm.ManagePeople) } }));
        Assert.DoesNotContain(Hidden, await Text('L', "/api/projects"));
        await http['L'].PutAsJsonAsync($"/api/members/{id['D']}", new { reportsToMemberId = id['L'] });
        Assert.DoesNotContain(Hidden, await Text('L', "/api/projects"));
        Assert.Equal(HttpStatusCode.Forbidden, (await http['L'].GetAsync($"/api/time/week?memberId={id['D']}")).StatusCode);
    }

    [Fact]
    public async Task A_manager_who_corrects_a_job_title_does_not_get_the_phone_number()
    {
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { managersEditTeam = true }));
        Assert.DoesNotContain($"+9190000000{(int)'D'}", await Text('M', "/api/members"));
        var res = await http['M'].PutAsJsonAsync($"/api/members/{id['D']}", new { title = "Engineer" });
        res.EnsureSuccessStatusCode();
        Assert.DoesNotContain($"+9190000000{(int)'D'}", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Two_owners_who_demote_each_other_at_once_leave_one_owner()
    {
        for (var i = 0; i < 25; i++)
        {
            await Db(wsA, db => db.Members.Where(m => m.Id == id['O'] || m.Id == id['A']).ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, MemberRole.Owner)));
            await Task.WhenAll(http['O'].PutAsJsonAsync($"/api/members/{id['A']}", new { role = "Member" }), http['A'].PutAsJsonAsync($"/api/members/{id['O']}", new { role = "Member" }));
            await Db(wsA, async db => Assert.True(await db.Members.AnyAsync(m => m.Role == MemberRole.Owner), $"No owner is left after try {i + 1}."));
        }
    }

    [Fact]
    public async Task Owners_who_remove_or_replace_each_other_at_once_leave_one_owner_who_is_here()
    {
        for (var i = 0; i < 12; i++)
        {
            await Db(wsA, db => db.Members.Where(m => m.Id == id['O'] || m.Id == id['A']).ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, MemberRole.Owner).SetProperty(m => m.Status, MemberStatus.Active)));
            await Task.WhenAll(http['O'].DeleteAsync($"/api/members/{id['A']}"), i % 2 == 0 ? http['A'].DeleteAsync($"/api/members/{id['O']}") : http['A'].PutAsJsonAsync($"/api/members/{id['O']}", new { role = "Guest" }));
            await Db(wsA, async db => Assert.Equal(1, await db.Members.CountAsync(m => m.Role == MemberRole.Owner && m.Status == MemberStatus.Active)));
        }
    }

    [Fact]
    public async Task A_lead_who_manages_people_arranges_others_but_not_what_they_themselves_get_to_see()
    {
        await Json(await http['O'].PutAsJsonAsync("/api/roles", new { roles = new { Lead = Perm.For(new Workspace { Name = "" }, MemberRole.Lead).Append(Perm.ManagePeople).Append(Perm.Invite) } }));
        await Json(await http['O'].PutAsJsonAsync($"/api/members/{id['P']}", new { reportsToMemberId = id['L'] }));
        await Json(await http['O'].PutAsJsonAsync($"/api/members/{id['L']}", new { reportsToMemberId = id['M'] }));
        async Task Is(HttpStatusCode want, Task<HttpResponseMessage> call) { var r = await call; Assert.True(want == r.StatusCode, $"{r.RequestMessage!.RequestUri}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}"); }
        await Is(HttpStatusCode.Forbidden, http['L'].PutAsJsonAsync($"/api/members/{id['D']}", new { reportsToMemberId = id['P'] })); // someone in their own line
        await Is(HttpStatusCode.Forbidden, http['L'].PutAsJsonAsync($"/api/members/{id['D']}", new { backupApproverMemberId = id['L'] }));
        await Is(HttpStatusCode.Forbidden, http['L'].PutAsJsonAsync($"/api/members/{id['L']}", new { reportsToMemberId = id['O'] })); // themselves
        await Is(HttpStatusCode.Forbidden, http['L'].PutAsJsonAsync($"/api/members/{id['L']}", new { clearManager = true }));
        await Is(HttpStatusCode.Forbidden, http['L'].PutAsJsonAsync($"/api/members/{id['M']}", new { reportsToMemberId = id['J'] })); // who they report to
        await Is(HttpStatusCode.Forbidden, http['L'].PostAsJsonAsync("/api/members/invite", new { emails = new[] { "new@vapt.test" }, reportsToMemberId = id['L'] }));
        await Is(HttpStatusCode.OK, http['L'].PutAsJsonAsync($"/api/members/{id['D']}", new { reportsToMemberId = id['J'], title = "Engineer" }));
        await Is(HttpStatusCode.OK, http['L'].PutAsJsonAsync($"/api/members/{id['P']}", new { reportsToMemberId = id['L'], title = "Same manager" })); // sent back unchanged
        await Is(HttpStatusCode.OK, http['L'].PostAsJsonAsync("/api/members/invite", new { emails = new[] { "new@vapt.test" }, reportsToMemberId = id['J'] }));
        await Is(HttpStatusCode.OK, http['A'].PutAsJsonAsync($"/api/members/{id['D']}", new { reportsToMemberId = id['A'] }));
    }

    [Fact]
    public async Task A_task_leaves_a_team_only_project_only_with_someone_who_runs_it_and_its_notices_go_along()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await http['D'].PostAsJsonAsync($"/api/tasks/{closed.Task}/move", new { projectId = open.Project })).StatusCode);
        Assert.Contains("NOT_ALLOWED", await (await http['D'].PostAsJsonAsync("/api/tasks/bulk", new { ids = new[] { closed.Task }, projectId = open.Project })).Content.ReadAsStringAsync());
        var t = (await Json(await http['J'].PostAsJsonAsync("/api/tasks", new { projectId = open.Project, title = "Travels", assigneeMemberId = id['P'] }))).GetProperty("id").GetGuid();
        Assert.Contains("Travels", await Text('P', "/api/notifications"));
        await Json(await http['J'].PostAsJsonAsync($"/api/tasks/{t}/move", new { projectId = closed.Project }));
        await PutOnClosed("JD");
        Assert.DoesNotContain("Travels", await Text('P', "/api/notifications"));
        await Json(await http['J'].PostAsJsonAsync($"/api/tasks/{t}/move", new { projectId = open.Project }));
        Assert.Contains("Travels", await Text('P', "/api/notifications"));
    }

    // ---------- What guests, and people who may not see hours, are told ----------

    [Fact]
    public async Task Hours_that_only_admins_may_see_are_not_on_the_task_and_the_project()
    {
        var ws = await Json(await http['O'].GetAsync("/api/workspace"));
        var set = ws.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value); set["hoursVisibility"] = "AdminsOnly";
        await Json(await http['O'].PutAsJsonAsync("/api/workspace", set));
        foreach (var who in "PG") // all 1.5 hours on the only assignee's task are D's
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await http[who].GetAsync($"/api/time/week?memberId={id['D']}")).StatusCode);
            Assert.DoesNotContain("\"loggedHours\":1.5", await Text(who, $"/api/tasks/{open.Task}"));
            Assert.DoesNotContain("\"loggedHours\":1.5", await Text(who, "/api/projects"));
        }
    }

    [Fact]
    public async Task A_guest_is_not_told_how_many_people_in_the_company_owe_a_timesheet() =>
        Assert.DoesNotContain("timesheet", (await Json(await http['G'].GetAsync("/api/dashboard"))).GetProperty("summary").GetRawText());

    [Fact]
    public async Task A_guest_sees_only_labels_that_are_on_their_projects()
    {
        var label = (await Json(await http['J'].PostAsJsonAsync("/api/labels", new { name = $"{Hidden} client" }))).GetProperty("id").GetGuid();
        await Json(await http['J'].PutAsJsonAsync($"/api/tasks/{closed.Task}/labels", new { ids = new[] { label } }));
        Assert.DoesNotContain(Hidden, await Text('G', "/api/labels"));
    }

    [Fact]
    public async Task A_guest_gets_no_leave_rules_no_budget_and_no_company_totals()
    {
        await Db(wsA, db => db.Projects.ExecuteUpdateAsync(s => s.SetProperty(p => p.HoursBudget, 777)));
        Assert.Equal(HttpStatusCode.Forbidden, (await http['G'].GetAsync("/api/leave/rules")).StatusCode);
        Assert.DoesNotContain("777", await Text('G', "/api/projects")); Assert.Contains("777", await Text('P', "/api/projects"));
        var space = await Json(await http['G'].GetAsync("/api/files/space"));
        foreach (var f in new[] { "used", "files", "quota" }) Assert.Equal(JsonValueKind.Null, space.GetProperty(f).ValueKind);
        Assert.True(space.GetProperty("maxFile").GetInt64() > 0);
    }

    // ---------- The last line of defence ----------

    [Fact]
    public async Task Without_a_company_nothing_is_read_and_a_foreign_row_is_not_saved()
    {
        await Db(Guid.Empty, async db => { Assert.Equal(0, await db.Projects.CountAsync()); Assert.Equal(0, await db.Messages.CountAsync()); Assert.Equal(0, await db.Members.CountAsync()); });
        await Db(wsA, async db =>
        {
            db.Teams.Add(new Team { Name = "x", WorkspaceId = wsB });
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        });
    }

    /// <summary>Nothing in the app saves this way today; the guard should not depend on that.</summary>
    [Fact]
    public async Task The_save_guard_also_covers_the_other_way_of_saving() =>
        await Db(wsA, db =>
        {
            db.Teams.Add(new Team { Name = "x", WorkspaceId = wsB });
            Assert.Throws<InvalidOperationException>(() => { db.SaveChanges(); });
            return Task.CompletedTask;
        });

    /// <summary>The guard looks at the row, not at what it points to, and the database has no rule either.</summary>
    [Fact]
    public async Task The_database_refuses_a_team_member_from_another_company() =>
        await Db(wsA, async db =>
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = open.Project, MemberId = id['Y'] });
            await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());
        });

    /// <summary>Down and up again over rows like those from before: notices learn what they are about, and a row that points into another company stops it.</summary>
    [Fact]
    public async Task The_migration_fills_old_notices_and_stops_at_a_row_that_points_into_another_company()
    {
        const string before = "20261224045140_SecContent";
        await Db(wsA, async db =>
        {
            void Old(char to, string kind, string title, string link) => db.Notifications.Add(new Notification { RecipientMemberId = id[to], Kind = kind, Title = title, Link = link });
            Old('P', "project", $"added to {Hidden}", $"/board?project={closed.Project}"); Old('P', "assigned", $"gone {Hidden}", $"/tasks/{Guid.NewGuid()}"); Old('P', "assigned", "Kept one", $"/tasks/{open.Task}");
            Old('P', "message", "Kept chat", $"/messages?c={open.Chat}"); Old('P', "mention", $"in {Hidden}", $"/messages?c={closed.Chat}");
            Old('M', "approve-leave", "Dev Worker asked for sick leave", "/leave"); Old('L', "approve-leave", "Dev Worker asked for sick leave", "/leave");
            db.LeaveRequests.Add(new LeaveRequest { MemberId = id['D'], StartDate = Today, EndDate = Today });
            await db.SaveChangesAsync();
        });
        async Task Migrate(string? to) => await Db(wsA, db => db.GetInfrastructure().GetRequiredService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(to));
        await Migrate(before);
        await Db(wsA, db => db.Database.ExecuteSqlAsync($"""insert into "ProjectMembers" ("ProjectId", "MemberId", "WorkspaceId") values ({open.Project}, {id['Y']}, {wsA})"""));
        var stopped = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Migrate(null));
        Assert.Contains("ProjectMembers.MemberId: 1", stopped.MessageText);
        await Db(wsA, db => db.Database.ExecuteSqlAsync($"""delete from "ProjectMembers" where "MemberId" = {id['Y']}"""));
        await Migrate(null);
        var p = await Text('P', "/api/notifications");
        Assert.Contains("Kept one", p); Assert.Contains("Kept chat", p); Assert.DoesNotContain(Hidden, p);
        var m = await Text('M', "/api/notifications"); Assert.Contains("Dev Worker asked for time off", m); Assert.DoesNotContain("sick", m);
        Assert.DoesNotContain("Dev Worker", await Text('L', "/api/notifications"));
    }

    /// <summary>A new column that points at a person, project, task or chat belongs in the list of the database's own rules, or in the list of exceptions.</summary>
    [Fact]
    public async Task Every_column_that_points_at_something_of_the_company_has_a_rule_in_the_database() => await Db(wsA, async db =>
    {
        string[] free = ["Messages.SharedTaskId", "Notifications.ProjectId", "Notifications.TaskId", "Notifications.ConversationId", "Notifications.AboutMemberId", "ErasureRequests.MemberId", "TaskEvents.MemberId"];
        var has = (await db.Database.SqlQueryRaw<string>("select conrelid::regclass::text || '.' || conname as \"Value\" from pg_constraint where conname like '%_same_workspace'").ToListAsync()).Select(x => Regex.Match(x, @"FK_(\w+?)_(\w+)_same_workspace") is var m ? $"{m.Groups[1].Value}.{m.Groups[2].Value}" : "").ToHashSet();
        var all = db.Model.GetEntityTypes().Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType)).SelectMany(t => t.GetProperties().Where(x => Regex.IsMatch(x.Name, "(MemberId|ProjectId|TaskId|ConversationId)$")).Select(x => $"{t.GetTableName()}.{x.GetColumnName()}"));
        Assert.Empty(all.Except(has).Except(free));
    });
}
