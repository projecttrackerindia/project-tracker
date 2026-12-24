using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Security;

/// <summary>Whoever is using the owner's console in this request.</summary>
public sealed class CurrentOwner
{
    public OwnerSession? Session { get; set; }
    public string Email { get; set; } = "";
    public Guid UserId => Session?.UserId ?? throw new UnauthorizedAccessException();
}

/// <summary>
/// The sign-in of the people who run the product: the emailed code, then a passkey (fingerprint, face or PIN of their own device), every time.
/// Whoever only gets into the mailbox gets no further, and can't add a passkey of their own either: the first one needs a one-time key that is
/// made on the server (deploy/side-by-side/owner-key.sh). The session is a cookie that is looked up on every request, so it ends at once.
/// </summary>
public sealed class OwnerAuth(AppDbContext db, PlatformAdmins platform, AuthOptions options, IConfiguration config, TimeProvider clock, EmailOutbox outbox)
{
    public const string Cookie = "pt_owner", Header = "X-Owner";
    private const string SetupKey = "owner.setup";
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(30), Whole = TimeSpan.FromHours(12), Fresh = TimeSpan.FromMinutes(10), Waiting = TimeSpan.FromMinutes(15), SetupLasts = TimeSpan.FromMinutes(15);

    private string App => (config["App:PublicUrl"] ?? "http://localhost:5173").TrimEnd('/');
    private Fido2 Passkeys => new(new Fido2Configuration { ServerDomain = new Uri(App).Host, ServerName = "Project Tracker owner", Origins = new HashSet<string> { App } });

    private CookieOptions CookieFor(DateTimeOffset until) => new() { HttpOnly = true, Secure = options.SecureCookies, SameSite = SameSiteMode.Strict, Path = "/api", Expires = until };
    private static byte[] Hash(string s) => SHA256.HashData(Encoding.UTF8.GetBytes(s));
    private static string Clean(string? s) => new string([.. (s ?? "").Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();
    private static string Letters(int n) => RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", n);
    private static string Grouped(string s) => string.Join('-', s.Chunk(4).Select(c => new string(c)));

    /// <summary>After a right code from the mailbox. This alone opens nothing.</summary>
    public async Task BeginAsync(HttpContext http, string email, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (user is null) db.Users.Add(user = new User { Email = email, Name = "Owner" });
        var now = clock.GetUtcNow(); var (raw, hash) = TokenService.NewRefreshToken();
        db.Add(new OwnerSession { UserId = user.Id, TokenHash = hash, Device = Sessions.Device(http), CreatedAt = now, LastUsedAt = now, ExpiresAt = now + Waiting });
        // Nothing of this address may still be open as a member.
        await db.SignInSessions.Where(s => s.UserId == user.Id && s.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        await db.SaveChangesAsync(ct);
        http.Response.Cookies.Append(Cookie, raw, CookieFor(now + Waiting));
    }

    /// <summary>The session of this request, whatever step it is at. Null when there is none that still stands.</summary>
    public async Task<(OwnerSession Session, string Email)?> FindAsync(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.Cookies.TryGetValue(Cookie, out var raw) || raw is not { Length: 43 }) return null;
        var hash = TokenService.Hash(raw); var now = clock.GetUtcNow(); var idle = now - Idle;
        var row = await (from s in db.Set<OwnerSession>() where s.TokenHash == hash && s.RevokedAt == null && s.ExpiresAt > now && s.LastUsedAt > idle
                         join u in db.Users on s.UserId equals u.Id select new { s, u.Email }).FirstOrDefaultAsync(ct);
        // The list of owners is asked every time, so taking an address off it ends its sessions too.
        return row is null || !platform.Has(row.Email) ? null : (row.s, row.Email);
    }

    public bool IsIn(OwnerSession s) => s.SecondStepAt is not null;
    public bool IsFresh(OwnerSession s) => s.SecondStepAt > clock.GetUtcNow() - Fresh;
    public bool MayAdd(OwnerSession s) => IsFresh(s) || s.SetupAt > clock.GetUtcNow() - SetupLasts;

    public async Task TouchAsync(OwnerSession s, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (now - s.LastUsedAt > TimeSpan.FromMinutes(1)) await db.Set<OwnerSession>().Where(x => x.Id == s.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.LastUsedAt, now), ct);
    }

    /// <summary>A new cookie at the moment the session becomes worth something, so one seen earlier is worth nothing.</summary>
    private void Raise(HttpContext http, OwnerSession s)
    {
        var now = clock.GetUtcNow(); var first = s.SecondStepAt is null;
        s.SecondStepAt = now; s.LastUsedAt = now; s.Challenge = null;
        if (!first) return;
        var (raw, hash) = TokenService.NewRefreshToken();
        s.TokenHash = hash; s.ExpiresAt = now + Whole;
        http.Response.Cookies.Append(Cookie, raw, CookieFor(s.ExpiresAt));
    }

    // ---------- Passkeys ----------
    private static readonly IReadOnlyList<PubKeyCredParam> Kinds = [PubKeyCredParam.ES256, PubKeyCredParam.RS256];

    public async Task<string> AskNewAsync(OwnerSession s, string email, CancellationToken ct)
    {
        var have = await db.Set<OwnerPasskey>().Where(k => k.UserId == s.UserId).Select(k => k.CredentialId).ToListAsync(ct);
        var o = Passkeys.RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = s.UserId.ToByteArray(), Name = email, DisplayName = "Project Tracker owner" },
            ExcludeCredentials = [.. have.Select(id => new PublicKeyCredentialDescriptor(id))],
            AuthenticatorSelection = new AuthenticatorSelection { ResidentKey = ResidentKeyRequirement.Preferred, UserVerification = UserVerificationRequirement.Required },
            AttestationPreference = AttestationConveyancePreference.None, PubKeyCredParams = Kinds,
        });
        s.Challenge = "new:" + o.ToJson(); await db.SaveChangesAsync(ct);
        return o.ToJson();
    }

    /// <returns>Recovery codes when there were none yet; null when the answer of the browser is wrong.</returns>
    public async Task<string[]?> AddAsync(HttpContext http, OwnerSession s, string email, JsonElement answer, string? name, CancellationToken ct)
    {
        if (Take(s, "new:") is not { } asked) return null;
        RegisteredPublicKeyCredential made;
        try
        {
            made = await Passkeys.MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = answer.Deserialize<AuthenticatorAttestationRawResponse>()!, OriginalOptions = CredentialCreateOptions.FromJson(asked),
                IsCredentialIdUniqueToUserCallback = async (p, c) => !await db.Set<OwnerPasskey>().AnyAsync(k => k.CredentialId == p.CredentialId, c),
            }, ct);
        }
        catch (Exception e) when (Wrong(e)) { await db.SaveChangesAsync(ct); return null; }
        var now = clock.GetUtcNow();
        db.Add(new OwnerPasskey { UserId = s.UserId, CredentialId = made.Id, PublicKey = made.PublicKey, SignCount = made.SignCount, Name = Features.Validation.Clean(name, 60) is { Length: > 0 } n ? n : s.Device, CreatedAt = now, LastUsedAt = now });
        s.SetupAt = null;
        Raise(http, s);
        Log(s, "platform.passkey_added", s.Device);
        Tell(email, "A passkey was added", $"A passkey was added to the owner account, on {s.Device}.");
        var codes = await db.Set<OwnerRecoveryCode>().AnyAsync(c => c.UserId == s.UserId && c.UsedAt == null, ct) ? [] : NewCodes(s.UserId);
        await db.SaveChangesAsync(ct);
        return codes;
    }

    public async Task<string?> AskAsync(OwnerSession s, CancellationToken ct)
    {
        var have = await db.Set<OwnerPasskey>().Where(k => k.UserId == s.UserId).Select(k => k.CredentialId).ToListAsync(ct);
        if (have.Count == 0) return null;
        var o = Passkeys.GetAssertionOptions(new GetAssertionOptionsParams { AllowedCredentials = [.. have.Select(id => new PublicKeyCredentialDescriptor(id))], UserVerification = UserVerificationRequirement.Required });
        s.Challenge = "use:" + o.ToJson(); await db.SaveChangesAsync(ct);
        return o.ToJson();
    }

    public async Task<bool> UseAsync(HttpContext http, OwnerSession s, string email, JsonElement answer, CancellationToken ct)
    {
        if (Take(s, "use:") is not { } asked) return false;
        var known = false;
        try
        {
            var a = answer.Deserialize<AuthenticatorAssertionRawResponse>()!;
            var key = await db.Set<OwnerPasskey>().FirstOrDefaultAsync(k => k.UserId == s.UserId && k.CredentialId == a.RawId, ct);
            if (key is not null)
            {
                var r = await Passkeys.MakeAssertionAsync(new MakeAssertionParams
                {
                    AssertionResponse = a, OriginalOptions = AssertionOptions.FromJson(asked), StoredPublicKey = key.PublicKey, StoredSignatureCounter = (uint)key.SignCount,
                    IsUserHandleOwnerOfCredentialIdCallback = (p, _) => Task.FromResult(p.UserHandle is not { Length: > 0 } || p.UserHandle.AsSpan().SequenceEqual(s.UserId.ToByteArray())),
                }, ct);
                key.SignCount = r.SignCount; key.LastUsedAt = clock.GetUtcNow(); known = true;
            }
        }
        catch (Exception e) when (Wrong(e)) { known = false; }
        if (known) await EnteredAsync(http, s, email, "passkey", ct); else Log(s, "platform.sign_in_refused", s.Device);
        await db.SaveChangesAsync(ct);
        return known;
    }

    private static bool Wrong(Exception e) => e is Fido2VerificationException or JsonException or FormatException or ArgumentException or NullReferenceException or InvalidOperationException or CryptographicException;
    private static string? Take(OwnerSession s, string kind) { var c = s.Challenge; s.Challenge = null; return c?.StartsWith(kind, StringComparison.Ordinal) == true ? c[kind.Length..] : null; }

    private async Task EnteredAsync(HttpContext http, OwnerSession s, string email, string by, CancellationToken ct)
    {
        var first = s.SecondStepAt is null; Raise(http, s);
        if (!first) return;
        Log(s, "platform.signed_in", $"{by}, {s.Device}");
        if (!await db.Set<OwnerSession>().AnyAsync(x => x.UserId == s.UserId && x.Id != s.Id && x.Device == s.Device && x.SecondStepAt != null, ct))
            Tell(email, "New sign-in to the owner console", $"Someone signed in to the owner console on {s.Device}, with a {by}.");
    }

    // ---------- Recovery codes, and the one-time key from the server ----------
    private string[] NewCodes(Guid user)
    {
        var codes = Enumerable.Range(0, 10).Select(_ => Letters(16)).ToArray(); // 80 bits each: a plain hash is enough
        db.AddRange(codes.Select(c => new OwnerRecoveryCode { UserId = user, Hash = Hash(c) }));
        return [.. codes.Select(Grouped)];
    }
    public async Task<string[]> RenewCodesAsync(OwnerSession s, string email, CancellationToken ct)
    {
        await db.Set<OwnerRecoveryCode>().Where(c => c.UserId == s.UserId).ExecuteDeleteAsync(ct);
        var codes = NewCodes(s.UserId);
        Log(s, "platform.recovery_codes_renewed", ""); Tell(email, "New recovery codes", "New recovery codes were made for the owner account. The old ones no longer work.");
        await db.SaveChangesAsync(ct);
        return codes;
    }
    public async Task<bool> RecoverAsync(HttpContext http, OwnerSession s, string email, string? code, CancellationToken ct)
    {
        var hash = Hash(Clean(code)); var now = clock.GetUtcNow();
        var ok = await db.Set<OwnerRecoveryCode>().Where(c => c.UserId == s.UserId && c.UsedAt == null && c.Hash == hash).ExecuteUpdateAsync(x => x.SetProperty(c => c.UsedAt, now), ct) == 1;
        if (!ok) Log(s, "platform.sign_in_refused", "recovery code");
        else { await EnteredAsync(http, s, email, "recovery code", ct); Tell(email, "A recovery code was used", $"A recovery code opened the owner console on {s.Device}. That code no longer works."); }
        await db.SaveChangesAsync(ct);
        return ok;
    }

    /// <summary>Run on the server by whoever has access to it: prints a key that lets the next sign-in add a passkey, for 15 minutes, once.</summary>
    public async Task<string> MakeSetupKeyAsync(bool reset, CancellationToken ct)
    {
        var key = Letters(20); var value = $"{Convert.ToHexString(Hash(key))}|{(clock.GetUtcNow() + SetupLasts).ToUnixTimeSeconds()}";
        var row = await db.PlatformSettings.FindAsync([SetupKey], ct);
        if (row is null) db.PlatformSettings.Add(new PlatformSetting { Key = SetupKey, Value = value }); else row.Value = value;
        if (reset)
        {
            await db.Set<OwnerPasskey>().ExecuteDeleteAsync(ct); await db.Set<OwnerRecoveryCode>().ExecuteDeleteAsync(ct); await db.Set<OwnerSession>().ExecuteDeleteAsync(ct);
        }
        db.AuditLogs.Add(new AuditLog { Action = reset ? "platform.owner_reset" : "platform.setup_key_made", TargetType = "Platform", TargetId = "", Details = "on the server" });
        await db.SaveChangesAsync(ct);
        return Grouped(key);
    }
    public async Task<bool> SetUpAsync(OwnerSession s, string? key, CancellationToken ct)
    {
        var row = await db.PlatformSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == SetupKey, ct);
        var p = (row?.Value ?? "").Split('|');
        var ok = p.Length == 2 && long.TryParse(p[1], out var until) && until > clock.GetUtcNow().ToUnixTimeSeconds() && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(p[0]), Hash(Clean(key)))
            && await db.PlatformSettings.Where(x => x.Key == SetupKey && x.Value == row!.Value).ExecuteDeleteAsync(ct) == 1; // once
        if (ok) s.SetupAt = clock.GetUtcNow(); else Log(s, "platform.sign_in_refused", "setup key");
        await db.SaveChangesAsync(ct);
        return ok;
    }

    public async Task EndAsync(OwnerSession s, bool others, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.Set<OwnerSession>().Where(x => x.UserId == s.UserId && x.RevokedAt == null && (others ? x.Id != s.Id : x.Id == s.Id)).ExecuteUpdateAsync(x => x.SetProperty(y => y.RevokedAt, now), ct);
        Log(s, others ? "platform.other_devices_signed_out" : "platform.signed_out", ""); await db.SaveChangesAsync(ct);
    }

    public void Log(OwnerSession s, string action, string details) => db.AuditLogs.Add(new AuditLog { ActorUserId = s.UserId, Action = action, TargetType = "Platform", TargetId = "", Details = details });
    private void Tell(string email, string title, string text) { var (subject, html) = EmailTemplates.OwnerNotice(title, text, App + "/admin/security"); outbox.Queue(email, subject, html); }
}
