using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;

namespace ProjectTracker.Tests;

/// <summary>Sent, delivered, seen, and what a person keeps to themselves.</summary>
public sealed class ReceiptTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private sealed record Person(HttpClient Http, string Token, Guid Id);
    private Person ana = null!, dev = null!, qa = null!;

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        ana = await SignInAsync("ana@receipts.test", "Ana Rao", "Receipts");
        await Ok(ana.Http.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "dev@receipts.test", "qa@receipts.test" }, role = "Member" }));
        dev = await SignInAsync("dev@receipts.test", "Dev Nair"); qa = await SignInAsync("qa@receipts.test", "Qadir Khan");
    }
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<Person> SignInAsync(string email, string name, string? workspace = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var body = await Ok(client.PostAsJsonAsync("/api/auth/verify", new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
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
    private async Task<HubConnection> ConnectAsync(Person p)
    {
        var hub = new HubConnectionBuilder().WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/chat?access_token=" + p.Token), o =>
        {
            o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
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

    private static Task<JsonElement> Send(Person p, Guid chat, string body, Guid? clientId = null) => Ok(p.Http.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body, clientId }));
    private static Task<JsonElement> Info(Person p, Guid message) => Ok(p.Http.GetAsync($"/api/messages/{message}/receipts"));
    private static Task<JsonElement> State(Person p, Guid chat) => Ok(p.Http.GetAsync($"/api/conversations/{chat}/receipts"));
    private static Task<JsonElement> Read(Person p, Guid chat, Guid? message = null) => Ok(p.Http.PostAsJsonAsync($"/api/conversations/{chat}/read", new { messageId = message }));
    private static Guid[] Ids(JsonElement info, string list) => [.. info.GetProperty(list).EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetGuid() : x.GetProperty("id").GetGuid())];
    private static Guid Id(JsonElement m) => m.GetProperty("id").GetGuid();
    private async Task<Guid> Direct() => Id(await Ok(ana.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = dev.Id })));
    private async Task<Guid> Group()
    {
        var p = await Ok(ana.Http.PostAsJsonAsync("/api/projects", new { name = "Launch", memberIds = new[] { dev.Id, qa.Id } }));
        return (await Ok(ana.Http.GetAsync("/api/conversations"))).EnumerateArray().First(c => c.GetProperty("projectId").ValueKind != JsonValueKind.Null && c.GetProperty("projectId").GetGuid() == Id(p)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_message_is_sent_then_delivered_then_seen_and_the_author_hears_it_live()
    {
        var chat = await Direct();
        await using var mine = await ConnectAsync(ana);
        var news = new ConcurrentQueue<JsonElement>();
        mine.On<JsonElement>("receipts", x => news.Enqueue(x));
        await mine.InvokeAsync("Join", chat);
        var m = Id(await Send(ana, chat, "Hello"));
        Assert.Equal([dev.Id], Ids(await Info(ana, m), "waiting")); // their app is closed

        // Their app is open on any page: it hears about the message and answers for them.
        await using var theirs = await ConnectAsync(dev);
        await theirs.InvokeAsync("Here", "pc", true); // what waited arrives on opening
        await Until(async () => Ids(await Info(ana, m), "delivered").Contains(dev.Id), "delivered on opening the app");
        theirs.On<JsonElement>("inbox", x => theirs.InvokeAsync("Delivered", new[] { x.GetProperty("conversationId").GetGuid() }));
        var second = Id(await Send(ana, chat, "Are you there?"));
        await Until(async () => Ids(await Info(ana, second), "delivered").Contains(dev.Id), "delivered while open");
        Assert.Contains(news, x => x.GetProperty("people")[0].GetProperty("id").GetGuid() == dev.Id && x.GetProperty("people")[0].GetProperty("seenAt").ValueKind == JsonValueKind.Null);

        // Fetching the chat isn't seeing it. Seeing the first message isn't seeing the second.
        await Ok(dev.Http.GetAsync($"/api/conversations/{chat}/messages"));
        Assert.Empty(Ids(await Info(ana, m), "seen"));
        Assert.Equal(1, (await Read(dev, chat, m)).GetProperty("unread").GetInt32());
        Assert.Equal([dev.Id], Ids(await Info(ana, m), "seen")); Assert.Empty(Ids(await Info(ana, second), "seen"));
        Assert.Equal(0, (await Read(dev, chat, second)).GetProperty("unread").GetInt32());
        await Until(() => Task.FromResult(news.Any(x => x.GetProperty("people")[0].GetProperty("seenAt").ValueKind != JsonValueKind.Null)), "seen, live");
        var info = await Info(ana, second);
        Assert.True(info.GetProperty("seen")[0].GetProperty("exact").GetBoolean());

        // Opening it again changes nothing about when it was seen; a newer message makes the older time an upper bound.
        var at = info.GetProperty("seen")[0].GetProperty("at").GetDateTimeOffset();
        await Read(dev, chat); Assert.Equal(at, (await Info(ana, second)).GetProperty("seen")[0].GetProperty("at").GetDateTimeOffset());
        await Send(ana, chat, "One more"); await Read(dev, chat);
        Assert.False((await Info(ana, second)).GetProperty("seen")[0].GetProperty("exact").GetBoolean());

        // Only the author may ask, and nobody can answer for a chat they aren't in.
        Assert.Equal(HttpStatusCode.NotFound, (await dev.Http.GetAsync($"/api/messages/{m}/receipts")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await qa.Http.PostAsJsonAsync($"/api/conversations/{chat}/read", new { })).StatusCode);
        await using var outsider = await ConnectAsync(qa);
        await outsider.InvokeAsync("Delivered", new[] { chat }); await Task.Delay(900);
        Assert.DoesNotContain(news.SelectMany(x => x.GetProperty("people").EnumerateArray()), p => p.GetProperty("id").GetGuid() == qa.Id);
    }

    [Fact]
    public async Task Not_sharing_works_both_ways_and_never_catches_up_behind_someones_back()
    {
        var chat = await Group();
        await using var hub = await ConnectAsync(ana);
        var news = new ConcurrentQueue<JsonElement>();
        hub.On<JsonElement>("receipts", x => news.Enqueue(x));
        await hub.InvokeAsync("Join", chat);
        await Ok(dev.Http.PutAsJsonAsync("/api/me/receipts", new { on = false }));
        var m = Id(await Send(ana, chat, "Ready?"));
        await Read(dev, chat); await Read(qa, chat);
        var info = await Info(ana, m);
        Assert.Equal([qa.Id], Ids(info, "seen")); Assert.Equal([dev.Id], Ids(info, "delivered")); // Dev only shows as delivered
        await Until(() => Task.FromResult(news.SelectMany(x => x.GetProperty("people").EnumerateArray()).Any(p => p.GetProperty("id").GetGuid() == qa.Id && p.GetProperty("seenAt").ValueKind != JsonValueKind.Null)), "seen, live");
        Assert.DoesNotContain(news.SelectMany(x => x.GetProperty("people").EnumerateArray()), p => p.GetProperty("id").GetGuid() == dev.Id && p.GetProperty("seenAt").ValueKind != JsonValueKind.Null);

        // Dev doesn't see others' either.
        var back = Id(await Send(dev, chat, "Yes")); await Read(ana, chat); await Read(qa, chat);
        var theirs = await Info(dev, back);
        Assert.Empty(Ids(theirs, "seen")); Assert.False(theirs.GetProperty("sharing").GetBoolean()); Assert.Equal(2, Ids(theirs, "delivered").Length);
        Assert.All((await State(dev, chat)).GetProperty("people").EnumerateArray(), p => Assert.Equal(JsonValueKind.Null, p.GetProperty("seenAt").ValueKind));

        // Switched on again: what was read in between stays private until they open the chat again.
        await Ok(dev.Http.PutAsJsonAsync("/api/me/receipts", new { on = true }));
        Assert.Equal([qa.Id], Ids(await Info(ana, m), "seen"));
        await Read(dev, chat); Assert.Equal(2, Ids(await Info(ana, m), "seen").Length);

        // Switched off with the chat open: from now on that page is told nothing.
        await Ok(ana.Http.PutAsJsonAsync("/api/me/receipts", new { on = false })); news.Clear();
        await Send(ana, chat, "Off now"); await Read(qa, chat); await Task.Delay(900);
        Assert.DoesNotContain(news.SelectMany(x => x.GetProperty("people").EnumerateArray()), p => p.GetProperty("seenAt").ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Marking_unread_is_private_and_the_new_line_is_exact()
    {
        var chat = await Direct();
        var one = Id(await Send(ana, chat, "One")); var two = Id(await Send(ana, chat, "Two")); await Send(dev, chat, "Mine"); var three = Id(await Send(ana, chat, "Three"));
        var s = await State(dev, chat);
        Assert.Equal((3, one), (s.GetProperty("unread").GetInt32(), Id(s.GetProperty("firstUnread")))); // your own message in between doesn't hide what came before it
        await Read(dev, chat);
        Assert.Equal(JsonValueKind.Null, (await State(dev, chat)).GetProperty("firstUnread").ValueKind);

        Assert.Equal(2, (await Ok(dev.Http.PostAsJsonAsync($"/api/conversations/{chat}/unread", new { messageId = two }))).GetProperty("unread").GetInt32());
        s = await State(dev, chat);
        Assert.Equal((2, two), (s.GetProperty("unread").GetInt32(), Id(s.GetProperty("firstUnread"))));
        Assert.Equal(2, (await Ok(dev.Http.GetAsync("/api/conversations/unread"))).GetProperty("unread").GetInt32());
        Assert.Equal([dev.Id], Ids(await Info(ana, three), "seen")); // what they saw, they saw
        await Read(dev, chat);
        Assert.Equal(1, (await Ok(dev.Http.PostAsJsonAsync($"/api/conversations/{chat}/unread", new { }))).GetProperty("unread").GetInt32()); // the newest
        var quiet = Id(await Ok(ana.Http.PostAsJsonAsync("/api/conversations/direct", new { memberId = qa.Id })));
        Assert.Equal(HttpStatusCode.Conflict, (await ana.Http.PostAsJsonAsync($"/api/conversations/{quiet}/unread", new { })).StatusCode);
    }

    [Fact]
    public async Task Sending_again_never_doubles_a_message()
    {
        var chat = await Direct(); var key = Guid.NewGuid();
        var file = Id(await Ok(ana.Http.PostAsync($"/api/conversations/{chat}/attachments?name=a.txt&type=text/plain", new ByteArrayContent("hi"u8.ToArray()))));
        Task<HttpResponseMessage> Post() => ana.Http.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "Once", clientId = key, attachmentIds = new[] { file } });
        var first = await Ok(Post()); var again = await Ok(Post());
        Assert.Equal(Id(first), Id(again)); Assert.Equal(key, again.GetProperty("clientId").GetGuid()); Assert.Single(again.GetProperty("attachments").EnumerateArray());
        var burst = Guid.NewGuid();
        var all = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Send(ana, chat, "At once", burst)));
        Assert.Single(all.Select(Id).Distinct());
        Assert.Equal(2, (await Ok(dev.Http.GetAsync($"/api/conversations/{chat}/messages"))).GetArrayLength());
        // Someone else's key is theirs: the same one from another person is another message.
        Assert.NotEqual(Id(first), Id(await Send(dev, chat, "Mine", key)));
        var other = await Group();
        Assert.Equal(HttpStatusCode.BadRequest, (await ana.Http.PostAsJsonAsync($"/api/conversations/{other}/messages", new { body = "Once", clientId = key })).StatusCode);
    }
}
