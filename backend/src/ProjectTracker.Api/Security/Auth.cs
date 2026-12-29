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
    public int CodeMinutes { get; set; } = 10;
    public int CodeMaxAttempts { get; set; } = 5;
    public int CodesPerWindow { get; set; } = 5;
    /// <summary>The same for one network and one address, whatever browser it says it is.</summary>
    public int CodesPerNetwork { get; set; } = 5;
    public int CodeWindowMinutes { get; set; } = 15;
    /// <summary>Wrong codes for one address in an hour, and in a day, after which only longer codes with letters are sent and taken. Nobody is locked out.</summary>
    public int CodeMaxFailuresPerHour { get; set; } = 10;
    public int CodeMaxFailuresPerDay { get; set; } = 20;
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
    public const string RefreshCookie = "pt_refresh", BrowserCookie = "pt_browser";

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

    /// <summary>
    /// The hash of this browser's own cookie: a random number that stays when someone signs out. Sign-in codes work only in the browser that asked
    /// for them, and an email tells people about browsers they haven't used before.
    /// </summary>
    public byte[]? BrowserOf(HttpContext http) => http.Request.Cookies.TryGetValue(BrowserCookie, out var c) && c is { Length: 43 } ? Hash(c) : null;
    public byte[] MarkBrowser(HttpContext http)
    {
        var cookie = BrowserOf(http) is null ? Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32)) : http.Request.Cookies[BrowserCookie]!;
        http.Response.Cookies.Append(BrowserCookie, cookie, RefreshCookieOptions(DateTimeOffset.UtcNow.AddDays(365)));
        return Hash(cookie);
    }

    public CookieOptions RefreshCookieOptions(DateTimeOffset expires) => new()
    {
        HttpOnly = true,
        Secure = options.SecureCookies,
        SameSite = SameSiteMode.Strict,
        Path = "/api/auth",
        Expires = expires,
    };
}

/// <summary>
/// Passwordless sign-in: a code sent by email. Only a salted, peppered hash is stored. Every try is counted before it is looked at, and
/// requests about one address take turns, so many at once can't share one count.
/// </summary>
public sealed class LoginCodeService(AppDbContext db, AuthOptions options, TimeProvider clock)
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // nothing that looks like something else
    private byte[] Pepper => Convert.FromBase64String(options.CodePepper);

    public static string Normalize(string email) => email.Trim().ToLowerInvariant();
    private static string Clean(string code) => new string([.. code.Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();

    private byte[] HashCode(string code, byte[] salt)
    {
        using var hmac = new HMACSHA256(Pepper);
        return hmac.ComputeHash([.. salt, .. Encoding.UTF8.GetBytes(code)]);
    }

    private Task TurnAsync(string email, CancellationToken ct) => db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({"code:" + email}, 0))", ct);

    /// <summary>Whose tries are counted together: those of one known browser, or those of everyone else.</summary>
    private IQueryable<LoginCode> Lane(string email, bool known, byte[]? browser) => db.LoginCodes.Where(c => c.Email == email && c.Known == known && (!known || c.Browser == browser));

    private async Task<bool> GuessedAtAsync(string email, bool known, byte[]? browser, DateTimeOffset now, CancellationToken ct)
    {
        DateTimeOffset hour = now.AddHours(-1), day = now.AddDays(-1);
        return await Lane(email, known, browser).Where(c => c.CreatedAt > hour).SumAsync(c => c.Attempts, ct) >= options.CodeMaxFailuresPerHour
            || await Lane(email, known, browser).Where(c => c.CreatedAt > day).SumAsync(c => c.Attempts, ct) >= options.CodeMaxFailuresPerDay;
    }

    private async Task<string> AddAsync(string email, byte[]? browser, bool known, bool letters, DateTimeOffset now, CancellationToken ct)
    {
        var code = letters ? RandomNumberGenerator.GetString(Alphabet, 10) : RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var salt = RandomNumberGenerator.GetBytes(16);
        db.LoginCodes.Add(new LoginCode { Email = email, Salt = salt, CodeHash = HashCode(code, salt), Browser = browser, Known = known, Letters = letters, ExpiresAt = now.AddMinutes(options.CodeMinutes), CreatedAt = now });
        await db.SaveChangesAsync(ct);
        return letters ? $"{code[..5]}-{code[5..]}" : code;
    }

    /// <summary>For confirming something inside the app. The key names the person, so only they can use up its tries.</summary>
    /// <returns>The code to email, or null when too many were asked for recently.</returns>
    public async Task<string?> IssueAsync(string key, CancellationToken ct)
    {
        key = Normalize(key);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await TurnAsync(key, ct);
        var now = clock.GetUtcNow(); var since = now.AddMinutes(-options.CodeWindowMinutes);
        if (await db.LoginCodes.CountAsync(c => c.Email == key && c.CreatedAt > since, ct) >= options.CodesPerWindow) return null;
        var code = await AddAsync(key, null, false, false, now, ct);
        await tx.CommitAsync(ct);
        return code;
    }

    /// <summary>For signing in. Letters: someone has been guessing at this address, so the code is a long one. True for addresses without an account too.</summary>
    public async Task<(string? Code, bool Letters)> IssueSignInAsync(string email, byte[] browser, bool known, CancellationToken ct)
    {
        email = Normalize(email);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await TurnAsync(email, ct);
        var now = clock.GetUtcNow(); DateTimeOffset since = now.AddMinutes(-options.CodeWindowMinutes), hour = now.AddHours(-1);
        var letters = await GuessedAtAsync(email, known, browser, now, ct);
        if (await db.LoginCodes.CountAsync(c => c.Email == email && c.Browser == browser && c.CreatedAt > since, ct) >= options.CodesPerWindow) return (null, letters);
        // All unknown browsers together, so nobody's mailbox can be filled. The person's own browsers don't count in this.
        if (!known && await Lane(email, false, null).CountAsync(c => c.CreatedAt > hour, ct) >= options.CodesPerWindow * 4) return (null, letters);
        var code = await AddAsync(email, browser, known, letters, now, ct);
        await tx.CommitAsync(ct);
        return (code, letters);
    }

    /// <param name="use">False only checks: wrong tries count, but a right code can be used again. For steps that need two codes at once.</param>
    /// <param name="browser">For signing in: the browser that types it, which has to be the one that asked.</param>
    public async Task<bool> VerifyAsync(string email, string code, CancellationToken ct, bool use = true, byte[]? browser = null)
    {
        email = Normalize(email); code = Clean(code);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await TurnAsync(email, ct);
        var now = clock.GetUtcNow();
        var row = await db.LoginCodes.AsNoTracking().Where(c => c.Email == email && c.Browser == browser && c.ConsumedAt == null && c.ExpiresAt > now)
            .OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        if (row is null || row.Attempts >= options.CodeMaxAttempts) return false;
        if (!row.Letters && await GuessedAtAsync(email, row.Known, browser, now, ct)) return false; // a new code is a long one, and works
        var live = db.LoginCodes.Where(c => c.Id == row.Id && c.ConsumedAt == null && c.Attempts < options.CodeMaxAttempts);
        if (!CryptographicOperations.FixedTimeEquals(HashCode(code, row.Salt), row.CodeHash))
        {
            await live.ExecuteUpdateAsync(s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1), ct);
            await tx.CommitAsync(ct);
            return false;
        }
        var ok = !use || await live.ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAt, now), ct) == 1;
        await tx.CommitAsync(ct);
        return ok;
    }
}

/// <summary>The signed-in person in the current workspace, re-read from the database on every request.</summary>
public sealed class CurrentMember
{
    public Member? Member { get; set; }
    public Guid UserId { get; set; }
    /// <summary>This sign-in, on this browser.</summary>
    public SignInSession? Session { get; set; }
    public Guid? SessionId => Session?.Id;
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

/// <summary>
/// The people who run the product itself, by email address: Platform:Admins, comma-separated. They have a sign-in of their own. Such an
/// address is never a member of a workspace: it can't sign in here, be invited, or be taken on by changing an email address.
/// </summary>
public sealed class PlatformAdmins(IConfiguration config)
{
    private readonly HashSet<string> _emails = (config["Platform:Admins"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(LoginCodeService.Normalize).ToHashSet();
    public IReadOnlyCollection<string> All => _emails;
    public bool Has(string? email) => email is not null && _emails.Contains(LoginCodeService.Normalize(email));
}

public sealed class CurrentMemberMiddleware(RequestDelegate next)
{
    private static readonly ClaimsPrincipal Nobody = new(new ClaimsIdentity());

    /// <summary>What works before the second step that a workspace asks for: setting it up, seeing who one is, and leaving.</summary>
    private static bool BeforeSecondStep(PathString path) => path.StartsWithSegments("/api/auth") || path.StartsWithSegments("/api/me/second-step") || path == "/api/me" || path.StartsWithSegments("/api/me/invitations");

    public async Task InvokeAsync(HttpContext ctx, TenantContext tenant, CurrentMember current, AppDbContext db, PlatformAdmins platform, TimeProvider clock)
    {
        var principal = ctx.User;
        if (principal.Identity?.IsAuthenticated == true
            && Guid.TryParse(principal.FindFirstValue(Claims.Workspace), out var ws)
            && Guid.TryParse(principal.FindFirstValue(Claims.Member), out var mid)
            && Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? principal.FindFirstValue(ClaimTypes.NameIdentifier), out var uid))
        {
            tenant.Set(ws);
            var sid = Guid.TryParse(principal.FindFirstValue(Claims.Session), out var s) ? s : Guid.Empty;
            var row = await (from m in db.Members.AsNoTracking() where m.Id == mid && m.UserId == uid
                             join w in db.Workspaces on m.WorkspaceId equals w.Id
                             join u in db.Users on m.UserId equals u.Id
                             join x in db.SignInSessions.Where(x => x.Id == sid && x.UserId == uid) on m.UserId equals x.UserId into sessions from x in sessions.DefaultIfEmpty()
                             select new { Member = m, Workspace = w, u.Email, Session = x }).FirstOrDefaultAsync();
            // Removed people lose access immediately, even with an unexpired token. The same goes for a sign-in that was ended, ran out, or has moved
            // on to another workspace: from here on the request counts as not signed in, and the page asks for a new token.
            if (row is { Member.Status: MemberStatus.Active } && (platform.Has(row.Email) || row.Session?.WorkspaceId != ws || !Services.Sessions.Stands(row.Session, row.Member.Role, row.Workspace)))
            {
                ctx.User = Nobody;
                await next(ctx);
                return;
            }
            var member = row?.Member;
            if (row is { Workspace.SuspendedAt: not null } && !ctx.Request.Path.StartsWithSegments("/api/auth") && !ctx.Request.Path.StartsWithSegments("/api/platform")
                // Closed by its owner: it can still be looked at from outside, downloaded and opened again. The handlers check who asks.
                && !(row.Workspace.SuspendedReason == Services.Erasure.ClosedReason && Features.AccountEndpoints.WhileClosed.Contains((ctx.Request.Path.Value ?? "").TrimEnd('/'))))
            {
                await Results.Problem("This workspace is paused. Write to support@projecttracker.in and we will help.", statusCode: 403, title: "WORKSPACE_PAUSED").ExecuteAsync(ctx);
                return;
            }
            if (member is { Status: MemberStatus.Active })
            {
                if (row!.Session!.SecondStepAt is null && Services.Sessions.SecondStepBy(row.Workspace, member.Role) is { } by && by <= DateTimeOffset.UtcNow && !BeforeSecondStep(ctx.Request.Path))
                {
                    await Results.Problem($"{row.Workspace.Name} asks for a second step when you sign in. Set it up to go on.", statusCode: 403, title: "SECOND_STEP").ExecuteAsync(ctx);
                    return;
                }
                current.Member = member;
                current.UserId = uid;
                tenant.Act(member.Id);
                current.Session = row.Session;
                current.Workspace = row.Workspace;
                await Services.Sessions.TouchAsync(db, row.Session, ctx.RequestAborted);
                await Services.Viewer.LoadAsync(db, tenant, member, row.Workspace, clock, ctx.RequestAborted);
            }
        }
        await next(ctx);
    }
}
