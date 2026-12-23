using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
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
using ProjectTracker.Api.Services.Files;

namespace ProjectTracker.Tests;

/// <summary>Sending files in parts, the check before anyone else sees them, reading them back, and who may do what.</summary>
public sealed class FileTests(ApiFactory baseFactory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const int Part = FileVault.PartBytes;
    private readonly FakeScanner _scanner = new();
    private readonly FakeInspector _rules = new();
    private WebApplicationFactory<Program> _app = null!;

    /// <summary>The verdict comes from words in the file, so these tests don't depend on the real inspector's rules.</summary>
    private sealed class FakeInspector : IFileInspector
    {
        public TaskCompletionSource? Hold; public FilePolicy? Asked; public Func<string, FileVerdict>? Says;
        public async Task<FileCheck> InspectAsync(Stream s, string name, long size, FilePolicy policy, CancellationToken ct)
        {
            Asked = policy;
            if (Hold is { } h) await h.Task;
            var head = new byte[64]; await s.ReadAtLeastAsync(head, 64, false, ct);
            // Jumps about like a zip reader does.
            Assert.Equal(size, s.Length); s.Seek(-1, SeekOrigin.End); Assert.Equal(1, s.Read(new byte[8], 0, 8));
            var t = Encoding.ASCII.GetString(head);
            var v = t.StartsWith("BAD") ? FileVerdict.Blocked : t.StartsWith("ODD") ? FileVerdict.Careful : FileVerdict.Clean;
            v = Says?.Invoke(name) ?? v;
            return new(v, v == FileVerdict.Clean ? "ok" : "test", v == FileVerdict.Clean ? "" : "Told by the test.", "text/plain", "rules", DateTimeOffset.UtcNow);
        }
    }
    private sealed class FakeScanner : IVirusScanner
    {
        public bool Configured { get; set; }
        public FileVerdict Says = FileVerdict.Clean;
        public int Asked; public byte[]? Sha;
        public async Task<FileCheck> ScanAsync(Stream content, long size, CancellationToken ct)
        {
            Asked++;
            if (Says == FileVerdict.Unknown) throw new HttpRequestException("asleep");
            Sha = await SHA256.HashDataAsync(content, ct);
            return new(Says, Says == FileVerdict.Blocked ? "virus" : "ok", Says == FileVerdict.Blocked ? "A virus was found." : "", "", "clamav 1", DateTimeOffset.UtcNow);
        }
    }

    public async Task InitializeAsync()
    {
        await baseFactory.ResetDatabaseAsync();
        _app = baseFactory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Files:WorkspaceQuotaMb", "60"); b.UseSetting("Files:ScanWaitSeconds", "0");
            b.UseSetting("RateLimits:FilePartsPerMinute", "5000"); b.UseSetting("RateLimits:FilesPerMinute", "5000"); b.UseSetting("RateLimits:RequestsPerMinute", "50000");
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<IVirusScanner>(); s.AddSingleton<IVirusScanner>(_scanner);
                s.RemoveAll<IFileInspector>(); s.AddSingleton<IFileInspector>(_rules);
            });
        });
    }
    public async Task DisposeAsync() => await _app.DisposeAsync();

    // ---------- Helpers ----------
    private sealed record Person(HttpClient Http, Guid Member);
    private async Task<Person> SignIn(string email, string name, string? workspace = null)
    {
        var c = _app.CreateClient();
        (await c.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var b = await Ok(c.PostAsJsonAsync("/api/auth/verify", new { email, code = await baseFactory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", b.GetProperty("accessToken").GetString());
        return new(c, b.GetProperty("me").GetProperty("memberId").GetGuid());
    }
    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> call)
    {
        var res = await call;
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
    private async Task<(Person Own, Person B, Person Out, Guid Chat, Guid Task, Guid Project)> Team()
    {
        var own = await SignIn("own@files.test", "Asha Rao", "Files");
        foreach (var e in new[] { "b@files.test", "c@files.test" }) await Ok(own.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { e }, role = "Member" }));
        var b = await SignIn("b@files.test", "Bala Iyer"); var c = await SignIn("c@files.test", "Chitra Das");
        var chat = (await Ok(own.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = b.Member }))).GetProperty("id").GetGuid();
        var project = (await Ok(own.Http.PostAsJsonAsync("/api/projects", new { name = "Bills", memberIds = new[] { b.Member } }))).GetProperty("id").GetGuid();
        var task = (await Ok(own.Http.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Collect bills" }))).GetProperty("id").GetGuid();
        return (own, b, c, chat, task, project);
    }
    private static string Hex(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    private static string Whole(byte[] data) => Hex([.. data.Chunk(Part).SelectMany(SHA256.HashData)]);
    private static byte[] Bytes(int n, string start = "") { var d = new byte[n]; Random.Shared.NextBytes(d); Encoding.ASCII.GetBytes(start.PadRight(4)).CopyTo(d, 0); return d; }
    private static Task<HttpResponseMessage> Start(Person p, object target, long size, string name = "plan.bin")
    {
        var body = JsonSerializer.SerializeToNode(target)!; body["name"] = name; body["size"] = size;
        return p.Http.PostAsync("/api/uploads", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
    }
    private static Task<HttpResponseMessage> Put(Person p, Guid id, int n, byte[] data, string? sha = null)
    {
        var m = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{id}/parts/{n}") { Content = new ByteArrayContent(data) };
        m.Headers.Add("X-Part-Sha256", sha ?? Hex(data));
        return p.Http.SendAsync(m);
    }
    private static async Task<(Guid Id, JsonElement File)> Send(Person p, object target, byte[] data, string name = "plan.bin")
    {
        var id = (await Ok(Start(p, target, data.Length, name))).GetProperty("id").GetGuid();
        var n = 0;
        foreach (var part in data.Chunk(Part)) await Ok(Put(p, id, n++, part));
        return (id, await Ok(p.Http.PostAsJsonAsync($"/api/uploads/{id}/finish", new { sha256 = Whole(data) })));
    }
    private static Task<JsonElement> Say(Person p, Guid chat, params Guid[] files) => Ok(p.Http.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "", attachmentIds = files }));
    private static async Task<HttpStatusCode> Status(Person p, string path) => (await p.Http.GetAsync(path)).StatusCode;
    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> read) { using var s = _app.Services.CreateScope(); return await read(s.ServiceProvider.GetRequiredService<AppDbContext>()); }
    private FileSweeper Sweeper() => ActivatorUtilities.CreateInstance<FileSweeper>(_app.Services, NullLogger<FileSweeper>.Instance);
    private async Task<int> StoredBytes(Guid id)
    {
        var a = await Db(db => db.Attachments.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id));
        var root = Path.Combine(Path.GetTempPath(), "project-tracker-files", a is null ? "none" : FileVault.Folder(a));
        return Directory.Exists(root) ? Directory.GetFiles(root).Length : 0;
    }

    // ---------- Sending ----------
    [Fact]
    public async Task A_big_file_goes_up_in_parts_continues_after_a_break_and_comes_down_in_ranges()
    {
        var (own, b, outsider, chat, _, _) = await Team();
        var data = Bytes(2 * Part + 70_001, "OK");
        var id = (await Ok(Start(own, new { conversationId = chat }, data.Length))).GetProperty("id").GetGuid();
        await Ok(Put(own, id, 2, data[(2 * Part)..])); // any order
        await Ok(Put(own, id, 0, data[..Part]));
        Assert.Equal(HttpStatusCode.Conflict, (await own.Http.PostAsJsonAsync($"/api/uploads/{id}/finish", new { sha256 = Whole(data) })).StatusCode);

        var have = (await Ok(own.Http.GetAsync($"/api/uploads/{id}"))).GetProperty("have");
        Assert.Equal(Hex(data[..Part]), have.GetProperty("0").GetString());
        Assert.False(have.TryGetProperty("1", out _));

        // Wrong size, damaged on the way, no such part, someone else.
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(own, id, 1, data[..100])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(own, id, 1, data[Part..(2 * Part)], Hex([1]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(own, id, 3, [1])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(b, id, 1, data[Part..(2 * Part)])).StatusCode);
        Assert.Equal(2, await StoredBytes(id)); // what was refused was not kept
        await Ok(Put(own, id, 1, Bytes(Part))); await Ok(Put(own, id, 1, data[Part..(2 * Part)])); // sent again: the later one counts
        Assert.Equal(HttpStatusCode.Conflict, (await own.Http.PostAsJsonAsync($"/api/uploads/{id}/finish", new { sha256 = Hex([1]) })).StatusCode);
        Assert.Equal("Ready", (await Ok(own.Http.PostAsJsonAsync($"/api/uploads/{id}/finish", new { sha256 = Whole(data) }))).GetProperty("state").GetString());
        // Nothing can be changed after the check.
        Assert.Equal(HttpStatusCode.Conflict, (await Put(own, id, 1, data[Part..(2 * Part)])).StatusCode);
        Assert.Equal(3, await StoredBytes(id));

        Assert.Equal(HttpStatusCode.NotFound, await Status(b, $"/api/attachments/{id}")); // not sent yet
        await Say(own, chat, id);
        Assert.Equal(HttpStatusCode.NotFound, await Status(outsider, $"/api/attachments/{id}"));
        Assert.Equal(data, await b.Http.GetByteArrayAsync($"/api/attachments/{id}"));
        foreach (var (range, from, to) in new[] { ("0-0", 0, 1), ($"{Part - 5}-{Part + 4}", Part - 5, Part + 5), ($"{2 * Part + 65530}-", 2 * Part + 65530, data.Length), ("-10", data.Length - 10, data.Length), ("65536-131071", 65536, 131072), ("100-99999999", 100, data.Length) })
        {
            var m = new HttpRequestMessage(HttpMethod.Get, $"/api/attachments/{id}"); m.Headers.TryAddWithoutValidation("Range", "bytes=" + range);
            var r = await b.Http.SendAsync(m);
            Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
            Assert.Equal($"bytes {from}-{to - 1}/{data.Length}", r.Content.Headers.ContentRange!.ToString());
            Assert.Equal(data[from..to], await r.Content.ReadAsByteArrayAsync());
        }
        var past = new HttpRequestMessage(HttpMethod.Get, $"/api/attachments/{id}"); past.Headers.TryAddWithoutValidation("Range", $"bytes={data.Length}-");
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await b.Http.SendAsync(past)).StatusCode);
    }

    [Fact]
    public async Task Limits_on_size_space_and_unfinished_files()
    {
        var (own, _, outsider, chat, task, _) = await Team();
        const long mb = 1024 * 1024;
        Assert.Contains("99 MB", await (await Start(own, new { conversationId = chat }, 99 * mb + 1)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(own, new { conversationId = chat }, 0)).StatusCode);
        Assert.Contains("out of file space", await (await Start(own, new { conversationId = chat }, 61 * mb)).Content.ReadAsStringAsync()); // the test's workspace has 60 MB
        // Chat and task files share it, started ones included; cancelling gives it back.
        var first = (await Ok(Start(own, new { taskId = task }, 40 * mb))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(own, new { conversationId = chat }, 40 * mb)).StatusCode);
        Assert.Equal(40 * mb, (await Ok(own.Http.GetAsync("/api/files/space"))).GetProperty("used").GetInt64());
        await Ok(own.Http.DeleteAsync($"/api/uploads/{first}"));
        await Ok(Start(own, new { conversationId = chat }, 40 * mb));
        // Somewhere it doesn't belong, or two places at once.
        Assert.Equal(HttpStatusCode.NotFound, (await Start(outsider, new { conversationId = chat }, 10)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Start(own, new { conversationId = chat, taskId = task }, 10)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Start(own, new { }, 10)).StatusCode);
        for (var i = 1; i < 20; i++) await Ok(Start(own, new { conversationId = chat }, 10));
        Assert.Contains("unfinished", await (await Start(own, new { conversationId = chat }, 10)).Content.ReadAsStringAsync());

        // After a day nobody comes back for them.
        await Db(db => db.Attachments.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25))));
        await Sweeper().RunOnceAsync(default);
        Assert.Equal(0, await Db(db => db.Attachments.IgnoreQueryFilters().CountAsync()));
    }

    // ---------- The check ----------
    [Fact]
    public async Task Nobody_but_the_sender_opens_a_file_before_the_check_and_a_bad_one_is_erased()
    {
        var (own, b, _, chat, _, _) = await Team();
        _rules.Hold = new();
        var (id, file) = await Send(own, new { conversationId = chat }, Bytes(1000, "BAD"));
        Assert.Equal("Checking", file.GetProperty("state").GetString());
        await Say(own, chat, id);
        Assert.Equal(HttpStatusCode.Conflict, await Status(b, $"/api/attachments/{id}"));
        Assert.Equal(HttpStatusCode.OK, await Status(own, $"/api/attachments/{id}"));
        _rules.Hold.SetResult(); _rules.Hold = null;
        await _app.Services.GetRequiredService<FileChecker>().CheckAsync(Guid.Empty, id); // joins the running one

        var shown = (await Ok(b.Http.GetAsync($"/api/conversations/{chat}/messages")))[0].GetProperty("attachments")[0];
        Assert.Equal("Blocked", shown.GetProperty("state").GetString());
        Assert.Equal("Told by the test.", shown.GetProperty("note").GetString());
        Assert.Equal(HttpStatusCode.Gone, await Status(own, $"/api/attachments/{id}"));
        Assert.Equal(0, await StoredBytes(id));
        Assert.Equal(0, (await Ok(own.Http.GetAsync("/api/files/space"))).GetProperty("used").GetInt64());
        var log = await Db(db => db.AuditLogs.SingleAsync(l => l.Action == "file.blocked"));
        Assert.DoesNotContain("plan", log.Details);
        Assert.Equal(1, await Db(db => db.Notifications.IgnoreQueryFilters().CountAsync(n => n.Kind == "file" && n.RecipientMemberId == own.Member)));

        // Blocked before the message was sent: it can't be sent at all.
        var (again, state) = await Send(own, new { conversationId = chat }, Bytes(1000, "BAD"));
        Assert.Equal("Blocked", state.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await own.Http.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "", attachmentIds = new[] { again } })).StatusCode);
        Assert.Equal("Careful", (await Send(own, new { conversationId = chat }, Bytes(1000, "ODD"))).File.GetProperty("state").GetString());
    }

    [Fact]
    public async Task The_antivirus_engine_is_asked_and_asked_again_when_it_was_away()
    {
        var (own, b, _, chat, _, _) = await Team();
        _scanner.Configured = true;
        var data = Bytes(Part + 1000, "OK");
        var (seen, ok) = await Send(own, new { conversationId = chat }, data);
        Assert.False(ok.GetProperty("rulesOnly").GetBoolean());
        Assert.Equal(SHA256.HashData(data), _scanner.Sha); // it got the whole readable file

        _scanner.Says = FileVerdict.Blocked;
        Assert.Equal("Blocked", (await Send(own, new { conversationId = chat }, data)).File.GetProperty("state").GetString());

        // Away: the file isn't lost, our rules decide, and it says so.
        _scanner.Says = FileVerdict.Unknown;
        var (id, file) = await Send(own, new { conversationId = chat }, data);
        Assert.Equal("Ready", file.GetProperty("state").GetString());
        Assert.True(file.GetProperty("rulesOnly").GetBoolean());
        await Say(own, chat, id, seen);
        // Back again: the next round finds what the rules missed. The one it already saw is left alone.
        _scanner.Says = FileVerdict.Blocked; _scanner.Asked = 0;
        await Sweeper().RunOnceAsync(default);
        Assert.Equal(1, _scanner.Asked);
        Assert.Equal(HttpStatusCode.Gone, await Status(b, $"/api/attachments/{id}"));
        Assert.Equal(HttpStatusCode.OK, await Status(b, $"/api/attachments/{seen}"));
        Assert.Equal(1, _scanner.Asked);
        // A day later a download has it looked at once more.
        await Db(db => db.Attachments.IgnoreQueryFilters().Where(x => x.Id == seen).ExecuteUpdateAsync(s => s.SetProperty(a => a.CheckedAt, DateTimeOffset.UtcNow.AddDays(-2))));
        Assert.Equal(HttpStatusCode.OK, await Status(b, $"/api/attachments/{seen}"));
        await _app.Services.GetRequiredService<FileChecker>().CheckAsync(Guid.Empty, seen);
        Assert.Equal(HttpStatusCode.Gone, await Status(b, $"/api/attachments/{seen}"));
    }

    [Fact]
    public async Task Files_from_before_the_checks_are_looked_at_and_only_a_virus_takes_one_away()
    {
        var (own, b, _, chat, _, _) = await Team();
        var (fine, _) = await Send(own, new { conversationId = chat }, Bytes(500, "OK"), "photo.jpg"); var (risky, _) = await Send(own, new { conversationId = chat }, Bytes(500, "OK"), "setup.bin");
        await Say(own, chat, fine); await Say(own, chat, risky);
        await Db(db => db.Attachments.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(a => a.CheckedBy, "")));
        _rules.Says = name => name == "setup.bin" ? FileVerdict.Blocked : FileVerdict.Clean;
        await Sweeper().RunOnceAsync(default);
        var states = await Db(db => db.Attachments.IgnoreQueryFilters().ToDictionaryAsync(a => a.Id, a => (a.State, a.CheckedBy.Length > 0, a.Size > 0)));
        Assert.Equal((FileState.Ready, true, true), states[fine]); Assert.Equal((FileState.Careful, true, true), states[risky]);
        Assert.Equal(HttpStatusCode.OK, await Status(b, $"/api/attachments/{risky}"));
    }

    [Fact]
    public async Task The_programs_setting_reaches_the_inspector_and_only_admins_change_it()
    {
        var (own, b, _, chat, _, _) = await Team();
        await Send(own, new { conversationId = chat }, Bytes(100, "OK"));
        Assert.Equal(ProgramFiles.NotAllowed, _rules.Asked!.Programs);
        var s = JsonSerializer.SerializeToNode(await Ok(own.Http.GetAsync("/api/workspace")))!; s["programFiles"] = "Warn";
        Assert.Equal(HttpStatusCode.Forbidden, (await b.Http.PutAsJsonAsync("/api/workspace", s)).StatusCode);
        await Ok(own.Http.PutAsJsonAsync("/api/workspace", s));
        await Send(own, new { conversationId = chat }, Bytes(100, "OK"));
        Assert.Equal(ProgramFiles.Warn, _rules.Asked!.Programs);
        s.AsObject().Remove("programFiles"); // an app from before this setting leaves it as it is
        Assert.Equal("Warn", (await Ok(own.Http.PutAsJsonAsync("/api/workspace", s))).GetProperty("programFiles").GetString());
        // Scripts Windows runs on a double-click come down as text.
        var (js, _) = await Send(own, new { conversationId = chat }, Bytes(100, "OK"), "build.JS");
        Assert.Equal("build.JS.txt", (await own.Http.GetAsync($"/api/attachments/{js}")).Content.Headers.ContentDisposition!.FileNameStar);
    }

    [Fact]
    public async Task Previews_have_to_be_plain_small_pictures()
    {
        var (own, b, _, chat, _, _) = await Team();
        byte[] Jpeg(int w = 640, byte[]? after = null) => [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, .. "JFIF\0"u8, .. new byte[9], 0xFF, 0xC0, 0, 17, 8, 1, 0xE0, (byte)(w >> 8), (byte)w, 3, .. new byte[9], 0xFF, 0xDA, 0, 8, .. new byte[6], .. new byte[80], 0xFF, 0, 0xFF, 0xD9, .. after ?? []];
        Assert.True(Thumbs.IsPlainJpeg(Jpeg()));
        Assert.False(Thumbs.IsPlainJpeg(Jpeg(5000)));
        Assert.False(Thumbs.IsPlainJpeg(Jpeg(after: [.. "<script>"u8, 0xFF, 0xD9])));
        Assert.False(Thumbs.IsPlainJpeg([.. "<html>"u8, .. Jpeg()]));

        var data = Bytes(200, "OK");
        var id = (await Ok(Start(own, new { conversationId = chat }, data.Length, "a.png"))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await own.Http.PutAsync($"/api/uploads/{id}/thumb", new ByteArrayContent(Bytes(500)))).StatusCode);
        await Ok(own.Http.PutAsync($"/api/uploads/{id}/thumb", new ByteArrayContent(Jpeg())));
        await Ok(Put(own, id, 0, data));
        Assert.True((await Ok(own.Http.PostAsJsonAsync($"/api/uploads/{id}/finish", new { sha256 = Whole(data) }))).GetProperty("hasThumb").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, await Status(b, $"/api/attachments/{id}/thumb"));
        await Say(own, chat, id);
        Assert.Equal(Jpeg(), await b.Http.GetByteArrayAsync($"/api/attachments/{id}/thumb"));
    }

    // ---------- Tasks, lists, removing ----------
    [Fact]
    public async Task Files_on_tasks_are_counted_listed_and_erased_with_the_task()
    {
        var (own, b, c, chat, task, project) = await Team();
        var (bill, _) = await Send(b, new { taskId = task }, Bytes(500, "OK"), "Electricity bill March.pdf");
        await Send(own, new { taskId = task }, Bytes(500, "BAD"), "x.exe");
        Assert.Equal(1, (await Ok(own.Http.GetAsync($"/api/tasks?projectId={project}")))[0].GetProperty("fileCount").GetInt32());
        Assert.Equal(HttpStatusCode.OK, await Status(c, $"/api/attachments/{bill}")); // whoever sees the task
        var mine = (await Ok(c.Http.GetAsync($"/api/files?taskId={task}"))).GetProperty("items").EnumerateArray().Single(x => x.GetProperty("file").GetProperty("id").GetGuid() == bill);
        Assert.False(mine.GetProperty("canRemove").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await c.Http.DeleteAsync($"/api/attachments/{bill}")).StatusCode);

        // Project chat files and task files in one list; direct messages never.
        var projectChat = (await Ok(own.Http.GetAsync("/api/conversations"))).EnumerateArray().Single(x => x.GetProperty("projectId").ValueKind == JsonValueKind.String).GetProperty("id").GetGuid();
        var (photo, _) = await Send(b, new { conversationId = projectChat }, Bytes(500, "OK"), "Site photo.jpg"); await Say(b, projectChat, photo);
        var (secret, _) = await Send(b, new { conversationId = chat }, Bytes(500, "OK"), "Private bill.pdf"); await Say(b, chat, secret);
        async Task<string[]> Names(Person p, string query) => [.. (await Ok(p.Http.GetAsync("/api/files?" + query))).GetProperty("items").EnumerateArray().Select(x => x.GetProperty("file").GetProperty("name").GetString()!)];
        Assert.Equal(["Site photo.jpg", "Electricity bill March.pdf"], await Names(own, $"projectId={project}"));
        Assert.Equal(["Private bill.pdf", "Electricity bill March.pdf"], await Names(own, "q=BILL"));
        Assert.Equal(["Electricity bill March.pdf"], await Names(c, "q=march bill"));
        Assert.Equal(["Site photo.jpg"], await Names(own, "kind=pictures"));
        Assert.Equal(["Private bill.pdf"], await Names(own, $"conversationId={chat}"));
        Assert.Empty(await Names(c, $"conversationId={chat}"));

        // The owner runs the project, so may remove from its chat, but not from a direct chat. A message that was only the file goes too.
        Assert.Equal(HttpStatusCode.Forbidden, (await own.Http.DeleteAsync($"/api/attachments/{secret}")).StatusCode);
        await Ok(own.Http.DeleteAsync($"/api/attachments/{photo}"));
        Assert.True((await Ok(b.Http.GetAsync($"/api/conversations/{projectChat}/messages")))[0].GetProperty("deleted").GetBoolean());
        Assert.Equal(0, await StoredBytes(photo));

        var row = await Db(db => db.Attachments.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == bill));
        await Ok(own.Http.DeleteAsync($"/api/tasks/{task}"));
        Assert.Equal(HttpStatusCode.NotFound, await Status(b, $"/api/attachments/{bill}"));
        // The task is in the bin: its file can't be opened or listed, but is still there for Undo. Emptying the bin erases it.
        var folder = Path.Combine(Path.GetTempPath(), "project-tracker-files", FileVault.Folder(row));
        Assert.Empty(await Names(own, "q=electricity")); Assert.True(Directory.Exists(folder));
        using (var s = _app.Services.CreateScope())
            await TaskBin.EmptyAsync(s.ServiceProvider.GetRequiredService<AppDbContext>(), s.ServiceProvider.GetRequiredService<FileVault>(), DateTimeOffset.UtcNow.AddDays(TaskBin.Days + 1), default);
        Assert.False(Directory.Exists(folder)); Assert.False(await Db(db => db.Attachments.IgnoreQueryFilters().AnyAsync(a => a.Id == bill)));
    }

    [Fact]
    public async Task Files_of_a_team_only_project_stay_with_its_team_and_the_real_rules_are_wired_in()
    {
        var (own, b, outsider, _, _, _) = await Team();
        var project = (await Ok(own.Http.PostAsJsonAsync("/api/projects", new { name = "Quiet", memberIds = new[] { b.Member }, visibility = "Team" }))).GetProperty("id").GetGuid();
        var task = (await Ok(own.Http.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Offer" }))).GetProperty("id").GetGuid();
        var (id, _) = await Send(own, new { taskId = task }, Bytes(200, "OK"), "Offer.txt");
        Assert.Equal(HttpStatusCode.OK, await Status(b, $"/api/attachments/{id}"));
        Assert.Equal(HttpStatusCode.NotFound, await Status(outsider, $"/api/attachments/{id}"));
        Assert.Equal(HttpStatusCode.NotFound, (await Start(outsider, new { taskId = task }, 10)).StatusCode);
        Assert.Equal(0, (await Ok(outsider.Http.GetAsync("/api/files"))).GetProperty("items").GetArrayLength());
        Assert.Equal(200, (await Ok(outsider.Http.GetAsync("/api/files/space"))).GetProperty("used").GetInt64()); // the space is everyone's
        // A name that hides its ending is refused before anything is sent.
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(own, new { taskId = task }, 10, "invoice\u202Efdp.exe")).StatusCode);
        Assert.IsType<FileInspector>(baseFactory.Services.GetRequiredService<IFileInspector>());
    }

    [Fact]
    public async Task Files_from_before_parts_still_open_and_stored_frames_cannot_be_swapped()
    {
        var (own, b, _, chat, _, _) = await Team();
        var data = Bytes(3 * FileVault.Frame, "OK");
        var (id, _) = await Send(own, new { conversationId = chat }, data); await Say(own, chat, id);
        using var scope = _app.Services.CreateScope();
        var blobs = scope.ServiceProvider.GetRequiredService<IBlobStore>(); var cipher = scope.ServiceProvider.GetRequiredService<IFieldCipher>();
        var a = await Db(db => db.Attachments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id));
        var name = $"{FileVault.Folder(a)}/{(await Db(db => db.FileParts.IgnoreQueryFilters().SingleAsync(p => p.AttachmentId == id))).Blob:N}";
        var box = (await blobs.GetAsync(name))!;
        const int f = FileVault.Frame + FileVault.Extra;
        await blobs.PutAsync(name, new MemoryStream([.. box[f..(2 * f)], .. box[..f], .. box[(2 * f)..]]));
        await Assert.ThrowsAnyAsync<Exception>(() => b.Http.GetByteArrayAsync($"/api/attachments/{id}"));

        // As stored by the version before: one sealed blob and no parts.
        await blobs.DeleteAllAsync(FileVault.Folder(a));
        await blobs.PutAsync(FileVault.Folder(a), new MemoryStream(await cipher.EncryptBytesAsync(a.WorkspaceId, data)));
        await Db(async db => await db.FileParts.IgnoreQueryFilters().ExecuteDeleteAsync() + await db.Attachments.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(x => x.PartBytes, 0).SetProperty(x => x.KeyId, (Guid?)null).SetProperty(x => x.CheckedBy, "").SetProperty(x => x.CheckedAt, (DateTimeOffset?)null)));
        Assert.Equal(data, await b.Http.GetByteArrayAsync($"/api/attachments/{id}"));
        await Ok(own.Http.DeleteAsync($"/api/attachments/{id}"));
        Assert.Null(await blobs.GetAsync(FileVault.Folder(a)));
    }
}
