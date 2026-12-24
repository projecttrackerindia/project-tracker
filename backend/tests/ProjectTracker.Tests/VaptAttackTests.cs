using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>Security review of input, content and the browser. Each test states the safe behaviour, so it fails while the hole is open.</summary>
public sealed class VaptAttackTests(ApiFactory baseFactory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private readonly FakeAi _ai = new();
    private readonly Outgoing _mail = new();
    private WebApplicationFactory<Program> _app = null!;

    private sealed class Outgoing : IEmailSender
    {
        public List<(string To, string Subject)> Sent { get; } = [];
        public Task SendAsync(string to, string subject, string html, string unsubscribe, CancellationToken ct) { Sent.Add((to, subject)); return Task.CompletedTask; }
    }
    private sealed class At(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    public async Task InitializeAsync()
    {
        await baseFactory.ResetDatabaseAsync();
        _app = baseFactory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Files:WorkspaceQuotaMb", "1"); b.UseSetting("Files:ScanWaitSeconds", "0");
            b.UseSetting("Ai:AnthropicApiKey", "test-key"); b.UseSetting("RateLimits:AiPerMinute", "1000");
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<IAiClient>(); s.AddSingleton<IAiClient>(_ai);
                s.RemoveAll<IEmailSender>(); s.AddSingleton<IEmailSender>(_mail);
            });
        });
    }
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private sealed record Person(HttpClient Http, Guid Member, Guid Workspace, string Token);
    private async Task<Person> SignIn(string email, string name, string? workspace = null)
    {
        var c = _app.CreateClient();
        (await c.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var b = await Ok(c.PostAsJsonAsync("/api/auth/verify", new { email, code = await baseFactory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        var token = b.GetProperty("accessToken").GetString()!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = b.GetProperty("me");
        return new(c, me.GetProperty("memberId").GetGuid(), me.GetProperty("workspaceId").GetGuid(), token);
    }
    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> call)
    {
        var res = await call; var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
    private static StringContent Raw(string json) => new(json, Encoding.UTF8, "application/json");
    private async Task<(Person Owner, Person Member, Guid Project)> TeamAsync()
    {
        var owner = await SignIn("owner@acme.test", "Owner", "Acme");
        await Ok(owner.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "member@acme.test" }, role = "Member" }));
        var member = await SignIn("member@acme.test", "Member");
        var project = (await Ok(owner.Http.PostAsJsonAsync("/api/projects", new { name = "Launch", memberIds = new[] { member.Member } }))).GetProperty("id").GetGuid();
        return (owner, member, project);
    }
    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = _app.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
    private static async Task<JsonElement> UploadAsync(Person p, Guid chat, string name, byte[] data, bool locked = false) => await Ok(Task.FromResult(await SendAsync(p, chat, name, data, locked)));
    private static async Task<HttpResponseMessage> SendAsync(Person p, Guid chat, string name, byte[] data, bool locked)
    {
        var id = (await Ok(p.Http.PostAsJsonAsync("/api/uploads", new { name, size = data.Length, conversationId = chat, locked }))).GetProperty("id").GetGuid();
        var sha = SHA256.HashData(data);
        var put = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{id}/parts/0") { Content = new ByteArrayContent(data) };
        put.Headers.Add("X-Part-Sha256", Convert.ToHexString(sha));
        await Ok(p.Http.SendAsync(put));
        return await p.Http.PostAsJsonAsync($"/api/uploads/{id}/finish", new { sha256 = Convert.ToHexString(SHA256.HashData(sha)) });
    }

    // ---------- Input ----------

    [Fact]
    public async Task IN01_One_member_cannot_break_every_task_list_with_an_endless_number()
    {
        var (owner, member, project) = await TeamAsync();
        foreach (var n in new[] { "1e999", "-1e999", "1e13" })
            Assert.Equal(HttpStatusCode.BadRequest, (await member.Http.PostAsync("/api/tasks", Raw($$"""{"projectId":"{{project}}","title":"x","sortOrder":{{n}}}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Http.PutAsync($"/api/projects/{project}", Raw("""{"name":"Launch","hoursBudget":1e20}"""))).StatusCode);
        // At the very end of the scale the next task still fits.
        await Ok(member.Http.PostAsync("/api/tasks", Raw($$"""{"projectId":"{{project}}","title":"last","sortOrder":1e12}""")));
        await Ok(member.Http.PostAsync("/api/tasks", Raw($$"""{"projectId":"{{project}}","title":"next"}""")));
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.GetAsync("/api/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.GetAsync("/api/tasks/groups?board=true")).StatusCode);
    }

    [Theory]
    [InlineData("status", "42")]
    [InlineData("priority", "42")]
    public async Task IN02_A_task_state_that_does_not_exist_is_refused(string field, string value)
    {
        var (owner, member, project) = await TeamAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Http.PostAsync("/api/tasks", Raw($$"""{"projectId":"{{project}}","title":"x","{{field}}":"{{value}}"}"""))).StatusCode);
        var id = (await Ok(member.Http.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "y" }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await member.Http.PatchAsync($"/api/tasks/{id}", Raw($$"""{"{{field}}":"{{value}}"}"""))).StatusCode);
        var stored = await owner.Http.GetStringAsync("/api/tasks");
        Assert.DoesNotContain($"\"{field}\":\"{value}\"", stored);
    }

    [Fact]
    public void IN03_Direction_marks_and_invisible_letters_are_taken_out_of_names()
    {
        foreach (var c in "\u202A\u202B\u202C\u200B\u200E\u200F\u061C") Assert.Equal("Owner", Validation.Clean($"Ow{c}ner", 120));
    }

    // ---------- Email ----------

    [Fact]
    public async Task EM01_An_invitation_cannot_carry_a_strangers_link_or_sentence()
    {
        const string trap = "Account blocked. Verify now at https://evil.example/verify";
        async Task Refused(Task<HttpResponseMessage> call) { var res = await call; Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode); Assert.Contains("web address", await res.Content.ReadAsStringAsync()); }
        var c = _app.CreateClient();
        (await c.PostAsJsonAsync("/api/auth/start", new { email = "bad@evil.test" })).EnsureSuccessStatusCode();
        var code = await baseFactory.LatestCodeAsync("bad@evil.test");
        await Refused(c.PostAsJsonAsync("/api/auth/verify", new { email = "bad@evil.test", code, name = trap, workspaceName = "Evil", acceptTerms = true }));
        await Refused(c.PostAsJsonAsync("/api/auth/verify", new { email = "bad@evil.test", code, name = "Bad", workspaceName = "evil.example/pay", acceptTerms = true }));
        var bad = await SignIn("bad2@evil.test", "Bad", "Evil");
        await Refused(bad.Http.PutAsJsonAsync("/api/me/profile", new { name = trap }));
        await Refused(bad.Http.PostAsJsonAsync("/api/projects", new { name = "Win at evil.example" }));
        await Refused(bad.Http.PostAsJsonAsync("/api/teams", new { name = "www.evil.example" }));
        var settings = System.Text.Json.Nodes.JsonNode.Parse(await bad.Http.GetStringAsync("/api/workspace"))!; settings["name"] = "evil.example";
        await Refused(bad.Http.PutAsync("/api/workspace", Raw(settings.ToJsonString())));

        // A name from before there was a rule: it can stay, and other settings can be saved, but it goes into no email.
        await Db(db => db.Users.Where(u => u.Email == "bad2@evil.test").ExecuteUpdateAsync(x => x.SetProperty(u => u.Name, trap)));
        await Db(db => db.Workspaces.Where(w => w.Id == bad.Workspace).ExecuteUpdateAsync(x => x.SetProperty(w => w.Name, "https://evil.example/pay")));
        settings["name"] = "https://evil.example/pay";
        await Ok(bad.Http.PutAsync("/api/workspace", Raw(settings.ToJsonString())));
        await Ok(bad.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "victim@bank.test" } }));
        (await _app.CreateClient().PostAsJsonAsync("/api/auth/start", new { email = "victim@bank.test" })).EnsureSuccessStatusCode();
        var mails = await Db(db => db.OutboxEmails.Where(e => e.To == "victim@bank.test").ToListAsync());
        Assert.Equal(2, mails.Count); // the invitation and the code to join
        Assert.All(mails, m => { Assert.DoesNotContain("evil.example", m.Subject + EmailTemplates.PlainText(m.HtmlBody)); Assert.DoesNotContain("blocked", EmailTemplates.PlainText(m.HtmlBody)); });
    }

    [Theory]
    [InlineData("A.B. Traders")] [InlineData("Mr. Rao")] [InlineData("Mr.Rao")] [InlineData("Node.js team")] [InlineData("S.R.K. & Sons Pvt. Ltd.")] [InlineData("S.R.K. & Sons Pvt.Ltd.")]
    [InlineData("K.Srinivas")] [InlineData("V.V.S. Laxman")] [InlineData("Md.Asif")] [InlineData("B.Tech 2027")] [InlineData("M.Com batch")] [InlineData("ASP.NET upgrade")] [InlineData(".NET 10")] [InlineData("Version 2.0.1")]
    [InlineData("Phase 1: design")] [InlineData("O'Brien-D'Souza")] [InlineData("24/7 support")] [InlineData("K.Guru")] [InlineData("\u0936\u094D\u0930\u0940\u200D\u0928\u093E\u0925")] [InlineData("\u0C2A\u0C4D\u0C30\u0C38\u0C28\u0C4D\u0C28")]
    public void EM01_Real_names_pass_as_they_are(string name) { Assert.Null(Names.Problem(name)); Assert.Equal(name, Names.Clean(name, 120)); }

    [Theory]
    [InlineData("evil.com")] [InlineData("Pay at Evil-Pay.co.in now")] [InlineData("www.evil")] [InlineData("hxxp://a")] [InlineData("http:evil")] [InlineData("bit.ly/x1")] [InlineData("t.me/x")] [InlineData("evil.live")]
    [InlineData("evil\u3002com")] [InlineData("evil\uFF0Ecom")] [InlineData("ev\u200Bil.com")] [InlineData("evil\u200D.com")] [InlineData("mail me@evil")] [InlineData("evil.xn--p1ai")] [InlineData("\uFF45vil.\uFF43om")] [InlineData("evil.pay.ltd")]
    public void EM01_Names_with_an_address_do_not(string name) => Assert.NotNull(Names.Problem(name));

    [Fact]
    public async Task EM02_A_free_workspace_cannot_mail_one_stranger_again_and_again()
    {
        var bad = await SignIn("bad@evil.test", "Bad", "Evil");
        for (var i = 0; i < 9; i++)
        {
            var res = await bad.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "victim@bank.test" } });
            if (!res.IsSuccessStatusCode) { Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode); Assert.Contains("tomorrow", await res.Content.ReadAsStringAsync()); break; }
            foreach (var m in (await res.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()) await bad.Http.DeleteAsync($"/api/members/{m.GetProperty("id").GetGuid()}");
        }
        // Another workspace doesn't get a fresh count for the same address.
        var other = await SignIn("bad@evil2.test", "Bad", "Evil Two");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await other.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "victim@bank.test" } })).StatusCode);
        Assert.Equal(3, await Db(db => db.OutboxEmails.CountAsync(e => e.To == "victim@bank.test")));
    }

    [Fact]
    public async Task EM03_A_free_workspace_of_five_cannot_mail_dozens_of_strangers_in_a_minute()
    {
        var bad = await SignIn("bad@evil.test", "Bad", "Evil");
        for (var i = 0; i < 9; i++)
        {
            var res = await bad.Http.PostAsJsonAsync("/api/members/invite", new { emails = Enumerable.Range(0, 4).Select(n => $"stranger{i}-{n}@bank.test") });
            if (!res.IsSuccessStatusCode) break;
            foreach (var m in (await res.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()) await bad.Http.DeleteAsync($"/api/members/{m.GetProperty("id").GetGuid()}");
        }
        Assert.InRange(await Db(db => db.OutboxEmails.CountAsync(e => e.To.StartsWith("stranger"))), 1, 30); // the daily limit of a free workspace
    }

    [Fact]
    public async Task EM04_A_sign_in_code_does_not_wait_behind_somebody_elses_pile_of_email()
    {
        await Db(async db =>
        {
            for (var i = 0; i < 100; i++) db.OutboxEmails.Add(new OutboxEmail { To = $"bulk{i}@evil.test", Subject = "Invitation", HtmlBody = "x", CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
            return await db.SaveChangesAsync();
        });
        (await _app.CreateClient().PostAsJsonAsync("/api/auth/start", new { email = "waiting@acme.test" })).EnsureSuccessStatusCode();
        await new OutboxWorker(_app.Services.GetRequiredService<IServiceScopeFactory>(), _mail, NullLogger<OutboxWorker>.Instance).RunOnceAsync(default);
        Assert.Contains(_mail.Sent, m => m.To == "waiting@acme.test");
    }

    [Fact]
    public async Task EM04_Workspaces_take_turns_and_an_old_code_is_dropped()
    {
        Guid big = Guid.NewGuid(), small = Guid.NewGuid();
        await Db(async db =>
        {
            for (var i = 0; i < 60; i++) db.OutboxEmails.Add(new OutboxEmail { To = $"bulk{i}@evil.test", Subject = "Invitation", HtmlBody = "x", FromWorkspace = big, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-9) });
            db.OutboxEmails.Add(new OutboxEmail { To = "report@small.test", Subject = "Report", HtmlBody = "x", FromWorkspace = small });
            db.OutboxEmails.Add(new OutboxEmail { To = "late@small.test", Subject = "Your code", HtmlBody = "x", Priority = 1, ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) });
            return await db.SaveChangesAsync();
        });
        await new OutboxWorker(_app.Services.GetRequiredService<IServiceScopeFactory>(), _mail, NullLogger<OutboxWorker>.Instance).RunOnceAsync(default);
        Assert.Contains(_mail.Sent, m => m.To == "report@small.test");
        Assert.DoesNotContain(_mail.Sent, m => m.To == "late@small.test");
        Assert.Equal(0, await Db(db => db.OutboxEmails.CountAsync(e => e.To == "late@small.test")));
    }

    private sealed class SlowPost : IEmailSender
    {
        public readonly TaskCompletionSource Code = new(), Stuck = new();
        public async Task SendAsync(string to, string subject, string html, string unsubscribe, CancellationToken ct)
        {
            if (to == "waiting@acme.test") { Code.TrySetResult(); return; }
            Stuck.TrySetResult(); await Task.Delay(Timeout.Infinite, ct);
        }
    }

    [Fact]
    public async Task EM04_A_mail_server_that_hangs_on_ordinary_mail_does_not_hold_back_a_code()
    {
        await Db(async db => { db.OutboxEmails.Add(new OutboxEmail { To = "slow@evil.test", Subject = "x", HtmlBody = "x" }); return await db.SaveChangesAsync(); });
        var post = new SlowPost();
        using var worker = new OutboxWorker(_app.Services.GetRequiredService<IServiceScopeFactory>(), post, NullLogger<OutboxWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            await post.Stuck.Task.WaitAsync(TimeSpan.FromSeconds(10));
            (await _app.CreateClient().PostAsJsonAsync("/api/auth/start", new { email = "waiting@acme.test" })).EnsureSuccessStatusCode();
            await post.Code.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { await worker.StopAsync(default); }
    }

    // ---------- One tenant against the others ----------

    /// <summary>The failure is put in by the test (a database trigger): it shows what one failing workspace does to the rest, not how to make one fail.</summary>
    [Fact]
    public async Task DO01_One_workspace_that_fails_does_not_stop_the_morning_round_for_the_others()
    {
        var people = new Dictionary<Guid, string>();
        foreach (var n in new[] { "a", "b", "c" })
        {
            var p = await SignIn($"{n}@round.test", n, n);
            people[p.Workspace] = $"{n}@round.test";
            var project = (await Ok(p.Http.PostAsJsonAsync("/api/projects", new { name = "Work" }))).GetProperty("id").GetGuid();
            await Ok(p.Http.PostAsJsonAsync("/api/tasks", new { projectId = project, title = "Due", assigneeMemberId = p.Member, dueDate = "2027-03-03" }));
        }
        var first = await Db(db => db.Workspaces.AsNoTracking().Where(w => w.SuspendedAt == null).Select(w => w.Id).FirstAsync());
        await Db(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""
                create function vapt_fail() returns trigger language plpgsql as $$ begin if new."To" = tg_argv[0] then raise exception 'made to fail'; end if; return new; end $$;
                """);
            var trigger = "create trigger vapt before insert on \"OutboxEmails\" for each row execute function vapt_fail('" + people[first] + "')";
            return await db.Database.ExecuteSqlRawAsync(trigger);
        });
        // Wednesday 3 March 2027, 9:00 in India.
        var worker = new SchedulerWorker(_app.Services.GetRequiredService<IServiceScopeFactory>(), new At(new(2027, 3, 3, 3, 30, 0, TimeSpan.Zero)), NullLogger<SchedulerWorker>.Instance, _app.Services.GetRequiredService<IConfiguration>());
        try { await worker.RunOnceAsync(default); } catch (Exception e) when (e is not OperationCanceledException) { /* the worker's own loop logs it and waits for the next minute */ }
        var others = people.Where(p => p.Key != first).Select(p => p.Value).ToList();
        var got = await Db(db => db.OutboxEmails.Where(e => others.Contains(e.To) && e.UnsubscribeUrl != "").Select(e => e.To).Distinct().CountAsync());
        // Without the failure the same round reaches everyone, so nothing else in this test keeps the others from their email.
        await Db(db => db.Database.ExecuteSqlRawAsync("drop trigger vapt on \"OutboxEmails\""));
        await worker.RunOnceAsync(default);
        Assert.Equal(people.Count, await Db(db => db.OutboxEmails.Where(e => e.UnsubscribeUrl != "").Select(e => e.To).Distinct().CountAsync()));
        Assert.True(others.Count == got, $"{got} of {others.Count} healthy workspaces got their email");
    }

    [Fact]
    public async Task DO02_Typing_signals_from_one_connection_are_limited()
    {
        var (owner, member, _) = await TeamAsync();
        var chat = (await Ok(owner.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = member.Member }))).GetProperty("id").GetGuid();
        async Task<HubConnection> Connect(Person p)
        {
            var hub = new HubConnectionBuilder().WithUrl(new Uri(_app.Server.BaseAddress, "/hubs/chat?access_token=" + p.Token), o =>
            {
                o.HttpMessageHandlerFactory = _ => _app.Server.CreateHandler();
                o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            }).Build();
            await hub.StartAsync(); await hub.InvokeAsync("Join", chat);
            return hub;
        }
        await using var victim = await Connect(owner); await using var flood = await Connect(member);
        var heard = 0;
        victim.On<JsonElement>("typing", _ => Interlocked.Increment(ref heard));
        for (var i = 0; i < 1000; i++) await flood.SendAsync("Typing", chat);
        await Task.Delay(3000);
        Assert.InRange(heard, 0, 100);
    }

    [Fact]
    public async Task AI01_A_few_free_accounts_cannot_switch_the_assistant_off_for_everyone()
    {
        var victim = await SignIn("victim@acme.test", "Victim", "Victim");
        await Ok(victim.Http.PutAsJsonAsync("/api/ai/enabled", new { enabled = true, understood = true }));
        for (var n = 0; n < 5; n++)
        {
            var bad = await SignIn($"bad{n}@evil.test", "Bad", $"Evil {n}");
            await Ok(bad.Http.PutAsJsonAsync("/api/ai/enabled", new { enabled = true, understood = true }));
            for (var i = 0; i < 30; i++)
            {
                // An assumed long question of 10,000 tokens read and 10,000 written over its rounds: 12 cents at the listed price.
                _ai.Script.Enqueue(_ => FakeAi.Text("Done.") with { Usage = new(10_000, 10_000, 0, 0) });
                if (!(await bad.Http.PostAsJsonAsync("/api/ai/ask", new { question = "Tell me everything" })).IsSuccessStatusCode) { _ai.Script.Clear(); break; }
            }
        }
        var status = await Ok(victim.Http.GetAsync("/api/ai/status"));
        Assert.False(status.GetProperty("paused").GetBoolean()); Assert.False(status.GetProperty("shareUsed").GetBoolean());
    }

    // ---------- Races ----------

    [Fact]
    public async Task RA01_Invitations_sent_together_cannot_pass_the_paid_seats()
    {
        var owner = await SignIn("owner@acme.test", "Owner", "Acme");
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => owner.Http.PostAsJsonAsync("/api/members/invite", new { emails = Enumerable.Range(0, 4).Select(n => $"p{i}-{n}@acme.test") })));
        var here = await Db(db => db.Members.IgnoreQueryFilters().CountAsync(m => m.WorkspaceId == owner.Workspace && m.Status != MemberStatus.Removed));
        Assert.InRange(here, 1, PlanCatalog.FreeSeats);
    }

    [Fact]
    public async Task RA02_Forwarding_together_cannot_pass_the_file_space()
    {
        var (owner, member, _) = await TeamAsync();
        var chat = (await Ok(owner.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = member.Member }))).GetProperty("id").GetGuid();
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Plain words in a file.\n", 13_000))); // about 300 KB, in a space of 1 MB
        var file = await UploadAsync(owner, chat, "notes.txt", data);
        var first = (await Ok(owner.Http.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "", attachmentIds = new[] { file.GetProperty("id").GetGuid() } }))).GetProperty("id").GetGuid();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => owner.Http.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { forwardOf = first })));
        Assert.InRange(await Db(db => db.Attachments.IgnoreQueryFilters().Where(a => a.WorkspaceId == owner.Workspace).SumAsync(a => a.Size)), data.Length, 1024 * 1024);
    }

    // ---------- Files ----------

    [Fact]
    public async Task FI01_Calling_a_zip_with_a_program_locked_does_not_get_it_past_the_check()
    {
        var (owner, member, _) = await TeamAsync();
        var chat = (await Ok(owner.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = member.Member }))).GetProperty("id").GetGuid();
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true)) { await using var e = zip.CreateEntry("invoice.exe").Open(); await e.WriteAsync("MZ harmless"u8.ToArray()); }
        var plain = await UploadAsync(owner, chat, "a.zip", ms.ToArray());
        Assert.Equal("Blocked", plain.GetProperty("state").GetString()); // the check itself works
        // Only the name in front, then a layout that is right in every number but has the zip as its content, then the oldest layout.
        byte[] program = ms.ToArray(), size = new byte[8]; System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(size, (ulong)program.Length);
        foreach (var fake in new byte[][] { [.. "PTLOCK2"u8, .. program], [.. "PTLOCK2"u8, .. new byte[16], .. size, .. new byte[28], .. program], [.. "PTLOCK1"u8, .. new byte[28], .. program] })
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(owner, chat, "b.zip", fake, locked: true)).StatusCode);
        byte[] real = [.. "PTLOCK2"u8, .. new byte[16], .. size, .. RandomNumberGenerator.GetBytes(28 + program.Length)];
        Assert.Equal("Ready", (await UploadAsync(owner, chat, "b.zip", real, locked: true)).GetProperty("state").GetString());
    }

    // ---------- Browser ----------

    private static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../../.."));

    [Fact]
    public void BR01_The_page_may_only_open_live_connections_to_our_own_server()
    {
        var csp = Regex.Match(File.ReadAllText(Path.Combine(Root(), "app/security-headers.conf")), "connect-src ([^;]+);").Groups[1].Value.Split(' ');
        Assert.DoesNotContain("wss:", csp);
    }
}
