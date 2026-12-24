using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record StartRequest(string Email);
public record VerifyRequest(string Email, string Code, string? Name, string? WorkspaceName, Guid? WorkspaceId, bool AcceptTerms);
public record SwitchRequest(Guid WorkspaceId);
public record WorkspaceChoice(Guid Id, string Name, string Role);
public record SessionResponse(string AccessToken, MeResponse Me, IReadOnlyList<WorkspaceChoice> Workspaces, string? Welcome = null);
public record MeResponse(Guid UserId, Guid MemberId, string Name, string Email, string Role, Guid WorkspaceId,
    string WorkspaceName, string AvatarColor, bool ThemeOptOut, bool IsPlatformAdmin,
    string[] Can, bool ManagesPeople, string? Ask, string TimeZone);

public static class AuthEndpoints
{
    public const int TermsVersion = 1;

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/auth").RequireRateLimiting("session");

        // Always 202, whether or not the address has an account, so the endpoint can't reveal who uses the product.
        g.MapPost("/start", async (StartRequest req, LoginCodeService codes, EmailOutbox outbox, AppDbContext db, CancellationToken ct) =>
        {
            if (!Validation.IsEmail(req.Email)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["Enter a valid email address."] });
            var code = await codes.IssueAsync(req.Email, ct);
            if (code is not null)
            {
                // Which of the three it is shows only in the inbox: the answer to this request is always the same.
                var email = LoginCodeService.Normalize(req.Email);
                var places = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => m.User!.Email == email && m.Status != MemberStatus.Removed)
                    .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new { m.Status, m.InvitedAt, w.Name }).ToListAsync(ct);
                var (subject, html) = places.Count == 0 ? EmailTemplates.SignUpCode(code)
                    : places.Any(p => p.Status == MemberStatus.Active) ? EmailTemplates.LoginCode(code)
                    : EmailTemplates.JoinCode(code, places.OrderByDescending(p => p.InvitedAt).First().Name);
                outbox.Queue(email, subject, html);
                await db.SaveChangesAsync(ct);
            }
            return Results.Accepted();
        }).RequireRateLimiting("auth");

        g.MapPost("/verify", async (VerifyRequest req, HttpContext http, LoginCodeService codes, AppDbContext db,
            TenantContext tenant, TokenService tokens, AuthOptions opts, IFieldCipher cipher, PlatformAdmins platform, EmailOutbox outbox, Notifier notify, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if ((Names.Refuse(req.Name, "name") ?? Names.Refuse(req.WorkspaceName, "workspaceName")) is { } badName) return badName; // before the code is used up
            var email = LoginCodeService.Normalize(req.Email ?? "");
            if (!Validation.IsEmail(email) || !await codes.VerifyAsync(email, req.Code ?? "", ct))
                return Results.Problem("That code is wrong or has expired. Ask for a new one.", statusCode: 401);

            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
            var memberships = user is null ? [] : await db.Members.IgnoreQueryFilters()
                .Where(m => m.UserId == user.Id && m.Status != MemberStatus.Removed).ToListAsync(ct);

            Member member;
            string? welcome = null; // what the app should greet: a new workspace, or having joined one
            if (memberships.Count == 0)
            {
                // Sign-up: create the person, their workspace, and record consent.
                if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.WorkspaceName))
                    return Results.Problem("No account for this email yet. Add your name and team name to sign up.", statusCode: 404, title: "NO_ACCOUNT");
                if (!req.AcceptTerms)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["acceptTerms"] = ["Please accept the Terms and Privacy policy."] });

                if (!platform.Has(email) && await db.PlatformSettings.AnyAsync(s => s.Key == "signUps" && s.Value == "closed", ct))
                    return Results.Problem("New sign-ups are closed for now. Write to support@projecttracker.in.", statusCode: 403);
                user ??= new User { Email = email, Name = Names.Clean(req.Name, 120) };
                if (db.Entry(user).State == EntityState.Detached) db.Users.Add(user);
                var ws = new Workspace { Name = Names.Clean(req.WorkspaceName, 120) };
                db.Workspaces.Add(ws);
                tenant.Set(ws.Id);
                member = new Member { WorkspaceId = ws.Id, UserId = user.Id, Role = MemberRole.Owner, Status = MemberStatus.Active, Title = "Founder" };
                db.Members.Add(member);
                foreach (var h in Seed.NationalHolidays(WorkCalendar.Today(ws, clock).Year)) db.Holidays.Add(h);
                db.ConsentRecords.Add(new ConsentRecord { UserId = user.Id, Document = "terms-and-privacy", Version = TermsVersion });
                audit.Log(user.Id, "workspace.created", "Workspace", ws.Id);
                var (subject, html) = EmailTemplates.Welcome(user.Name.Split(' ')[0], ws.Name, notify.App);
                outbox.Queue(email, subject, html);
                welcome = "created";
                await db.SaveChangesAsync(ct);
                await cipher.EnsureWorkspaceKeyAsync(ws.Id, ct);
            }
            else
            {
                // Accepting invitations: proving the inbox is enough, for every workspace that is waiting for this person.
                var waiting = memberships.Where(m => m.Status == MemberStatus.Invited).ToList();
                if (waiting.Count > 0)
                {
                    if (!string.IsNullOrWhiteSpace(req.Name) && (user!.Name.Length == 0 || user.Name == user.Email.Split('@')[0])) user.Name = Names.Clean(req.Name, 120);
                    foreach (var w in waiting)
                    {
                        tenant.Set(w.WorkspaceId); // rows are saved one workspace at a time
                        w.Status = MemberStatus.Active;
                        audit.Log(user!.Id, "member.joined", "Member", w.Id);
                        if (w.InvitedAt is not null) await GreetAsync(db, outbox, notify, user, w, ct); // not people brought over from the earlier product
                        await db.SaveChangesAsync(ct);
                    }
                }
                // A paused workspace opens nothing, so it is only the last choice.
                var ids = memberships.Select(m => m.WorkspaceId).ToList();
                var paused = await db.Workspaces.Where(w => ids.Contains(w.Id) && w.SuspendedAt != null).Select(w => w.Id).ToListAsync(ct);
                member = memberships.FirstOrDefault(m => m.WorkspaceId == req.WorkspaceId)
                         ?? memberships.OrderBy(m => paused.Contains(m.WorkspaceId)).ThenBy(m => !waiting.Contains(m)).ThenBy(m => m.CreatedAt).First();
                tenant.Set(member.WorkspaceId);
                audit.Log(user!.Id, "auth.signed_in", "Member", member.Id);
                if (waiting.Contains(member) && member.InvitedAt is not null) welcome = "joined";
                await db.SaveChangesAsync(ct);
            }

            await Sessions.TellAboutNewDeviceAsync(db, outbox, notify.App, user!, member, Sessions.Device(http), clock, ct);
            return Results.Ok(await IssueSessionAsync(http, db, tokens, opts, user!, member, ct, welcome: welcome));
        }).RequireRateLimiting("auth");

        g.MapPost("/refresh", async (HttpContext http, AppDbContext db, TenantContext tenant, TokenService tokens, AuthOptions opts, CancellationToken ct) =>
        {
            if (!http.Request.Cookies.TryGetValue(TokenService.RefreshCookie, out var raw)) return Results.Unauthorized();
            var hash = TokenService.Hash(raw);
            var row = await db.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == hash, ct);
            if (row is null) return Results.Unauthorized();
            if (row.RevokedAt is { } revokedAt)
            {
                // Signed out, or the person was removed: just refuse.
                if (row.ReplacedById is null) return Results.Unauthorized();
                // Rotated moments ago: another tab renewed at the same time. Let this one through too.
                if (revokedAt < DateTimeOffset.UtcNow.AddSeconds(-opts.RefreshReuseGraceSeconds))
                {
                    // A rotated token came back long after: it was stolen. Sign that person out everywhere.
                    await db.RefreshTokens.Where(r => r.UserId == row.UserId && r.RevokedAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTimeOffset.UtcNow), ct);
                    return Results.Unauthorized();
                }
            }
            if (row.ExpiresAt < DateTimeOffset.UtcNow) return Results.Unauthorized();

            tenant.Set(row.WorkspaceId);
            var member = await db.Members.FirstOrDefaultAsync(m => m.UserId == row.UserId && m.Status == MemberStatus.Active, ct);
            var user = await db.Users.FirstAsync(u => u.Id == row.UserId, ct);
            if (member is null) return Results.Unauthorized();
            var inGrace = row.RevokedAt is not null;
            row.RevokedAt ??= DateTimeOffset.UtcNow;
            var session = await IssueSessionAsync(http, db, tokens, opts, user, member, ct, inGrace ? null : row, sameAs: row);
            return Results.Ok(session);
        });

        g.MapPost("/switch", async (SwitchRequest req, HttpContext http, CurrentMember current, AppDbContext db, TenantContext tenant,
            TokenService tokens, AuthOptions opts, CancellationToken ct) =>
        {
            if (!current.IsSignedIn) return Results.Unauthorized();
            tenant.Set(req.WorkspaceId);
            var member = await db.Members.FirstOrDefaultAsync(m => m.UserId == current.UserId && m.Status == MemberStatus.Active, ct);
            if (member is null) return Results.NotFound();
            var user = await db.Users.FirstAsync(u => u.Id == current.UserId, ct);
            // Moving to another workspace stays the same sign-in: the old row is replaced, or it would live on as a device nobody can name.
            RefreshToken? row = null;
            if (http.Request.Cookies.TryGetValue(TokenService.RefreshCookie, out var raw)) { var hash = TokenService.Hash(raw); row = await db.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == hash && r.UserId == user.Id && r.RevokedAt == null, ct); }
            // Only from a sign-in that still stands. An access token lives a few minutes longer than one that was ended from another device, and must not grow a new one.
            if (row is null || row.ExpiresAt < DateTimeOffset.UtcNow) return Results.Unauthorized();
            row.RevokedAt = DateTimeOffset.UtcNow;
            return Results.Ok(await IssueSessionAsync(http, db, tokens, opts, user, member, ct, row, sameAs: row));
        }).RequireAuthorization();

        g.MapPost("/logout", async (HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            if (http.Request.Cookies.TryGetValue(TokenService.RefreshCookie, out var raw))
            {
                var hash = TokenService.Hash(raw);
                await db.RefreshTokens.Where(r => r.TokenHash == hash)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTimeOffset.UtcNow), ct);
            }
            http.Response.Cookies.Delete(TokenService.RefreshCookie, new CookieOptions { Path = "/api/auth" });
            return Results.NoContent();
        });

        app.MapGet("/api/me", async (CurrentMember current, AppDbContext db, PlatformAdmins platform, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == current.UserId, ct);
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == current.WorkspaceId, ct);
            return Results.Ok(await ToMeAsync(db, user, current.Member!, ws, platform.Has(user.Email), ct));
        }).RequireAuthorization("member");
    }

    /// <summary>Tells a new person where they fit in, and whoever invited them that they are here.</summary>
    private static async Task GreetAsync(AppDbContext db, EmailOutbox outbox, Notifier notify, User user, Member m, CancellationToken ct)
    {
        var workspace = await db.Workspaces.Where(w => w.Id == m.WorkspaceId).Select(w => w.Name).FirstAsync(ct);
        var manager = await db.Members.Where(x => x.Id == m.ReportsToMemberId && x.Status != MemberStatus.Removed).Select(x => x.User!.Name).FirstOrDefaultAsync(ct);
        var projects = await db.Projects.Where(p => p.ArchivedAt == null && p.Members.Any(x => x.MemberId == m.Id)).OrderBy(p => p.Name).Select(p => p.Name).ToListAsync(ct);
        var tasks = await db.Tasks.CountAsync(t => t.AssigneeMemberId == m.Id && t.Status != Domain.TaskStatus.Done && t.Project!.ArchivedAt == null, ct);
        var (subject, html) = EmailTemplates.Joined(user.Name.Split(' ')[0], workspace, manager, projects, tasks, notify.App);
        outbox.Queue(user.Email, subject, html);
        if (m.InvitedByMemberId is not { } inviter || inviter == m.Id || !await db.Members.AnyAsync(x => x.Id == inviter && x.Status == MemberStatus.Active, ct)) return;
        var joined = EmailTemplates.MemberJoined(user.Name, workspace, notify.App);
        await notify.NotifyAsync(inviter, "joined", $"{user.Name} joined {workspace}", "They accepted your invitation.", "/settings/team", mail: _ => new Mail(EmailTopic.Projects, joined.Subject, joined.Html), ct: ct);
    }

    /// <summary>Can: what the role allows here. ManagesPeople: someone reports to them. Ask: who can allow more.</summary>
    public static async Task<MeResponse> ToMeAsync(AppDbContext db, User u, Member m, Workspace ws, bool platformAdmin, CancellationToken ct) =>
        new(u.Id, m.Id, u.Name, u.Email, m.Role.ToString(), ws.Id, ws.Name, m.AvatarColor, m.ThemeOptOut, platformAdmin,
            Services.Perm.For(ws, m.Role), m.Role != MemberRole.Guest && (m.StandsInFor.Count > 0 || await db.Members.AnyAsync(x => x.ReportsToMemberId == m.Id && x.Status != MemberStatus.Removed, ct)),
            m.Role == MemberRole.Owner ? null : await db.Members.Where(x => x.Role == MemberRole.Owner && x.Status == MemberStatus.Active).OrderBy(x => x.CreatedAt).Select(x => x.User!.Name).FirstOrDefaultAsync(ct), WorkCalendar.Zone(ws).Id);

    private static async Task<SessionResponse> IssueSessionAsync(HttpContext http, AppDbContext db, TokenService tokens,
        AuthOptions opts, User user, Member member, CancellationToken ct, RefreshToken? replaces = null, string? welcome = null, RefreshToken? sameAs = null)
    {
        var (raw, hash) = TokenService.NewRefreshToken();
        var expires = DateTimeOffset.UtcNow.AddDays(opts.RefreshTokenDays);
        var row = new RefreshToken { UserId = user.Id, WorkspaceId = member.WorkspaceId, TokenHash = hash, ExpiresAt = expires,
            SessionId = sameAs is null ? Guid.NewGuid() : Sessions.IdOf(sameAs), SignedInAt = sameAs is null ? DateTimeOffset.UtcNow : sameAs.SignedInAt ?? sameAs.CreatedAt, Device = Sessions.Device(http) };
        db.RefreshTokens.Add(row);
        if (replaces is not null) replaces.ReplacedById = row.Id;
        await db.SaveChangesAsync(ct);
        http.Response.Cookies.Append(TokenService.RefreshCookie, raw, tokens.RefreshCookieOptions(expires));

        var workspaces = await db.Members.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.UserId == user.Id && m.Status == MemberStatus.Active)
            .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new WorkspaceChoice(w.Id, w.Name, m.Role.ToString()))
            .ToListAsync(ct);
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == member.WorkspaceId, ct);
        return new SessionResponse(tokens.CreateAccessToken(user, member, row.SessionId), await ToMeAsync(db, user, member, ws, http.RequestServices.GetRequiredService<PlatformAdmins>().Has(user.Email), ct), workspaces, welcome);
    }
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
