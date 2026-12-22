using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

public record StartTimerRequest(Guid TaskId);
public record TimerDto(Guid TaskId, string TaskTitle, string ProjectName, DateTimeOffset StartedAt);
public record ManualTimeRequest(Guid? TaskId, DateOnly Date, decimal Hours, string? Note);
public record WeekRequest(DateOnly WeekStart);
public record ReviewRequest(string? Note);
public record WeekRow(Guid? TaskId, string Title, string ProjectName, string ProjectColor, decimal[] PerDay, decimal Total);
public record MyWeekDto(DateOnly WeekStart, IEnumerable<WeekRow> Rows, decimal[] DayTotals, decimal Total, decimal Expected,
    decimal DaysAway, decimal TimerHours, decimal ManualHours, string TimesheetStatus, Guid? TimesheetId, string ReviewNote,
    bool Locked, IEnumerable<object> ByProject);
public record TeamRow(Guid MemberId, decimal[] PerDay, decimal Total, decimal Expected, decimal DaysAway, bool Overtime,
    int Utilization, int TasksDone, string TimesheetStatus, Guid? TimesheetId);

public static class TimeEndpoints
{
    public const int MaxEntryMinutes = 16 * 60;

    private static async Task<Workspace> WsAsync(AppDbContext db, CurrentMember me, CancellationToken ct) =>
        await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);

    /// <summary>Hours in a submitted or approved week can't change unless the timesheet is sent back.</summary>
    public static async Task<bool> WeekLockedAsync(AppDbContext db, Guid memberId, DateOnly day, CancellationToken ct)
    {
        var week = WorkCalendar.WeekStart(day);
        return await db.Timesheets.AnyAsync(t => t.MemberId == memberId && t.WeekStart == week
            && (t.Status == TimesheetStatus.Submitted || t.Status == TimesheetStatus.Approved), ct);
    }

    private static async Task<TimeEntry?> StopTimerAsync(AppDbContext db, Workspace ws, Guid memberId, TimeProvider clock, CancellationToken ct)
    {
        var timer = await db.RunningTimers.FirstOrDefaultAsync(r => r.MemberId == memberId, ct);
        if (timer is null) return null;
        db.RunningTimers.Remove(timer);
        var now = clock.GetUtcNow();
        var minutes = (int)Math.Round((now - timer.StartedAt).TotalMinutes);
        if (minutes < 1) return null;
        var task = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == timer.TaskId, ct);
        var entry = new TimeEntry
        {
            MemberId = memberId, TaskId = timer.TaskId, ProjectId = task?.ProjectId,
            Date = WorkCalendar.LocalDate(ws, timer.StartedAt), Minutes = Math.Min(minutes, MaxEntryMinutes),
            Source = TimeSource.Timer, StartedAt = timer.StartedAt, EndedAt = now,
        };
        db.TimeEntries.Add(entry);
        return entry;
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- Timer ----------
        g.MapGet("/timer", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var r = await db.RunningTimers.AsNoTracking().Where(x => x.MemberId == me.Id)
                .Join(db.Tasks, x => x.TaskId, t => t.Id, (x, t) => new TimerDto(t.Id, t.Title, t.Project!.Name, x.StartedAt))
                .FirstOrDefaultAsync(ct);
            return Results.Ok(r);
        });

        g.MapPost("/timer/start", async (StartTimerRequest req, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var task = await db.Tasks.Include(t => t.Project).FirstOrDefaultAsync(t => t.Id == req.TaskId, ct);
            if (task is null) return Results.NotFound();
            var ws = await WsAsync(db, me, ct);
            if (await WeekLockedAsync(db, me.Id, WorkCalendar.Today(ws, clock), ct))
                return Results.Problem("This week's timesheet is already sent. Ask your manager to send it back to add time.", statusCode: 409);
            await StopTimerAsync(db, ws, me.Id, clock, ct);
            db.RunningTimers.Add(new RunningTimer { MemberId = me.Id, TaskId = task.Id, StartedAt = clock.GetUtcNow() });
            if (task.Status == TaskStatus.ToDo && task.AssigneeMemberId == me.Id) task.Status = TaskStatus.InProgress;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new TimerDto(task.Id, task.Title, task.Project!.Name, clock.GetUtcNow()));
        });

        g.MapPost("/timer/stop", async (CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var entry = await StopTimerAsync(db, await WsAsync(db, me, ct), me.Id, clock, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { minutes = entry?.Minutes ?? 0 });
        });

        // ---------- Entries ----------
        g.MapPost("/time", async (ManualTimeRequest req, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            if (req.Hours <= 0 || req.Hours * 60 > MaxEntryMinutes) return Results.ValidationProblem(new Dictionary<string, string[]> { ["hours"] = ["Enter between 0.1 and 16 hours."] });
            if (req.Date > WorkCalendar.Today(ws, clock)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["date"] = ["You can't log time in the future."] });
            if (await WeekLockedAsync(db, me.Id, req.Date, ct)) return Results.Problem("That week's timesheet is already sent.", statusCode: 409);
            Guid? projectId = null;
            if (req.TaskId is { } tid)
            {
                projectId = await db.Tasks.Where(t => t.Id == tid).Select(t => (Guid?)t.ProjectId).FirstOrDefaultAsync(ct);
                if (projectId is null) return Results.NotFound();
            }
            var e = new TimeEntry { MemberId = me.Id, TaskId = req.TaskId, ProjectId = projectId, Date = req.Date,
                Minutes = (int)Math.Round(req.Hours * 60), Note = Validation.Clean(req.Note, 300), Source = TimeSource.Manual };
            db.TimeEntries.Add(e);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new TimeLogDto(e.Id, e.MemberId, e.Date, req.Hours, e.Note, e.Source.ToString()));
        });

        g.MapDelete("/time/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var e = await db.TimeEntries.FirstOrDefaultAsync(x => x.Id == id && x.MemberId == me.Id, ct);
            if (e is null) return Results.NotFound();
            if (await WeekLockedAsync(db, me.Id, e.Date, ct)) return Results.Problem("That week's timesheet is already sent.", statusCode: 409);
            db.TimeEntries.Remove(e); await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // One person's week by task and day. Your own, or someone you're allowed to see.
        g.MapGet("/time/week", async (DateOnly? weekStart, Guid? memberId, CurrentMember me, AppDbContext db, HoursCalculator hours,
            TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            var start = WorkCalendar.WeekStart(weekStart ?? WorkCalendar.Today(ws, clock));
            var all = await db.Members.AsNoTracking().Where(m => m.Status != MemberStatus.Removed).ToListAsync(ct);
            var target = all.FirstOrDefault(m => m.Id == (memberId ?? me.Id));
            if (target is null) return Results.NotFound();
            if (!HoursPrivacy.CanSee(ws, me.Member!, target, all)) return Results.Problem("Your workspace doesn't let you see this person's hours.", statusCode: 403);

            var end = start.AddDays(6);
            var entries = await db.TimeEntries.AsNoTracking().Where(e => e.MemberId == target.Id && e.Date >= start && e.Date <= end).ToListAsync(ct);
            var taskIds = entries.Where(e => e.TaskId != null).Select(e => e.TaskId!.Value).Distinct().ToList();
            var tasks = await db.Tasks.AsNoTracking().Include(t => t.Project).Where(t => taskIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
            var projects = await db.Projects.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);

            var rows = entries.GroupBy(e => e.TaskId).Select(grp =>
            {
                var perDay = new decimal[7];
                foreach (var e in grp) perDay[e.Date.DayNumber - start.DayNumber] += e.Minutes / 60m;
                perDay = perDay.Select(x => Math.Round(x, 2)).ToArray();
                var t = grp.Key is { } id ? tasks.GetValueOrDefault(id) : null;
                var p = t?.Project ?? (grp.First().ProjectId is { } pid ? projects.GetValueOrDefault(pid) : null);
                return new WeekRow(grp.Key, t?.Title ?? "Other work", p?.Name ?? "No project", p?.Color ?? "#E6E6E2", perDay, perDay.Sum());
            }).OrderByDescending(r => r.Total).ToList();

            var week = (await hours.WeekAsync(ws, [target], start, ct))[target.Id];
            var sheet = await db.Timesheets.AsNoTracking().FirstOrDefaultAsync(s => s.MemberId == target.Id && s.WeekStart == start, ct);
            var byProject = rows.GroupBy(r => (r.ProjectName, r.ProjectColor))
                .Select(x => (object)new { name = x.Key.ProjectName, color = x.Key.ProjectColor, hours = x.Sum(r => r.Total) });
            return Results.Ok(new MyWeekDto(start, rows, week.PerDay, week.Logged, week.Expected, week.DaysAway,
                Math.Round(entries.Where(e => e.Source == TimeSource.Timer).Sum(e => e.Minutes) / 60m, 1),
                Math.Round(entries.Where(e => e.Source == TimeSource.Manual).Sum(e => e.Minutes) / 60m, 1),
                (sheet?.Status ?? TimesheetStatus.Draft).ToString(), sheet?.Id, sheet?.ReviewNote ?? "",
                sheet?.Status is TimesheetStatus.Submitted or TimesheetStatus.Approved, byProject));
        });

        // Everyone you're allowed to see, for the Time screen.
        g.MapGet("/time/team", async (DateOnly? weekStart, CurrentMember me, AppDbContext db, HoursCalculator hours, TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            var start = WorkCalendar.WeekStart(weekStart ?? WorkCalendar.Today(ws, clock));
            var all = await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
            var visible = all.Where(m => HoursPrivacy.CanSee(ws, me.Member!, m, all)).ToList();
            var week = await hours.WeekAsync(ws, visible, start, ct);
            var ids = visible.Select(v => v.Id).ToList();
            var from = start.ToDateTime(TimeOnly.MinValue); var to = start.AddDays(7).ToDateTime(TimeOnly.MinValue);
            var doneCounts = await db.Tasks.AsNoTracking()
                .Where(t => t.AssigneeMemberId != null && ids.Contains(t.AssigneeMemberId.Value) && t.CompletedAt >= new DateTimeOffset(from, TimeSpan.Zero) && t.CompletedAt < new DateTimeOffset(to, TimeSpan.Zero))
                .GroupBy(t => t.AssigneeMemberId!.Value).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            var sheets = await db.Timesheets.AsNoTracking().Where(s => s.WeekStart == start && ids.Contains(s.MemberId)).ToDictionaryAsync(s => s.MemberId, ct);
            var rows = visible.Select(m =>
            {
                var w = week[m.Id];
                var s = sheets.GetValueOrDefault(m.Id);
                return new TeamRow(m.Id, w.PerDay, w.Logged, w.Expected, w.DaysAway, w.Overtime, (int)Math.Round(w.Utilization * 100),
                    doneCounts.GetValueOrDefault(m.Id), (s?.Status ?? TimesheetStatus.Draft).ToString(), s?.Id);
            }).OrderByDescending(r => r.Total).ToList();
            return Results.Ok(new
            {
                weekStart = start, rows,
                total = rows.Sum(r => r.Total), expected = rows.Sum(r => r.Expected),
                overtime = rows.Count(r => r.Overtime), missing = rows.Count(r => r.TimesheetStatus is "Draft" or "Returned"),
                approved = rows.Count(r => r.TimesheetStatus == "Approved"), toReview = rows.Count(r => r.TimesheetStatus == "Submitted"),
                overtimeLine = ws.OvertimeThresholdHours, visibility = ws.HoursVisibility.ToString(),
            });
        });

        g.MapGet("/time/history/{memberId:guid}", async (Guid memberId, int? weeks, CurrentMember me, AppDbContext db, HoursCalculator hours,
            TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            var all = await db.Members.AsNoTracking().ToListAsync(ct);
            var target = all.FirstOrDefault(m => m.Id == memberId);
            if (target is null) return Results.NotFound();
            if (!HoursPrivacy.CanSee(ws, me.Member!, target, all)) return Results.Forbid();
            var thisWeek = WorkCalendar.WeekStart(WorkCalendar.Today(ws, clock));
            var list = new List<object>();
            for (var i = Math.Clamp(weeks ?? 4, 1, 12) - 1; i >= 0; i--)
            {
                var start = thisWeek.AddDays(-7 * i);
                var w = (await hours.WeekAsync(ws, [target], start, ct))[target.Id];
                list.Add(new { weekStart = start, hours = w.Logged, expected = w.Expected, overtime = w.Overtime });
            }
            return Results.Ok(list);
        });

        // ---------- Timesheets ----------
        g.MapPost("/timesheets/submit", async (WeekRequest req, CurrentMember me, AppDbContext db, ApprovalRouter router, Notifier notify, Audit audit, CancellationToken ct) =>
        {
            var start = WorkCalendar.WeekStart(req.WeekStart);
            var ws = await WsAsync(db, me, ct);
            var sheet = await db.Timesheets.FirstOrDefaultAsync(s => s.MemberId == me.Id && s.WeekStart == start, ct);
            if (sheet is { Status: TimesheetStatus.Submitted or TimesheetStatus.Approved }) return Results.Problem("This week is already sent.", statusCode: 409);
            if (sheet is null) { sheet = new Timesheet { MemberId = me.Id, WeekStart = start }; db.Timesheets.Add(sheet); }
            await db.RunningTimers.Where(r => r.MemberId == me.Id).ExecuteDeleteAsync(ct);
            var approver = await router.ApproverForAsync(me.Member!, ws, ct);
            sheet.ReviewerMemberId = approver.Id;
            sheet.SubmittedAt = DateTimeOffset.UtcNow;
            var minutes = await db.TimeEntries.Where(e => e.MemberId == me.Id && e.Date >= start && e.Date <= start.AddDays(6)).SumAsync(e => e.Minutes, ct);
            var name = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
            if (approver.Id == me.Id)
            {
                sheet.Status = TimesheetStatus.Approved; sheet.ReviewedAt = DateTimeOffset.UtcNow; sheet.ReviewNote = "Owner's own timesheet";
            }
            else
            {
                sheet.Status = TimesheetStatus.Submitted;
                await notify.NotifyAsync(approver.Id, "approve-timesheet", $"{name} sent their timesheet: {Math.Round(minutes / 60m, 1)} hours",
                    $"Week of {start:d MMM}", $"/time/review/{sheet.Id}", email: true, ct: ct);
            }
            audit.Log(me.UserId, "timesheet.submitted", "Timesheet", sheet.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { sheet.Id, status = sheet.Status.ToString(), reviewer = approver.Id });
        });

        g.MapGet("/timesheets/review", async (CurrentMember me, AppDbContext db, ApprovalRouter router, CancellationToken ct) =>
        {
            var sheets = await db.Timesheets.AsNoTracking().Where(s => s.Status == TimesheetStatus.Submitted).OrderBy(s => s.SubmittedAt).ToListAsync(ct);
            var members = await db.Members.AsNoTracking().ToDictionaryAsync(m => m.Id, ct);
            var mine = new List<object>();
            foreach (var s in sheets)
                if (members.TryGetValue(s.MemberId, out var m) && (s.ReviewerMemberId == me.Id || await router.CanApproveAsync(me.Member!, m, ct)))
                    mine.Add(new { s.Id, s.MemberId, s.WeekStart, s.SubmittedAt,
                        hours = Math.Round(await db.TimeEntries.Where(e => e.MemberId == s.MemberId && e.Date >= s.WeekStart && e.Date <= s.WeekStart.AddDays(6)).SumAsync(e => e.Minutes, ct) / 60m, 1) });
            return Results.Ok(mine);
        });

        g.MapGet("/timesheets/{id:guid}", async (Guid id, AppDbContext db, CurrentMember me, ApprovalRouter router, CancellationToken ct) =>
        {
            var s = await db.Timesheets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            var m = await db.Members.AsNoTracking().FirstAsync(x => x.Id == s.MemberId, ct);
            var canReview = s.Status == TimesheetStatus.Submitted && (s.ReviewerMemberId == me.Id || await router.CanApproveAsync(me.Member!, m, ct));
            if (!canReview && s.MemberId != me.Id && s.ReviewerMemberId != me.Id)
            {
                var ws = await WsAsync(db, me, ct);
                var all = await db.Members.AsNoTracking().ToListAsync(ct);
                if (!HoursPrivacy.CanSee(ws, me.Member!, m, all)) return Results.NotFound();
            }
            return Results.Ok(new { s.Id, s.MemberId, s.WeekStart, status = s.Status.ToString(), s.SubmittedAt, s.ReviewNote, s.ReviewerMemberId, canReview });
        });

        async Task<IResult> Decide(Guid id, ReviewRequest req, bool approve, CurrentMember me, AppDbContext db, ApprovalRouter router,
            Notifier notify, Audit audit, CancellationToken ct)
        {
            var s = await db.Timesheets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            if (s.Status != TimesheetStatus.Submitted) return Results.Problem("This timesheet isn't waiting for review.", statusCode: 409);
            var m = await db.Members.AsNoTracking().FirstAsync(x => x.Id == s.MemberId, ct);
            if (s.ReviewerMemberId != me.Id && !await router.CanApproveAsync(me.Member!, m, ct)) return Results.Forbid();
            if (!approve && string.IsNullOrWhiteSpace(req.Note)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = ["Say what needs fixing."] });
            s.Status = approve ? TimesheetStatus.Approved : TimesheetStatus.Returned;
            s.ReviewedAt = DateTimeOffset.UtcNow; s.ReviewerMemberId = me.Id; s.ReviewNote = Validation.Clean(req.Note, 1000);
            await notify.NotifyAsync(s.MemberId, approve ? "timesheet-approved" : "timesheet-returned",
                approve ? $"Your timesheet for {s.WeekStart:d MMM} is approved" : $"Your timesheet for {s.WeekStart:d MMM} was sent back",
                s.ReviewNote, "/my-work", email: !approve, ct: ct);
            audit.Log(me.UserId, approve ? "timesheet.approved" : "timesheet.returned", "Timesheet", s.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { s.Id, status = s.Status.ToString() });
        }

        g.MapPost("/timesheets/{id:guid}/approve", (Guid id, ReviewRequest req, CurrentMember me, AppDbContext db, ApprovalRouter r, Notifier n, Audit a, CancellationToken ct)
            => Decide(id, req, true, me, db, r, n, a, ct));
        g.MapPost("/timesheets/{id:guid}/return", (Guid id, ReviewRequest req, CurrentMember me, AppDbContext db, ApprovalRouter r, Notifier n, Audit a, CancellationToken ct)
            => Decide(id, req, false, me, db, r, n, a, ct));
    }
}
