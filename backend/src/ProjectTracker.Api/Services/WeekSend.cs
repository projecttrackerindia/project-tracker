using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

/// <summary>One day of the week as it stands. Note: why nothing is expected. Missing: less than half of it is saved. Items: what it could be, never saved by itself.</summary>
public sealed record WeekDay(DateOnly Date, decimal Logged, decimal Target, string? Note, bool Missing, IReadOnlyList<TodayItem> Items);
public sealed record WeekCheck(DateOnly WeekStart, IReadOnlyList<WeekDay> Days, decimal Logged, decimal Expected, bool TimerRunning, bool SentBack, bool Last);
public sealed record WeekFill(DateOnly Date, IReadOnlyList<TodayEntry>? Items);
/// <summary>Logged: the hours that were on the card, so nobody sends a week that changed since.</summary>
public sealed record WeekSendRequest(DateOnly WeekStart, decimal Logged, IReadOnlyList<WeekFill>? Days);

/// <summary>
/// "Your week is ready. Send it?" On the day timesheets are due, the whole week on one card. Empty days come with a suggestion made from what the
/// person really did on tasks that day; only the ones they take are saved.
/// </summary>
public sealed class WeekSend(AppDbContext db, HoursCalculator hours, HoursToday today, ApprovalRouter router, Notifier notify, Audit audit, TimeProvider clock)
{
    /// <param name="asked">The person came for it, so it doesn't matter whether it is time yet.</param>
    public async Task<WeekCheck?> LookAsync(Workspace ws, Member m, bool asked, CancellationToken ct)
    {
        if (m.WeeklyHours <= 0) return null;
        var now = WorkCalendar.LocalNow(ws, clock); var day = DateOnly.FromDateTime(now.DateTime);
        DateOnly start = WorkCalendar.WeekStart(day), last = start.AddDays(-7);
        var sheets = await db.Timesheets.AsNoTracking().Where(s => s.MemberId == m.Id && (s.WeekStart == start || s.WeekStart == last)).ToDictionaryAsync(s => s.WeekStart, s => s.Status, ct);
        bool Open(DateOnly w) => sheets.GetValueOrDefault(w) is TimesheetStatus.Draft or TimesheetStatus.Returned;

        // The same two hours before it is due as the reminder, and from then until it is sent.
        static int Nth(DayOfWeek d) => ((int)d + 6) % 7;
        var due = start.AddDays(Nth(ws.TimesheetDueDay)).ToDateTime(ws.TimesheetDueTime).AddHours(-2);
        var time = now.DateTime >= due;
        // Last week, if something was logged in it: a week nobody worked in here isn't asked about.
        var week = !time && Open(last) && await db.TimeEntries.AnyAsync(e => e.MemberId == m.Id && e.Date >= last && e.Date < start, ct) ? last : start;
        if (!Open(week) || week == start && !time && !asked) return null;

        var hoursOf = (await hours.WeekAsync(ws, [m], week, ct))[m.Id];
        var holidays = await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && h.Date >= week && h.Date <= week.AddDays(6) && (h.OfficeId == null || h.OfficeId == m.OfficeId)).ToListAsync(ct);
        var leave = await db.LeaveRequests.AsNoTracking().Where(l => l.MemberId == m.Id && (l.Status == LeaveStatus.Approved || l.Status == LeaveStatus.Pending) && l.StartDate <= week.AddDays(6) && l.EndDate >= week).ToListAsync(ct);
        var entries = (await db.TimeEntries.AsNoTracking().Where(e => e.MemberId == m.Id && e.Date >= week && e.Date <= week.AddDays(6) && e.TaskId != null).Select(e => new { e.Date, e.TaskId }).ToListAsync(ct)).ToLookup(e => e.Date, e => e.TaskId!.Value);
        var perDay = m.WeeklyHours / Math.Max(1, Enumerable.Range(0, 7).Count(i => (ws.WorkDays & 1 << i) != 0));
        var joined = WorkCalendar.LocalDate(ws, m.CreatedAt);
        var timer = await db.RunningTimers.AsNoTracking().FirstOrDefaultAsync(r => r.MemberId == m.Id, ct);
        var timed = timer is null ? default : WorkCalendar.LocalDate(ws, timer.StartedAt);

        var days = new List<WeekDay>();
        for (var d = week; d <= week.AddDays(6) && d <= day; d = d.AddDays(1))
        {
            var logged = hoursOf.PerDay[d.DayNumber - week.DayNumber];
            if (timer is not null && timed == d) logged += Math.Round((decimal)Math.Max(0, (clock.GetUtcNow() - timer.StartedAt).TotalMinutes) / 60m, 2);
            var works = WorkCalendar.IsWorkDay(ws, d) && d >= joined;
            if (!works && logged == 0) continue;
            var off = holidays.Find(h => h.Date == d); var away = leave.Find(l => l.StartDate <= d && l.EndDate >= d);
            var part = away is null ? 0 : HoursCalculator.AwayFraction(away.Type);
            var target = !works || off is not null ? 0 : Math.Round(perDay * (1 - part), 2);
            var note = off?.Name ?? (part == 0 ? null : (part < 1 ? "Half day off" : "Time off") + (away!.Status == LeaveStatus.Pending ? ", not approved yet" : ""));
            var missing = target > 0 && logged < target / 2;
            var known = entries[d].ToHashSet(); if (timer is not null && timed == d) known.Add(timer.TaskId);
            var since = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), now.Offset).ToUniversalTime();
            days.Add(new(d, logged, target, note, missing, missing ? await today.PickAsync(m.Id, since, since.AddDays(1), known, (int)Math.Floor((target - logged) * 4), ct) : []));
        }
        if (days.Count == 0) return null;
        return new(week, days, days.Sum(d => d.Logged), hoursOf.Expected, timer is not null && timed >= week && timed <= week.AddDays(6), sheets.GetValueOrDefault(week) == TimesheetStatus.Returned, week == last);
    }

    /// <summary>Saves the days that were taken and sends the week: all of it or nothing. Pressed twice, it is sent once.</summary>
    public async Task<IResult> SendAsync(WeekSendRequest req, CurrentMember me, CancellationToken ct)
    {
        if (me.IsGuest) return Results.Problem("Guests don't send timesheets.", statusCode: 403, title: "NOT_ALLOWED");
        var (ws, m) = (me.Workspace!, me.Member!);
        var start = WorkCalendar.WeekStart(req.WeekStart); var day = WorkCalendar.Today(ws, clock);
        if (start > day) return Refs.Invalid("weekStart", "That week hasn't started yet.");
        var fills = req.Days ?? [];
        if (fills.Count > 7 || fills.Select(f => f.Date).Distinct().Count() != fills.Count || fills.Any(f => f.Date < start || f.Date > start.AddDays(6) || f.Date > day)) return Refs.Invalid("days", "Pick days of that week, up to today.");
        foreach (var f in fills)
            if (f.Items is not { Count: > 0 and <= 20 } list || list.Any(i => i.Hours <= 0 || Math.Round(i.Hours * 60) < 1) || list.Select(i => i.TaskId).Distinct().Count() != list.Count) return Refs.Invalid("days", "Enter the hours for each task.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // The same lock as saving a day, so the two can't run into each other.
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({"hours:" + m.Id}, 0))", ct);
        if (await TimeEndpoints.WeekLockedAsync(db, m.Id, start, ct)) return Results.Problem("This week is already sent.", statusCode: 409, title: "SENT");
        // A running timer of that week is stopped and its time counted. One of another week goes on.
        var saved = (await db.TimeEntries.Where(e => e.MemberId == m.Id && e.Date >= start && e.Date <= start.AddDays(6)).GroupBy(e => e.Date).Select(g => new { g.Key, Minutes = g.Sum(e => e.Minutes) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Minutes);
        var timer = await db.RunningTimers.AsNoTracking().FirstOrDefaultAsync(r => r.MemberId == m.Id, ct);
        if (timer is not null && WorkCalendar.WeekStart(WorkCalendar.LocalDate(ws, timer.StartedAt)) == start && await TimeEndpoints.StopTimerAsync(db, ws, m.Id, clock, ct) is { } e) saved[e.Date] = saved.GetValueOrDefault(e.Date) + e.Minutes;
        // The timer runs on while someone reads the card, so a quarter of an hour of difference is fine.
        if (Math.Abs(saved.Values.Sum() / 60m - req.Logged) > .25m) return Results.Problem("Your hours have changed since. Please look at the week again.", statusCode: 409, title: "CHANGED");
        if (fills.Any(f => f.Items!.Sum(i => i.Hours) * 60 + saved.GetValueOrDefault(f.Date) > TimeEndpoints.MaxEntryMinutes)) return Refs.Invalid("days", "That is more than 16 hours in one day.");
        var ids = fills.SelectMany(f => f.Items!).Select(i => i.TaskId).Distinct().ToList();
        var projects = await db.Tasks.Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.ProjectId }).ToDictionaryAsync(t => t.Id, t => t.ProjectId, ct);
        if (projects.Count != ids.Count) return Results.Problem("One of these tasks isn't there any more. Please look at the week again.", statusCode: 409, title: "CHANGED");
        db.TimeEntries.AddRange(fills.SelectMany(f => f.Items!.Select(i => new TimeEntry { MemberId = m.Id, TaskId = i.TaskId, ProjectId = projects[i.TaskId], Date = f.Date, Minutes = (int)Math.Round(i.Hours * 60), Source = TimeSource.Manual })));
        var res = await TimeEndpoints.SubmitAsync(start, me, ws, db, router, notify, audit, ct);
        // Its questions and reminders are answered.
        await db.Notifications.Where(n => n.RecipientMemberId == m.Id && n.ReadAt == null && (n.Kind == "timesheet-reminder" || n.Kind == "hours" && start == WorkCalendar.WeekStart(day))).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
        await tx.CommitAsync(ct);
        return res;
    }
}
