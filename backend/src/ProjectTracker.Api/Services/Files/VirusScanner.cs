using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ProjectTracker.Api.Services.Files;

/// <summary>For Admin, Health.</summary>
/// <param name="Paused">Several calls failed, so nothing is sent for a short while.</param>
/// <param name="Signatures">The date of the virus list. Files checked with an older one are worth checking again.</param>
public sealed record ScannerState(bool Configured, bool Paused, DateTimeOffset? LastAnswer, string? Engine, DateTimeOffset? Signatures, string? LastProblem);

/// <summary>
/// Sends files to our own ClamAV service (deploy/scanner), which sleeps when nobody needs it. The first call after a quiet time wakes it,
/// which takes about 20 seconds. Streams over HTTP/2: Cloud Run refuses bodies over 32 MiB otherwise.
/// It is told nothing about a file: no name, no workspace.
/// </summary>
public sealed class VirusScanner(HttpClient http, IConfiguration config, TimeProvider clock, ILogger<VirusScanner> log) : IVirusScanner
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMinutes(10), Pause = TimeSpan.FromMinutes(2);
    private readonly Uri? _url = Uri.TryCreate(config["Files:ScannerUrl"], UriKind.Absolute, out var u) ? new Uri(u.GetLeftPart(UriPartial.Authority)) : null;
    private readonly string _metadata = config["Files:MetadataUrl"] ?? "http://metadata.google.internal";
    private readonly SemaphoreSlim _tokenGate = new(1, 1), _two = new(2, 2); // the service runs at most two at a time, one file each
    private (string Token, DateTimeOffset Until) _token;
    private int _failures; private DateTimeOffset _pausedUntil, _lastAnswer; private string? _engine, _problem; private DateTimeOffset? _signatures;

    private sealed record Answer(string Result, string? Name, string? Engine, DateTimeOffset? Signatures);

    /// <summary>The settings its HttpClient needs. Calls may run at the same time; each file has its own time limit.</summary>
    public static HttpClient Client() => new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(10), AllowAutoRedirect = false })
    { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact };

    public bool Configured => _url is not null;
    public ScannerState State => new(Configured, clock.GetUtcNow() < _pausedUntil, _lastAnswer == default ? null : _lastAnswer, _engine, _signatures, _problem);

    public async Task<FileCheck> ScanAsync(Stream content, long size, CancellationToken ct)
    {
        if (_url is null) return Unknown("off", "The antivirus check isn't set up.");
        if (clock.GetUtcNow() < _pausedUntil) return Unknown("scanner-down", "The antivirus check isn't answering right now. It will be tried again.");
        await _two.WaitAsync(ct);
        try { return await TryAsync(content, size, ct); }
        finally { _two.Release(); }
    }

    private async Task<FileCheck> TryAsync(Stream content, long size, CancellationToken ct)
    {
        var start = content.CanSeek ? content.Position : 0;
        for (var turn = 0; ; turn++)
        {
            try
            {
                // Wake it with a small question first, so a 99 MB file isn't left waiting on a connection that may time out.
                if (turn > 0 || clock.GetUtcNow() - _lastAnswer > Quiet) await SendAsync(HttpMethod.Get, "/ready", null, 0, TimeSpan.FromSeconds(100), ct);
                var a = await SendAsync(HttpMethod.Post, "/scan", content, size, TimeSpan.FromSeconds(125), ct);
                _failures = 0; _problem = null;
                return Judge(a);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                _problem = e is HttpRequestException { StatusCode: { } s } ? $"HTTP {(int)s}" : e.GetType().Name; // never the address, a token or anything about the file
                if (turn == 0 && content.CanSeek && e is not HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.RequestEntityTooLarge })
                { content.Position = start; continue; }
                if (e is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized }) _token = default;
                if (Interlocked.Increment(ref _failures) >= 3) { _pausedUntil = clock.GetUtcNow() + Pause; Interlocked.Exchange(ref _failures, 2); } // after the pause one failure is enough
                log.LogWarning("The antivirus service did not answer: {Problem}", _problem);
                return Unknown("scanner-down", "The antivirus check isn't answering right now. It will be tried again.");
            }
        }
    }

    private FileCheck Judge(Answer a) => a.Result switch
    {
        "clean" => Check(FileVerdict.Clean, "ok", ""),
        "partial" => Check(FileVerdict.Careful, "scan-partial", "This file is too big or too deeply packed for a complete antivirus check. Open it only if you know the sender."),
        // "Heuristics" are guesses by the engine, not a known virus.
        "found" when a.Name?.StartsWith("Heuristics.", StringComparison.Ordinal) == true => Check(FileVerdict.Careful, "suspicious", "The antivirus check found something unusual in this file. Open it only if you know the sender and were expecting it."),
        "found" => Check(FileVerdict.Blocked, "virus", $"This file has a known virus in it ({Safe(a.Name)}), so it was erased."),
        _ => Unknown("scanner-down", "The antivirus check isn't answering right now. It will be tried again."),
    };

    private static string Safe(string? name) => string.Concat((name ?? "unknown").Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_').Take(60));
    private FileCheck Check(FileVerdict v, string code, string message) => new(v, code, message, "", $"ClamAV {_engine} {_signatures:yyyy-MM-dd}".TrimEnd(), clock.GetUtcNow());
    private FileCheck Unknown(string code, string message) => new(FileVerdict.Unknown, code, message, "", "none", clock.GetUtcNow());

    private async Task<Answer> SendAsync(HttpMethod method, string path, Stream? body, long size, TimeSpan limit, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); stop.CancelAfter(limit);
        using var m = new HttpRequestMessage(method, new Uri(_url!, path)) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        if (_url!.Scheme == Uri.UriSchemeHttps) m.Headers.Authorization = new("Bearer", await TokenAsync(stop.Token));
        if (body is not null)
        {
            m.Content = new StreamContent(new KeepOpen(body), 128 * 1024);
            m.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            m.Content.Headers.ContentLength = size;
        }
        using var r = await http.SendAsync(m, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        r.EnsureSuccessStatusCode();
        var a = await r.Content.ReadFromJsonAsync<Answer>(JsonSerializerOptions.Web, stop.Token) ?? throw new JsonException("No answer.");
        if (a.Result is not ("ready" or "clean" or "found" or "partial")) throw new JsonException("Not an answer.");
        _lastAnswer = clock.GetUtcNow(); _engine = Safe(a.Engine?.Replace('/', '-')); _signatures = a.Signatures;
        return a;
    }

    /// <summary>Google's proof of who this server is, made for the scanner's address only. No key is stored anywhere.</summary>
    private async Task<string> TokenAsync(CancellationToken ct)
    {
        if (_token.Until > clock.GetUtcNow()) return _token.Token;
        await _tokenGate.WaitAsync(ct);
        try
        {
            if (_token.Until > clock.GetUtcNow()) return _token.Token;
            using var m = new HttpRequestMessage(HttpMethod.Get, $"{_metadata}/computeMetadata/v1/instance/service-accounts/default/identity?audience={Uri.EscapeDataString(_url!.GetLeftPart(UriPartial.Authority))}")
            { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
            m.Headers.Add("Metadata-Flavor", "Google");
            using var r = await http.SendAsync(m, ct);
            r.EnsureSuccessStatusCode();
            var token = (await r.Content.ReadAsStringAsync(ct)).Trim();
            _token = (token, clock.GetUtcNow() + TimeSpan.FromMinutes(45)); // they last an hour
            return token;
        }
        finally { _tokenGate.Release(); }
    }

    /// <summary>The request closes its body when it is done, but a retry needs the stream again.</summary>
    private sealed class KeepOpen(Stream s) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) => s.ReadAsync(b, ct);
        public override Task<int> ReadAsync(byte[] b, int o, int n, CancellationToken ct) => s.ReadAsync(b, o, n, ct);
        public override int Read(byte[] b, int o, int n) => s.Read(b, o, n);
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin w) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }
}

public static class FileCheckSetup
{
    /// <summary>One scanner for the whole app, because it remembers its token and whether the service is up.</summary>
    public static IServiceCollection AddFileChecks(this IServiceCollection services) => services
        .AddSingleton<IFileInspector>(new FileInspector())
        .AddSingleton(s => new VirusScanner(VirusScanner.Client(), s.GetRequiredService<IConfiguration>(), s.GetService<TimeProvider>() ?? TimeProvider.System, s.GetRequiredService<ILogger<VirusScanner>>()))
        .AddSingleton<IVirusScanner>(s => s.GetRequiredService<VirusScanner>());
}
