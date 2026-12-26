using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

public record StartTimerRequest(Guid TaskId);
public record TimerDto(Guid TaskId, string TaskTitle, string ProjectName, DateTimeOffset StartedAt);
public record ManualTimeRequest(Guid? TaskId, DateOnly Date, decimal Hours, string? Note, Guid? ProjectId = null);
public record TodayRequest(DateOnly Date, TodayEntry[]? Items);
public record WeekRequest(DateOnly WeekStart);
public record RemindRequest(DateOnly WeekStart, Guid[]? MemberIds);
public record ReviewRequest(string? Note);
/// <summary>One logged entry behind a cell of the week. Day is 0 for Monday. Only in your own week.</summary>
public record WeekEntry(Guid Id, int Day, decimal Hours, string Source, string Note, Guid? ProjectId);
public record WeekRow(Guid? TaskId, string Title, string ProjectName, string ProjectColor, decimal[] PerDay, decimal Total, IEnumerable<WeekEntry> Entries);
public record MyWeekDto(DateOnly WeekStart, IEnumerable<WeekRow> Rows, decimal[] DayTotals, decimal Total, decimal Expected,
    decimal DaysAway, decimal TimerHours, decimal ManualHours, string TimesheetStatus, Guid? TimesheetId, string ReviewNote,
    bool Locked, IEnumerable<object> ByProject);
public record TeamRow(Guid MemberId, decimal[] PerDay, decimal Total, decimal Expected, decimal DaysAway, bool Overtime,
    int Utilization, int TasksDone, string TimesheetStatus, Guid? TimesheetId, bool CanRemind, bool RemindedToday);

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

    internal static async Task<TimeEntry?> StopTimerAsync(AppDbContext db, Workspace ws, Guid memberId, TimeProvider clock, CancellationToken ct)
    {
        var timer = await db.RunningTimers.FirstOrDefaultAsync(r => r.MemberId == memberId, ct);
        if (timer is null) return null;
        db.RunningTimers.Remove(timer);
        var now = clock.GetUtcNow();
        var minutes = (int)Math.Round((now - timer.StartedAt).TotalMinutes);
        if (minutes < 1) return null;
        var task = await db.Tasks.IgnoreQueryFilters(AppDbContext.AlsoHidden).AsNoTracking().FirstOrDefaultAsync(t => t.Id == timer.TaskId, ct); // the hours were worked, even if the project is closed to them since
        var entry = new TimeEntry
        {
            MemberId = memberId, TaskId = timer.TaskId, ProjectId = task?.ProjectId,
            Date = WorkCalendar.LocalDate(ws, timer.StartedAt), Minutes = Math.Min(minutes, MaxEntryMinutes),
            Source = TimeSource.Timer, StartedAt = timer.StartedAt, EndedAt = now,
        };
        db.TimeEntries.Add(entry);
        return entry;
    }

    /// <summary>
    /// Who this person can remind now: people they may approve, with hours expected in this or last week and no timesheet
    /// sent for it. Today holds everyone already reminded about that week today, by a person or by the automatic reminder.
    /// </summary>
    internal static async Task<(HashSet<Guid> Due, HashSet<Guid> Today)> RemindersAsync(AppDbContext db, Workspace ws, CurrentMember me, DateOnly start,
        HoursCalculator hours, TimeProvider clock, CancellationToken ct)
    {
        var today = WorkCalendar.Today(ws, clock);
        var thisWeek = WorkCalendar.WeekStart(today);
        if ((start != thisWeek && start != thisWeek.AddDays(-7))) return ([], []);
        var all = await db.Members.AsNoTracking().ToListAsync(ct);
        var mine = ApprovalRouter.CanApprove(ws, me.Member!, all, Perm.ApproveTimesheets);
        if (mine.Count == 0) return ([], []);
        var sent = await db.Timesheets.Where(s => s.WeekStart == start && (s.Status == TimesheetStatus.Submitted || s.Status == TimesheetStatus.Approved)).Select(s => s.MemberId).ToListAsync(ct);
        var missing = all.Where(m => m.Status == MemberStatus.Active && mine.Contains(m.Id) && !sent.Contains(m.Id)).ToList();
        var week = await hours.WeekAsync(ws, missing, start, ct);

        var link = ReminderLink(start);
        var since = clock.GetUtcNow().AddHours(-36);
        var reminded = (await db.Notifications.AsNoTracking().Where(n => n.Kind == "timesheet-reminder" && n.CreatedAt > since
                    && (n.Link == link || (start == thisWeek && (n.Link == "/my-work" || n.Link == WeekCard))))
                .Select(n => new { n.RecipientMemberId, n.CreatedAt }).ToListAsync(ct))
            .Where(n => WorkCalendar.LocalDate(ws, n.CreatedAt) == today).Select(n => n.RecipientMemberId).ToHashSet();
        return (missing.Where(m => week[m.Id].Expected > 0 && !reminded.Contains(m.Id)).Select(m => m.Id).ToHashSet(), reminded);
    }

    /// <summary>Sends a week to whoever approves it. Also from the card that shows the whole week (WeekSend).</summary>
    internal static async Task<IResult> SubmitAsync(DateOnly start, CurrentMember me, Workspace ws, AppDbContext db, ApprovalRouter router, Notifier notify, Audit audit, CancellationToken ct)
    {
        var sheet = await db.Timesheets.FirstOrDefaultAsync(s => s.MemberId == me.Id && s.WeekStart == start, ct);
        if (sheet is { Status: TimesheetStatus.Submitted or TimesheetStatus.Approved }) return Results.Problem("This week is already sent.", statusCode: 409, title: "SENT");
        if (sheet is null) { sheet = new Timesheet { MemberId = me.Id, WeekStart = start }; db.Timesheets.Add(sheet); }
        var approver = await router.ApproverForAsync(me.Member!, ws, ct);
        sheet.ReviewerMemberId = approver.Id;
        sheet.SubmittedAt = DateTimeOffset.UtcNow;
        var name = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
        if (approver.Id == me.Id)
        {
            sheet.Status = TimesheetStatus.Approved; sheet.ReviewedAt = DateTimeOffset.UtcNow; sheet.ReviewNote = "Owner's own timesheet";
        }
        else
        {
            sheet.Status = TimesheetStatus.Submitted;
            await notify.NotifyAsync(approver.Id, "approve-timesheet", $"{name} sent their timesheet",
                $"Week of {start:d MMM}", $"/time/review/{sheet.Id}", email: true, about: new(Person: me.Id, Target: sheet.Id), ct: ct);
        }
        audit.Log(me.UserId, "timesheet.submitted", "Timesheet", sheet.Id);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { sheet.Id, status = sheet.Status.ToString(), reviewer = approver.Id });
    }

    /// <summary>Where the automatic reminder leads: the card with the whole week on it.</summary>
    internal const string WeekCard = "/my-work?week=send";
    internal static string ReminderLink(DateOnly weekStart) => $"/time?week={weekStart:yyyy-MM-dd}";

    /// <summary>Also from the button under a notification (Presses).</summary>
    internal static async Task<IResult> DecideAsync(Guid id, ReviewRequest req, bool approve, CurrentMember me, AppDbContext db, ApprovalRouter router,
        Notifier notify, Audit audit, CancellationToken ct)
    {
        var s = await db.Timesheets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return Results.NotFound();
        if (s.Status != TimesheetStatus.Submitted) return Results.Problem("This timesheet isn't waiting for review.", statusCode: 409);
        var m = await db.Members.AsNoTracking().FirstAsync(x => x.Id == s.MemberId, ct);
        if ((s.ReviewerMemberId != me.Id || me.IsGuest) && !await router.CanApproveAsync(me.Member!, m, Perm.ApproveTimesheets, ct)) return Results.Problem("Only their manager or someone who approves for everyone can do this.", statusCode: 403, title: "NOT_ALLOWED");
        if (!approve && string.IsNullOrWhiteSpace(req.Note)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = ["Say what needs fixing."] });
        s.Status = approve ? TimesheetStatus.Approved : TimesheetStatus.Returned;
        s.ReviewedAt = DateTimeOffset.UtcNow; s.ReviewerMemberId = me.Id; s.ReviewNote = Validation.Clean(req.Note, 1000);
        await notify.NotifyAsync(s.MemberId, approve ? "timesheet-approved" : "timesheet-returned",
            approve ? $"Your timesheet for {s.WeekStart:d MMM} is approved" : $"Your timesheet for {s.WeekStart:d MMM} was sent back",
            s.ReviewNote, "/my-work", mail: n => new Mail(EmailTopic.Time, n.Title, EmailTemplates.Notification(n.Kind, n.Title,
                approve ? $"{s.WeekStart:d MMM} to {s.WeekStart.AddDays(6):d MMM}" : "Read the note in the app, fix your week and send it again.", notify.App + "/my-work")), ct: ct);
        audit.Log(me.UserId, approve ? "timesheet.approved" : "timesheet.returned", "Timesheet", s.Id);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { s.Id, status = s.Status.ToString() });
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
            else if (req.ProjectId is { } pid)
            {
                if (!await db.Projects.AnyAsync(p => p.Id == pid, ct)) return Results.NotFound();
                projectId = pid;
            }
            var e = new TimeEntry { MemberId = me.Id, TaskId = req.TaskId, ProjectId = projectId, Date = req.Date,
                Minutes = (int)Math.Round(req.Hours * 60), Note = Validation.Clean(req.Note, 300), Source = TimeSource.Manual };
            db.TimeEntries.Add(e);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new TimeLogDto(e.Id, e.MemberId, e.Date, req.Hours, e.Note, e.Source.ToString()));
        });

        // ---------- The whole day in one press ----------
        g.MapGet("/time/today", async (CurrentMember me, HoursToday today, CancellationToken ct) => Results.Ok(me.IsGuest ? null : await today.LookAsync(me.Workspace!, me.Member!, ct)));
        g.MapPost("/time/today", (TodayRequest req, CurrentMember me, HoursToday today, CancellationToken ct) => today.SaveAsync(me.Workspace!, me.Member!, req.Date, req.Items, null, ct));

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
            if (!HoursPrivacy.CanSee(ws, me.Member!, target, all)
                // Whoever was asked to approve this week needs to see it, even after the manager they stood in for is back.
                && !await db.Timesheets.AnyAsync(s => s.MemberId == target.Id && s.WeekStart == start && s.ReviewerMemberId == me.Id && s.Status == TimesheetStatus.Submitted, ct))
                return Results.Problem("Your workspace doesn't let you see this person's hours.", statusCode: 403);

            var end = start.AddDays(6);
            var entries = await db.TimeEntries.AsNoTracking().Where(e => e.MemberId == target.Id && e.Date >= start && e.Date <= end).ToListAsync(ct);
            var taskIds = entries.Where(e => e.TaskId != null).Select(e => e.TaskId!.Value).Distinct().ToList();
            var tasks = await db.Tasks.AsNoTracking().Include(t => t.Project).Where(t => taskIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
            var projects = await db.Projects.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);

            // Work on a project this person can't see still counts, without saying what it was.
            var closed = db.HiddenProjects.ToHashSet();
            bool Hidden(TimeEntry e) => e.ProjectId is { } p && closed.Contains(p);
            var rows = entries.GroupBy(e => (TaskId: Hidden(e) || e.TaskId is { } on && !tasks.ContainsKey(on) ? null : e.TaskId, Private: Hidden(e))).Select(grp =>
            {
                var perDay = new decimal[7];
                foreach (var e in grp) perDay[e.Date.DayNumber - start.DayNumber] += e.Minutes / 60m;
                perDay = perDay.Select(x => Math.Round(x, 2)).ToArray();
                var t = grp.Key.TaskId is { } id ? tasks.GetValueOrDefault(id) : null;
                var p = t?.Project ?? (grp.First().ProjectId is { } pid ? projects.GetValueOrDefault(pid) : null);
                return new WeekRow(grp.Key.TaskId, t?.Title ?? "Other work", grp.Key.Private ? "Private project" : p?.Name ?? "No project", p?.Color ?? "#E6E6E2", perDay, perDay.Sum(),
                    target.Id != me.Id ? [] : grp.OrderBy(e => e.Date).ThenBy(e => e.CreatedAt)
                        .Select(e => new WeekEntry(e.Id, e.Date.DayNumber - start.DayNumber, Math.Round(e.Minutes / 60m, 2), e.Source.ToString(), e.Note, grp.Key.Private ? null : e.ProjectId)).ToList());
            }).OrderByDescending(r => r.Total).ToList();

            var week = (await hours.WeekAsync(ws, [target], start, ct))[target.Id];
            var sheet = await db.Timesheets.AsNoTracking().FirstOrDefaultAsync(s => s.MemberId == target.Id && s.WeekStart == start, ct);
            var byProject = rows.GroupBy(r => (r.ProjectName, r.ProjectColor))
                .Select(x => (object)new { name = x.Key.ProjectName, color = x.Key.ProjectColor, hours = x.Sum(r => r.Total) });
            return Results.Ok(new MyWeekDto(start, rows, week.PerDay, week.Logged, week.Expected, week.DaysAway,
                Math.Round(entries.Where(e => e.Source == TimeSource.Timer).Sum(e => e.Minutes) / 60m, 2),
                Math.Round(entries.Where(e => e.Source == TimeSource.Manual).Sum(e => e.Minutes) / 60m, 2),
                (sheet?.Status ?? TimesheetStatus.Draft).ToString(), sheet?.Id, sheet?.ReviewNote ?? "",
                sheet?.Status is TimesheetStatus.Submitted or TimesheetStatus.Approved, byProject));
        });

        // Everyone you're allowed to see, for the Time screen.
        g.MapGet("/time/team", async (DateOnly? weekStart, CurrentMember me, AppDbContext db, HoursCalculator hours, TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            var start = WorkCalendar.WeekStart(weekStart ?? WorkCalendar.Today(ws, clock));
            var all = await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
            var may = HoursPrivacy.Visible(ws, me.Member!, all);
            var visible = all.Where(m => may.Contains(m.Id)).ToList();
            var week = await hours.WeekAsync(ws, visible, start, ct);
            var ids = visible.Select(v => v.Id).ToList();
            var from = start.ToDateTime(TimeOnly.MinValue); var to = start.AddDays(7).ToDateTime(TimeOnly.MinValue);
            var doneCounts = await db.Tasks.AsNoTracking()
                .Where(t => t.AssigneeMemberId != null && ids.Contains(t.AssigneeMemberId.Value) && t.CompletedAt >= new DateTimeOffset(from, TimeSpan.Zero) && t.CompletedAt < new DateTimeOffset(to, TimeSpan.Zero))
                .GroupBy(t => t.AssigneeMemberId!.Value).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            var sheets = await db.Timesheets.AsNoTracking().Where(s => s.WeekStart == start && ids.Contains(s.MemberId)).ToDictionaryAsync(s => s.MemberId, ct);
            var remind = await RemindersAsync(db, ws, me, start, hours, clock, ct);
            var rows = visible.Select(m =>
            {
                var w = week[m.Id];
                var s = sheets.GetValueOrDefault(m.Id);
                return new TeamRow(m.Id, w.PerDay, w.Logged, w.Expected, w.DaysAway, w.Overtime, (int)Math.Round(w.Utilization * 100),
                    doneCounts.GetValueOrDefault(m.Id), (s?.Status ?? TimesheetStatus.Draft).ToString(), s?.Id,
                    remind.Due.Contains(m.Id), remind.Today.Contains(m.Id));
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
            await db.RunningTimers.Where(r => r.MemberId == me.Id).ExecuteDeleteAsync(ct);
            return await SubmitAsync(start, me, await WsAsync(db, me, ct), db, router, notify, audit, ct);
        });

        // ---------- The whole week in one press ----------
        g.MapGet("/time/week-check", async (bool? now, CurrentMember me, WeekSend week, CancellationToken ct) => Results.Ok(me.IsGuest ? null : await week.LookAsync(me.Workspace!, me.Member!, now == true, ct)));
        g.MapPost("/time/week-send", (WeekSendRequest req, CurrentMember me, WeekSend week, CancellationToken ct) => week.SendAsync(req, me, ct));

        // A gentle nudge to people who haven't sent this or last week's timesheet: at most one a day about the same week.
        g.MapPost("/timesheets/remind", async (RemindRequest req, CurrentMember me, AppDbContext db, HoursCalculator hours, Notifier notify, Audit audit,
            TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            if (ApprovalRouter.CanApprove(ws, me.Member!, await db.Members.AsNoTracking().ToListAsync(ct), Perm.ApproveTimesheets).Count == 0)
                return Results.Problem("Only managers and admins can send reminders.", statusCode: 403, title: "NOT_ALLOWED");
            var start = WorkCalendar.WeekStart(req.WeekStart);
            var thisWeek = WorkCalendar.WeekStart(WorkCalendar.Today(ws, clock));
            if (start != thisWeek && start != thisWeek.AddDays(-7)) return Refs.Invalid("weekStart", "You can remind people about this week or last week.");
            // One at a time in a workspace, so two clicks or two leads don't remind the same person twice.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"remind:" + me.WorkspaceId}, 0))", ct);
            var (due, _) = await RemindersAsync(db, ws, me, start, hours, clock, ct);
            if (req.MemberIds is { } asked) due.IntersectWith(asked);
            var name = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
            foreach (var id in due)
                await notify.NotifyAsync(id, "timesheet-reminder", $"Please send your timesheet for {start:d MMM} to {start.AddDays(6):d MMM}",
                    $"{name} sent this reminder. Check your week and send it.", ReminderLink(start), email: true, ct: ct);
            if (due.Count > 0) audit.Log(me.UserId, "timesheet.reminded", "Timesheet", null, $"{due.Count} for the week of {start:yyyy-MM-dd}");
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { sent = due.Count, memberIds = due });
        }).RequireRateLimiting("heavy");

        g.MapGet("/timesheets/review", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var sheets = await db.Timesheets.AsNoTracking().Where(s => s.Status == TimesheetStatus.Submitted).OrderBy(s => s.SubmittedAt).ToListAsync(ct);
            var members = await db.Members.AsNoTracking().ToDictionaryAsync(m => m.Id, ct);
            var may = ApprovalRouter.CanApprove(me.Workspace!, me.Member!, members.Values, Perm.ApproveTimesheets);
            var mine = sheets.Where(s => members.ContainsKey(s.MemberId) && (s.ReviewerMemberId == me.Id && !me.IsGuest || may.Contains(s.MemberId))).ToList();
            if (mine.Count == 0) return Results.Ok(Array.Empty<object>());
            DateOnly from = mine.Min(s => s.WeekStart), to = mine.Max(s => s.WeekStart).AddDays(6);
            var who = mine.Select(s => s.MemberId).Distinct().ToList();
            var days = (await db.TimeEntries.Where(e => who.Contains(e.MemberId) && e.Date >= from && e.Date <= to).GroupBy(e => new { e.MemberId, e.Date })
                .Select(x => new { x.Key.MemberId, x.Key.Date, Minutes = x.Sum(e => e.Minutes) }).ToListAsync(ct)).ToLookup(x => x.MemberId);
            return Results.Ok(mine.Select(s => new { s.Id, s.MemberId, s.WeekStart, s.SubmittedAt,
                hours = Math.Round(days[s.MemberId].Where(d => d.Date >= s.WeekStart && d.Date <= s.WeekStart.AddDays(6)).Sum(d => d.Minutes) / 60m, 2) }));
        });

        g.MapGet("/timesheets/{id:guid}", async (Guid id, AppDbContext db, CurrentMember me, ApprovalRouter router, CancellationToken ct) =>
        {
            var s = await db.Timesheets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            var m = await db.Members.AsNoTracking().FirstAsync(x => x.Id == s.MemberId, ct);
            var canReview = s.Status == TimesheetStatus.Submitted && (s.ReviewerMemberId == me.Id && !me.IsGuest || await router.CanApproveAsync(me.Member!, m, Perm.ApproveTimesheets, ct));
            if (!canReview && s.MemberId != me.Id && s.ReviewerMemberId != me.Id)
            {
                var ws = await WsAsync(db, me, ct);
                var all = await db.Members.AsNoTracking().ToListAsync(ct);
                if (!HoursPrivacy.CanSee(ws, me.Member!, m, all)) return Results.NotFound();
            }
            return Results.Ok(new { s.Id, s.MemberId, s.WeekStart, status = s.Status.ToString(), s.SubmittedAt, s.ReviewNote, s.ReviewerMemberId, canReview });
        });

        g.MapPost("/timesheets/{id:guid}/approve", (Guid id, ReviewRequest req, CurrentMember me, AppDbContext db, ApprovalRouter r, Notifier n, Audit a, CancellationToken ct)
            => DecideAsync(id, req, true, me, db, r, n, a, ct));
        g.MapPost("/timesheets/{id:guid}/return", (Guid id, ReviewRequest req, CurrentMember me, AppDbContext db, ApprovalRouter r, Notifier n, Audit a, CancellationToken ct)
            => DecideAsync(id, req, false, me, db, r, n, a, ct));
    }
}
