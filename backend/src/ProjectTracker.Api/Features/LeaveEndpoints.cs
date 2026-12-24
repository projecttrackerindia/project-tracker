using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

/// <param name="Kind">Which allowance, when the workspace counts leave. Half days are Type HalfDay with any kind.</param>
/// <param name="OnBehalfOf">For HR: asks for someone else.</param>
public record LeaveRequestBody(string Type, DateOnly StartDate, DateOnly EndDate, string? Reason, string? Kind = null, Guid? OnBehalfOf = null);
public record LeaveRuleBody(string Kind, bool Active, decimal DaysPerYear, bool Monthly, decimal CarryOver);
public record LeaveRulesBody(bool On, int YearStartMonth, LeaveRuleBody[]? Rules);
public record LeaveAdjustBody(Guid MemberId, string Kind, decimal Days, string? Note);
public record LeaveDto(Guid Id, Guid MemberId, string Type, DateOnly StartDate, DateOnly EndDate, string Status,
    Guid? ApproverMemberId, string? Reason, decimal WorkingDays, bool CanDecide,
    string? Kind = null, decimal? LeftAfter = null);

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
        g.MapGet("/leave", async (int? year, int? month, [FromQuery(Name = "from")] DateOnly? rangeFrom, [FromQuery(Name = "to")] DateOnly? rangeTo, CurrentMember me, AppDbContext db, IFieldCipher cipher, LeaveBook book, CancellationToken ct) =>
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
            // Whoever decides sees what the person would have left.
            var policy = await book.PolicyAsync(ct);
            if (policy is not null) await book.CreditAsync(ws, ct);
            var left = new Dictionary<DateOnly, Dictionary<Guid, List<LeaveBalance>>>();
            async Task<decimal?> LeftAfter(LeaveRequest l)
            {
                if (policy is null || LeaveBook.KindOf(l) is not { } kind || members[l.MemberId].Role == MemberRole.Guest) return null;
                var year = LeaveBook.YearOf(policy, l.StartDate);
                if (!left.TryGetValue(year, out var all))
                    left[year] = all = await book.BalancesAsync(ws, policy, [.. rows.Where(x => x.Status == LeaveStatus.Pending).Select(x => x.MemberId).Distinct().Select(x => members[x])], year, ct);
                var end = year.AddYears(1).AddDays(-1);
                return all.GetValueOrDefault(l.MemberId)?.FirstOrDefault(b => b.Kind == kind.ToString())?.Left is { } now
                    ? now - LeaveBook.DaysWithin(ws, l, year, end, await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && h.Date >= l.StartDate && h.Date <= l.EndDate).ToListAsync(ct), members[l.MemberId].OfficeId) : null;
            }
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
                    reason, WorkingDays(ws, l, holidays, members[l.MemberId].OfficeId), canDecide,
                    mine || decides ? LeaveBook.KindOf(l)?.ToString() : null, l.Status == LeaveStatus.Pending && (mine || canDecide) ? await LeftAfter(l) : null));
            }
            return Results.Ok(new { leave = list, holidays = holidays.Where(h => h.Date >= from && h.Date <= to) });
        });

        g.MapPost("/leave", async (LeaveRequestBody req, CurrentMember me, AppDbContext db, ApprovalRouter router, IFieldCipher cipher,
            Notifier notify, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (!Enum.TryParse<LeaveType>(req.Type, out var type) || !Enum.IsDefined(type)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = ["Pick a type of time off."] });
            if (req.EndDate < req.StartDate) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["The end is before the start."] });
            if (type == LeaveType.HalfDay && req.EndDate != req.StartDate) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["A half day is a single day."] });
            if (req.EndDate.DayNumber - req.StartDate.DayNumber > 90) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["Ask for at most 90 days at a time."] });
            var ws = await WsAsync(db, me, ct);
            LeaveKind? kind = null;
            if (type != LeaveType.WorkFromHome && req.Kind is not null)
            {
                if (!Enum.TryParse<LeaveKind>(req.Kind, out var k) || !Enum.IsDefined(k) || !await db.Set<LeaveRule>().AnyAsync(r => r.Kind == k && r.Active, ct)) return Refs.Invalid("kind", "That kind of leave isn't used here.");
                kind = k;
                // To everyone else someone is simply away; only a sick day is stored as one.
                if (type != LeaveType.HalfDay) type = k == LeaveKind.Sick ? LeaveType.Sick : LeaveType.Leave;
            }
            var who = me.Member!;
            if (req.OnBehalfOf is { } other && other != me.Id)
            {
                if (me.Refuse(Perm.ManagePeople) is { } no) return no;
                if (await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.Id == other && m.Status == MemberStatus.Active, ct) is not { } m) return Refs.Invalid("onBehalfOf", "That person isn't in this workspace.");
                if (m.Role > me.Member!.Role) return Results.Problem("You can't do this for someone above you.", statusCode: 403, title: "NOT_ALLOWED");
                who = m;
            }
            var overlap = await db.LeaveRequests.AnyAsync(l => l.MemberId == who.Id && l.StartDate <= req.EndDate && l.EndDate >= req.StartDate
                && (l.Status == LeaveStatus.Pending || l.Status == LeaveStatus.Approved), ct);
            if (overlap) return Results.Problem(who.Id == me.Id ? "You already have time off on some of these days." : "They already have time off on some of these days.", statusCode: 409);

            var approver = await router.ApproverForAsync(who, ws, ct);
            var l = new LeaveRequest
            {
                MemberId = who.Id, Type = type, Kind = kind, StartDate = req.StartDate, EndDate = req.EndDate, ApproverMemberId = approver.Id,
                ReasonCipher = string.IsNullOrWhiteSpace(req.Reason) ? null : await cipher.EncryptAsync(me.WorkspaceId, Validation.Clean(req.Reason, 500), ct),
            };
            var name = await db.Users.Where(u => u.Id == who.UserId).Select(u => u.Name).FirstAsync(ct);
            if (approver.Id == me.Id) { l.Status = LeaveStatus.Approved; l.DecidedAt = DateTimeOffset.UtcNow; }
            else await notify.NotifyAsync(approver.Id, "approve-leave", $"{name} asked {type switch { LeaveType.Sick => "for sick leave", LeaveType.HalfDay => "for a half day", LeaveType.WorkFromHome => "to work from home", _ => "for leave" }}",
                $"{req.StartDate:ddd d MMM}{(req.EndDate != req.StartDate ? $" – {req.EndDate:ddd d MMM}" : "")}", "/leave",
                // The email doesn't say which kind of leave: that can be about someone's health.
                mail: n => new Mail(EmailTopic.Time, $"{name} asked for time off", EmailTemplates.Notification("approve-leave", $"{name} asked for time off", n.Body, notify.App + "/leave")), ct: ct);
            if (who.Id != me.Id)
                await notify.NotifyAsync(who.Id, "leave", l.Status == LeaveStatus.Approved ? "Time off was added for you" : "Time off was requested for you",
                    $"{req.StartDate:ddd d MMM}{(req.EndDate != req.StartDate ? $" – {req.EndDate:ddd d MMM}" : "")}", "/leave", email: true, ct: ct);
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
        // Days that are over stay on record: cancelling a leave that has begun gives back only what is still ahead.
        g.MapPost("/leave/{id:guid}/cancel", async (Guid id, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var l = await db.LeaveRequests.FirstOrDefaultAsync(x => x.Id == id && x.MemberId == me.Id, ct);
            if (l is null) return Results.NotFound();
            if (l.Status is LeaveStatus.Cancelled or LeaveStatus.Declined) return Results.NoContent();
            var today = WorkCalendar.Today(await WsAsync(db, me, ct), clock);
            var was = l.Status;
            if (was == LeaveStatus.Approved && l.EndDate < today) return Results.Problem("These days are already past. Ask whoever looks after leave to correct it.", statusCode: 409);
            var dates = $"{l.StartDate:ddd d MMM}{(l.EndDate != l.StartDate ? $" – {l.EndDate:ddd d MMM}" : "")}";
            if (was == LeaveStatus.Approved && l.StartDate < today) { l.EndDate = today.AddDays(-1); dates = $"From {today:ddd d MMM}"; }
            else l.Status = LeaveStatus.Cancelled;
            if (l.ApproverMemberId is { } approver && approver != me.Id)
            {
                var name = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
                var title = was == LeaveStatus.Approved ? $"{name} won't be away after all" : $"{name} took back a leave request";
                await notify.NotifyAsync(approver, "leave-cancelled", title, dates, "/leave", email: was == LeaveStatus.Approved, ct: ct);
            }
            audit.Log(me.UserId, "leave.cancelled", "LeaveRequest", l.Id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // ---------- Allowances ----------
        g.MapGet("/leave/rules", async (AppDbContext db, CancellationToken ct) => Results.Ok(await RulesAsync(db, ct)));

        g.MapPut("/leave/rules", async (LeaveRulesBody req, CurrentMember me, AppDbContext db, LeaveBook book, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePeople) is { } no) return no;
            if (req.YearStartMonth is not (1 or 4)) return Refs.Invalid("yearStartMonth", "The leave year starts in January or April.");
            var ws = await WsAsync(db, me, ct);
            var policy = await db.Set<LeavePolicy>().FirstOrDefaultAsync(ct);
            // Lines belong to a leave year, so moving its start would tear them apart.
            if (policy is not null && policy.YearStartMonth != req.YearStartMonth && await db.Set<LeaveLine>().AnyAsync(l => l.Reason != LeaveLineKind.Allowance, ct))
                return Refs.Invalid("yearStartMonth", "The start of the year can't change once days were corrected or carried over.");
            var wanted = new Dictionary<LeaveKind, LeaveRuleBody>();
            foreach (var r in req.Rules ?? [])
            {
                if (!Enum.TryParse<LeaveKind>(r.Kind, out var kind) || !Enum.IsDefined(kind)) return Refs.Invalid("rules", "That kind of leave doesn't exist.");
                if (r.DaysPerYear is < 0 or > 366 || r.CarryOver is < 0 or > 366) return Refs.Invalid("rules", "Enter between 0 and 366 days.");
                wanted[kind] = r;
            }
            if (req.On && !wanted.Values.Any(r => r.Active)) return Refs.Invalid("rules", "Turn on at least one kind of leave.");
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (policy is null) db.Add(policy = new LeavePolicy { WorkspaceId = ws.Id, StartedOn = WorkCalendar.Today(ws, clock) });
            else if (policy.YearStartMonth != req.YearStartMonth) await db.Set<LeaveLine>().ExecuteDeleteAsync(ct);
            policy.On = req.On; policy.YearStartMonth = req.YearStartMonth;
            var rules = await db.Set<LeaveRule>().ToDictionaryAsync(r => r.Kind, ct);
            foreach (var (kind, r) in wanted)
            {
                if (!rules.TryGetValue(kind, out var row)) db.Add(row = new LeaveRule { WorkspaceId = ws.Id, Kind = kind });
                row.Active = r.Active; row.Monthly = r.Monthly;
                row.DaysPerYear = kind is LeaveKind.Unpaid or LeaveKind.CompOff ? 0 : Math.Round(r.DaysPerYear * 2, MidpointRounding.AwayFromZero) / 2; // comp-off is earned, one correction at a time
                row.CarryOver = kind == LeaveKind.Unpaid ? 0 : Math.Round(r.CarryOver * 2, MidpointRounding.AwayFromZero) / 2;
            }
            audit.Log(me.UserId, "leave.rules_changed", "Workspace", ws.Id, req.On ? string.Join(", ", wanted.Where(w => w.Value.Active).Select(w => $"{LeaveBook.Label(w.Key)} {w.Value.DaysPerYear:0.#}")) : "off");
            await db.SaveChangesAsync(ct);
            await book.CreditAsync(ws, ct, force: true);
            await tx.CommitAsync(ct);
            return Results.Ok(await RulesAsync(db, ct));
        });

        // Your own, or of someone whose leave you may approve. With every line that makes it up.
        g.MapGet("/leave/balances", async (Guid? memberId, DateOnly? on, CurrentMember me, AppDbContext db, LeaveBook book, IFieldCipher cipher, TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            var m = me.Member!;
            if (memberId is { } id && id != me.Id)
            {
                var all = await db.Members.AsNoTracking().ToListAsync(ct);
                if (all.FirstOrDefault(x => x.Id == id) is not { } found) return Results.NotFound();
                if (!me.Can(Perm.ManagePeople) && !ApprovalRouter.CanApprove(ws, m, all, Perm.ApproveLeave).Contains(id)) return Perm.Denied(Perm.ApproveLeave);
                m = found;
            }
            if (await book.PolicyAsync(ct) is not { } policy || m.Role == MemberRole.Guest) return Results.Ok(new { on = false, year = (DateOnly?)null, balances = Array.Empty<LeaveBalance>(), lines = Array.Empty<object>() });
            await book.CreditAsync(ws, ct);
            var year = LeaveBook.YearOf(policy, on is { Year: >= 2000 and <= 2100 } d ? d : WorkCalendar.Today(ws, clock));
            var names = await db.Members.AsNoTracking().Select(x => new { x.Id, x.User!.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var lines = new List<object>();
            foreach (var l in await db.Set<LeaveLine>().AsNoTracking().Where(l => l.MemberId == m.Id && l.Year == year && l.Reason != LeaveLineKind.Allowance).OrderByDescending(l => l.CreatedAt).Take(100).ToListAsync(ct))
                lines.Add(new { l.Id, kind = l.Kind.ToString(), l.Days, reason = l.Reason.ToString(), note = l.NoteCipher is { } n ? await cipher.DecryptAsync(l.WorkspaceId, n, ct) : "", by = l.ByMemberId is { } b ? names.GetValueOrDefault(b) : null, on = WorkCalendar.LocalDate(ws, l.CreatedAt) });
            return Results.Ok(new { on = true, year = (DateOnly?)year, balances = (await book.BalancesAsync(ws, policy, [m], year, ct))[m.Id], lines });
        });

        // Everyone whose leave this person looks after: all for HR, their line for a manager, nobody for the rest.
        g.MapGet("/leave/team", async (CurrentMember me, AppDbContext db, LeaveBook book, TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            var all = await db.Members.AsNoTracking().Include(m => m.User).Where(m => m.Status != MemberStatus.Removed).ToListAsync(ct);
            var may = me.IsGuest ? [] : me.Can(Perm.ManagePeople) ? all.Select(m => m.Id).ToHashSet() : ApprovalRouter.CanApprove(ws, me.Member!, all, Perm.ApproveLeave);
            var people = all.Where(m => may.Contains(m.Id) && m.Role != MemberRole.Guest).OrderBy(m => m.User!.Name).ToList();
            if (people.Count == 0 || await book.PolicyAsync(ct) is not { } policy) return Results.Ok(new { year = (DateOnly?)null, people = Array.Empty<object>() });
            await book.CreditAsync(ws, ct);
            var year = LeaveBook.YearOf(policy, WorkCalendar.Today(ws, clock));
            var balances = await book.BalancesAsync(ws, policy, people, year, ct);
            return Results.Ok(new { year = (DateOnly?)year, people = people.Select(m => new { memberId = m.Id, balances = balances[m.Id] }) });
        });

        // Days added or taken away by hand: comp-off, an opening balance, a correction. Always with a reason.
        g.MapPost("/leave/adjust", async (LeaveAdjustBody req, CurrentMember me, AppDbContext db, LeaveBook book, IFieldCipher cipher, Notifier notify, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePeople) is { } no) return no;
            if (await book.PolicyAsync(ct) is not { } policy) return Results.Problem("Set up the leave rules first.", statusCode: 409);
            if (await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.Id == req.MemberId && m.Status != MemberStatus.Removed, ct) is not { } m) return Results.NotFound();
            if (m.Role > me.Member!.Role) return Results.Problem("You can't change someone above you.", statusCode: 403, title: "NOT_ALLOWED");
            if (m.Id == me.Id && me.Member.Role != MemberRole.Owner) return Results.Problem("Ask someone else to change your own days.", statusCode: 409);
            if (!Enum.TryParse<LeaveKind>(req.Kind, out var kind) || !Enum.IsDefined(kind) || kind == LeaveKind.Unpaid || !await db.Set<LeaveRule>().AnyAsync(r => r.Kind == kind && r.Active, ct)) return Refs.Invalid("kind", "That kind of leave isn't counted here.");
            if (req.Days == 0 || Math.Abs(req.Days) > 366 || req.Days * 2 % 1 != 0) return Refs.Invalid("days", "Enter whole or half days.");
            if (Validation.Required(req.Note, "note", "Say why, so they understand it later.") is { } bad) return bad;
            var ws = await WsAsync(db, me, ct);
            var line = new LeaveLine
            {
                MemberId = m.Id, Kind = kind, Days = req.Days, Reason = LeaveLineKind.Correction, ByMemberId = me.Id, Year = LeaveBook.YearOf(policy, WorkCalendar.Today(ws, clock)),
                Key = $"by-hand:{Guid.NewGuid():N}", NoteCipher = await cipher.EncryptAsync(me.WorkspaceId, Validation.Clean(req.Note, 200), ct),
            };
            db.Add(line);
            if (m.Id != me.Id) await notify.NotifyAsync(m.Id, "leave", $"Your {LeaveBook.Label(kind).ToLowerInvariant()} changed by {req.Days:+0.#;-0.#} {(Math.Abs(req.Days) == 1 ? "day" : "days")}", "The reason is on your leave page.", "/leave", ct: ct);
            audit.Log(me.UserId, "leave.adjusted", "Member", m.Id, $"{LeaveBook.Label(kind)} {req.Days:+0.#;-0.#}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { line.Id });
        });

        // For payroll: approved leave, one line for each, with the working days inside the dates asked for.
        g.MapGet("/leave/export.csv", async (DateOnly from, DateOnly to, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePeople) is { } no) return no;
            if (from.Year < 2000 || to < from || to > from.AddMonths(13)) return Refs.Invalid("to", "Pick up to 13 months.");
            var ws = await WsAsync(db, me, ct);
            var people = await db.Members.AsNoTracking().Include(m => m.User).ToDictionaryAsync(m => m.Id, ct);
            var holidays = await db.Holidays.AsNoTracking().Where(h => h.Date >= from && h.Date <= to).ToListAsync(ct);
            var rows = await db.LeaveRequests.AsNoTracking().Where(l => l.Status == LeaveStatus.Approved && l.StartDate <= to && l.EndDate >= from).ToListAsync(ct);
            var sb = new System.Text.StringBuilder("Person,Email,Kind,From,To,Half day,Working days in this period\n");
            foreach (var l in rows.OrderBy(l => people[l.MemberId].User!.Name).ThenBy(l => l.StartDate))
            {
                var m = people[l.MemberId];
                sb.AppendLine(string.Join(',', new[] { m.User!.Name, m.User.Email, LeaveBook.KindOf(l) is { } k ? LeaveBook.Label(k) : "Work from home", $"{l.StartDate:yyyy-MM-dd}", $"{l.EndDate:yyyy-MM-dd}",
                    l.Type == LeaveType.HalfDay ? "Yes" : "", LeaveBook.DaysWithin(ws, l, from, to, holidays, m.OfficeId).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) }.Select(Csv.Cell)));
            }
            audit.Log(me.UserId, "leave.exported", "Workspace", ws.Id, $"{from:yyyy-MM-dd} to {to:yyyy-MM-dd}");
            await db.SaveChangesAsync(ct);
            return Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"leave-{from:yyyy-MM-dd}-to-{to:yyyy-MM-dd}.csv");
        }).RequireRateLimiting("heavy");
    }

    private static async Task<object> RulesAsync(AppDbContext db, CancellationToken ct)
    {
        var p = await db.Set<LeavePolicy>().AsNoTracking().FirstOrDefaultAsync(ct);
        var rules = await db.Set<LeaveRule>().AsNoTracking().ToDictionaryAsync(r => r.Kind, ct);
        return new
        {
            on = p?.On == true, yearStartMonth = p?.YearStartMonth ?? 1,
            rules = LeaveBook.Kinds.Select(k => { var r = rules.GetValueOrDefault(k); return new { kind = k.ToString(), label = LeaveBook.Label(k), active = r?.Active ?? false, daysPerYear = r?.DaysPerYear ?? 0, monthly = r?.Monthly ?? false, carryOver = r?.CarryOver ?? 0 }; }),
        };
    }
}
