using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

/// <summary>How many codes one network may ask for, for one address. Kept in memory only: no address of a visitor is stored.</summary>
public sealed class AskLimit(AuthOptions options) : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limit = PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key,
        _ => new FixedWindowRateLimiterOptions { PermitLimit = options.CodesPerNetwork, Window = TimeSpan.FromMinutes(options.CodeWindowMinutes) }));
    public bool Take(HttpContext http, string email) { using var l = _limit.AttemptAcquire($"{ClientIp.Key(http)} {email}"); return l.IsAcquired; }
    public void Dispose() => _limit.Dispose();
}

/// <summary>New workspaces from one network in a day. In memory, like the other limits.</summary>
public sealed class SignUpLimit(IConfiguration config) : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limit = PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key,
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("SignUps:PerNetworkPerDay", 10), Window = TimeSpan.FromDays(1) }));
    public bool Take(HttpContext http) { using var l = _limit.AttemptAcquire(ClientIp.Key(http)); return l.IsAcquired; }
    public void Dispose() => _limit.Dispose();
}

/// <summary>Between the right code and being signed in. Random, kept as a hash, tied to the browser, and good for a few minutes.</summary>
public static class Tickets
{
    public const int MaxAttempts = 5;

    public static async Task<string> IssueAsync(AppDbContext db, Guid user, byte[] browser, TicketStage stage, DateTimeOffset? secondStep, CancellationToken ct)
    {
        var (raw, hash) = TokenService.NewRefreshToken();
        db.SignInTickets.Add(new SignInTicket { UserId = user, Browser = browser, Stage = stage, Hash = hash, SecondStepAt = secondStep, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(stage == TicketStage.SecondStep ? 10 : 30) });
        await db.SaveChangesAsync(ct);
        return raw;
    }

    /// <summary>The ticket, with this try counted already. Null when it is unknown, too old, from another browser or used up.</summary>
    public static async Task<SignInTicket?> TryAsync(AppDbContext db, string? raw, byte[] browser, TicketStage stage, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > 100) return null;
        var hash = TokenService.Hash(raw); var now = DateTimeOffset.UtcNow;
        var most = stage == TicketStage.SecondStep ? MaxAttempts : 20;
        if (await db.SignInTickets.Where(t => t.Hash == hash && t.Browser == browser && t.Stage == stage && t.ExpiresAt > now && t.Attempts < most).ExecuteUpdateAsync(u => u.SetProperty(t => t.Attempts, t => t.Attempts + 1), ct) != 1) return null;
        return await db.SignInTickets.AsNoTracking().FirstOrDefaultAsync(t => t.Hash == hash, ct);
    }

    /// <summary>Uses it up. False when another request was first.</summary>
    public static async Task<bool> UseAsync(AppDbContext db, SignInTicket t, CancellationToken ct) => await db.SignInTickets.Where(x => x.Id == t.Id).ExecuteDeleteAsync(ct) == 1;
}

/// <summary>What happens once someone has proven who they are: a new workspace, an invitation to answer, or straight in.</summary>
public sealed class Entrance(AppDbContext db, TenantContext tenant, TokenService tokens, IFieldCipher cipher, SignUpLimit signUps, EmailOutbox outbox, Notifier notify, Leaving leaving, Audit audit, TimeProvider clock)
{
    public async Task<IResult> EnterAsync(HttpContext http, string email, User? user, VerifyRequest req, byte[] browser, DateTimeOffset? secondStep, CancellationToken ct)
    {
        var memberships = user is null ? [] : await db.Members.IgnoreQueryFilters().Where(m => m.UserId == user.Id && m.Status != MemberStatus.Removed).ToListAsync(ct);
        // People brought over from the earlier product were in the team already: they just come in. They are the ones without a date.
        var moved = memberships.Where(m => m is { Status: MemberStatus.Invited, InvitedAt: null }).ToList();
        if (moved.Count > 0 && user is not null) NameThem(user, req.Name);
        foreach (var m in moved)
        {
            tenant.Set(m.WorkspaceId); // rows are saved one workspace at a time
            m.Status = MemberStatus.Active;
            audit.Log(user!.Id, "member.joined", "Member", m.Id);
            await db.SaveChangesAsync(ct);
        }
        var active = memberships.Where(m => m.Status == MemberStatus.Active).ToList();
        if (active.Count == 0)
        {
            var waiting = user is null || !string.IsNullOrWhiteSpace(req.WorkspaceName) ? [] : await WaitingAsync(user.Id, ct);
            if (waiting.Count > 0) return Results.Ok(new NextStepResponse(await Tickets.IssueAsync(db, user!.Id, browser, TicketStage.Invitation, secondStep, ct), false, waiting, Unnamed(user) ? null : user.Name));
            return await SignUpAsync(http, email, user, req, browser, secondStep, ct);
        }
        // A paused workspace opens nothing, so it is only the last choice.
        var ids = active.Select(m => m.WorkspaceId).ToList();
        var paused = await db.Workspaces.Where(w => ids.Contains(w.Id) && w.SuspendedAt != null).Select(w => w.Id).ToListAsync(ct);
        var member = active.FirstOrDefault(m => m.WorkspaceId == req.WorkspaceId) ?? active.OrderBy(m => paused.Contains(m.WorkspaceId)).ThenBy(m => !moved.Contains(m)).ThenBy(m => m.CreatedAt).First();
        return await OpenAsync(http, user!, member, browser, secondStep, null, first: moved.Count == active.Count, ct);
    }

    /// <summary>Always a workspace of their own. Invitations stay open and are shown inside.</summary>
    private async Task<IResult> SignUpAsync(HttpContext http, string email, User? user, VerifyRequest req, byte[] browser, DateTimeOffset? secondStep, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.WorkspaceName))
            return Results.Problem("No account for this email yet. Add your name and team name to sign up.", statusCode: 404, title: "NO_ACCOUNT");
        if (!req.AcceptTerms) return Refs.Invalid("acceptTerms", "Please accept the Terms and Privacy policy.");
        if (await db.PlatformSettings.AnyAsync(s => s.Key == "signUps" && s.Value == "closed", ct))
            return Results.Problem("New sign-ups are closed for now. Write to support@projecttracker.in.", statusCode: 403);
        if (SignUpRules.Problem(email) is { } bad) return Refs.Invalid("email", bad);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await SignUpRules.TooManyAsync(db, SignUpRules.Inbox(email), ct) is { } many) return many;
        if (!signUps.Take(http)) return Results.Problem("Many workspaces were opened from your network today. Please try again tomorrow, or write to support@projecttracker.in.", statusCode: 429, title: "SIGN_UP_LIMIT");
        if (user is null) db.Users.Add(user = new User { Email = email, Name = Names.Clean(req.Name, 120) }); else NameThem(user, req.Name);
        user.Inbox = SignUpRules.Inbox(email);
        var ws = new Workspace { Name = Names.Clean(req.WorkspaceName, 120) };
        db.Workspaces.Add(ws);
        tenant.Set(ws.Id);
        var member = new Member { WorkspaceId = ws.Id, UserId = user.Id, Role = MemberRole.Owner, Status = MemberStatus.Active, Title = "Founder" };
        db.Members.Add(member);
        foreach (var h in Seed.NationalHolidays(WorkCalendar.Today(ws, clock).Year)) db.Holidays.Add(h);
        db.ConsentRecords.Add(new ConsentRecord { UserId = user.Id, Document = "terms-and-privacy", Version = AuthEndpoints.TermsVersion });
        audit.Log(user.Id, "workspace.created", "Workspace", ws.Id);
        var (subject, html) = EmailTemplates.Welcome(user.Name.Split(' ')[0], ws.Name, notify.App);
        outbox.Queue(email, subject, html);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await cipher.EnsureWorkspaceKeyAsync(ws.Id, ct);
        return await OpenAsync(http, user, member, browser, secondStep, "created", first: true, ct);
    }

    /// <summary>Someone who was only invited so far has the front of their address as a name.</summary>
    private static bool Unnamed(User user) => user.Name.Length == 0 || user.Name == user.Email.Split('@')[0];
    private static void NameThem(User user, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name) && Unnamed(user)) user.Name = Names.Clean(name, 120);
    }

    // ---------- Invitations ----------
    /// <summary>The same for one that was used, taken back, or is somebody else's.</summary>
    public static IResult NotOpen() => Results.Problem("That invitation is no longer open. Ask for a new one.", statusCode: 409, title: "NOT_OPEN");

    /// <summary>Those the person hasn't answered. Names are shown as in the email: they were typed by someone this person may not know.</summary>
    public async Task<List<InvitationDto>> WaitingAsync(Guid user, CancellationToken ct)
    {
        var rows = await (from m in db.Members.IgnoreQueryFilters().AsNoTracking() where m.UserId == user && m.Status == MemberStatus.Invited && m.InvitedAt != null
                          join w in db.Workspaces on m.WorkspaceId equals w.Id where w.SuspendedAt == null
                          orderby m.InvitedAt descending
                          select new { m.Id, w.Name, m.Role, By = db.Members.IgnoreQueryFilters().Where(x => x.Id == m.InvitedByMemberId && x.Status == MemberStatus.Active).Select(x => x.User!.Name).FirstOrDefault() }).Take(20).ToListAsync(ct);
        return [.. rows.Select(r => new InvitationDto(r.Id, Names.ForMail(r.Name, "A team"), r.By is null ? null : Names.ForMail(r.By, "Someone"), r.Role.ToString()))];
    }

    private async Task<Member?> OpenInvitationAsync(Guid user, Guid id, CancellationToken ct)
    {
        var where = await db.Members.IgnoreQueryFilters().Where(m => m.Id == id && m.UserId == user && m.Status == MemberStatus.Invited && m.InvitedAt != null).Join(db.Workspaces.Where(w => w.SuspendedAt == null), m => m.WorkspaceId, w => w.Id, (m, w) => w.Id).FirstOrDefaultAsync(ct);
        if (where == Guid.Empty) return null;
        tenant.Set(where);
        return await db.Members.Include(m => m.User).FirstAsync(m => m.Id == id, ct);
    }

    /// <summary>Yes to one invitation. Null when it isn't open, or isn't theirs.</summary>
    public async Task<Member?> AcceptAsync(User user, Guid id, string? name, CancellationToken ct)
    {
        if (await OpenInvitationAsync(user.Id, id, ct) is not { } m) return null;
        // Only the first of two presses goes on.
        if (await db.Members.Where(x => x.Id == id && x.Status == MemberStatus.Invited).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, MemberStatus.Active), ct) != 1) return null;
        m.Status = MemberStatus.Active; db.Entry(m).Property(x => x.Status).OriginalValue = MemberStatus.Active; // saved just now
        NameThem(user, name);
        audit.Log(user.Id, "member.joined", "Member", m.Id);
        await GreetAsync(user, m, ct);
        await db.SaveChangesAsync(ct);
        return m;
    }

    public async Task<bool> DeclineAsync(Guid user, Guid id, CancellationToken ct)
    {
        if (await OpenInvitationAsync(user, id, ct) is not { } m) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == m.WorkspaceId, ct);
        var (inviter, email) = (m.InvitedByMemberId, m.User!.Email);
        await leaving.RemoveAsync(ws, m, null, null, null, ct); // frees the seat, and what was planned for them
        if (inviter is { } to && await db.Members.AnyAsync(x => x.Id == to && x.Status == MemberStatus.Active, ct))
            await notify.NotifyAsync(to, "joined", $"{email} said no to your invitation", "The seat is free again.", "/settings/team", ct: ct);
        audit.Log(null, "member.declined", "Member", m.Id, email);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Tells a new person where they fit in, and whoever invited them that they are here.</summary>
    private async Task GreetAsync(User user, Member m, CancellationToken ct)
    {
        var workspace = await db.Workspaces.Where(w => w.Id == m.WorkspaceId).Select(w => w.Name).FirstAsync(ct);
        var manager = await db.Members.Where(x => x.Id == m.ReportsToMemberId && x.Status == MemberStatus.Active).Select(x => x.User!.Name).FirstOrDefaultAsync(ct);
        var projects = await db.Projects.Where(p => p.ArchivedAt == null && p.Members.Any(x => x.MemberId == m.Id)).OrderBy(p => p.Name).Select(p => p.Name).ToListAsync(ct);
        var tasks = await db.Tasks.CountAsync(t => t.AssigneeMemberId == m.Id && t.Status != Domain.TaskStatus.Done && t.Status != Domain.TaskStatus.Cancelled && t.Project!.ArchivedAt == null, ct);
        var (subject, html) = EmailTemplates.Joined(user.Name.Split(' ')[0], workspace, manager, projects, tasks, notify.App);
        outbox.Queue(user.Email, subject, html);
        if (m.InvitedByMemberId is not { } inviter || inviter == m.Id || !await db.Members.AnyAsync(x => x.Id == inviter && x.Status == MemberStatus.Active, ct)) return;
        var joined = EmailTemplates.MemberJoined(user.Name, workspace, notify.App);
        await notify.NotifyAsync(inviter, "joined", $"{user.Name} joined {workspace}", "They accepted your invitation.", "/settings/team", mail: _ => new Mail(EmailTopic.Projects, joined.Subject, joined.Html), ct: ct);
    }

    // ---------- In ----------
    public async Task<IResult> OpenAsync(HttpContext http, User user, Member member, byte[] browser, DateTimeOffset? secondStep, string? welcome, bool first, CancellationToken ct)
    {
        tenant.Set(member.WorkspaceId);
        var device = Sessions.Device(http);
        if (welcome is null) audit.Log(user.Id, "auth.signed_in", "Member", member.Id);
        await Sessions.RememberBrowserAsync(db, outbox, notify.App, user, member, device, browser, first, clock, ct);
        tokens.MarkBrowser(http); // another year
        var session = Sessions.Begin(user, member, device, secondStep);
        db.SignInSessions.Add(session);
        return Results.Ok(await IssueAsync(http, user, member, session, null, welcome, ct));
    }

    /// <summary>A new pair of tokens for a sign-in that stands. Saves.</summary>
    public async Task<SessionResponse> IssueAsync(HttpContext http, User user, Member member, SignInSession session, RefreshToken? replaces, string? welcome, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == member.WorkspaceId, ct);
        var (raw, hash) = TokenService.NewRefreshToken();
        var expires = Sessions.Until(session, member.Role, ws.SessionLength);
        var row = new RefreshToken { UserId = user.Id, WorkspaceId = member.WorkspaceId, TokenHash = hash, ExpiresAt = expires, SessionId = session.Id };
        db.RefreshTokens.Add(row);
        if (replaces is not null) replaces.ReplacedById = row.Id;
        await db.SaveChangesAsync(ct);
        http.Response.Cookies.Append(TokenService.RefreshCookie, raw, tokens.RefreshCookieOptions(expires));
        var workspaces = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => m.UserId == user.Id && m.Status == MemberStatus.Active)
            .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new WorkspaceChoice(w.Id, w.Name, m.Role.ToString())).ToListAsync(ct);
        return new(tokens.CreateAccessToken(user, member, session.Id), await AuthEndpoints.ToMeAsync(db, user, member, ws, session, ct), workspaces, welcome, await WaitingAsync(user.Id, ct));
    }
}
