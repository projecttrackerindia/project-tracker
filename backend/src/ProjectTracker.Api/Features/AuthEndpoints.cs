using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record StartRequest(string Email);
public record VerifyRequest(string Email, string Code, string? Name, string? WorkspaceName, Guid? WorkspaceId, bool AcceptTerms);
/// <summary>The second step: a code from the authenticator app, or a recovery code. The rest as in the request before it.</summary>
public record SecondRequest(string? Ticket, string? Code, string? Name, string? WorkspaceName, Guid? WorkspaceId, bool AcceptTerms);
public record JoinRequest(string? Ticket, Guid Id, string? Name);
public record RefreshRequest(Guid? MemberId);
public record SwitchRequest(Guid WorkspaceId);
public record WorkspaceChoice(Guid Id, string Name, string Role);
public record InvitationDto(Guid Id, string Workspace, string? InvitedBy, string Role);
public record SessionResponse(string AccessToken, MeResponse Me, IReadOnlyList<WorkspaceChoice> Workspaces, string? Welcome = null, IReadOnlyList<InvitationDto>? Invitations = null);
/// <summary>Not signed in yet: the ticket is for the next step. SecondStep: a code is needed. Otherwise: an invitation to say yes to. Name: what the person called themselves, if they ever did.</summary>
public record NextStepResponse(string Ticket, bool SecondStep, IReadOnlyList<InvitationDto> Invitations, string? Name = null);
/// <summary>SecondStepBy: the workspace asks for a second step and this person hasn't set one up; from then on nothing opens without it.</summary>
public record MeResponse(Guid UserId, Guid MemberId, string Name, string Email, string Role, Guid WorkspaceId,
    string WorkspaceName, string AvatarColor, bool ThemeOptOut,
    string[] Can, bool ManagesPeople, string? Ask, string TimeZone, DateTimeOffset? SecondStepBy, WorkStyleDto Work);

public static class AuthEndpoints
{
    public const int TermsVersion = 1;
    private static IResult WrongCode() => Results.Problem("That code is wrong or has expired. Ask for a new one.", statusCode: 401);
    private static IResult StartAgain() => Results.Problem("That took a while. Please sign in again.", statusCode: 401, title: "START_AGAIN");

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/auth").RequireRateLimiting("session");

        // Always 202, whether or not the address has an account, so the endpoint can't reveal who uses the product.
        // The one exception: a throwaway address is turned down, unless it is somebody's already.
        g.MapPost("/start", async (StartRequest req, HttpContext http, LoginCodeService codes, TokenService tokens, EmailOutbox outbox, AppDbContext db, AskLimit asks, CancellationToken ct) =>
        {
            if (!Validation.IsEmail(req.Email)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["Enter a valid email address."] });
            var email = LoginCodeService.Normalize(req.Email);
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email, ct);
            if (user is null && SignUpRules.Problem(email) is { } bad) return Refs.Invalid("email", bad);
            var browser = tokens.MarkBrowser(http);
            var known = user is not null && await db.KnownBrowsers.AnyAsync(b => b.UserId == user.Id && b.Hash == browser, ct);
            // One network can't use up what an address may be sent. A browser the person has used before isn't held up by any of this.
            var (code, letters) = known || asks.Take(http, email) ? await codes.IssueSignInAsync(email, browser, known, ct) : (null, false);
            if (code is not null)
            {
                // Which of the three it is shows only in the inbox: the answer to this request is always the same.
                var places = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => m.User!.Email == email && m.Status != MemberStatus.Removed)
                    .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new { m.Status, m.InvitedAt, w.Name }).ToListAsync(ct);
                var (subject, html) = places.Count == 0 ? EmailTemplates.SignUpCode(code)
                    : places.Any(p => p.Status == MemberStatus.Active || p.InvitedAt == null) ? // brought over from the earlier product: they were in already
                        EmailTemplates.LoginCode(code)
                    : EmailTemplates.JoinCode(code, places.OrderByDescending(p => p.InvitedAt).First().Name);
                outbox.Queue(email, subject, html);
                await db.SaveChangesAsync(ct);
            }
            // Says only that somebody has been guessing at this address, so the page can take a longer code.
            return letters ? Results.Accepted(value: new { letters }) : Results.Accepted();
        }).RequireRateLimiting("auth");

        g.MapPost("/verify", async (VerifyRequest req, HttpContext http, LoginCodeService codes, TokenService tokens, AppDbContext db, PlatformAdmins platform, OwnerAuth owners, SecondSteps second, Entrance entrance, CancellationToken ct) =>
        {
            if ((Names.Refuse(req.Name, "name") ?? Names.Refuse(req.WorkspaceName, "workspaceName")) is { } badName) return badName; // before the code is used up
            var email = LoginCodeService.Normalize(req.Email ?? "");
            if (!Validation.IsEmail(email) || tokens.BrowserOf(http) is not { } browser || !await codes.VerifyAsync(email, req.Code ?? "", ct, browser: browser)) return WrongCode();
            if (platform.Has(email))
            {
                await owners.BeginAsync(http, email, ct);
                return Results.Problem("Next, confirm with your passkey.", statusCode: 403, title: "OWNER_ACCOUNT");
            }
            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
            if (user is not null && await second.OnAsync(user.Id, ct))
                return Results.Ok(new NextStepResponse(await Tickets.IssueAsync(db, user.Id, browser, TicketStage.SecondStep, null, ct), true, []));
            return await entrance.EnterAsync(http, email, user, req, browser, null, ct);
        }).RequireRateLimiting("auth");

        g.MapPost("/second", async (SecondRequest req, HttpContext http, TokenService tokens, AppDbContext db, PlatformAdmins platform, SecondSteps second, Entrance entrance, EmailOutbox outbox, EmailLinks links, Audit audit, CancellationToken ct) =>
        {
            if ((Names.Refuse(req.Name, "name") ?? Names.Refuse(req.WorkspaceName, "workspaceName")) is { } badName) return badName;
            if (tokens.BrowserOf(http) is not { } browser || await Tickets.TryAsync(db, req.Ticket, browser, TicketStage.SecondStep, ct) is not { } ticket) return StartAgain();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ticket.UserId, ct);
            if (user is null || platform.Has(user.Email)) return StartAgain();
            var how = await second.CheckAsync(user.Id, req.Code, ct);
            if (how == SecondSteps.Answer.Wrong)
            {
                // Whoever gets this far has the mailbox, so the person should hear about it. Once for each time someone comes this way.
                if (ticket.Attempts == Tickets.MaxAttempts) { var (s, h) = EmailTemplates.SecondStepFailed(links.App); outbox.Queue(user.Email, s, h); audit.Log(user.Id, "auth.second_step_failed"); await db.SaveChangesAsync(ct); }
                return Results.Problem("That code isn't right. Wait for the next one in your app, or use a recovery code.", statusCode: 401);
            }
            if (!await Tickets.UseAsync(db, ticket, ct)) return StartAgain();
            if (how == SecondSteps.Answer.Recovery)
            {
                var left = await db.RecoveryCodes.CountAsync(c => c.UserId == user.Id && c.UsedAt == null, ct);
                var (s, h) = EmailTemplates.RecoveryCodeUsed(left, links.App); outbox.Queue(user.Email, s, h);
                audit.Log(user.Id, "auth.recovery_code_used");
            }
            return await entrance.EnterAsync(http, user.Email, user, new(user.Email, "", req.Name, req.WorkspaceName, req.WorkspaceId, req.AcceptTerms), browser, DateTimeOffset.UtcNow, ct);
        }).RequireRateLimiting("auth");

        // For someone who isn't in any workspace yet. Everyone else answers from inside the app (SecurityEndpoints).
        g.MapPost("/join", async (JoinRequest req, HttpContext http, TokenService tokens, AppDbContext db, PlatformAdmins platform, Entrance entrance, CancellationToken ct) =>
        {
            if (Names.Refuse(req.Name, "name") is { } badName) return badName;
            if (tokens.BrowserOf(http) is not { } browser || await Tickets.TryAsync(db, req.Ticket, browser, TicketStage.Invitation, ct) is not { } ticket) return StartAgain();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == ticket.UserId, ct);
            if (user is null || platform.Has(user.Email)) return StartAgain();
            if (await entrance.AcceptAsync(user, req.Id, req.Name, ct) is not { } member) return Entrance.NotOpen();
            await Tickets.UseAsync(db, ticket, ct);
            return await entrance.OpenAsync(http, user, member, browser, ticket.SecondStepAt, "joined", first: true, ct);
        }).RequireRateLimiting("auth");

        g.MapPost("/decline", async (JoinRequest req, HttpContext http, TokenService tokens, AppDbContext db, Entrance entrance, CancellationToken ct) =>
        {
            if (tokens.BrowserOf(http) is not { } browser || await Tickets.TryAsync(db, req.Ticket, browser, TicketStage.Invitation, ct) is not { } ticket) return StartAgain();
            return await entrance.DeclineAsync(ticket.UserId, req.Id, ct) ? Results.NoContent() : Entrance.NotOpen();
        }).RequireRateLimiting("auth");

        // The page says who it is showing. Another tab may have moved this browser to another workspace: then nothing is renewed, and the page
        // starts again, instead of going on in the wrong company.
        g.MapPost("/refresh", async (HttpContext http, RefreshRequest? req, AppDbContext db, TenantContext tenant, TokenService tokens, AuthOptions opts, PlatformAdmins platform, Entrance entrance, CancellationToken ct) =>
        {
            if (!http.Request.Cookies.TryGetValue(TokenService.RefreshCookie, out var raw)) return Results.Unauthorized();
            var hash = TokenService.Hash(raw); var now = DateTimeOffset.UtcNow;
            var row = await db.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == hash, ct);
            if (row is null) return Results.Unauthorized();
            if (row.RevokedAt is { } revokedAt)
            {
                // Signed out, or the person was removed: just refuse.
                if (row.ReplacedById is null) return Results.Unauthorized();
                // Rotated moments ago: another tab renewed at the same time. Let this one through too.
                if (revokedAt < now.AddSeconds(-opts.RefreshReuseGraceSeconds))
                {
                    // A rotated token came back long after: it was stolen. Sign that person out everywhere.
                    await Sessions.EndAsync(db, row.UserId, null, null, ct);
                    return Results.Unauthorized();
                }
            }
            if (row.ExpiresAt < now) return Results.Unauthorized();

            tenant.Set(row.WorkspaceId);
            var member = await db.Members.FirstOrDefaultAsync(m => m.UserId == row.UserId && m.Status == MemberStatus.Active, ct);
            if (member is null) return Results.Unauthorized();
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == row.WorkspaceId, ct);
            var session = await db.SignInSessions.FirstOrDefaultAsync(s => s.Id == row.SessionId && s.UserId == row.UserId, ct);
            if (!Sessions.Stands(session, member.Role, ws)) return Results.Unauthorized();
            var user = await db.Users.FirstAsync(u => u.Id == row.UserId, ct);
            if (platform.Has(user.Email)) return Results.Unauthorized();
            // An older token of a browser that has moved on: the newer one is in its cookie already.
            if (session!.WorkspaceId != row.WorkspaceId || req?.MemberId is { } expected && expected != member.Id)
                return Results.Problem("This browser is now in another workspace.", statusCode: 409, title: "WORKSPACE_CHANGED");
            var inGrace = row.RevokedAt is not null;
            row.RevokedAt ??= now;
            session.LastUsedAt = now;
            return Results.Ok(await entrance.IssueAsync(http, user, member, session, inGrace ? null : row, null, ct));
        });

        g.MapPost("/switch", async (SwitchRequest req, HttpContext http, CurrentMember current, AppDbContext db, TenantContext tenant, Entrance entrance, CancellationToken ct) =>
        {
            if (!current.IsSignedIn) return Results.Unauthorized();
            tenant.Set(req.WorkspaceId);
            var member = await db.Members.FirstOrDefaultAsync(m => m.UserId == current.UserId && m.Status == MemberStatus.Active, ct);
            if (member is null) return Results.NotFound();
            var user = await db.Users.FirstAsync(u => u.Id == current.UserId, ct);
            // Moving to another workspace stays the same sign-in: the old token is replaced.
            RefreshToken? row = null;
            if (http.Request.Cookies.TryGetValue(TokenService.RefreshCookie, out var raw)) { var hash = TokenService.Hash(raw); row = await db.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == hash && r.UserId == user.Id && r.SessionId == current.SessionId && r.RevokedAt == null, ct); }
            if (row is null || row.ExpiresAt < DateTimeOffset.UtcNow) return Results.Unauthorized();
            var session = await db.SignInSessions.FirstAsync(s => s.Id == row.SessionId, ct);
            // The workspace moved to may end sign-ins sooner than the one left.
            if (!Sessions.Stands(session, member.Role, await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == member.WorkspaceId, ct)))
                return Results.Problem("That workspace asks you to sign in more often. Please sign out and in again.", statusCode: 409, title: "SIGN_IN_AGAIN");
            row.RevokedAt = DateTimeOffset.UtcNow;
            session.WorkspaceId = member.WorkspaceId;
            return Results.Ok(await entrance.IssueAsync(http, user, member, session, row, null, ct));
        }).RequireAuthorization();

        // Ends the whole sign-in, whichever of its tokens comes along. Also an old one: better one sign-out too many.
        g.MapPost("/logout", async (HttpContext http, AppDbContext db, TokenService tokens, CancellationToken ct) =>
        {
            if (http.Request.Cookies.TryGetValue(TokenService.RefreshCookie, out var raw))
            {
                var hash = TokenService.Hash(raw);
                if (await db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(r => r.TokenHash == hash, ct) is { } row) await Sessions.EndAsync(db, row.UserId, row.SessionId, null, ct);
            }
            http.Response.Cookies.Delete(TokenService.RefreshCookie, new CookieOptions { Path = "/api/auth" });
            return Results.NoContent();
        });

        app.MapGet("/api/me", async (CurrentMember current, AppDbContext db, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == current.UserId, ct);
            return Results.Ok(await ToMeAsync(db, user, current.Member!, current.Workspace!, current.Session, ct));
        }).RequireAuthorization("member");
    }

    /// <summary>Can: what the role allows here. ManagesPeople: someone reports to them. Ask: who can allow more.</summary>
    public static async Task<MeResponse> ToMeAsync(AppDbContext db, User u, Member m, Workspace ws, SignInSession? session, CancellationToken ct) =>
        new(u.Id, m.Id, u.Name, u.Email, m.Role.ToString(), ws.Id, ws.Name, m.AvatarColor, m.ThemeOptOut,
            Services.Perm.For(ws, m.Role), m.Role != MemberRole.Guest && (m.StandsInFor.Count > 0 || await db.Members.AnyAsync(x => x.ReportsToMemberId == m.Id && x.Status != MemberStatus.Removed, ct)),
            m.Role == MemberRole.Owner ? null : await db.Members.Where(x => x.Role == MemberRole.Owner && x.Status == MemberStatus.Active).OrderBy(x => x.CreatedAt).Select(x => x.User!.Name).FirstOrDefaultAsync(ct), WorkCalendar.Zone(ws).Id,
            session?.SecondStepAt is null ? Sessions.SecondStepBy(ws, m.Role) : null, await WorkStyle.ForAsync(db, ws, ct));
}

public static class Validation
{
    public static bool IsEmail(string? s) =>
        !string.IsNullOrWhiteSpace(s) && s.Length <= 320 && System.Net.Mail.MailAddress.TryCreate(s.Trim(), out var a) && a.Address == s.Trim();

    /// <summary>
    /// Trims, caps the length and removes control characters. Short fields (300 characters or fewer: names, titles)
    /// become a single line, so they can't break email subjects or headers; longer ones keep line breaks and tabs.
    /// </summary>
    public static string Clean(string? s, int max, bool? multiline = null)
    {
        var keepLines = multiline ?? max > 300;
        var sb = new System.Text.StringBuilder((s ?? "").Length);
        foreach (var c in (s ?? "").Replace("\r\n", "\n"))
        {
            if (c == '\n' || c == '\t') sb.Append(keepLines ? c : ' ');
            else if (c == '\r') sb.Append(keepLines ? '\n' : ' ');
            else if (!char.IsControl(c) && !Names.Hidden(c, keepLines)) sb.Append(c);
        }
        var t = sb.ToString().Trim();
        return t.Length > max ? t[..max].TrimEnd() : t;
    }

    private static readonly System.Text.RegularExpressions.Regex HexColor = new("^#[0-9A-Fa-f]{6}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Only plain #RRGGBB colours are stored; anything else falls back.</summary>
    public static string Color(string? value, string fallback) => value is not null && HexColor.IsMatch(value) ? value.ToUpperInvariant() : fallback;

    public static IResult? Required(string? value, string field, string message) =>
        string.IsNullOrWhiteSpace(value) ? Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] }) : null;
}

/// <summary>
/// IDs that arrive in a request body (people, teams, offices) must belong to the caller's workspace.
/// The tenant filter scopes every query here, so a foreign ID simply isn't found.
/// </summary>
public static class Refs
{
    public static async Task<bool> MemberAsync(AppDbContext db, Guid? id, CancellationToken ct) =>
        id is not { } v || await db.Members.AnyAsync(m => m.Id == v && m.Status != MemberStatus.Removed, ct);

    public static async Task<List<Guid>> MembersAsync(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await db.Members.Where(m => list.Contains(m.Id) && m.Status != MemberStatus.Removed).Select(m => m.Id).ToListAsync(ct);
    }

    public static async Task<bool> TeamAsync(AppDbContext db, Guid? id, CancellationToken ct) =>
        id is not { } v || await db.Teams.AnyAsync(t => t.Id == v, ct);

    public static async Task<bool> OfficeAsync(AppDbContext db, Guid? id, CancellationToken ct) =>
        id is not { } v || await db.Offices.AnyAsync(o => o.Id == v, ct);

    public static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

public static class Seed
{
    /// <summary>Fixed-date national holidays. Festivals whose dates move each year are added from each state's official list.</summary>
    public static IEnumerable<Holiday> NationalHolidays(int year)
    {
        foreach (var y in new[] { year, year + 1 })
        {
            yield return new Holiday { Name = "Republic Day", Date = new DateOnly(y, 1, 26) };
            yield return new Holiday { Name = "Independence Day", Date = new DateOnly(y, 8, 15) };
            yield return new Holiday { Name = "Gandhi Jayanti", Date = new DateOnly(y, 10, 2) };
            yield return new Holiday { Name = "Christmas", Date = new DateOnly(y, 12, 25), FestivalKey = "christmas" };
        }
    }
}
