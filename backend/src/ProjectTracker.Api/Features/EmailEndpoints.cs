using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

public record EmailChoices(bool Tasks, bool Comments, bool Projects, bool Digest, bool Weekly, bool Time);

/// <summary>Each person's email choices, the unsubscribe links, and the first steps shown on the welcome page.</summary>
public static class EmailEndpoints
{
    private static EmailChoices ToChoices(EmailTopic off)
    {
        bool On(EmailTopic t) => !off.HasFlag(t);
        return new(On(EmailTopic.Tasks), On(EmailTopic.Comments), On(EmailTopic.Projects), On(EmailTopic.Digest), On(EmailTopic.Weekly), On(EmailTopic.Time));
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");
        g.MapGet("/me/emails", (CurrentMember me) => Results.Ok(ToChoices(me.Member!.EmailOff)));
        g.MapPut("/me/emails", async (EmailChoices c, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var m = await db.Members.FirstAsync(x => x.Id == me.Id, ct);
            m.EmailOff = (c.Tasks ? 0 : EmailTopic.Tasks) | (c.Comments ? 0 : EmailTopic.Comments) | (c.Projects ? 0 : EmailTopic.Projects)
                | (c.Digest ? 0 : EmailTopic.Digest) | (c.Weekly ? 0 : EmailTopic.Weekly) | (c.Time ? 0 : EmailTopic.Time);
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToChoices(m.EmailOff));
        });

        // ---------- Unsubscribe links: no sign-in, the signed token says who and what ----------
        var open = app.MapGroup("/api/email").RequireRateLimiting("session");
        static IResult Bad() => Results.Problem("This link isn't complete. Open it from the email again, or change your emails in Settings.", statusCode: 404);

        // Opening the link never changes anything: mail scanners open links too. It leads to a page with a button.
        open.MapGet("/unsubscribe", (string? t, EmailLinks links) => Results.Redirect($"{links.App}/unsubscribe?t={Uri.EscapeDataString(t ?? "")}"));

        open.MapGet("/choice", async (string? t, EmailLinks links, AppDbContext db, CancellationToken ct) =>
        {
            if (links.Read(t) is not { } who) return Bad();
            var m = await db.Members.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == who.Member, ct);
            return m is null ? Bad() : Results.Ok(new { topic = who.Topic.ToString(), name = EmailTemplates.TopicName(who.Topic), on = !m.EmailOff.HasFlag(who.Topic) });
        });

        // The mail app's one-click button (RFC 8058) and the page's button both come here. on=true turns it back on.
        open.MapPost("/unsubscribe", async (string? t, bool? on, EmailLinks links, AppDbContext db, TenantContext tenant, CancellationToken ct) =>
        {
            if (links.Read(t) is not { } who) return Bad();
            var m = await db.Members.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == who.Member, ct);
            if (m is null) return Bad();
            tenant.Set(m.WorkspaceId);
            m.EmailOff = on == true ? m.EmailOff & ~who.Topic : m.EmailOff | who.Topic;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { topic = who.Topic.ToString(), name = EmailTemplates.TopicName(who.Topic), on = on == true });
        });

        // ---------- Welcome page: which first steps are done, and for someone invited, where they fit in ----------
        g.MapGet("/me/first-steps", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var manager = me.Member!.ReportsToMemberId is { } mid
                ? await db.Members.AsNoTracking().Where(m => m.Id == mid && m.Status != MemberStatus.Removed).Select(m => new { m.Id, Name = m.NameHidden && m.Status != MemberStatus.Active ? m.User!.Email : m.User!.Name, m.Title, m.AvatarColor }).FirstOrDefaultAsync(ct) : null;
            return Results.Ok(new
            {
                joined = me.Member.InvitedAt is not null,
                project = await db.Projects.AnyAsync(p => p.Key != "DEMO", ct),
                task = await db.Tasks.AnyAsync(t => t.Project!.Key != "DEMO", ct),
                invited = await db.Members.AnyAsync(m => m.Id != me.Id && m.Status != MemberStatus.Removed, ct),
                time = await db.TimeEntries.AnyAsync(e => e.MemberId == me.Id, ct),
                manager,
                projects = await db.Projects.AsNoTracking().Where(p => p.ArchivedAt == null && p.Members.Any(m => m.MemberId == me.Id)).OrderBy(p => p.Name).Take(6).Select(p => new { p.Id, p.Name, p.Color }).ToListAsync(ct),
                tasks = await db.Tasks.CountAsync(t => t.AssigneeMemberId == me.Id && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.Project!.ArchivedAt == null, ct),
            });
        });
    }
}
