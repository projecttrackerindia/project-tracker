using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record CodeBody(string? Code);
public record AnswerBody(string? Name);
public record CompanySecurityRequest(string[]? InviteDomains, string? SecondStep, string? SessionLength);

/// <summary>Someone's second step and invitations, and the security rules that the owners of a workspace set for it.</summary>
public static class SecurityEndpoints
{
    private static string Key(Guid user) => $"confirm-second:{user:D}";
    private static bool IsOwner(CurrentMember me) => me.Member?.Role == MemberRole.Owner;
    private static IResult OwnersOnly() => Results.Problem("Only an owner of the workspace can do this.", statusCode: 403, title: "NOT_ALLOWED");
    private static IResult WrongEmailCode() => Refs.Invalid("code", "That code is wrong or has expired. Ask for a new one.");
    private static IResult WrongAppCode() => Refs.Invalid("code", "That code isn't right. Wait for the next one in your app and try again.");

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- My second step ----------
        g.MapGet("/me/second-step", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var row = await db.SecondSteps.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == me.UserId && s.ConfirmedAt != null, ct);
            return Results.Ok(new { on = row is not null, since = row?.ConfirmedAt, codesLeft = row is null ? 0 : await db.RecoveryCodes.CountAsync(c => c.UserId == me.UserId && c.UsedAt == null, ct), askedBy = await AskedByAsync(db, me.UserId, ct) });
        });

        g.MapPost("/me/second-step/email-code", async (CurrentMember me, AppDbContext db, LoginCodeService codes, EmailOutbox outbox, CancellationToken ct) =>
        {
            if (await codes.IssueAsync(Key(me.UserId), ct) is not { } code) return Results.Problem("You asked for several codes already. Please wait 15 minutes.", statusCode: 429);
            var (subject, html) = EmailTemplates.ConfirmCode("set up your second step", code);
            outbox.Queue(await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Email).FirstAsync(ct), subject, html);
            await db.SaveChangesAsync(ct);
            return Results.Accepted();
        }).RequireRateLimiting("heavy");

        // The secret is shown to this page only once, and does nothing until a code from the app was right.
        g.MapPost("/me/second-step/start", async (CodeBody req, CurrentMember me, AppDbContext db, LoginCodeService codes, SecondSteps second, CancellationToken ct) =>
        {
            if (await second.OnAsync(me.UserId, ct)) return Results.Problem("Your second step is on already.", statusCode: 409);
            if (!await codes.VerifyAsync(Key(me.UserId), req.Code ?? "", ct)) return WrongEmailCode();
            if (await second.StartAsync(me.UserId, ct) is not { } secret) return Results.Problem("Your second step is on already.", statusCode: 409);
            var email = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Email).FirstAsync(ct);
            var key = Totp.Base32(secret);
            return Results.Ok(new { key, uri = $"otpauth://totp/{Uri.EscapeDataString("Project Tracker:" + email)}?secret={key}&issuer={Uri.EscapeDataString("Project Tracker")}&algorithm=SHA1&digits=6&period=30" });
        }).RequireRateLimiting("heavy");

        g.MapPost("/me/second-step/confirm", async (CodeBody req, CurrentMember me, AppDbContext db, SecondSteps second, EmailOutbox outbox, EmailLinks links, Audit audit, CancellationToken ct) =>
        {
            if (await second.ConfirmAsync(me.UserId, req.Code ?? "", ct) is not { } codes) return WrongAppCode();
            var now = DateTimeOffset.UtcNow;
            await db.SignInSessions.Where(s => s.Id == me.SessionId).ExecuteUpdateAsync(u => u.SetProperty(s => s.SecondStepAt, now), ct);
            await Sessions.EndAsync(db, me.UserId, null, me.SessionId, ct); // sign-ins that never did the second step
            await TellAsync(db, outbox, me.UserId, EmailTemplates.SecondStepChanged("on", links.App), ct);
            audit.Log(me.UserId, "account.second_step_on"); await db.SaveChangesAsync(ct);
            return Results.Ok(new { codes });
        }).RequireRateLimiting("heavy");

        g.MapPost("/me/second-step/codes", async (CodeBody req, CurrentMember me, AppDbContext db, SecondSteps second, EmailOutbox outbox, EmailLinks links, Audit audit, CancellationToken ct) =>
        {
            if (!await second.OnAsync(me.UserId, ct) || await second.CheckAsync(me.UserId, req.Code, ct) == SecondSteps.Answer.Wrong) return WrongAppCode();
            var codes = await second.NewCodesAsync(me.UserId, ct);
            await TellAsync(db, outbox, me.UserId, EmailTemplates.SecondStepChanged("codes", links.App), ct);
            audit.Log(me.UserId, "account.recovery_codes_replaced"); await db.SaveChangesAsync(ct);
            return Results.Ok(new { codes });
        }).RequireRateLimiting("heavy");

        g.MapPost("/me/second-step/off", async (CodeBody req, CurrentMember me, AppDbContext db, SecondSteps second, EmailOutbox outbox, EmailLinks links, Audit audit, CancellationToken ct) =>
        {
            if (!await second.OnAsync(me.UserId, ct)) return Results.NoContent();
            if (await AskedByAsync(db, me.UserId, ct) is { Count: > 0 } by) return Results.Problem($"{string.Join(" and ", by)} asks for a second step, so it can't be turned off.", statusCode: 409, title: "SECOND_STEP_ASKED");
            if (await second.CheckAsync(me.UserId, req.Code, ct) == SecondSteps.Answer.Wrong) return WrongAppCode();
            await second.RemoveAsync(me.UserId, ct);
            await db.SignInSessions.Where(s => s.UserId == me.UserId).ExecuteUpdateAsync(u => u.SetProperty(s => s.SecondStepAt, (DateTimeOffset?)null), ct);
            await TellAsync(db, outbox, me.UserId, EmailTemplates.SecondStepChanged("off", links.App), ct);
            audit.Log(me.UserId, "account.second_step_off"); await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        // ---------- My invitations ----------
        g.MapGet("/me/invitations", async (CurrentMember me, Entrance entrance, CancellationToken ct) => Results.Ok(await entrance.WaitingAsync(me.UserId, ct)));
        // The page then moves over with /auth/switch.
        g.MapPost("/me/invitations/{id:guid}/join", async (Guid id, CurrentMember me, AppDbContext db, Entrance entrance, CancellationToken ct) =>
            await entrance.AcceptAsync(await db.Users.FirstAsync(u => u.Id == me.UserId, ct), id, null, ct) is { } m ? Results.Ok(new { m.WorkspaceId }) : Results.Problem("That invitation is no longer open. Ask for a new one.", statusCode: 404)).RequireRateLimiting("heavy");
        g.MapPost("/me/invitations/{id:guid}/decline", async (Guid id, CurrentMember me, Entrance entrance, CancellationToken ct) =>
            await entrance.DeclineAsync(me.UserId, id, ct) ? Results.NoContent() : Results.NotFound()).RequireRateLimiting("heavy");

        // ---------- The workspace's rules ----------
        g.MapGet("/workspace/security", async (CurrentMember me, AppDbContext db, CancellationToken ct) => IsOwner(me) ? Results.Ok(await ViewAsync(me.Workspace!, db, ct)) : OwnersOnly());

        g.MapPut("/workspace/security", async (CompanySecurityRequest req, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            var domains = (req.InviteDomains ?? []).Select(d => (d ?? "").Trim().TrimStart('@').ToLowerInvariant()).Where(d => d.Length > 0).Distinct().ToArray();
            if (domains.Length > 20) return Refs.Invalid("inviteDomains", "That is a lot of domains. Keep it to 20.");
            if (domains.FirstOrDefault(d => !SignUpRules.IsDomain(d)) is { } odd) return Refs.Invalid("inviteDomains", $"{Validation.Clean(odd, 60)} isn't a domain. Write it like company.in.");
            if (!Enum.TryParse<SecondStepFrom>(req.SecondStep, out var step) || !Enum.IsDefined(step)) return Refs.Invalid("secondStep", "Choose nobody, admins or everyone.");
            if (!Enum.TryParse<SessionLength>(req.SessionLength, out var length) || !Enum.IsDefined(length)) return Refs.Invalid("sessionLength", "Choose how long people stay signed in.");
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            var list = string.Join(',', domains);
            if (list.Length > 1000) return Refs.Invalid("inviteDomains", "That is a lot of domains. Keep it to 20.");
            if (list != w.InviteDomains) { audit.Log(me.UserId, "security.changed", "Workspace", w.Id, domains.Length == 0 ? "Any address can be invited" : $"Only addresses at {string.Join(", ", domains)} can be invited"); w.InviteDomains = list; }
            if (step != w.SecondStepFrom)
            {
                // More people than before get their days from now. Fewer keep the date they had.
                w.SecondStepSince = step == SecondStepFrom.Nobody ? null : step > w.SecondStepFrom ? DateTimeOffset.UtcNow : w.SecondStepSince;
                w.SecondStepFrom = step;
                audit.Log(me.UserId, "security.changed", "Workspace", w.Id, step switch { SecondStepFrom.Everyone => "Everyone needs a second step", SecondStepFrom.Admins => "Owners and admins need a second step", _ => "Nobody has to use a second step" });
            }
            if (length != w.SessionLength) { w.SessionLength = length; audit.Log(me.UserId, "security.changed", "Workspace", w.Id, length switch { SessionLength.Day => "People sign in again every day", SessionLength.Week => "People sign in again every week", _ => "People stay signed in as usual" }); }
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ViewAsync(w, db, ct));
        }).RequireRateLimiting("heavy");

        g.MapPost("/workspace/security/sign-out-everyone", async (CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            var n = await Sessions.EndAsync(db, db.SignInSessions.Where(s => s.WorkspaceId == me.WorkspaceId && s.Id != me.SessionId), ct);
            audit.Log(me.UserId, "security.everyone_signed_out", "Workspace", me.WorkspaceId, $"{n} sign-in{(n == 1 ? "" : "s")}"); await db.SaveChangesAsync(ct);
            return Results.Ok(new { ended = n });
        }).RequireRateLimiting("heavy");
    }

    private static async Task TellAsync(AppDbContext db, EmailOutbox outbox, Guid user, (string Subject, string Html) mail, CancellationToken ct) =>
        outbox.Queue(await db.Users.Where(u => u.Id == user).Select(u => u.Email).FirstAsync(ct), mail.Subject, mail.Html);

    /// <summary>The person's workspaces that ask for a second step.</summary>
    private static async Task<List<string>> AskedByAsync(AppDbContext db, Guid user, CancellationToken ct) =>
        [.. (await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => m.UserId == user && m.Status == MemberStatus.Active).Join(db.Workspaces.AsNoTracking(), m => m.WorkspaceId, w => w.Id, (m, w) => new { m.Role, w }).ToListAsync(ct))
            .Where(x => Sessions.AsksSecondStep(x.w, x.Role)).Select(x => x.w.Name).Order()];

    private static async Task<object> ViewAsync(Workspace w, AppDbContext db, CancellationToken ct) => new
    {
        inviteDomains = SignUpRules.Domains(w.InviteDomains), secondStep = w.SecondStepFrom.ToString(), sessionLength = w.SessionLength.ToString(),
        secondStepBy = w.SecondStepFrom == SecondStepFrom.Nobody ? null : w.SecondStepSince?.AddDays(Sessions.GraceDays),
        // Who is left to set one up, so an owner can see what the rule will do.
        without = await db.Members.Where(m => m.Status == MemberStatus.Active && !db.SecondSteps.Any(s => s.UserId == m.UserId && s.ConfirmedAt != null)).GroupBy(m => m.Role).Select(x => new { role = x.Key.ToString(), people = x.Count() }).ToListAsync(ct),
    };
}
