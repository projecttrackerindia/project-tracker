using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectTracker.Api.Services.Files;

namespace ProjectTracker.Tests;

public class VirusScannerTests
{
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero); public override DateTimeOffset GetUtcNow() => Now; }

    /// <summary>A stand-in for the service, speaking HTTP/2 without TLS as Cloud Run does to the container.</summary>
    private sealed class Service : IAsyncDisposable
    {
        public readonly List<string> Calls = []; public Func<HttpContext, Task<(int Status, string Json)>> Scan = async c => { await c.Request.Body.CopyToAsync(Stream.Null); return (200, Clean); };
        public const string Clean = """{"result":"clean","engine":"1.5.5/28210","signatures":"2026-12-13T06:26:32Z"}""";
        private readonly WebApplication _app;
        public string Url => _app.Urls.First();
        public Service()
        {
            var b = WebApplication.CreateSlimBuilder();
            b.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = null; k.Listen(IPAddress.Loopback, 0, l => l.Protocols = HttpProtocols.Http2); });
            _app = b.Build();
            _app.Run(async c =>
            {
                lock (Calls) Calls.Add(c.Request.Path);
                var (status, json) = c.Request.Path == "/scan" ? await Scan(c) : (200, Clean.Replace("clean", "ready"));
                c.Response.StatusCode = status; c.Response.ContentType = "application/json"; await c.Response.WriteAsync(json);
            });
            _app.StartAsync().GetAwaiter().GetResult();
        }
        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    private static VirusScanner Client(string? url, Clock? clock = null, HttpClient? http = null) => new(http ?? VirusScanner.Client(),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Files:ScannerUrl"] = url, ["Files:MetadataUrl"] = "http://metadata.test" }).Build(), clock ?? new Clock(), NullLogger<VirusScanner>.Instance);
    private static Task<FileCheck> Send(VirusScanner s, byte[]? data = null) { data ??= [1, 2, 3]; return s.ScanAsync(new MemoryStream(data), data.Length, CancellationToken.None); }

    [Fact]
    public async Task Without_an_address_it_is_off()
    {
        var s = Client(null);
        Assert.False(s.Configured); Assert.Equal((FileVerdict.Unknown, "off"), (await Send(s)) is var c ? (c.Verdict, c.Code) : default);
    }

    [Theory]
    [InlineData("clean", "", FileVerdict.Clean, "ok")]
    [InlineData("found", "Eicar-Test-Signature", FileVerdict.Blocked, "virus")]
    [InlineData("found", "Heuristics.Phishing.Email", FileVerdict.Careful, "suspicious")]
    [InlineData("partial", "Heuristics.Limits.Exceeded.MaxFileSize", FileVerdict.Careful, "scan-partial")]
    [InlineData("strange", "", FileVerdict.Unknown, "scanner-down")]
    public async Task Answers_become_verdicts(string result, string name, FileVerdict verdict, string code)
    {
        await using var service = new Service { Scan = c => Task.FromResult((200, Service.Clean.Replace("clean", result).Replace("{", $"{{\"name\":\"{name}\","))) };
        var check = await Send(Client(service.Url));
        Assert.Equal((verdict, code), (check.Verdict, check.Code));
        if (verdict != FileVerdict.Unknown) Assert.Equal("ClamAV 1.5.5-28210 2026-12-13", check.Engine);
    }

    [Fact]
    public async Task Ninety_nine_megabytes_arrive_whole_over_http2_without_a_name()
    {
        var data = RandomNumberGenerator.GetBytes(99 << 20); string? protocol = null, headers = null; byte[]? hash = null; long? length = 0;
        await using var service = new Service { Scan = async c => { protocol = c.Request.Protocol; length = c.Request.ContentLength; headers = string.Join(",", c.Request.Headers.Keys); hash = await SHA256.HashDataAsync(c.Request.Body); return (200, Service.Clean); } };
        Assert.Equal(FileVerdict.Clean, (await Send(Client(service.Url), data)).Verdict);
        Assert.Equal("HTTP/2", protocol); Assert.Equal(data.Length, length); Assert.Equal(SHA256.HashData(data), hash);
        Assert.DoesNotContain("Disposition", headers);
    }

    [Fact]
    public async Task It_wakes_the_service_first_and_tries_a_failed_file_once_more_from_the_start()
    {
        var turn = 0; var sizes = new List<long>();
        await using var service = new Service();
        service.Scan = async c => { var m = new MemoryStream(); await c.Request.Body.CopyToAsync(m); sizes.Add(m.Length); return turn++ == 0 ? (503, "{}") : (200, Service.Clean); };
        var s = Client(service.Url);
        Assert.Equal(FileVerdict.Clean, (await Send(s)).Verdict);
        Assert.Equal(["/ready", "/scan", "/ready", "/scan"], service.Calls); Assert.Equal([3, 3], sizes);
        service.Calls.Clear(); await Send(s);
        Assert.Equal(["/scan"], service.Calls); // awake: no extra question
    }

    [Fact]
    public async Task After_three_failures_it_pauses_and_then_tries_again()
    {
        var clock = new Clock(); await using var service = new Service { Scan = _ => Task.FromResult((503, "{}")) };
        var s = Client(service.Url, clock);
        for (var i = 0; i < 3; i++) Assert.Equal(FileVerdict.Unknown, (await Send(s)).Verdict);
        var calls = service.Calls.Count;
        Assert.True(s.State.Paused); await Send(s); Assert.Equal(calls, service.Calls.Count); // nothing is sent while paused
        clock.Now += TimeSpan.FromMinutes(3); service.Scan = _ => Task.FromResult((200, Service.Clean));
        Assert.Equal(FileVerdict.Clean, (await Send(s)).Verdict); Assert.False(s.State.Paused); Assert.Null(s.State.LastProblem);
    }

    private sealed class Fake(List<HttpRequestMessage> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage m, CancellationToken ct)
        {
            seen.Add(m);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = m.RequestUri!.Host == "metadata.test" ? new StringContent("the-token\n") : new StringContent(Service.Clean, null, "application/json") });
        }
    }

    [Fact]
    public async Task It_proves_who_it_is_with_a_token_for_that_address_only()
    {
        var seen = new List<HttpRequestMessage>(); var s = Client("https://scanner.example.run.app/", http: new HttpClient(new Fake(seen)));
        await Send(s); await Send(s);
        var ask = Assert.Single(seen, m => m.RequestUri!.Host == "metadata.test");
        Assert.Contains("audience=https%3A%2F%2Fscanner.example.run.app", ask.RequestUri!.AbsoluteUri); Assert.EndsWith(".app", ask.RequestUri.AbsoluteUri);
        Assert.Equal("Google", ask.Headers.GetValues("Metadata-Flavor").Single()); Assert.Null(ask.Headers.Authorization);
        Assert.All(seen.Where(m => m != ask), m => { Assert.Equal("Bearer the-token", m.Headers.Authorization!.ToString()); Assert.Equal(HttpVersion.Version20, m.Version); });
    }

    /// <summary>Against the real container: SCANNER_URL=http://localhost:18080 dotnet test --filter VirusScannerTests</summary>
    [Fact]
    public async Task The_real_engine_when_it_runs()
    {
        if (Environment.GetEnvironmentVariable("SCANNER_URL") is not { Length: > 0 } url) return;
        var s = Client(url);
        Assert.Equal("virus", (await Send(s, FileRules.Eicar)).Code); Assert.Equal("virus", (await Send(s, Samples.Zip(("a.txt", FileRules.Eicar)))).Code);
        Assert.Equal(FileVerdict.Clean, (await Send(s, RandomNumberGenerator.GetBytes(99 << 20))).Verdict); Assert.NotNull(s.State.Signatures);
    }
}
