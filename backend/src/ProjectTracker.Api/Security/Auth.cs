using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Security;

public sealed class AuthOptions
{
    /// <summary>At least 64 random bytes, base64. HMAC-SHA512 signing is symmetric, so it is not exposed to Shor's algorithm.</summary>
    public string JwtKey { get; set; } = "";
    /// <summary>Secret mixed into sign-in code hashes, base64.</summary>
    public string CodePepper { get; set; } = "";
    public string Issuer { get; set; } = "project-tracker";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
    public int CodeMinutes { get; set; } = 10;
    public int CodeMaxAttempts { get; set; } = 5;
    public int CodesPerWindow { get; set; } = 5;
    public int CodeWindowMinutes { get; set; } = 15;
    /// <summary>Wrong codes allowed per address per hour, across all its codes. Caps guessing at a few hundred tries a day.</summary>
    public int CodeMaxFailuresPerHour { get; set; } = 10;
    /// <summary>Two tabs renewing at the same moment both present the same refresh token; the second is let through for this long.</summary>
    public int RefreshReuseGraceSeconds { get; set; } = 30;
    public bool SecureCookies { get; set; } = true;
}

public static class Claims
{
    public const string Workspace = "ws";
    public const string Member = "mid";
    public const string Session = "sid";
}

public sealed class TokenService(AuthOptions options)
{
    public const string RefreshCookie = "pt_refresh";

    public SymmetricSecurityKey SigningKey { get; } = new(Convert.FromBase64String(
        string.IsNullOrWhiteSpace(options.JwtKey) ? throw new InvalidOperationException("Auth:JwtKey is not set.") : options.JwtKey));

    /// <param name="session">Which sign-in it belongs to, so "this device" can be told apart from the others.</param>
    public string CreateAccessToken(User user, Member member, Guid? session = null)
    {
        if (SigningKey.KeySize < 512) throw new InvalidOperationException("Auth:JwtKey must be at least 64 bytes.");
        var creds = new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha512);
        var token = new JwtSecurityToken(
            issuer: options.Issuer, audience: options.Issuer,
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(Claims.Workspace, member.WorkspaceId.ToString()),
                new Claim(Claims.Member, member.Id.ToString()),
                .. session is { } s ? new[] { new Claim(Claims.Session, s.ToString()) } : [],
            ],
            expires: DateTime.UtcNow.AddMinutes(options.AccessTokenMinutes),
            signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static (string token, byte[] hash) NewRefreshToken()
    {
        var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return (token, Hash(token));
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public CookieOptions RefreshCookieOptions(DateTimeOffset expires) => new()
    {
        HttpOnly = true,
        Secure = options.SecureCookies,
        SameSite = SameSiteMode.Strict,
        Path = "/api/auth",
        Expires = expires,
    };
}

/// <summary>Passwordless sign-in: a 6-digit code sent by email. Only a salted, peppered hash is stored.</summary>
public sealed class LoginCodeService(AppDbContext db, AuthOptions options, TimeProvider clock)
{
    private byte[] Pepper => Convert.FromBase64String(options.CodePepper);

    public static string Normalize(string email) => email.Trim().ToLowerInvariant();

    private byte[] HashCode(string code, byte[] salt)
    {
        using var hmac = new HMACSHA256(Pepper);
        return hmac.ComputeHash([.. salt, .. Encoding.UTF8.GetBytes(code)]);
    }

    /// <returns>The code to email, or null when this address asked for too many codes recently.</returns>
    public async Task<string?> IssueAsync(string email, CancellationToken ct)
    {
        email = Normalize(email);
        var now = clock.GetUtcNow();
        var windowStart = now.AddMinutes(-options.CodeWindowMinutes);
        if (await db.LoginCodes.CountAsync(c => c.Email == email && c.CreatedAt > windowStart, ct) >= options.CodesPerWindow)
            return null;

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var salt = RandomNumberGenerator.GetBytes(16);
        db.LoginCodes.Add(new LoginCode
        {
            Email = email, Salt = salt, CodeHash = HashCode(code, salt),
            ExpiresAt = now.AddMinutes(options.CodeMinutes), CreatedAt = now,
        });
        await db.SaveChangesAsync(ct);
        return code;
    }

    /// <param name="use">False only checks: wrong tries count, but a right code can be used again. For steps that need two codes at once.</param>
    public async Task<bool> VerifyAsync(string email, string code, CancellationToken ct, bool use = true)
    {
        email = Normalize(email);
        var now = clock.GetUtcNow();
        var row = await db.LoginCodes
            .Where(c => c.Email == email && c.ConsumedAt == null && c.ExpiresAt > now)
            .OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        if (row is null || row.Attempts >= options.CodeMaxAttempts) return false;
        var hourAgo = now.AddHours(-1);
        var recentFailures = await db.LoginCodes.Where(c => c.Email == email && c.CreatedAt > hourAgo).SumAsync(c => c.Attempts, ct);
        if (recentFailures >= options.CodeMaxFailuresPerHour) return false;

        var ok = code.Length == 6 && code.All(char.IsAsciiDigit)
            && CryptographicOperations.FixedTimeEquals(HashCode(code, row.Salt), row.CodeHash);
        if (ok) { if (use) row.ConsumedAt = now; } else row.Attempts++;
        await db.SaveChangesAsync(ct);
        return ok;
    }
}

/// <summary>The signed-in person in the current workspace, re-read from the database on every request.</summary>
public sealed class CurrentMember
{
    public Member? Member { get; set; }
    public Guid UserId { get; set; }
    public Guid? SessionId { get; set; }
    public bool IsSignedIn => Member is not null;
    public Guid Id => Member?.Id ?? throw new UnauthorizedAccessException();
    public Guid WorkspaceId => Member?.WorkspaceId ?? throw new UnauthorizedAccessException();
    public bool IsAdmin => Member?.Role is MemberRole.Admin or MemberRole.Owner;
    public bool IsLeadOrAbove => Member?.Role >= MemberRole.Lead;
    public bool IsGuest => Member?.Role == MemberRole.Guest;
    /// <summary>The workspace's settings as they were when the request came in.</summary>
    public Workspace? Workspace { get; set; }
    /// <summary>One of the switches in Settings, Roles and permissions. See Services/Permissions.cs.</summary>
    public bool Can(string permission) => Member is { } m && Workspace is { } w && Services.Perm.Has(w, m.Role, permission);
    /// <summary>The same inside one project: its lead can always do the project's own things.</summary>
    public bool CanIn(Guid? projectLeadId, string permission) => Can(permission) || !IsGuest && Member is { } m && projectLeadId == m.Id;
}

/// <summary>The people who run the product itself, by email address: Platform:Admins, comma-separated.</summary>
public sealed class PlatformAdmins(IConfiguration config)
{
    private readonly HashSet<string> _emails = (config["Platform:Admins"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(LoginCodeService.Normalize).ToHashSet();
    public bool Has(string? email) => email is not null && _emails.Contains(LoginCodeService.Normalize(email));
}

public sealed class CurrentMemberMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, TenantContext tenant, CurrentMember current, AppDbContext db, TimeProvider clock)
    {
        var principal = ctx.User;
        if (principal.Identity?.IsAuthenticated == true
            && Guid.TryParse(principal.FindFirstValue(Claims.Workspace), out var ws)
            && Guid.TryParse(principal.FindFirstValue(Claims.Member), out var mid)
            && Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? principal.FindFirstValue(ClaimTypes.NameIdentifier), out var uid))
        {
            tenant.Set(ws);
            var row = await db.Members.AsNoTracking().Where(m => m.Id == mid && m.UserId == uid)
                .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new { Member = m, Workspace = w }).FirstOrDefaultAsync();
            var member = row?.Member;
            if (row is { Workspace.SuspendedAt: not null } && !ctx.Request.Path.StartsWithSegments("/api/auth") && !ctx.Request.Path.StartsWithSegments("/api/platform")
                // Closed by its owner: it can still be looked at from outside, downloaded and opened again. The handlers check who asks.
                && !(row.Workspace.SuspendedReason == Services.Erasure.ClosedReason && Features.AccountEndpoints.WhileClosed.Contains((ctx.Request.Path.Value ?? "").TrimEnd('/'))))
            {
                await Results.Problem("This workspace is paused. Write to support@projecttracker.in and we will help.", statusCode: 403, title: "WORKSPACE_PAUSED").ExecuteAsync(ctx);
                return;
            }
            // Removed people lose access immediately, even with an unexpired token.
            if (member is { Status: MemberStatus.Active })
            {
                current.Member = member;
                current.UserId = uid;
                tenant.Act(member.Id);
                current.SessionId = Guid.TryParse(principal.FindFirstValue(Claims.Session), out var sid) ? sid : null;
                current.Workspace = row!.Workspace;
                await Services.Viewer.LoadAsync(db, tenant, member, row.Workspace, clock, ctx.RequestAborted);
            }
        }
        await next(ctx);
    }
}
