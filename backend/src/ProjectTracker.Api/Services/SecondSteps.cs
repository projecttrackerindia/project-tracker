using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

/// <summary>Codes from an authenticator app (RFC 6238: SHA-1, 6 digits, 30 seconds, which is what every app understands).</summary>
public static class Totp
{
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public static long Step(DateTimeOffset at) => at.ToUnixTimeSeconds() / 30;

    public static string Code(byte[] secret, long step)
    {
        Span<byte> message = stackalloc byte[8], mac = stackalloc byte[20];
        BinaryPrimitives.WriteInt64BigEndian(message, step);
        HMACSHA1.HashData(secret, message, mac);
        var value = BinaryPrimitives.ReadInt32BigEndian(mac[(mac[19] & 15)..]) & 0x7fffffff;
        return (value % 1_000_000).ToString("D6");
    }

    /// <summary>The time-step a code belongs to: now, or one before or after, for clocks that are a little off. Takes the same time whatever is typed.</summary>
    public static long? Match(byte[] secret, string code, DateTimeOffset now)
    {
        long? found = null; var typed = Encoding.UTF8.GetBytes(code);
        for (var s = Step(now) - 1; s <= Step(now) + 1; s++)
            if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Code(secret, s)), typed)) found = s;
        return found;
    }

    public static string Base32(byte[] data)
    {
        var sb = new StringBuilder(); int bits = 0, value = 0;
        foreach (var b in data) { value = value << 8 | b; bits += 8; while (bits >= 5) { sb.Append(Letters[value >> bits - 5 & 31]); bits -= 5; } value &= (1 << bits) - 1; }
        if (bits > 0) sb.Append(Letters[value << 5 - bits & 31]);
        return sb.ToString();
    }
}

/// <summary>The second step of a person: setting it up, checking it, recovery codes, turning it off.</summary>
public sealed class SecondSteps(AppDbContext db, IKeyWrapper wrapper, AuthOptions auth)
{
    private const int Codes = 10, MostFailures = 10;
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 32 signs, 5 bits each; 16 of them are 80 bits
    private static byte[] Aad(Guid user) => [.. "second-step:"u8, .. user.ToByteArray()];

    public Task<bool> OnAsync(Guid user, CancellationToken ct) => db.SecondSteps.AnyAsync(s => s.UserId == user && s.ConfirmedAt != null, ct);

    /// <summary>A new secret that protects nothing yet. Null when it is on already.</summary>
    public async Task<byte[]?> StartAsync(Guid user, CancellationToken ct)
    {
        if (await OnAsync(user, ct)) return null;
        var secret = RandomNumberGenerator.GetBytes(20);
        var wrapped = await wrapper.WrapAsync(secret, Aad(user), ct); var now = DateTimeOffset.UtcNow;
        var n = await db.Database.ExecuteSqlAsync($"""
            insert into "SecondSteps" ("UserId", "SecretWrapped", "CreatedAt", "LastStep", "Failures", "FailuresSince") values ({user}, {wrapped}, {now}, 0, 0, {now})
            on conflict ("UserId") do update set "SecretWrapped" = excluded."SecretWrapped", "CreatedAt" = excluded."CreatedAt", "LastStep" = 0, "Failures" = 0 where "SecondSteps"."ConfirmedAt" is null
            """, ct);
        return n == 1 ? secret : null;
    }

    /// <summary>The first code from the app turns it on. Returns the recovery codes, shown once.</summary>
    public async Task<string[]?> ConfirmAsync(Guid user, string code, CancellationToken ct)
    {
        if (!await AppCodeAsync(user, code, confirmed: false, ct)) return null;
        var now = DateTimeOffset.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.SecondSteps.Where(s => s.UserId == user && s.ConfirmedAt == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.ConfirmedAt, now), ct) != 1) return null;
        var codes = await NewCodesAsync(user, ct);
        await tx.CommitAsync(ct);
        return codes;
    }

    /// <summary>Replaces all recovery codes. 80 random bits each, so guessing is hopeless; the slow hash is for a stolen database.</summary>
    public async Task<string[]> NewCodesAsync(Guid user, CancellationToken ct)
    {
        await db.RecoveryCodes.Where(c => c.UserId == user).ExecuteDeleteAsync(ct);
        var codes = Enumerable.Range(0, Codes).Select(_ => RandomNumberGenerator.GetString(Alphabet, 16)).ToArray();
        var salt = RandomNumberGenerator.GetBytes(16); // one for the ten, so checking hashes once and not ten times
        foreach (var c in codes) db.RecoveryCodes.Add(new RecoveryCode { UserId = user, Salt = salt, Hash = Hash(c, salt) });
        await db.SaveChangesAsync(ct);
        return [.. codes.Select(c => string.Join('-', c.Chunk(4).Select(x => new string(x))))];
    }

    private byte[] Hash(string code, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(HMACSHA256.HashData(Convert.FromBase64String(auth.CodePepper), Encoding.UTF8.GetBytes("recovery:" + code)), salt, 100_000, HashAlgorithmName.SHA256, 32);

    public enum Answer { Wrong, App, Recovery }

    /// <summary>A code from the app, or a recovery code. Each works once.</summary>
    public async Task<Answer> CheckAsync(Guid user, string? typed, CancellationToken ct)
    {
        var code = new string([.. (typed ?? "").Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();
        if (code.Length == 6) return await AppCodeAsync(user, code, confirmed: true, ct) ? Answer.App : Answer.Wrong;
        if (code.Length != 16) return Answer.Wrong;
        var left = await db.RecoveryCodes.AsNoTracking().Where(c => c.UserId == user && c.UsedAt == null).ToListAsync(ct);
        if (left.Count == 0) return Answer.Wrong;
        var hash = Hash(code, left[0].Salt); RecoveryCode? hit = null;
        foreach (var c in left) if (CryptographicOperations.FixedTimeEquals(c.Hash, hash)) hit = c;
        if (hit is null) return Answer.Wrong;
        var now = DateTimeOffset.UtcNow;
        return await db.RecoveryCodes.Where(c => c.Id == hit.Id && c.UsedAt == null).ExecuteUpdateAsync(u => u.SetProperty(c => c.UsedAt, now), ct) == 1 ? Answer.Recovery : Answer.Wrong;
    }

    private async Task<bool> AppCodeAsync(Guid user, string code, bool confirmed, CancellationToken ct)
    {
        code = code.Replace(" ", "");
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) return false;
        DateTimeOffset now = DateTimeOffset.UtcNow, hour = now.AddHours(-1);
        // The try is counted before the code is looked at, so many at once can't share one count. Only someone who has the mailbox gets here,
        // so a stranger can't use this up for the person; recovery codes go on working.
        if (await db.SecondSteps.Where(s => s.UserId == user && s.ConfirmedAt != null == confirmed && (s.Failures < MostFailures || s.FailuresSince < hour))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Failures, s => s.FailuresSince < hour ? 1 : s.Failures + 1).SetProperty(s => s.FailuresSince, s => s.FailuresSince < hour ? now : s.FailuresSince), ct) != 1) return false;
        var row = await db.SecondSteps.AsNoTracking().FirstAsync(s => s.UserId == user, ct);
        if (Totp.Match(await wrapper.UnwrapAsync(row.SecretWrapped, Aad(user), ct), code, now) is not { } step) return false;
        return await db.SecondSteps.Where(s => s.UserId == user && s.LastStep < step).ExecuteUpdateAsync(u => u.SetProperty(s => s.LastStep, step).SetProperty(s => s.Failures, 0), ct) == 1;
    }

    /// <summary>Also for support, after checking who is asking: someone who lost the phone and the recovery codes.</summary>
    public async Task RemoveAsync(Guid user, CancellationToken ct)
    {
        await db.RecoveryCodes.Where(c => c.UserId == user).ExecuteDeleteAsync(ct);
        await db.SecondSteps.Where(s => s.UserId == user).ExecuteDeleteAsync(ct);
    }
}
