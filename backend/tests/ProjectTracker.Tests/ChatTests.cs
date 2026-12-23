using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using Xunit.Abstractions;

namespace ProjectTracker.Tests;

public class MentionRuleTests
{
    private static readonly Guid Nair = Guid.NewGuid(), Shah = Guid.NewGuid(), Dev = Guid.NewGuid();
    private static readonly (Guid, string)[] People = [(Nair, "Priya Nair"), (Shah, "Priya Shah"), (Dev, "Dev Rao")];
    private static HashSet<Guid> Who(string text, params Guid[] picked) => ChatRules.Mentioned(text, People, picked);

    [Fact]
    public void Two_people_with_one_first_name_are_told_apart()
    {
        Assert.Equal([Nair], Who("@Priya Nair can you look?", Nair));
        Assert.Equal([Shah], Who("@priya shah can you look?")); // typed by hand, in full
        Assert.Empty(Who("@Priya can you look?")); // either could be meant
        Assert.Equal([Dev], Who("@dev and @Priya"));
        Assert.Empty(Who("mail dev@example.com about it"));
    }
}

/// <summary>Groups, alerts, search, mentions, pins, forwarding, quotes and ticks in threads.</summary>
public sealed class ChatTests(ApiFactory baseFactory, ITestOutputHelper output) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private sealed record Person(HttpClient Http, string Token, Guid Id);
    private WebApplicationFactory<Program> factory = null!;
    private Person ana = null!, nair = null!, shah = null!;
    private Guid ws;

    public async Task InitializeAsync()
    {
        await baseFactory.ResetDatabaseAsync();
        factory = baseFactory.WithWebHostBuilder(b => { foreach (var k in new[] { "Heavy", "Chat", "Requests", "Search", "Files" }) b.UseSetting($"RateLimits:{k}PerMinute", "100000"); });
        ana = await SignInAsync("ana@chat.test", "Ana Rao", "Chat");
        await Ok(ana.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "nair@chat.test", "shah@chat.test" }, role = "Member" }));
        nair = await SignInAsync("nair@chat.test", "Priya Nair"); shah = await SignInAsync("shah@chat.test", "Priya Shah");
        ws = (await Ok(ana.Http.GetAsync("/api/me"))).GetProperty("workspaceId").GetGuid();
    }
    public async Task DisposeAsync() => await factory.DisposeAsync();

    private async Task<Person> SignInAsync(string email, string name, string? workspace = null)
    {
        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var body = await Ok(client.PostAsJsonAsync("/api/auth/verify", new { email, code = await baseFactory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        var token = body.GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new(client, token, body.GetProperty("me").GetProperty("memberId").GetGuid());
    }
    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> call)
    {
        var r = await call; var t = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{r.RequestMessage?.RequestUri}: {(int)r.StatusCode} {t}");
        return t.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(t);
    }
    private static async Task Refused(HttpStatusCode code, Task<HttpResponseMessage> call) { var r = await call; Assert.True(code == r.StatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}"); }
    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();
    private static Task<JsonElement> Send(Person p, Guid chat, object message) => Ok(p.Http.PostAsJsonAsync($"/api/conversations/{chat}/messages", message));
    private static Task<JsonElement> Say(Person p, Guid chat, string body) => Send(p, chat, new { body });
    private async Task<Guid> Group(params Person[] people) => Id(await Ok(ana.Http.PostAsJsonAsync("/api/conversations/group", new { title = "Launch", memberIds = people.Select(p => p.Id) })));
    private static async Task<List<string>> Notes(Person p) => [.. (await Ok(p.Http.GetAsync("/api/notifications"))).GetProperty("items").EnumerateArray().Select(n => n.GetProperty("title").GetString()!)];
    private static async Task<JsonElement?> Chat(Person p, Guid chat) => (await Ok(p.Http.GetAsync("/api/conversations"))).EnumerateArray().Where(c => Id(c) == chat).Select(c => (JsonElement?)c).FirstOrDefault();
    private static Task<JsonElement> Find(Person p, object what) => Ok(p.Http.PostAsJsonAsync("/api/messages/search", what));
    private static string[] Lines(JsonElement found) => [.. found.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("snippet").GetString()!)];
    private async Task Db(Func<AppDbContext, Task> work)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(ws);
        await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
    private async Task<HubConnection> ConnectAsync(Person p)
    {
        var server = factory.Server;
        var hub = new HubConnectionBuilder().WithUrl(new Uri(server.BaseAddress, "/hubs/chat?access_token=" + p.Token), o =>
        {
            o.HttpMessageHandlerFactory = _ => server.CreateHandler();
            o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
        }).Build();
        await hub.StartAsync();
        return hub;
    }
    private static async Task Until(Func<Task<bool>> done, string what)
    {
        for (var i = 0; i < 100; i++) { if (await done()) return; await Task.Delay(100); }
        Assert.Fail("Didn't happen in 10 seconds: " + what);
    }

    [Fact]
    public async Task A_group_is_made_changed_left_and_closed_to_who_is_taken_out()
    {
        await Refused(HttpStatusCode.BadRequest, ana.Http.PostAsJsonAsync("/api/conversations/group", new { title = " ", memberIds = new[] { nair.Id } }));
        var g = await Group(nair);
        Assert.Contains("Ana Rao added you to Launch", await Notes(nair));
        await Say(ana, g, "Before Shah came");
        await Refused(HttpStatusCode.NotFound, shah.Http.GetAsync($"/api/conversations/{g}/messages"));

        await Ok(nair.Http.PostAsJsonAsync($"/api/conversations/{g}/members", new { memberIds = new[] { shah.Id } }));
        Assert.Single((await Ok(shah.Http.GetAsync($"/api/conversations/{g}/messages"))).EnumerateArray());
        var project = Id(await Ok(ana.Http.PostAsJsonAsync("/api/projects", new { name = "Site" })));
        var its = (await Ok(ana.Http.GetAsync("/api/conversations"))).EnumerateArray().First(c => c.GetProperty("projectId").ValueKind != JsonValueKind.Null && c.GetProperty("projectId").GetGuid() == project);
        await Refused(HttpStatusCode.Conflict, ana.Http.PatchAsJsonAsync($"/api/conversations/{Id(its)}", new { title = "Mine" })); // follows its project
        Assert.Equal(0, (await Chat(shah, g))!.Value.GetProperty("unread").GetInt32()); // earlier messages aren't new to them
        await Ok(nair.Http.PatchAsJsonAsync($"/api/conversations/{g}", new { title = "Launch day" }));
        Assert.Equal("Launch day", (await Chat(ana, g))!.Value.GetProperty("title").GetString());

        // Only an admin of the group takes others out, and then nothing more reaches them, also not on a page that is open.
        await Refused(HttpStatusCode.Forbidden, nair.Http.DeleteAsync($"/api/conversations/{g}/members/{shah.Id}"));
        await using var hub = await ConnectAsync(shah);
        var heard = new List<string>(); hub.On<JsonElement>("message", m => { lock (heard) heard.Add(m.GetProperty("body").GetString()!); });
        await hub.InvokeAsync("Join", g);
        await Say(ana, g, "Still here"); await Until(() => Task.FromResult(heard.Count == 1), "live message");
        await Ok(ana.Http.DeleteAsync($"/api/conversations/{g}/members/{shah.Id}"));
        await Say(ana, g, "Without Shah"); await Task.Delay(400);
        Assert.Equal(["Still here"], heard);
        await Refused(HttpStatusCode.NotFound, shah.Http.GetAsync($"/api/conversations/{g}/messages"));
        Assert.Empty(Lines(await Find(shah, new { q = "still" })));

        // The admin leaves: whoever is left looks after it. The last one out closes it, and nothing stays behind.
        await Ok(ana.Http.DeleteAsync($"/api/conversations/{g}/members/{ana.Id}"));
        Assert.True((await Chat(nair, g))!.Value.GetProperty("canManage").GetBoolean());
        await Ok(nair.Http.DeleteAsync($"/api/conversations/{g}/members/{nair.Id}"));
        await Db(async db => { Assert.False(await db.Conversations.AnyAsync(c => c.Id == g)); Assert.False(await db.Messages.AnyAsync(m => m.ConversationId == g)); });
    }

    [Fact]
    public async Task Guests_only_join_groups_with_people_they_work_with()
    {
        await Ok(ana.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "guest@chat.test" }, role = "Guest" }));
        var guest = await SignInAsync("guest@chat.test", "Gita Guest");
        await Refused(HttpStatusCode.Conflict, ana.Http.PostAsJsonAsync("/api/conversations/group", new { title = "Client", memberIds = new[] { guest.Id, nair.Id } }));
        await Ok(ana.Http.PostAsJsonAsync("/api/projects", new { name = "Site", memberIds = new[] { guest.Id, nair.Id } }));
        var g = Id(await Ok(ana.Http.PostAsJsonAsync("/api/conversations/group", new { title = "Client", memberIds = new[] { guest.Id, nair.Id } })));
        await Refused(HttpStatusCode.Conflict, ana.Http.PostAsJsonAsync($"/api/conversations/{g}/members", new { memberIds = new[] { shah.Id } }));
        await Refused(HttpStatusCode.Forbidden, guest.Http.PatchAsJsonAsync($"/api/conversations/{g}", new { title = "Mine" }));
    }

    [Fact]
    public async Task Each_person_decides_what_a_chat_may_alert()
    {
        var g = await Group(nair, shah);
        for (var i = 0; i < 100; i++) await Say(ana, g, $"Busy {i}");
        Assert.Equal(["New messages in Launch"], await Notes(nair)); // a hundred messages, one line

        await Ok(nair.Http.PutAsJsonAsync($"/api/conversations/{g}/alerts", new { alerts = "Mentions" }));
        await Ok(nair.Http.PostAsync("/api/notifications/read-all", null));
        await Say(ana, g, "Not for you");
        Assert.Equal(0, (await Ok(nair.Http.GetAsync("/api/notifications"))).GetProperty("unread").GetInt32());
        await Send(ana, g, new { body = "@Priya Nair look", mentionIds = new[] { nair.Id } });
        Assert.Contains("Ana Rao mentioned you in Launch", await Notes(nair)); Assert.DoesNotContain("Ana Rao mentioned you in Launch", await Notes(shah));

        await Ok(nair.Http.PostAsync("/api/notifications/read-all", null));
        await Ok(nair.Http.PostAsJsonAsync($"/api/conversations/{g}/read", new { }));
        var set = await Ok(nair.Http.PutAsJsonAsync($"/api/conversations/{g}/alerts", new { alerts = "All", mute = "tomorrow" }));
        var until = TimeZoneInfo.ConvertTime(set.GetProperty("mutedUntil").GetDateTimeOffset(), WorkCalendar.India);
        Assert.Equal((9, 0), (until.Hour, until.Minute));
        await Say(ana, g, "While muted");
        Assert.Equal(0, (await Ok(nair.Http.GetAsync("/api/conversations/unread"))).GetProperty("unread").GetInt32()); // not on the menu
        Assert.Equal(1, (await Chat(nair, g))!.Value.GetProperty("unread").GetInt32()); // but in the list
        await Send(ana, g, new { body = "@everyone lunch", mentionAll = true });
        Assert.Equal(0, (await Ok(nair.Http.GetAsync("/api/notifications"))).GetProperty("unread").GetInt32());
        Assert.True((await Chat(nair, g))!.Value.GetProperty("mentioned").GetBoolean());
        Assert.Equal(1, (await Ok(nair.Http.GetAsync("/api/conversations/unread"))).GetProperty("unread").GetInt32());
        await Ok(nair.Http.PutAsJsonAsync($"/api/conversations/{g}/alerts", new { mute = "none" }));
        await Say(ana, g, "Back"); Assert.Equal(1, (await Ok(nair.Http.GetAsync("/api/notifications"))).GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task Mentions_pins_quotes_and_forwarding()
    {
        var g = await Group(nair, shah);
        var small = await Group(nair);
        await Refused(HttpStatusCode.BadRequest, ana.Http.PostAsJsonAsync($"/api/conversations/{small}/messages", new { body = "@Priya Shah hi", mentionIds = new[] { shah.Id } }));

        // A quote follows its message, also when that is changed or deleted.
        var first = Id(await Say(nair, g, "Ship on Friday"));
        var answer = await Send(ana, g, new { body = "Yes", quoteOf = first });
        Assert.Equal("Ship on Friday", answer.GetProperty("quote").GetProperty("text").GetString());
        await Refused(HttpStatusCode.BadRequest, ana.Http.PostAsJsonAsync($"/api/conversations/{small}/messages", new { body = "Yes", quoteOf = first }));

        // Pins: everyone in the chat, twenty at most.
        await Ok(shah.Http.PutAsync($"/api/messages/{first}/pin", null));
        Assert.Equal(1, (await Chat(ana, g))!.Value.GetProperty("pins").GetInt32());

        // Forwarding is a copy: with its files, without saying from where, and only from a chat you are in.
        var file = Id(await Ok(nair.Http.PostAsync($"/api/conversations/{g}/attachments?name=plan.txt&type=text/plain", new ByteArrayContent("the plan"u8.ToArray()))));
        var original = Id(await Send(nair, g, new { body = "The plan, @Shah and @everyone", attachmentIds = new[] { file } }));
        var direct = Id(await Ok(ana.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = shah.Id })));
        var copy = await Send(ana, direct, new { forwardOf = original, body = "Something I made up" });
        Assert.Equal("The plan, @Shah and @everyone", copy.GetProperty("body").GetString()); Assert.True(copy.GetProperty("forwarded").GetBoolean());
        var secret = Id(await Say(ana, small, "Only for Nair"));
        await Refused(HttpStatusCode.BadRequest, shah.Http.PostAsJsonAsync($"/api/conversations/{direct}/messages", new { forwardOf = secret }));
        await Ok(nair.Http.DeleteAsync($"/api/messages/{original}")); await Ok(nair.Http.DeleteAsync($"/api/messages/{first}"));
        Assert.Equal("the plan", await (await shah.Http.GetAsync($"/api/attachments/{Id(copy.GetProperty("attachments")[0])}")).Content.ReadAsStringAsync());
        Assert.Empty((await Ok(ana.Http.GetAsync($"/api/conversations/{g}/pins"))).EnumerateArray());
        var after = (await Ok(ana.Http.GetAsync($"/api/conversations/{g}/messages"))).EnumerateArray().First(m => Id(m) == Id(answer)).GetProperty("quote");
        Assert.True(after.GetProperty("deleted").GetBoolean()); Assert.Equal("", after.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Replies_have_their_own_ticks()
    {
        var g = await Group(nair, shah);
        var top = Id(await Say(nair, g, "Who tests?"));
        var reply = Id(await Send(ana, g, new { body = "I do", parentMessageId = top }));
        async Task<Guid[]> Seen() => [.. (await Ok(ana.Http.GetAsync($"/api/messages/{reply}/receipts"))).GetProperty("seen").EnumerateArray().Select(Id)];
        await Ok(nair.Http.PostAsJsonAsync($"/api/conversations/{g}/read", new { })); // reading the chat isn't reading the thread
        Assert.Empty(await Seen());
        await using var hub = await ConnectAsync(ana);
        var told = 0; hub.On<JsonElement>("receipts", x => { if (x.GetProperty("threadId").ValueKind != JsonValueKind.Null && x.GetProperty("threadId").GetGuid() == top) Interlocked.Increment(ref told); });
        await hub.InvokeAsync("Join", g);
        await Ok(nair.Http.PostAsJsonAsync($"/api/messages/{top}/thread/seen", new { messageId = reply }));
        Assert.Equal([nair.Id], await Seen());
        await Until(() => Task.FromResult(told > 0), "live tick in a thread");
        // Someone who keeps it to themselves leaves no mark.
        await Ok(shah.Http.PutAsJsonAsync("/api/me/receipts", new { on = false }));
        await Ok(shah.Http.PostAsJsonAsync($"/api/messages/{top}/thread/seen", new { messageId = reply }));
        await Db(async db => Assert.Equal([nair.Id], await db.ThreadSeen.Select(t => t.MemberId).ToListAsync()));
        var people = (await Ok(ana.Http.GetAsync($"/api/messages/{top}/thread"))).GetProperty("people").EnumerateArray().ToList();
        Assert.Equal(2, people.Count);
    }

    [Fact]
    public async Task Search_reads_only_your_chats_in_any_script()
    {
        var g = await Group(nair);
        await Say(ana, g, "Invoice for the MANGO order"); await Say(nair, g, "कल बैठक है"); await Say(nair, g, "நாளை கூட்டம்");
        var gone = Id(await Say(ana, g, "mango secret")); await Ok(ana.Http.DeleteAsync($"/api/messages/{gone}"));
        Assert.Equal(["Invoice for the MANGO order"], Lines(await Find(nair, new { q = "mango invoice" })));
        Assert.Single(Lines(await Find(ana, new { q = "बैठक" }))); Assert.Single(Lines(await Find(ana, new { q = "கூட்டம்" })));
        Assert.Empty(Lines(await Find(ana, new { q = "mango", from = nair.Id }))); Assert.Empty(Lines(await Find(shah, new { q = "mango" })));

        var open = Id(await Ok(nair.Http.PostAsync($"/api/conversations/{g}/attachments?name=Budget-2027.xlsx", new ByteArrayContent([1, 2, 3]))));
        var locked = Id(await Ok(nair.Http.PostAsync($"/api/conversations/{g}/attachments?name=Budget-private.xlsx&locked=true", new ByteArrayContent([.. "PTLOCK1"u8, .. new byte[60]]))));
        await Send(nair, g, new { attachmentIds = new[] { open } }); await Send(nair, g, new { attachmentIds = new[] { locked } });
        Assert.Single(Lines(await Find(ana, new { q = "budget" }))); // a locked file's name isn't given away
        Assert.Equal(2, Lines(await Find(ana, new { q = "", files = true })).Length);
        await Refused(HttpStatusCode.BadRequest, ana.Http.PostAsJsonAsync("/api/messages/search", new { q = "a" }));

        // Nothing readable is stored: not in messages, and there is no index of words anywhere.
        await Db(async db => Assert.Equal(0, await db.Database.SqlQuery<int>($"""select count(*)::int as "Value" from "Messages" where position(convert_to('MANGO', 'UTF8') in "BodyCipher") > 0""").SingleAsync()));

        // Found: its place in the chat, with what came before and after.
        for (var i = 0; i < 80; i++) await Say(ana, g, $"Line {i}");
        var hit = Id((await Find(ana, new { q = "mango", chat = g })).GetProperty("items")[0]);
        var near = (await Ok(ana.Http.GetAsync($"/api/conversations/{g}/messages?around={hit}&take=20"))).EnumerateArray().ToList();
        Assert.Equal(hit, Id(near[0])); Assert.Equal(11, near.Count);
        var more = (await Ok(ana.Http.GetAsync($"/api/conversations/{g}/messages?after={Uri.EscapeDataString(near[^1].GetProperty("createdAt").GetString()!)}&take=20"))).EnumerateArray().ToList();
        Assert.Equal(20, more.Count); Assert.DoesNotContain(more, m => near.Any(n => Id(n) == Id(m)));
    }

    [Fact]
    public async Task Search_does_a_fixed_amount_of_work_however_long_the_chat()
    {
        var g = await Group(nair);
        var cipher = factory.Services.GetRequiredService<IFieldCipher>();
        var from = DateTimeOffset.UtcNow.AddDays(-60);
        var texts = new List<byte[]>();
        for (var i = 0; i < 100; i++) texts.Add(await cipher.EncryptAsync(ws, $"Message {i}: checked the staging build again, and moved the rest of the work to next week", default));
        var needle = await cipher.EncryptAsync(ws, "the needle", default);
        for (var part = 0; part < 30; part++)
        {
            var rows = new List<Message>();
            for (var i = 0; i < 1000; i++)
            {
                var n = part * 1000 + i;
                rows.Add(new Message { ConversationId = g, AuthorMemberId = nair.Id, CreatedAt = from.AddMinutes(n), BodyCipher = n == 0 ? needle : texts[n % 100] });
            }
            await Db(async db => { db.AddRange(rows); await db.SaveChangesAsync(); });
        }
        await Db(db => db.Database.ExecuteSqlAsync($"""analyze "Messages" """));
        await Find(ana, new { q = "warm up" });
        GC.Collect(); var before = GC.GetTotalMemory(true); var clock = Stopwatch.StartNew();
        var first = await Find(ana, new { q = "needle" });
        output.WriteLine($"First step {clock.ElapsedMilliseconds} ms, back to {first.GetProperty("back")}, memory +{(GC.GetTotalMemory(true) - before) / 1024} KB");
        Assert.Empty(Lines(first)); Assert.True(clock.ElapsedMilliseconds < 6000);
        var next = first.GetProperty("next").GetString(); Assert.NotNull(next);
        for (var i = 0; i < 20 && next is not null; i++)
        {
            var page = await Find(ana, new { q = "needle", next }); next = page.GetProperty("next").GetString();
            if (Lines(page).Length == 1) return;
        }
        Assert.Fail("Going on didn't reach the oldest message.");
    }
}
