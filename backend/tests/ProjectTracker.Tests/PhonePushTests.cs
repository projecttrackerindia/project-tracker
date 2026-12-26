using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>Notifications to the Android app, against a stand-in for Google.</summary>
public sealed class PhonePushTests : IAsyncLifetime
{
    private static readonly byte[] Key = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    private WebApplication _google = null!;
    private string _at = "", _answer = "{}"; private int _status = 200, _tokens;
    private readonly List<(string Auth, string Path, JsonElement Body)> _sent = [];

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateBuilder(); b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders();
        _google = b.Build();
        _google.MapGet("/computeMetadata/v1/instance/service-accounts/default/token", (HttpRequest r) => r.Headers["Metadata-Flavor"] == "Google" && r.Query["scopes"] == "https://www.googleapis.com/auth/firebase.messaging"
            ? Results.Json(new { access_token = "t" + ++_tokens, expires_in = 3600 }) : Results.StatusCode(403));
        _google.MapPost("/v1/projects/{**rest}", async (HttpRequest r) => { _sent.Add((r.Headers.Authorization.ToString(), r.Path, await r.ReadFromJsonAsync<JsonElement>())); return Results.Text(_answer, "application/json", statusCode: _status); });
        await _google.StartAsync();
        _at = _google.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }
    public async Task DisposeAsync() => await _google.DisposeAsync();

    private PhonePush Make(string project = "my-project")
    {
        var s = new ServiceCollection(); s.AddHttpClient("push");
        return new(s.BuildServiceProvider().GetRequiredService<IHttpClientFactory>(), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Push:Project"] = project, ["Push:AppId"] = "1:2:android:3", ["Push:Url"] = _at, ["Files:MetadataUrl"] = _at }).Build(),
            TimeProvider.System, NullLogger<PhonePush>.Instance);
    }
    private static PushDevice Phone() => new() { Device = "phone-1", Endpoint = PhonePush.Address("abcdefghij:APA91bXyz_-0123456789")!, PublicKey = [], Auth = Key };
    private static Task<PhonePush.Result> Send(PhonePush p, string title = "Nadia sent a message", string body = "", string group = "messages") => p.SendAsync(Phone(), Guid.NewGuid(), "message", group, title, body, "/messages?c=1", "/messages?c=1", [], default);

    private static string Open(string sealedText)
    {
        var b = Base64Url.DecodeFromChars(sealedText); var text = new byte[b.Length - 28];
        using var aes = new AesGcm(Key, 16); aes.Decrypt(b.AsSpan(0, 12), b.AsSpan(12, text.Length), b.AsSpan(b.Length - 16), text, "pt-phone-1"u8);
        return Encoding.UTF8.GetString(text);
    }

    [Fact] // the same example is in mobile/native/test/SealedTest.java
    public void The_phone_can_open_what_the_server_seals() =>
        Assert.Equal("ZGVmZ2hpamtsbW5vMzmqDw2FM7wEQBGJvgwL3S-ndXnqC5YWh6jDPdtTOsYdyz2-agpg5pEZKJgenlxaXUB4", PhonePush.Seal(Encoding.UTF8.GetBytes("{\"title\":\"Nadia messaged you 🎉\"}"), Key, [.. Enumerable.Range(100, 12).Select(i => (byte)i)]));

    [Fact]
    public async Task Google_carries_it_and_can_not_read_it()
    {
        var p = Make();
        Assert.Equal(PhonePush.Result.Sent, await Send(p)); Assert.Equal(PhonePush.Result.Sent, await Send(p, string.Concat(Enumerable.Repeat("😀", 500)), new string('x', 9000), "calls"));
        Assert.Equal(1, _tokens); // kept until it runs out
        Assert.All(_sent, s => Assert.Equal(("Bearer t1", "/v1/projects/my-project/messages:send"), (s.Auth, s.Path)));
        var m = _sent[0].Body.GetProperty("message");
        Assert.Equal(["android", "data", "token"], m.EnumerateObject().Select(x => x.Name).Order()); Assert.DoesNotContain("Nadia", m.ToString()); Assert.DoesNotContain("/messages?c", m.ToString());
        using var note = JsonDocument.Parse(Open(m.GetProperty("data").GetProperty("e").GetString()!));
        Assert.Equal(("Nadia sent a message", "/messages?c=1", "messages"), (note.RootElement.GetProperty("title").GetString(), note.RootElement.GetProperty("link").GetString(), note.RootElement.GetProperty("group").GetString()));
        Assert.True(_sent[1].Body.ToString().Length < 4000); Assert.Equal("60s", _sent[1].Body.GetProperty("message").GetProperty("android").GetProperty("ttl").GetString());
        Assert.NotEqual("", Open(_sent[1].Body.GetProperty("message").GetProperty("data").GetProperty("e").GetString()!));
    }

    [Fact]
    public async Task A_removed_app_is_forgotten_and_trouble_is_not()
    {
        var p = Make();
        (_status, _answer) = (404, """{"error":{"status":"NOT_FOUND","details":[{"errorCode":"UNREGISTERED"}]}}"""); Assert.Equal(PhonePush.Result.Gone, await Send(p));
        (_status, _answer) = (401, "{}"); Assert.Equal(PhonePush.Result.Failed, await Send(p));
        (_status, _answer) = (200, "{}"); Assert.Equal(PhonePush.Result.Sent, await Send(p)); Assert.Equal(2, _tokens); // asked for a new one
        (_status, _answer) = (404, """{"error":{"status":"NOT_FOUND"}}"""); Assert.Equal(PhonePush.Result.Failed, await Send(p)); // our own mistake must not wipe everybody's phone
        Assert.False(Make("").On);
        foreach (var bad in new[] { null, "", "short", "https://evil.example/abcdefghijklmnop", "abcdefghijklmnopqrstu/../x", new string('a', 901) }) Assert.Null(PhonePush.Address(bad));
    }
}
