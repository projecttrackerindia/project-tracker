using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using ProjectTracker.Api.Services.Files;

namespace ProjectTracker.Api.Features;

public record PressRequest(string? K, string? Text);
public record OwnPressRequest(int D, Guid O, string? Text, Guid Once);
public record ReportRequest(Guid? MessageId, Guid? MemberId, string? Reason, string? Note);
public record CloseReportRequest(bool RemoveMessage = false);

/// <summary>Reporting and blocking in chat, and the buttons under notifications.</summary>
public static class SafetyEndpoints
{
    public static readonly string[] Reasons = ["Harassment", "Hate", "Sexual", "Threat", "Spam", "Private", "Other"];

    /// <summary>Between these two, private messages and calls are off, whoever of them asked for it.</summary>
    internal static Task<bool> BlockedAsync(AppDbContext db, Guid a, Guid b, CancellationToken ct) =>
        db.Set<MemberBlock>().AnyAsync(x => x.MemberId == a && x.BlockedMemberId == b || x.MemberId == b && x.BlockedMemberId == a, ct);

    /// <summary>Why nothing can be sent in this private chat, or null.</summary>
    internal static async Task<IResult?> RefuseAsync(AppDbContext db, Conversation conv, CurrentMember me, CancellationToken ct)
    {
        if (conv.Kind != ConversationKind.Direct || conv.Members.FirstOrDefault(m => m.MemberId != me.Id) is not { } other || !await BlockedAsync(db, me.Id, other.MemberId, ct)) return null;
        return Results.Problem("Private messages between you two are off. You can still work together in tasks and project chats.", statusCode: 403, title: "BLOCKED");
    }

    /// <summary>People who don't want to be told about messages from this person.</summary>
    internal static async Task<HashSet<Guid>> DeafToAsync(AppDbContext db, Guid author, CancellationToken ct) =>
        (await db.Set<MemberBlock>().Where(x => x.BlockedMemberId == author).Select(x => x.MemberId).ToListAsync(ct)).ToHashSet();

    public static void Map(WebApplication app)
    {
        // ---------- Buttons under notifications ----------
        // No sign-in here: the key says which device it is, and that device's own sign-in is checked.
        app.MapPost("/api/press", (PressRequest req, Presses presses, CancellationToken ct) => presses.ByKeyAsync(req.K, req.Text, ct)).RequireRateLimiting("session");

        var g = app.MapGroup("/api").RequireAuthorization("member");
        g.MapPost("/me/press", (OwnPressRequest req, Presses presses, CancellationToken ct) =>
            Enum.IsDefined((PressKind)Math.Clamp(req.D, 0, 255)) ? presses.DoAsync((PressKind)req.D, req.O, req.Text, req.Once, ct) : Task.FromResult(Results.NotFound())).RequireRateLimiting("chat");

        // ---------- Blocking ----------
        g.MapGet("/blocks", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Set<MemberBlock>().Where(b => b.MemberId == me.Id).OrderBy(b => b.CreatedAt).Select(b => b.BlockedMemberId).ToListAsync(ct)));

        g.MapPut("/blocks/{memberId:guid}", async (Guid memberId, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (memberId == me.Id) return Results.Problem("You can't block yourself.", statusCode: 400);
            if (!await db.Members.AnyAsync(m => m.Id == memberId, ct) || await Viewer.KnownPeopleAsync(db, me, ct) is { } known && !known.Contains(memberId)) return Results.NotFound();
            // Pressed twice at the same moment: once is enough. Nobody is told, and it isn't in the activity log.
            await db.Database.ExecuteSqlAsync($"""insert into "MemberBlocks" ("MemberId", "BlockedMemberId", "WorkspaceId", "CreatedAt") values ({me.Id}, {memberId}, {me.WorkspaceId}, {DateTimeOffset.UtcNow}) on conflict do nothing""", ct);
            await db.Set<ReturnWatch>().Where(w => w.WatcherMemberId == memberId && w.TargetMemberId == me.Id).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("chat");

        g.MapDelete("/blocks/{memberId:guid}", async (Guid memberId, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            await db.Set<MemberBlock>().Where(b => b.MemberId == me.Id && b.BlockedMemberId == memberId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // ---------- Reporting ----------
        g.MapPost("/reports", async (ReportRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, Notifier notify, Audit audit, CancellationToken ct) =>
        {
            if (req.Reason is null || !Reasons.Contains(req.Reason)) return Refs.Invalid("reason", "Say what is wrong.");
            Guid about; byte[]? text = null;
            if (req.MessageId is { } mid)
            {
                var m = await db.Messages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == mid && x.DeletedAt == null, ct);
                if (m is null || !await db.ConversationMembers.AnyAsync(c => c.ConversationId == m.ConversationId && c.MemberId == me.Id, ct)) return Results.NotFound();
                about = m.AuthorMemberId;
                var body = await cipher.DecryptAsync(m.WorkspaceId, m.BodyCipher, ct);
                var files = await db.Attachments.CountAsync(a => a.MessageId == mid, ct);
                if (body.Length == 0) body = m.Sticker is not null ? "(a sticker)" : m.CallUrlCipher is not null ? "(a call)" : "";
                if (files > 0) body = $"{body}\n({files} file{(files == 1 ? "" : "s")})".Trim();
                text = await cipher.EncryptAsync(me.WorkspaceId, body, ct);
            }
            else if (req.MemberId is { } who && await db.Members.AnyAsync(m => m.Id == who, ct) && (await Viewer.KnownPeopleAsync(db, me, ct))?.Contains(who) != false) about = who;
            else return Results.NotFound();
            if (about == me.Id) return Results.Problem("You can't report yourself.", statusCode: 400);
            if (await db.Set<ChatReport>().AnyAsync(r => r.ReporterMemberId == me.Id && r.AboutMemberId == about && r.MessageId == req.MessageId && r.ClosedAt == null, ct)) return Results.Ok(new { again = true, readers = 1 });
            // Whoever it is about never reads it, not even an owner.
            var readers = await db.Members.Where(m => m.Status == MemberStatus.Active && m.Role >= MemberRole.Admin && m.Id != about).Select(m => m.Id).ToListAsync(ct);
            var note = Validation.Clean(req.Note, 1000);
            db.Add(new ChatReport { ReporterMemberId = me.Id, AboutMemberId = about, MessageId = req.MessageId, Reason = req.Reason, TextCipher = text, NoteCipher = note.Length == 0 ? null : await cipher.EncryptAsync(me.WorkspaceId, note, ct) });
            foreach (var r in readers.Where(r => r != me.Id)) await notify.NotifyAsync(r, "report", "Someone reported a problem in chat", "Please look at it soon.", "/settings/reports", ct: ct);
            audit.Log(null, "chat.reported"); // that it happened, not who and about whom
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { again = false, readers = readers.Count(r => r != me.Id) });
        }).RequireRateLimiting("heavy");

        g.MapGet("/reports", async (CurrentMember me, AppDbContext db, IFieldCipher cipher, CancellationToken ct) =>
        {
            if (!me.IsAdmin) return Perm.Denied(Perm.ManagePeople);
            var rows = await db.Set<ChatReport>().AsNoTracking().Where(r => r.AboutMemberId != me.Id).OrderBy(r => r.ClosedAt != null).ThenByDescending(r => r.CreatedAt).Take(200).ToListAsync(ct);
            var ids = rows.Where(r => r.MessageId != null).Select(r => r.MessageId!.Value).ToList();
            var there = await db.Messages.IgnoreQueryFilters(AppDbContext.AlsoHidden).Where(m => ids.Contains(m.Id) && m.DeletedAt == null).Select(m => m.Id).ToListAsync(ct);
            var list = new List<object>();
            foreach (var r in rows)
                list.Add(new
                {
                    r.Id, r.Reason, r.ReporterMemberId, r.AboutMemberId, r.CreatedAt, r.ClosedAt, r.ClosedByMemberId, r.MessageRemoved, canRemove = r.ClosedAt == null && r.MessageId is { } m && there.Contains(m),
                    text = r.TextCipher is null ? null : await cipher.DecryptAsync(r.WorkspaceId, r.TextCipher, ct), note = r.NoteCipher is null ? "" : await cipher.DecryptAsync(r.WorkspaceId, r.NoteCipher, ct),
                });
            return Results.Ok(list);
        });

        g.MapPost("/reports/{id:guid}/close", async (Guid id, CloseReportRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, FileVault vault, IHubContext<ChatHub> hub, Notifier notify, Audit audit, CancellationToken ct) =>
        {
            if (!me.IsAdmin) return Perm.Denied(Perm.ManagePeople);
            var r = await db.Set<ChatReport>().FirstOrDefaultAsync(x => x.Id == id && x.AboutMemberId != me.Id, ct);
            if (r is null) return Results.NotFound();
            if (r.ClosedAt is not null) return Results.Problem("Someone else already looked at this one.", statusCode: 409, title: "CLOSED");
            Message? gone = null;
            if (req.RemoveMessage && r.MessageId is { } mid && (gone = await db.Messages.IgnoreQueryFilters(AppDbContext.AlsoHidden).FirstOrDefaultAsync(m => m.Id == mid && m.DeletedAt == null, ct)) is not null)
            {
                await PeopleEndpoints.EraseAsync(gone, db, cipher, vault, ct);
                r.MessageRemoved = true;
            }
            r.ClosedAt = DateTimeOffset.UtcNow; r.ClosedByMemberId = me.Id;
            if (r.ReporterMemberId != me.Id) await notify.NotifyAsync(r.ReporterMemberId, "report", "Your report was looked at", r.MessageRemoved ? "The message was removed." : "Thank you for telling us.", "/notifications", ct: ct);
            audit.Log(me.UserId, r.MessageRemoved ? "chat.report_removed_message" : "chat.report_closed", "ChatReport", r.Id);
            await db.SaveChangesAsync(ct);
            if (gone is not null) await hub.Clients.Group(gone.ConversationId.ToString()).SendAsync("deleted", new { gone.Id }, ct);
            return Results.NoContent();
        });
    }
}
