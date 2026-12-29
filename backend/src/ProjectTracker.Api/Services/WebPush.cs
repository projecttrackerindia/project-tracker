using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

/// <summary>Which group a notification belongs to, what may be said outside the app, and when to stay quiet.</summary>
public static class AlertRules
{
    public static readonly string[] Groups = ["messages", "mentions", "calls", "tasks", "time", "leave", "other"];

    public static string Group(string kind, string title) =>
        kind == "call" || kind == "message" && title.Contains(" started a call") ? "calls"
        : kind is "message" or "back" ? "messages"
        : kind is "mention" or "comment" ? "mentions"
        : kind.Contains("timesheet") || kind == "hours" ? "time"
        : kind.Contains("leave") ? "leave"
        : kind is "assigned" or "done" or "project" || kind.StartsWith("task") ? "tasks" : "other";

    /// <summary>For the desktop and lock screens: never message text, a kind of leave, or a note about it. Whoever decides sees the days, or they couldn't decide.</summary>
    public static (string Title, string Body) Outside(string kind, string title, string body) =>
        kind == "approve-leave" && title.IndexOf(" asked ", StringComparison.Ordinal) is > 0 and var at ? (title[..at] + " asked for time off", body)
        : (title, kind is "assigned" or "done" or "comment" or "approve-timesheet" or "project" or "hours" ? body : "");

    public static bool Has(string list, string group) => list.Split(',').Contains(group);

    public static bool Quiet(SpaceFacts f, Guid member, string kind, string group, DateTimeOffset now)
    {
        var a = f.Alerts.GetValueOrDefault(member) ?? new AlertChoice();
        if (group == "calls" ? a.CallsThrough : kind is "message" or "mention" && a.MentionsThrough) return false;
        if (PresenceRules.Focused(f.Choices.GetValueOrDefault(member), now)) return true;
        var local = f.Local(now);
        if (f.Away(member, DateOnly.FromDateTime(local))) return true;
        return a.Quiet switch
        {
            QuietMode.AfterWork => f.OutsideWork(member, now),
            QuietMode.Custom => SpaceFacts.Between(TimeOnly.FromDateTime(local), a.QuietFrom, a.QuietTo),
            _ => false,
        };
    }
}

public sealed record Alert(Guid WorkspaceId, Guid Id, Guid Recipient, string Kind, string Title, string Body, string Link, Guid? Task = null, Guid? Chat = null, Guid? Target = null);

public sealed class AlertQueue
{
    private readonly Channel<Alert> _q = Channel.CreateBounded<Alert>(new BoundedChannelOptions(20_000) { FullMode = BoundedChannelFullMode.DropOldest });
    public void Add(Alert a) => _q.Writer.TryWrite(a);
    public IAsyncEnumerable<Alert> ReadAllAsync(CancellationToken ct) => _q.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Watches what is saved, so every notification goes out live without the code that made it knowing about it, and presence notices
/// approved leave, new people and changed settings at once.
/// </summary>
public sealed class LiveChanges(AlertQueue queue, IPresence presence) : SaveChangesInterceptor
{
    private readonly List<Alert> _alerts = [];
    private readonly HashSet<Guid> _refresh = [];
    private readonly List<(Guid Ws, Guid Member)> _calls = [];

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
    {
        _alerts.Clear(); _refresh.Clear(); _calls.Clear();
        foreach (var x in e.Context!.ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList())
            switch (x.Entity)
            {
                case Notification n when x.State == EntityState.Added || x.State == EntityState.Modified && x.Property(nameof(Notification.CreatedAt)).IsModified: // brought to the top again: a chat has one line
                    var group = AlertRules.Group(n.Kind, n.Title);
                    // Switched off in the app: kept in the list, but already read.
                    if ((await presence.FactsAsync(n.WorkspaceId, ct)).Alerts.GetValueOrDefault(n.RecipientMemberId) is { } a && AlertRules.Has(a.AppOff, group)) n.ReadAt ??= DateTimeOffset.UtcNow;
                    else _alerts.Add(new(n.WorkspaceId, n.Id, n.RecipientMemberId, n.Kind, n.Title, n.Body, n.Link, n.TaskId, n.ConversationId, n.TargetId));
                    break;
                case Message { CallUrlCipher: not null } m when x.State == EntityState.Added: _calls.Add((m.WorkspaceId, m.AuthorMemberId)); break;
                case LeaveRequest or Member or Holiday or PresenceChoice or AlertChoice or WorkHours or ReturnWatch: _refresh.Add(((ITenantOwned)x.Entity).WorkspaceId); break;
                case Workspace w: _refresh.Add(w.Id); break;
            }
        return await base.SavingChangesAsync(e, result, ct);
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData e, int result, CancellationToken ct = default)
    {
        foreach (var ws in _refresh) presence.Refresh(ws);
        foreach (var (ws, member) in _calls) presence.Call(ws, member, true);
        foreach (var a in _alerts) queue.Add(a);
        _alerts.Clear(); _refresh.Clear(); _calls.Clear();
        return base.SavedChangesAsync(e, result, ct);
    }
}

/// <summary>Tells open tabs, and browsers where the app is closed.</summary>
public sealed class AlertWorker(AlertQueue queue, IPresence presence, WebPush push, PhonePush phone, PressKeys presses, IServiceScopeFactory scopes, IHubContext<ChatHub> hub, TimeProvider clock, ILogger<AlertWorker> log) : BackgroundService
{
    public static string Room(Guid memberId) => "alerts:" + memberId;

    protected override Task ExecuteAsync(CancellationToken stop) =>
        // A few at a time, so one slow push service doesn't hold up everybody.
        Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                await foreach (var a in queue.ReadAllAsync(stop))
                    try { await SendAsync(a, stop); }
                    catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "An alert wasn't sent"); }
            }
            catch (OperationCanceledException) { /* shutting down */ }
        }));

    private async Task SendAsync(Alert a, CancellationToken ct)
    {
        var facts = await presence.FactsAsync(a.WorkspaceId, ct);
        if (!facts.Members.ContainsKey(a.Recipient)) return;
        var group = AlertRules.Group(a.Kind, a.Title);
        var quiet = AlertRules.Quiet(facts, a.Recipient, a.Kind, group, clock.GetUtcNow());
        var desktop = !AlertRules.Has(facts.Alerts.GetValueOrDefault(a.Recipient)?.DesktopOff ?? "", group);
        var (title, body) = AlertRules.Outside(a.Kind, a.Title, a.Body);
        var tag = a.Link.StartsWith("/messages?c=") ? a.Link : a.Id.ToString();
        var button = PressKeys.For(a);
        // Open pages press as the person who is signed in there; only a device where the app is closed gets a key.
        object Note(PressButton[] acts) => new { id = a.Id, kind = a.Kind, group, title, body, link = a.Link, tag, acts };
        await hub.Clients.Group(Room(a.Recipient)).SendAsync("alert", new { note = Note(button is null ? [] : [button]), quiet, desktop, mute = presence.InCall(a.WorkspaceId, a.Recipient) }, ct);
        if (quiet || !desktop) return;
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(a.WorkspaceId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var since = clock.GetUtcNow().AddDays(-30);
        foreach (var d in await db.Set<PushDevice>().AsNoTracking().Where(d => d.MemberId == a.Recipient && d.LastUsedAt > since).ToListAsync(ct))
            // Phones always get it: Android puts an app to sleep without telling us, and the app itself says nothing while it is in front.
            if (PhonePush.Is(d)
                ? await phone.SendAsync(d, a.Id, a.Kind, group, title, body, a.Link, tag, presses.On(d, button), ct) == PhonePush.Result.Gone
                : !presence.DeviceOpen(a.WorkspaceId, a.Recipient, d.Device) && !await push.SendAsync(d, Note(presses.On(d, button)), tag, group, ct))
                await db.Set<PushDevice>().Where(x => x.Id == d.Id).ExecuteDeleteAsync(ct);
    }
}

/// <summary>Web Push: the message is encrypted for that one browser (RFC 8291) and signed with our own key (RFC 8292).</summary>
public sealed class WebPush(IHttpClientFactory http, IServiceScopeFactory scopes, IKeyWrapper keys, IConfiguration config, ILogger<WebPush> log)
{
    private const string Key = "push.keys";
    private static readonly byte[] Aad = Encoding.UTF8.GetBytes("platform:" + Key);
    private sealed record Saved(string Public, string Private);
    private readonly SemaphoreSlim _once = new(1, 1);
    private (byte[] Public, ECDsa Private)? _pair;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> _tokens = new();

    /// <summary>Only the browser makers' own push services, so the server can't be pointed anywhere else.</summary>
    public static bool Allowed(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0
        && (u.Host is "fcm.googleapis.com" or "web.push.apple.com" || new[] { ".push.services.mozilla.com", ".push.apple.com", ".notify.windows.com", ".push.samsungosp.com" }.Any(h => u.Host.EndsWith(h, StringComparison.Ordinal)));

    private static byte[] Point(ECParameters p) => [4, .. p.Q.X!, .. p.Q.Y!];
    private static ECParameters Params(byte[] point, byte[]? d = null) => new() { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..65] }, D = d };

    /// <summary>Made on first use and kept with the platform settings; the private half is wrapped by the key service.</summary>
    private async Task<(byte[] Public, ECDsa Private)> PairAsync(CancellationToken ct)
    {
        if (_pair is { } known) return known;
        await _once.WaitAsync(ct);
        try
        {
            if (_pair is { } made) return made;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            async Task<string?> Read() => await db.PlatformSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
            var text = await Read();
            if (text is null)
            {
                using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var p = fresh.ExportParameters(true);
                text = JsonSerializer.Serialize(new Saved(Base64Url.EncodeToString(Point(p)), Convert.ToBase64String(await keys.WrapAsync(p.D!, Aad, ct))));
                // Two servers starting together: the first one wins and both use its key.
                await db.Database.ExecuteSqlAsync($"""insert into "PlatformSettings" ("Key", "Value") values ({Key}, {text}) on conflict do nothing""", ct);
                text = (await Read())!;
            }
            var saved = JsonSerializer.Deserialize<Saved>(text)!;
            var pub = Base64Url.DecodeFromChars(saved.Public);
            _pair = (pub, ECDsa.Create(Params(pub, await keys.UnwrapAsync(Convert.FromBase64String(saved.Private), Aad, ct))));
            return _pair.Value;
        }
        finally { _once.Release(); }
    }

    public async Task<string> PublicKeyAsync(CancellationToken ct) => Base64Url.EncodeToString((await PairAsync(ct)).Public);

    public static bool KeysAreValid(byte[] publicKey, byte[] auth)
    {
        if (publicKey.Length != 65 || publicKey[0] != 4 || auth.Length != 16) return false;
        try { using var _ = ECDiffieHellman.Create(Params(publicKey)); return true; } catch (CryptographicException) { return false; }
    }

    /// <summary>The aes128gcm body for one browser. Salt and sender key are given only by the test with the standard's own example.</summary>
    public static byte[] Encrypt(byte[] text, byte[] theirPublic, byte[] auth, byte[]? salt = null, ECParameters? sender = null)
    {
        salt ??= RandomNumberGenerator.GetBytes(16);
        using var mine = sender is { } s ? ECDiffieHellman.Create(s) : ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var theirs = ECDiffieHellman.Create(Params(theirPublic));
        var my = Point(mine.ExportParameters(false));
        var shared = mine.DeriveRawSecretAgreement(theirs.PublicKey);
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, auth, [.. "WebPush: info\0"u8, .. theirPublic, .. my]);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());
        byte[] plain = [.. text, 2];
        var box = new byte[plain.Length]; var tag = new byte[16]; var size = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, 4096);
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, box, tag);
        return [.. salt, .. size, 65, .. my, .. box, .. tag];
    }

    private async Task<string> TokenAsync(string origin, CancellationToken ct)
    {
        if (_tokens.TryGetValue(origin, out var t) && t.Until > DateTimeOffset.UtcNow) return t.Token;
        var pair = await PairAsync(ct);
        static string B(object o) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(o));
        var contact = config["Smtp:ReplyTo"] is { Length: > 0 } r ? r : "support@projecttracker.in";
        var head = B(new { typ = "JWT", alg = "ES256" }) + "." + B(new { aud = origin, exp = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds(), sub = "mailto:" + contact });
        string signed; lock (pair.Private) signed = head + "." + Base64Url.EncodeToString(pair.Private.SignData(Encoding.ASCII.GetBytes(head), HashAlgorithmName.SHA256));
        _tokens[origin] = (signed, DateTimeOffset.UtcNow.AddHours(8));
        return signed;
    }

    /// <summary>False when that browser is gone for good and its address should be deleted.</summary>
    public async Task<bool> SendAsync(PushDevice d, object note, string tag, string group, CancellationToken ct)
    {
        if (!Allowed(d.Endpoint)) return false;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, d.Endpoint) { Content = new ByteArrayContent(Encrypt(JsonSerializer.SerializeToUtf8Bytes(note), d.PublicKey, d.Auth)) };
            req.Content.Headers.ContentType = new("application/octet-stream"); req.Content.Headers.ContentEncoding.Add("aes128gcm");
            req.Headers.TryAddWithoutValidation("TTL", group == "calls" ? "60" : "43200");
            // A phone that lies still keeps "normal" ones back, sometimes for an hour. Someone writing to you shouldn't wait that long.
            req.Headers.TryAddWithoutValidation("Urgency", group is "calls" or "messages" or "mentions" or "test" ? "high" : "normal");
            // A newer alert for the same chat replaces one still waiting. Hashed: the push service learns nothing from it.
            req.Headers.TryAddWithoutValidation("Topic", Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(d.Id + tag)))[..32]);
            var origin = new Uri(d.Endpoint).GetLeftPart(UriPartial.Authority);
            req.Headers.TryAddWithoutValidation("Authorization", $"vapid t={await TokenAsync(origin, ct)}, k={await PublicKeyAsync(ct)}");
            using var res = await http.CreateClient("push").SendAsync(req, ct);
            if (res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return false;
            if (!res.IsSuccessStatusCode) log.LogWarning("A push service answered {Status}", (int)res.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { log.LogWarning("A push service couldn't be reached"); }
        return true;
    }
}

public static class LiveServices
{
    public static void AddLive(this IServiceCollection s)
    {
        s.AddSingleton<Presence>();
        s.AddSingleton<IPresence>(x => x.GetRequiredService<Presence>());
        s.AddHostedService(x => x.GetRequiredService<Presence>());
        s.AddSingleton<AlertQueue>();
        s.AddSingleton<Receipts>();
        s.AddHostedService(x => x.GetRequiredService<Receipts>());
        s.AddSingleton<WebPush>();
        s.AddSingleton<PhonePush>();
        s.AddHostedService<AlertWorker>();
        s.AddHttpClient("push", c => c.Timeout = TimeSpan.FromSeconds(10)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        s.AddScoped<LiveChanges>();
        s.ConfigureDbContext<AppDbContext>((x, o) => o.AddInterceptors(x.GetRequiredService<LiveChanges>()));
        // Browsers slow hidden tabs down to one timer a minute; with the usual 30 seconds they would keep dropping off.
        s.Configure<HubOptions<ChatHub>>(o => o.ClientTimeoutInterval = TimeSpan.FromSeconds(150));
    }
}
