using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record LeaveRequestBody(string Type, DateOnly StartDate, DateOnly EndDate, string? Reason);
public record LeaveDto(Guid Id, Guid MemberId, string Type, DateOnly StartDate, DateOnly EndDate, string Status,
    Guid? ApproverMemberId, string? Reason, decimal WorkingDays, bool CanDecide);

public static class LeaveEndpoints
{
    private static async Task<Workspace> WsAsync(AppDbContext db, CurrentMember me, CancellationToken ct) =>
        await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);

    public static decimal WorkingDays(Workspace ws, LeaveRequest l, IEnumerable<Holiday> holidays, Guid? officeId)
    {
        var days = WorkCalendar.Days(l.StartDate, l.EndDate)
            .Count(d => WorkCalendar.IsWorkDay(ws, d) && !holidays.Any(h => h.IsDayOff && h.Date == d && (h.OfficeId == null || h.OfficeId == officeId)));
        return l.Type == LeaveType.HalfDay ? days * 0.5m : days;
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- Leave ----------
        // One month (year and month), or any range of up to 13 months (from and to). A range also has your own declined requests.
        g.MapGet("/leave", async (int? year, int? month, [FromQuery(Name = "from")] DateOnly? rangeFrom, [FromQuery(Name = "to")] DateOnly? rangeTo, CurrentMember me, AppDbContext db, IFieldCipher cipher, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            DateOnly from, to;
            var range = rangeFrom is not null || rangeTo is not null;
            if (range)
            {
                if (rangeFrom is not { Year: >= 2000 and <= 2100 } a || rangeTo is not { } b || b < a) return Refs.Invalid("to", "Pick a start and an end date.");
                if (b >= a.AddMonths(13)) return Refs.Invalid("to", "Ask for up to 13 months at a time.");
                (from, to) = (a, b);
            }
            else
            {
                if (year is null || month is null) return Refs.Invalid("month", "Pick a month.");
                from = new DateOnly(Math.Clamp(year.Value, 2000, 2100), Math.Clamp(month.Value, 1, 12), 1);
                to = from.AddMonths(1).AddDays(-1);
            }
            var members = await db.Members.AsNoTracking().ToDictionaryAsync(m => m.Id, ct);
            var holidays = await db.Holidays.AsNoTracking().Where(h => h.Date >= from.AddDays(-7) && h.Date <= to.AddDays(7)).ToListAsync(ct);
            var rows = await db.LeaveRequests.AsNoTracking()
                .Where(l => l.StartDate <= to && l.EndDate >= from && l.Status != LeaveStatus.Cancelled
                    && (l.Status != LeaveStatus.Declined || range && l.MemberId == me.Id))
                .OrderBy(l => l.StartDate).ToListAsync(ct);
            var list = new List<LeaveDto>();
            var may = ApprovalRouter.CanApprove(ws, me.Member!, members.Values, Perm.ApproveLeave);
            foreach (var l in rows)
            {
                var mine = l.MemberId == me.Id;
                if (me.IsGuest && !mine) continue; // guests don't see who in the company is away
                var decides = l.ApproverMemberId == me.Id || may.Contains(l.MemberId);
                var canDecide = l.Status == LeaveStatus.Pending && decides;
                // Everyone can see who's away. Pending requests and reasons only reach the person and whoever decides.
                if (l.Status == LeaveStatus.Pending && !mine && !canDecide) continue;
                var reason = (mine || canDecide) && l.ReasonCipher is { } rc ? await cipher.DecryptAsync(l.WorkspaceId, rc, ct) : null;
                // That someone is ill is only for them and whoever decides; to others they are simply away.
                list.Add(new LeaveDto(l.Id, l.MemberId, (l.Type == LeaveType.Sick && !mine && !decides ? LeaveType.Leave : l.Type).ToString(), l.StartDate, l.EndDate, l.Status.ToString(), l.ApproverMemberId,
                    reason, WorkingDays(ws, l, holidays, members[l.MemberId].OfficeId), canDecide));
            }
            return Results.Ok(new { leave = list, holidays = holidays.Where(h => h.Date >= from && h.Date <= to) });
        });

        g.MapPost("/leave", async (LeaveRequestBody req, CurrentMember me, AppDbContext db, ApprovalRouter router, IFieldCipher cipher,
            Notifier notify, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (!Enum.TryParse<LeaveType>(req.Type, out var type)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = ["Pick a type of time off."] });
            if (req.EndDate < req.StartDate) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["The end is before the start."] });
            if (type == LeaveType.HalfDay && req.EndDate != req.StartDate) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["A half day is a single day."] });
            if (req.EndDate.DayNumber - req.StartDate.DayNumber > 90) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["Ask for at most 90 days at a time."] });
            var ws = await WsAsync(db, me, ct);
            var overlap = await db.LeaveRequests.AnyAsync(l => l.MemberId == me.Id && l.StartDate <= req.EndDate && l.EndDate >= req.StartDate
                && (l.Status == LeaveStatus.Pending || l.Status == LeaveStatus.Approved), ct);
            if (overlap) return Results.Problem("You already have time off on some of these days.", statusCode: 409);

            var approver = await router.ApproverForAsync(me.Member!, ws, ct);
            var l = new LeaveRequest
            {
                MemberId = me.Id, Type = type, StartDate = req.StartDate, EndDate = req.EndDate, ApproverMemberId = approver.Id,
                ReasonCipher = string.IsNullOrWhiteSpace(req.Reason) ? null : await cipher.EncryptAsync(me.WorkspaceId, Validation.Clean(req.Reason, 500), ct),
            };
            var name = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
            if (approver.Id == me.Id) { l.Status = LeaveStatus.Approved; l.DecidedAt = DateTimeOffset.UtcNow; }
            else await notify.NotifyAsync(approver.Id, "approve-leave", $"{name} asked {type switch { LeaveType.Sick => "for sick leave", LeaveType.HalfDay => "for a half day", LeaveType.WorkFromHome => "to work from home", _ => "for leave" }}",
                $"{req.StartDate:ddd d MMM}{(req.EndDate != req.StartDate ? $" – {req.EndDate:ddd d MMM}" : "")}", "/leave",
                // The email doesn't say which kind of leave: that can be about someone's health.
                mail: n => new Mail(EmailTopic.Time, $"{name} asked for time off", EmailTemplates.Notification("approve-leave", $"{name} asked for time off", n.Body, notify.App + "/leave")), ct: ct);
            db.LeaveRequests.Add(l);
            audit.Log(me.UserId, "leave.requested", "LeaveRequest", l.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { l.Id, status = l.Status.ToString(), approver = approver.Id });
        });

        async Task<IResult> DecideLeave(Guid id, ReviewRequest req, bool approve, CurrentMember me, AppDbContext db, ApprovalRouter router,
            Notifier notify, Audit audit, CancellationToken ct)
        {
            var l = await db.LeaveRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l is null) return Results.NotFound();
            if (l.Status != LeaveStatus.Pending) return Results.Problem("This request was already decided.", statusCode: 409);
            var requester = await db.Members.AsNoTracking().FirstAsync(m => m.Id == l.MemberId, ct);
            if ((l.ApproverMemberId != me.Id || me.IsGuest) && !await router.CanApproveAsync(me.Member!, requester, Perm.ApproveLeave, ct)) return Results.Problem("Only their manager or someone who approves for everyone can do this.", statusCode: 403, title: "NOT_ALLOWED");
            l.Status = approve ? LeaveStatus.Approved : LeaveStatus.Declined;
            l.DecidedAt = DateTimeOffset.UtcNow; l.ApproverMemberId = me.Id; l.DecisionNote = Validation.Clean(req.Note, 500);
            await notify.NotifyAsync(l.MemberId, approve ? "leave-approved" : "leave-declined",
                approve ? $"Your time off on {l.StartDate:d MMM} is approved" : $"Your time off on {l.StartDate:d MMM} was declined",
                l.DecisionNote, "/leave", mail: n => new Mail(EmailTopic.Time, n.Title, EmailTemplates.Notification(n.Kind, n.Title,
                    $"{l.StartDate:ddd d MMM}{(l.EndDate != l.StartDate ? $" – {l.EndDate:ddd d MMM}" : "")}{(l.DecisionNote.Length > 0 ? ". There is a note for you in the app." : "")}", notify.App + "/leave")), ct: ct);
            audit.Log(me.UserId, approve ? "leave.approved" : "leave.declined", "LeaveRequest", l.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { l.Id, status = l.Status.ToString() });
        }

        g.MapPost("/leave/{id:guid}/approve", (Guid id, ReviewRequest req, CurrentMember me, AppDbContext db, ApprovalRouter r, Notifier n, Audit a, CancellationToken ct)
            => DecideLeave(id, req, true, me, db, r, n, a, ct));
        g.MapPost("/leave/{id:guid}/decline", (Guid id, ReviewRequest req, CurrentMember me, AppDbContext db, ApprovalRouter r, Notifier n, Audit a, CancellationToken ct)
            => DecideLeave(id, req, false, me, db, r, n, a, ct));
        g.MapPost("/leave/{id:guid}/cancel", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var l = await db.LeaveRequests.FirstOrDefaultAsync(x => x.Id == id && x.MemberId == me.Id, ct);
            if (l is null) return Results.NotFound();
            l.Status = LeaveStatus.Cancelled; await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }
}
