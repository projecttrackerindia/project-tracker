using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

/// <summary>
/// Notifications for the Android app, brought by Firebase Cloud Messaging. Google sees which phone gets something and when, never what:
/// the text is sealed with a key that the phone made up and only it and this server have. No key of Google's is stored: the server
/// proves who it is through its own machine (Files:MetadataUrl), as for the virus scanner.
/// </summary>
public sealed partial class PhonePush(IHttpClientFactory http, IConfiguration config, TimeProvider clock, ILogger<PhonePush> log)
{
    private const string Prefix = "fcm:";
    private static readonly byte[] Aad = "pt-phone-1"u8.ToArray();
    private readonly string _project = config["Push:Project"] ?? "";
    private readonly string _metadata = config["Files:MetadataUrl"] ?? "http://metadata.google.internal";
    private readonly string _fcm = config["Push:Url"] ?? "https://fcm.googleapis.com"; // another address only in tests
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string Token, DateTimeOffset Until) _token = ("", default);

    /// <summary>What the app needs to be reachable. Google makes these for every app that uses Firebase and they are no secret; sending needs the server's own identity.</summary>
    public sealed record Setup(bool On, string? Project, string? AppId, string? ApiKey, string? Sender);
    public bool On => _project.Length > 0 && config["Push:AppId"] is { Length: > 0 };
    public Setup ForApp => On ? new(true, _project, config["Push:AppId"], config["Push:ApiKey"], config["Push:Sender"]) : new(false, null, null, null, null);
    public static bool Is(PushDevice d) => d.Endpoint.StartsWith(Prefix, StringComparison.Ordinal);

    [GeneratedRegex("^[A-Za-z0-9_:-]{20,900}$")] private static partial Regex Token();
    /// <summary>How a phone is kept, or null when it isn't one.</summary>
    public static string? Address(string? token) => token is not null && Token().IsMatch(token) ? Prefix + token : null;

    /// <summary>nonce (12), text, tag (16). The nonce is given only by the test that the app's own code is checked against.</summary>
    public static string Seal(byte[] text, byte[] key, byte[]? nonce = null)
    {
        nonce ??= RandomNumberGenerator.GetBytes(12);
        var box = new byte[text.Length]; var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, text, box, tag, Aad);
        return Base64Url.EncodeToString((byte[])[.. nonce, .. box, .. tag]);
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 2]) ? max - 2 : max - 1)] + "…";

    private async Task<string> AccessAsync(CancellationToken ct)
    {
        if (_token.Until > clock.GetUtcNow()) return _token.Token;
        await _gate.WaitAsync(ct);
        try
        {
            if (_token.Until > clock.GetUtcNow()) return _token.Token;
            using var m = new HttpRequestMessage(HttpMethod.Get, $"{_metadata}/computeMetadata/v1/instance/service-accounts/default/token?scopes=https://www.googleapis.com/auth/firebase.messaging");
            m.Headers.Add("Metadata-Flavor", "Google");
            using var r = await http.CreateClient("push").SendAsync(m, ct);
            r.EnsureSuccessStatusCode();
            using var a = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            _token = (a.RootElement.GetProperty("access_token").GetString()!, clock.GetUtcNow().AddSeconds(Math.Max(0, a.RootElement.GetProperty("expires_in").GetInt32() - 120)));
            return _token.Token;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Gone: that phone took the app away, so its address should be deleted. Sent: Google took it.</summary>
    public enum Result { Sent, Failed, Gone }

    public async Task<Result> SendAsync(PushDevice d, Guid id, string kind, string group, string title, string body, string link, string tag, PressButton[] acts, CancellationToken ct)
    {
        if (!On) return Result.Failed;
        try
        {
            var text = JsonSerializer.SerializeToUtf8Bytes(new { id, kind, group, title = Short(title, 160), body = Short(body, 400), link = Short(link, 300), tag = Short(tag, 300), acts });
            var message = new { message = new { token = d.Endpoint[Prefix.Length..], data = new { e = Seal(text, d.Auth) }, android = new { priority = "HIGH", ttl = group == "calls" ? "60s" : "43200s" } } };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_fcm}/v1/projects/{_project}/messages:send") { Content = new StringContent(JsonSerializer.Serialize(message), Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessAsync(ct));
            using var res = await http.CreateClient("push").SendAsync(req, ct);
            if (res.IsSuccessStatusCode) return Result.Sent;
            var why = await res.Content.ReadAsStringAsync(ct);
            if (why.Contains("UNREGISTERED") || why.Contains("SENDER_ID_MISMATCH")) return Result.Gone;
            if (res.StatusCode == HttpStatusCode.Unauthorized) _token = default;
            log.LogWarning("Phone notifications: Google answered {Status}", (int)res.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { log.LogWarning("Phone notifications: Google couldn't be reached"); }
        return Result.Failed;
    }
}
