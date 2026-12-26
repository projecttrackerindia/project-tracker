using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

public sealed class PresenceRulesTests
{
    // Wednesday 23 December 2026, 11:00 in India.
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 5, 30, 0, TimeSpan.Zero);
    private static readonly Guid Who = Guid.NewGuid();

    private static SpaceFacts Facts(PresenceChoice? choice = null, AlertChoice? alerts = null, LeaveRequest[]? leave = null, Holiday[]? holidays = null) => new()
    {
        Workspace = new Workspace { Name = "Test" }, Hours = new WorkHours(), Members = new() { [Who] = null },
        Leave = (leave ?? []).ToLookup(l => l.MemberId), Holidays = [.. holidays ?? []], Watched = [],
        Choices = choice is null ? [] : new() { [Who] = choice }, Alerts = alerts is null ? [] : new() { [Who] = alerts },
    };
    private static LeaveRequest Off(LeaveType type, int from, int to) => new() { MemberId = Who, Type = type, Status = LeaveStatus.Approved, StartDate = new(2026, 12, from), EndDate = new(2026, 12, to) };
    private static PresenceRules.Live Here(DateTimeOffset at) { var l = new PresenceRules.Live(); l.Beat("a", "pc", true, at); return l; }
    private static string State(SpaceFacts f, PresenceRules.Live? l, DateTimeOffset at) => PresenceRules.Show(Who, f, l, at).State;

    [Fact]
    public void Away_after_ten_minutes_and_back_on_the_first_use()
    {
        var l = Here(Now); var f = Facts();
        Assert.Equal("available", State(f, l, Now.AddMinutes(9)));
        l.Beat("a", "pc", false, Now.AddMinutes(10));
        Assert.Equal("away", State(f, l, Now.AddMinutes(10)));
        l.Beat("phone", "phone", true, Now.AddMinutes(11)); // any of the person's devices counts
        Assert.Equal("available", State(f, l, Now.AddMinutes(11)));
    }

    [Fact]
    public void A_reload_does_not_flicker_and_a_silent_connection_ends()
    {
        var l = Here(Now); var f = Facts();
        l.Connections.Clear(); l.GoneAt = Now;
        Assert.Equal("available", State(f, l, Now.AddSeconds(40)));
        Assert.Equal("offline", State(f, l, Now.AddSeconds(46)));
        l = Here(Now); l.Sweep(Now.AddMinutes(2)); Assert.Single(l.Connections);
        l.Sweep(Now.AddMinutes(4)); Assert.Empty(l.Connections);
    }

    [Fact]
    public void A_call_ends_after_steady_use_or_an_hour()
    {
        var l = Here(Now); var f = Facts();
        l.StartCall(Now);
        Assert.Equal("call", State(f, l, Now.AddMinutes(20))); // away in the other tab, still in the call
        l.Beat("a", "pc", true, Now.AddMinutes(20)); // back for a look
        for (var i = 21; i < 25; i++) l.Beat("a", "pc", true, Now.AddMinutes(i));
        Assert.Equal("call", State(f, l, Now.AddMinutes(24)));
        l.Beat("a", "pc", true, Now.AddMinutes(25));
        Assert.Equal("available", State(f, l, Now.AddMinutes(25)));
        l.StartCall(Now); Assert.NotEqual("call", State(f, l, Now.AddMinutes(61)));
    }

    [Fact]
    public void Leave_never_says_which_kind_and_knows_the_day_back()
    {
        // Sick until Thursday, Friday is a holiday, then the weekend.
        var f = Facts(leave: [Off(LeaveType.Sick, 22, 24)], holidays: [new Holiday { Name = "Christmas", Date = new(2026, 12, 25) }]);
        var p = PresenceRules.Show(Who, f, Here(Now), Now);
        Assert.Equal(("leave", new DateOnly(2026, 12, 28)), (p.State, p.Back));
        Assert.DoesNotContain("sick", JsonSerializer.Serialize(p), StringComparison.OrdinalIgnoreCase);
        p = PresenceRules.Show(Who, Facts(leave: [Off(LeaveType.WorkFromHome, 23, 23)]), Here(Now), Now);
        Assert.Equal(("available", "home"), (p.State, p.Place));
    }

    [Fact]
    public void Hiding_and_appearing_offline_show_nothing_more()
    {
        Assert.Equal(new PresenceDto(Who, "none"), PresenceRules.Show(Who, Facts(new PresenceChoice { Hidden = true, Text = "Lunch", LastSeen = new(2026, 12, 23) }), Here(Now), Now));
        var l = Here(Now); l.StartCall(Now);
        var p = PresenceRules.Show(Who, Facts(new PresenceChoice { Mode = PresenceMode.Offline, LastSeen = new(2026, 12, 22) }), l, Now);
        Assert.Equal(("offline", "yesterday"), (p.State, p.Seen));
        var focus = new PresenceChoice { Mode = PresenceMode.Focus, ModeUntil = Now.AddMinutes(30) };
        Assert.Equal("focus", State(Facts(focus), Here(Now), Now));
        var late = Here(Now.AddMinutes(31)); Assert.Equal("available", State(Facts(focus), late, Now.AddMinutes(31)));
    }

    [Fact]
    public void Quiet_after_work_in_focus_and_on_leave_with_exceptions()
    {
        var night = Now.AddHours(10);
        bool Quiet(SpaceFacts f, DateTimeOffset at, string kind = "assigned") => AlertRules.Quiet(f, Who, kind, AlertRules.Group(kind, ""), at);
        // Without a choice: only the night is quiet. An evening, a Saturday and a holiday are not.
        var xmas = Facts(holidays: [new Holiday { Name = "Christmas", Date = new(2026, 12, 25) }]);
        Assert.False(Quiet(Facts(), Now)); Assert.False(Quiet(Facts(), night)); Assert.False(Quiet(Facts(), Now.AddDays(3))); Assert.False(Quiet(xmas, Now.AddDays(2))); Assert.True(Quiet(Facts(), Now.AddHours(12)));
        var work = new AlertChoice { Quiet = QuietMode.AfterWork };
        Assert.False(Quiet(Facts(alerts: work), Now)); Assert.True(Quiet(Facts(alerts: work), night)); Assert.True(Quiet(Facts(alerts: work), Now.AddDays(3)));
        Assert.False(Quiet(Facts(alerts: new AlertChoice { Quiet = QuietMode.Never }), night));
        var own = new AlertChoice { Quiet = QuietMode.Custom, QuietFrom = new(22, 0), QuietTo = new(7, 0), CallsThrough = true };
        Assert.False(Quiet(Facts(alerts: own), night)); Assert.True(Quiet(Facts(alerts: own), Now.AddHours(12)));
        Assert.False(Quiet(Facts(alerts: own), Now.AddHours(12), "call"));
        Assert.True(Quiet(Facts(new PresenceChoice { Mode = PresenceMode.Focus, ModeUntil = Now.AddHours(1) }), Now, "message"));
        Assert.False(Quiet(Facts(new PresenceChoice { Mode = PresenceMode.Focus, ModeUntil = Now.AddHours(1) }, new AlertChoice { MentionsThrough = true }), Now, "message"));
        Assert.True(Quiet(Facts(leave: [Off(LeaveType.Leave, 23, 23)]), Now)); Assert.False(Quiet(Facts(leave: [Off(LeaveType.HalfDay, 23, 23)]), Now));
    }

    [Fact]
    public void Nothing_private_leaves_the_app()
    {
        Assert.Equal(("Meera asked for time off", "Wed 23 Dec"), AlertRules.Outside("approve-leave", "Meera asked for sick leave", "Wed 23 Dec"));
        Assert.Equal(("Your time off is approved", ""), AlertRules.Outside("leave-approved", "Your time off is approved", "Get well soon"));
        Assert.Equal("calls", AlertRules.Group("message", "Karan started a call in Mobile app"));
        Assert.Equal("messages", AlertRules.Group("message", "Karan sent you a message"));
    }
}

public sealed class WebPushTests
{
    private static byte[] B(string s) => Base64Url.DecodeFromChars(s);

    [Fact]
    public void Encrypts_exactly_like_the_example_in_the_standard() // RFC 8291, section 5
    {
        var sender = B("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        var box = WebPush.Encrypt(Encoding.UTF8.GetBytes("When I grow up, I want to be a watermelon"),
            B("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"), B("BTBZMqHH6r4Tts7J_aSIgg"), B("DGv6ra1nlYgDCS1FRnbzlw"),
            new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = sender[1..33], Y = sender[33..] }, D = B("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw") });
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN", Base64Url.EncodeToString(box));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("https://web.push.apple.com/abc", true)]
    [InlineData("https://wns2-pn1p.notify.windows.com/w/?token=abc", true)]
    [InlineData("http://fcm.googleapis.com/x", false)]
    [InlineData("https://fcm.googleapis.com:8443/x", false)]
    [InlineData("https://fcm.googleapis.com.evil.test/x", false)]
    [InlineData("https://evilpush.apple.com.test/x", false)]
    [InlineData("https://169.254.169.254/latest", false)]
    [InlineData("https://a@web.push.apple.com/x", false)]
    public void Only_the_browser_makers_own_services(string address, bool ok) => Assert.Equal(ok, WebPush.Allowed(address));
}

public sealed class PresenceApiTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(HttpClient Client, string Token, Guid Id)> SignInAsync(string email, string name, string? workspace = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var res = await client.VerifyAsync(new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var token = body.GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, token, body.GetProperty("me").GetProperty("memberId").GetGuid());
    }

    private async Task<HubConnection> ConnectAsync(string token)
    {
        var hub = new HubConnectionBuilder().WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/chat?access_token=" + token), o =>
        {
            o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
        }).Build();
        await hub.StartAsync();
        return hub;
    }

    private static async Task<JsonElement> PersonAsync(HttpClient c, Guid id) =>
        (await c.GetFromJsonAsync<JsonElement>("/api/presence")).GetProperty("people").EnumerateArray().First(p => p.GetProperty("id").GetGuid() == id);

    [Fact]
    public async Task Presence_alerts_choices_and_devices_work_together()
    {
        var a = await SignInAsync("owner@presence.test", "Ananya Rao", "Presence");
        (await a.Client.PostAsJsonAsync("/api/members/invite", new { emails = new[] { "meera@presence.test" }, role = "Member" })).EnsureSuccessStatusCode();
        var m = await SignInAsync("meera@presence.test", "Meera Iyer");
        var other = await SignInAsync("other@presence.test", "Someone Else", "Another");

        Assert.Equal("offline", (await PersonAsync(a.Client, m.Id)).GetProperty("state").GetString());
        await using var hub = await ConnectAsync(m.Token);
        var alerts = System.Threading.Channels.Channel.CreateUnbounded<JsonElement>();
        hub.On<JsonElement>("alert", x => alerts.Writer.TryWrite(x));
        async Task<JsonElement> Next() => await alerts.Reader.ReadAsync(new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
        await hub.InvokeAsync("Here", "pc-1", true);
        Assert.Equal("available", (await PersonAsync(a.Client, m.Id)).GetProperty("state").GetString());
        // Another workspace sees none of it.
        Assert.DoesNotContain((await other.Client.GetFromJsonAsync<JsonElement>("/api/presence")).GetProperty("people").EnumerateArray(), p => p.GetProperty("id").GetGuid() == m.Id);

        // A message arrives live, without its text. Quiet hours are off, so the time of day doesn't matter.
        var never = new { quiet = "Never", quietFrom = "19:00", quietTo = "09:00", callsThrough = false, mentionsThrough = false, appOff = new[] { "tasks" }, desktopOff = new[] { "messages", "made-up" } };
        var saved = await (await m.Client.PutAsJsonAsync("/api/alerts", never)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("messages", Assert.Single(saved.GetProperty("desktopOff").EnumerateArray()).GetString());
        var chat = (await (await a.Client.PostAsJsonAsync("/api/conversations/direct", new { memberId = m.Id })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await a.Client.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "the salary file" })).EnsureSuccessStatusCode();
        var alert = await Next();
        Assert.Equal("Ananya Rao sent you a message", alert.GetProperty("note").GetProperty("title").GetString());
        Assert.False(alert.GetProperty("quiet").GetBoolean()); Assert.False(alert.GetProperty("desktop").GetBoolean());
        Assert.DoesNotContain("salary", alert.GetRawText());
        async Task<int> Unread() => (await m.Client.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("unread").GetInt32();
        Assert.Equal(1, await Unread());
        await m.Client.GetAsync($"/api/conversations/{chat}/messages"); Assert.Equal(1, await Unread()); // fetching isn't reading
        await m.Client.PostAsJsonAsync($"/api/conversations/{chat}/read", new { }); // reading the chat clears the bell too
        Assert.Equal(0, await Unread());

        // Tasks are switched off on the bell: listed, already read, no alert.
        var project = await (await a.Client.PostAsJsonAsync("/api/projects", new { name = "App", memberIds = new[] { m.Id } })).Content.ReadFromJsonAsync<JsonElement>();
        (await a.Client.PostAsJsonAsync("/api/tasks", new { projectId = project.GetProperty("id").GetGuid(), title = "One", assigneeMemberId = m.Id })).EnsureSuccessStatusCode();
        var list = (await m.Client.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("items").EnumerateArray().First(n => n.GetProperty("kind").GetString() == "assigned");
        Assert.NotEqual(JsonValueKind.Null, list.GetProperty("readAt").ValueKind);

        // Focus makes the next message quiet, and shows until when.
        Assert.Equal(HttpStatusCode.BadRequest, (await m.Client.PutAsJsonAsync("/api/presence/mode", new { mode = "Focus" })).StatusCode);
        (await m.Client.PutAsJsonAsync("/api/presence/mode", new { mode = "Focus", until = DateTimeOffset.UtcNow.AddHours(1) })).EnsureSuccessStatusCode();
        Assert.Equal("focus", (await PersonAsync(a.Client, m.Id)).GetProperty("state").GetString());
        (await a.Client.PostAsJsonAsync($"/api/conversations/{chat}/messages", new { body = "hello" })).EnsureSuccessStatusCode();
        Assert.True((await Next()).GetProperty("quiet").GetBoolean());

        // A phone put away: the line is still open, but pushes go out from now on, until the app is in front again.
        var live = factory.Services.GetRequiredService<IPresence>(); var ws = Guid.Parse(new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(m.Token).Claims.First(c => c.Type == ProjectTracker.Api.Security.Claims.Workspace).Value);
        Assert.True(live.DeviceOpen(ws, m.Id, "pc-1")); await hub.InvokeAsync("Hidden"); Assert.False(live.DeviceOpen(ws, m.Id, "pc-1"));
        await hub.InvokeAsync("Here", "pc-1", true); Assert.True(live.DeviceOpen(ws, m.Id, "pc-1"));

        // "Tell me when they're back" is told once.
        (await a.Client.PutAsJsonAsync($"/api/presence/{m.Id}/watch", new { on = true })).EnsureSuccessStatusCode();
        await Task.Delay(2500); // the server has seen them in focus
        (await m.Client.PutAsJsonAsync("/api/presence/mode", new { mode = "Auto" })).EnsureSuccessStatusCode();
        JsonElement back = default;
        for (var i = 0; i < 40 && back.ValueKind == JsonValueKind.Undefined; i++)
        {
            await Task.Delay(250);
            back = (await a.Client.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("items").EnumerateArray().FirstOrDefault(n => n.GetProperty("kind").GetString() == "back");
        }
        Assert.Equal("Meera Iyer is back", back.GetProperty("title").GetString());
        Assert.Empty((await a.Client.GetFromJsonAsync<JsonElement>("/api/presence")).GetProperty("watching").EnumerateArray());

        // A status, then sharing nothing at all, not even the owner sees anything and the date is erased.
        (await m.Client.PutAsJsonAsync("/api/presence/status", new { emoji = "🎧", text = "Deep work" })).EnsureSuccessStatusCode();
        Assert.Equal("Deep work", (await PersonAsync(a.Client, m.Id)).GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await m.Client.PutAsJsonAsync("/api/presence/status", new { emoji = "<b>" })).StatusCode);
        (await m.Client.PutAsJsonAsync("/api/presence/share", new { on = false })).EnsureSuccessStatusCode();
        var hidden = await PersonAsync(a.Client, m.Id);
        Assert.Equal("none", hidden.GetProperty("state").GetString()); Assert.Equal(JsonValueKind.Null, hidden.GetProperty("text").ValueKind);
        await Task.Delay(2500);
        using (var scope = factory.Services.CreateScope())
            Assert.Null((await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<PresenceChoice>().IgnoreQueryFilters().FirstAsync(c => c.MemberId == m.Id)).LastSeen);

        // Only admins set work hours.
        Assert.Equal(HttpStatusCode.Forbidden, (await m.Client.PutAsJsonAsync("/api/work-hours", new { start = "10:00", end = "19:00" })).StatusCode);
        (await a.Client.PutAsJsonAsync("/api/work-hours", new { start = "10:00", end = "19:00" })).EnsureSuccessStatusCode();
        Assert.Equal("10:00:00", (await m.Client.GetFromJsonAsync<JsonElement>("/api/presence")).GetProperty("hours").GetProperty("start").GetString());

        // One key for the whole product, with the private half not readable in the database.
        var key = (await m.Client.GetFromJsonAsync<JsonElement>("/api/push/key")).GetProperty("key").GetString()!;
        Assert.Equal(65, Base64Url.DecodeFromChars(key).Length);
        Assert.Equal(key, (await other.Client.GetFromJsonAsync<JsonElement>("/api/push/key")).GetProperty("key").GetString());
        using var pair = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256); var q = pair.ExportParameters(false).Q;
        var p256dh = Base64Url.EncodeToString((byte[])[4, .. q.X!, .. q.Y!]); var auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        object Device(string endpoint) => new { endpoint, p256dh, auth, device = "pc-1" };
        Assert.Equal(HttpStatusCode.BadRequest, (await m.Client.PostAsJsonAsync("/api/push", Device("https://10.0.0.1/x"))).StatusCode);
        (await m.Client.PostAsJsonAsync("/api/push", Device("https://fcm.googleapis.com/fcm/send/one"))).EnsureSuccessStatusCode();
        // The same browser, now signed in as someone else in another workspace: it moves, so the first person's news stops there.
        (await other.Client.PostAsJsonAsync("/api/push", Device("https://fcm.googleapis.com/fcm/send/one"))).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
            Assert.Equal(other.Id, (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<PushDevice>().IgnoreQueryFilters().SingleAsync()).MemberId);
        (await other.Client.DeleteAsync("/api/push/pc-1")).EnsureSuccessStatusCode();
    }
}
