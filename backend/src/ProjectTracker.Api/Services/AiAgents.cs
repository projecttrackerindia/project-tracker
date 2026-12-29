using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

public sealed record SplitPart(string Title, decimal? Hours);
/// <summary>One change the person can apply: "assign", "date" or "split". Applied by the normal task routes.</summary>
public sealed record RiskFix(string Kind, Guid? AssigneeMemberId, DateOnly? DueDate, List<SplitPart> Parts);
/// <summary>Signs are worked out by us from the data; only Why and Fix come from the model.</summary>
public sealed record RiskItem(TaskLink Task, Guid ProjectId, string Project, Guid? AssigneeMemberId, DateOnly? StartDate, DateOnly? DueDate, List<string> Signs, string Why, RiskFix? Fix);
public sealed record RiskReport(int Late, int NoOwner, int Overloaded, int Stalled, List<RiskItem> Items, string Note);
public sealed record HoursGap(DateOnly Date, decimal Missing);
/// <summary>Because says what the line rests on. Sure is false when nothing shows work on that very day.</summary>
public sealed record HoursLine(TaskLink Task, string Project, DateOnly Date, decimal Hours, string Note, string Because, bool Sure);
public sealed record HoursDraft(DateOnly WeekStart, List<HoursGap> Gaps, List<HoursLine> Lines, string Note);
public sealed record AiHint(string Agent, string Title, string Text, Guid? ProjectId = null, DateOnly? WeekStart = null);

/// <summary>The risk scout, the timesheet helper and the suggestions on Home.</summary>
public sealed partial class AiAssistant
{
    private const int StalledAfterDays = 5;

    private const string RiskJob = """

        Your job now: look at tasks that need attention and suggest one concrete fix for each.
        - signs says what is wrong with each task. Give at most 10 items, the most important first. Skip a task when no useful step can be seen.
        - why: one short sentence on what this puts at risk or why this fix fits. Write about the work, never about how anyone performs. Don't repeat the signs.
        - fix: "assign" to give the task to someone else, "date" for a new due date, "split" for a task too big for one go, "none" when a talk is needed first.
        - owner, for assign: the ref of a person with room: more free hours, few open tasks, not away, a fitting job title, and in the project if possible. Otherwise an empty string.
        - due, for date: yyyy-mm-dd on a work day from today on, realistic for the hours left, the owner's days away and what the task waits for. Otherwise an empty string.
        - parts, for split: 2 to 4 smaller tasks, each with a title that starts with a verb and its hours, 0 if you can't tell. Otherwise an empty list.
        - note: one sentence on a pattern across the tasks, or an empty string.
        """;

    private const string HoursJob = """

        Your job now: help one person fill in the hours missing from their own timesheet.
        - days lists the days with missing hours. activity lists the tasks this person touched and what shows it. Use only those tasks and those days.
        - lines: key, date, hours in steps of 0.25, and note. The hours of a day must not add up to more than its missing hours. Leave hours out when nothing points to work; a gap is better than a guess.
        - Prefer a task with activity on that very day. A task that was only in progress may take part of a day.
        - note: a few words on the work, taken from the task's title or the person's earlier notes. Never claim something the data doesn't show. An empty string is fine.
        - remark: one sentence on what you left open, or an empty string.
        """;

    private sealed record PartOut(string? Title, decimal? Hours);
    private sealed record RiskItemOut(string? Key, string? Why, string? Fix, string? Owner, string? Due, List<PartOut?>? Parts);
    private sealed record RisksOut(List<RiskItemOut?>? Items, string? Note);
    private sealed record HoursLineOut(string? Key, string? Date, decimal? Hours, string? Note);
    private sealed record HoursOut(List<HoursLineOut?>? Lines, string? Remark);

    private static string Many(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
    private static decimal Quarter(decimal h) => Math.Floor(h * 4) / 4;

    /// <summary>Open tasks this person may change, by the same rule as editing a task.</summary>
    private IQueryable<TaskItem> Mine() => me.Can(Perm.EditTasks) ? facts.Live : facts.Live.Where(t => t.AssigneeMemberId == me.Id || t.CreatedByMemberId == me.Id || t.Project!.LeadMemberId == me.Id);

    // ---------- Risk scout ----------
    public async Task<RiskReport?> RisksAsync(Guid? projectId, CancellationToken ct)
    {
        if (projectId is { } pid && !await db.Projects.AnyAsync(p => p.Id == pid && p.ArchivedAt == null, ct)) return null;
        var ws = await facts.WorkspaceAsync(ct); var today = await facts.TodayAsync(ct); var soon = today.AddDays(6);
        var people = (await facts.PeopleAsync(ct)).Where(m => m.Status == MemberStatus.Active).Take(60).ToList();

        // Work due in the next seven days against the hours each person has then. From plans and estimates, never from logged hours.
        var load = await facts.Live.AsNoTracking().Where(t => t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.AssigneeMemberId != null).Select(t => new { Who = t.AssigneeMemberId!.Value, t.DueDate, t.EstimateHours }).ToListAsync(ct);
        var away = await db.LeaveRequests.AsNoTracking().Where(l => l.Status == LeaveStatus.Approved && l.Type != LeaveType.WorkFromHome && l.EndDate >= today && l.StartDate <= today.AddDays(30))
            .Select(l => new { l.MemberId, l.StartDate, l.EndDate, l.Type }).ToListAsync(ct);
        var holidays = await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && h.Date >= today && h.Date <= soon).Select(h => new { h.Date, h.OfficeId }).ToListAsync(ct);
        var perWeek = Math.Max(1, Enumerable.Range(0, 7).Count(i => (ws.WorkDays & (1 << i)) != 0));
        var room = people.ToDictionary(m => m.Id, m => Math.Round(m.WeeklyHours / perWeek * WorkCalendar.Days(today, soon).Where(d => WorkCalendar.IsWorkDay(ws, d) && !holidays.Any(h => h.Date == d && (h.OfficeId == null || h.OfficeId == m.OfficeId)))
            .Sum(d => 1 - away.Where(l => l.MemberId == m.Id && l.StartDate <= d && l.EndDate >= d).Select(l => HoursCalculator.AwayFraction(l.Type)).DefaultIfEmpty(0).Max()), 1));
        var due = people.ToDictionary(m => m.Id, m => load.Where(t => t.Who == m.Id && t.DueDate <= soon).Sum(t => t.EstimateHours ?? 0));
        var tooMuch = people.Where(m => due[m.Id] > room[m.Id]).ToDictionary(m => m.Id);

        var quiet = DateTimeOffset.UtcNow.AddDays(-StalledAfterDays); var quietDay = today.AddDays(-StalledAfterDays);
        var overIds = tooMuch.Keys.ToList();
        var found = await Mine().AsNoTracking().Where(t => t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && (projectId == null || t.ProjectId == projectId)).Select(t => new
        {
            t, t.Project!.Key, t.Project.Name, t.Project.LeadMemberId,
            Late = t.Status != TaskStatus.Waiting && t.DueDate < today, NoOwner = t.AssigneeMemberId == null, Over = t.AssigneeMemberId != null && overIds.Contains(t.AssigneeMemberId.Value) && t.DueDate <= soon,
            Stalled = (t.Status == TaskStatus.InProgress || t.Status == TaskStatus.InReview) && t.UpdatedAt < quiet
                && !db.TimeEntries.Any(e => e.TaskId == t.Id && e.Date > quietDay) && !db.Comments.Any(c => c.TaskId == t.Id && c.CreatedAt > quiet),
        }).Where(x => x.Late || x.NoOwner || x.Over || x.Stalled).ToListAsync(ct);
        RiskReport Report(List<RiskItem> items, string note) => new(found.Count(x => x.Late), found.Count(x => x.NoOwner), found.Where(x => x.Over).Select(x => x.t.AssigneeMemberId).Distinct().Count(), found.Count(x => x.Stalled), items, note);
        if (found.Count == 0) return Report([], ""); // nothing to look at, so nothing is sent or counted

        var picked = found.OrderByDescending(x => (x.Late ? 3 : 0) + (x.NoOwner ? 2 : 0) + (x.Over ? 1 : 0) + (x.Stalled ? 1 : 0) + (x.t.Priority == TaskPriority.Urgent ? 2 : x.t.Priority == TaskPriority.High ? 1 : 0)).ThenBy(x => x.t.DueDate ?? DateOnly.MaxValue).Take(25).ToDictionary(x => $"{x.Key}-{x.t.Number}");
        List<string> Signs(string key)
        {
            var x = picked[key]; var s = new List<string>();
            if (x.Late) s.Add($"{Many(today.DayNumber - x.t.DueDate!.Value.DayNumber, "day", "days")} late");
            if (x.NoOwner) s.Add("No owner");
            if (x.Over) s.Add($"{tooMuch[x.t.AssigneeMemberId!.Value].User!.Name} has {due[x.t.AssigneeMemberId.Value]:0.#}h due in 7 days, with room for {room[x.t.AssigneeMemberId.Value]:0.#}h");
            if (x.Stalled) s.Add($"No change for {(DateTimeOffset.UtcNow - x.t.UpdatedAt).Days} days");
            return s;
        }
        var ids = picked.Values.Select(x => x.t.Id).ToList();
        var projects = picked.Values.Select(x => x.t.ProjectId).Distinct().ToList();
        var teams = (await db.ProjectMembers.AsNoTracking().Where(m => projects.Contains(m.ProjectId)).Join(db.Projects, m => m.ProjectId, p => p.Id, (m, p) => new { m.MemberId, p.Name }).ToListAsync(ct)).ToLookup(x => x.MemberId, x => x.Name);
        var user = await facts.CalendarAsync(ct)
            + AiFacts.Data("tasks", (await facts.TasksAsync(db.Tasks.Where(t => ids.Contains(t.Id)), ct)).Where(t => picked.ContainsKey(t.Key)).OrderBy(t => picked.Keys.ToList().IndexOf(t.Key)).Select(t => new { task = t, signs = Signs(t.Key) }))
            + AiFacts.Data("people", people.Select((m, i) => new
            {
                @ref = $"P{i + 1}", m.User!.Name, title = m.Title.Length > 0 ? m.Title : null, projects = teams[m.Id].ToArray(), openTasks = load.Count(t => t.Who == m.Id),
                freeHoursNext7Days = Math.Max(0, room[m.Id] - due[m.Id]), away = away.Where(l => l.MemberId == m.Id).Select(l => new { from = l.StartDate, to = l.EndDate }).ToArray(),
            }))
            + "Suggest fixes.";
        var links = (await facts.LinksAsync(picked.Keys, ct)).ToDictionary(l => l.Key);
        var part = Shape(("title", Str()), ("hours", new() { ["type"] = "number" }));
        var item = Shape(("key", Str()), ("why", Str()), ("fix", new() { ["type"] = "string", ["enum"] = new System.Text.Json.Nodes.JsonArray("assign", "date", "split", "none") }), ("owner", Str()), ("due", Str()), ("parts", List(part)));
        return await AskForAsync<RisksOut, RiskReport>(false, 6000, RiskJob, user, Shape(("items", List(item)), ("note", Str())), raw =>
        {
            if (raw.Items is null) return null;
            var items = raw.Items.Where(i => i?.Key is not null && links.ContainsKey(i.Key) && !string.IsNullOrWhiteSpace(i.Why)).DistinctBy(i => i!.Key).Take(10).Select(i =>
            {
                var x = picked[i!.Key!];
                return new RiskItem(links[i.Key!], x.t.ProjectId, x.Name, x.t.AssigneeMemberId, x.t.StartDate, x.t.DueDate, Signs(i.Key!), Validation.Clean(i.Why, 300), Fix(i, x.t, people, today) is { } fix && (fix.Kind != "assign" || fix.AssigneeMemberId == me.Id || me.CanIn(x.LeadMemberId, Perm.Assign)) ? fix : null);
            }).ToList();
            return items.Count == 0 && raw.Items.Count > 0 ? null : Report(items, Validation.Clean(raw.Note, 300));
        }, ct);
    }

    /// <summary>A fix that wouldn't change anything, or that breaks our rules, is dropped. The task is still shown.</summary>
    private static RiskFix? Fix(RiskItemOut i, TaskItem t, List<Member> people, DateOnly today)
    {
        switch (i.Fix)
        {
            case "assign":
                for (var n = 0; n < people.Count; n++) if (i.Owner == $"P{n + 1}" && people[n].Id != t.AssigneeMemberId) return new("assign", people[n].Id, null, []);
                return null;
            case "date":
                return DateOnly.TryParseExact(i.Due, "yyyy-MM-dd", out var d) && d >= today && d <= today.AddYears(1) && d != t.DueDate && !(t.StartDate > d) ? new("date", null, d, []) : null;
            case "split":
                var parts = (i.Parts ?? []).Select(p => new SplitPart(Validation.Clean(p?.Title, 200), p?.Hours is > 0 and <= 200 ? Quarter(p.Hours.Value) : null)).Where(p => p.Title.Length > 0).Take(4).ToList();
                return parts.Count >= 2 ? new("split", null, null, parts) : null;
            default: return null;
        }
    }

    // ---------- Timesheet helper ----------
    /// <summary>Work days up to a date with fewer hours than planned. Holidays and approved leave are taken off first. Always the person's own.</summary>
    private async Task<List<HoursGap>> GapsAsync(DateOnly week, DateOnly last, CancellationToken ct)
    {
        var ws = await facts.WorkspaceAsync(ct); var m = me.Member!; var end = week.AddDays(6);
        var logged = (await hours.WeekAsync(ws, [m], week, ct))[m.Id].PerDay;
        var holidays = await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && h.Date >= week && h.Date <= end && (h.OfficeId == null || h.OfficeId == m.OfficeId)).Select(h => h.Date).ToListAsync(ct);
        var leave = await db.LeaveRequests.AsNoTracking().Where(l => l.MemberId == m.Id && l.Status == LeaveStatus.Approved && l.StartDate <= end && l.EndDate >= week).Select(l => new { l.StartDate, l.EndDate, l.Type }).ToListAsync(ct);
        var work = WorkCalendar.Days(week, end).Where(d => WorkCalendar.IsWorkDay(ws, d)).ToList();
        return [.. work.Where(d => d <= last && !holidays.Contains(d)).Select(d =>
        {
            var off = leave.Where(l => l.StartDate <= d && l.EndDate >= d).Select(l => HoursCalculator.AwayFraction(l.Type)).DefaultIfEmpty(0).Max();
            return new HoursGap(d, Quarter(m.WeeklyHours / work.Count * (1 - off) - logged[d.DayNumber - week.DayNumber]));
        }).Where(g => g.Missing >= 0.5m)];
    }

    private Task<bool> SentAsync(DateOnly week, CancellationToken ct) => db.Timesheets.AnyAsync(s => s.MemberId == me.Id && s.WeekStart == week && (s.Status == TimesheetStatus.Submitted || s.Status == TimesheetStatus.Approved), ct);

    public async Task<HoursDraft> HoursAsync(DateOnly week, CancellationToken ct)
    {
        if (await SentAsync(week, ct)) throw new AiException("That week's timesheet is already sent, so its hours can't change.", 409, "WEEK_LOCKED");
        var ws = await facts.WorkspaceAsync(ct); var today = await facts.TodayAsync(ct); var end = week.AddDays(6);
        var gaps = await GapsAsync(week, today, ct);
        if (gaps.Count == 0) return new(week, [], [], "");

        DateTimeOffset At(DateOnly d) => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), WorkCalendar.Zone(ws).GetUtcOffset(d.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        var from = At(week); var to = At(week.AddDays(7));
        var seen = new Dictionary<Guid, List<(DateOnly? Day, string What)>>();
        void Saw(Guid task, DateOnly? day, string what) { if (!seen.TryGetValue(task, out var l)) seen[task] = l = []; if (!l.Contains((day, what))) l.Add((day, what)); }
        // Strongest first: that is the reason shown when a day has several.
        var finished = await facts.Live.AsNoTracking().Where(t => t.AssigneeMemberId == me.Id && t.CompletedAt >= from && t.CompletedAt < to).Select(t => new { t.Id, t.CompletedAt }).Take(40).ToListAsync(ct);
        foreach (var t in finished) Saw(t.Id, WorkCalendar.LocalDate(ws, t.CompletedAt!.Value), "It was finished that day");
        // Only when you commented, never what you wrote.
        foreach (var c in await db.Comments.AsNoTracking().Where(c => c.AuthorMemberId == me.Id && c.CreatedAt >= from && c.CreatedAt < to).Select(c => new { c.TaskId, c.CreatedAt }).Take(100).ToListAsync(ct)) Saw(c.TaskId, WorkCalendar.LocalDate(ws, c.CreatedAt), "You commented on it that day");
        foreach (var t in await facts.Live.AsNoTracking().Where(t => t.CreatedByMemberId == me.Id && t.AssigneeMemberId == me.Id && t.CreatedAt >= from && t.CreatedAt < to).Select(t => new { t.Id, t.CreatedAt }).Take(40).ToListAsync(ct)) Saw(t.Id, WorkCalendar.LocalDate(ws, t.CreatedAt), "You added it that day");
        var log = await db.TimeEntries.AsNoTracking().Where(e => e.MemberId == me.Id && e.TaskId != null && e.Date >= week.AddDays(-7) && e.Date <= end).OrderBy(e => e.Date).Select(e => new { Task = e.TaskId!.Value, e.Date, e.Note }).Take(80).ToListAsync(ct);
        foreach (var e in log.Where(e => e.Date >= week)) Saw(e.Task, null, "You logged time on it that week");
        foreach (var id in await facts.Live.AsNoTracking().Where(t => t.AssigneeMemberId == me.Id && (t.Status == TaskStatus.InProgress || t.Status == TaskStatus.InReview) && t.CreatedAt < to).OrderByDescending(t => t.UpdatedAt).Select(t => t.Id).Take(15).ToListAsync(ct)) Saw(id, null, "It is your task in progress");
        var ids = seen.Keys.ToList();
        var tasks = await facts.Live.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, Key = t.Project!.Key + "-" + t.Number, t.Title, Status = t.Status.ToString(), Project = t.Project.Name }).ToListAsync(ct);
        if (tasks.Count == 0) return new(week, gaps, [], "Your tasks show no activity that week, so there is nothing to base hours on.");

        var user = await facts.CalendarAsync(ct) + AiFacts.Data("days", gaps.Select(g => new { g.Date, missingHours = g.Missing }))
            + AiFacts.Data("activity", tasks.Take(40).Select(t => new { t.Key, t.Title, t.Project, seen = seen[t.Id].Select(s => new { on = s.Day, what = s.What }), earlierNotes = log.Where(e => e.Task == t.Id && e.Note.Length > 0).Select(e => AiFacts.Cut(e.Note, 120)).Distinct().TakeLast(3).ToArray() }))
            + "Draft the missing hours.";
        var byKey = tasks.Take(40).ToDictionary(t => t.Key);
        var line = Shape(("key", Str()), ("date", Str()), ("hours", new() { ["type"] = "number" }), ("note", Str()));
        return await AskForAsync<HoursOut, HoursDraft>(false, 3000, HoursJob, user, Shape(("lines", List(line)), ("remark", Str())), raw =>
        {
            if (raw.Lines is null) return null;
            var left = gaps.ToDictionary(g => g.Date, g => g.Missing); var lines = new List<HoursLine>();
            foreach (var l in raw.Lines.Take(40))
            {
                if (l?.Key is null || !byKey.TryGetValue(l.Key, out var t) || !DateOnly.TryParseExact(l.Date, "yyyy-MM-dd", out var day) || !left.TryGetValue(day, out var most) || lines.Any(x => x.Task.Id == t.Id && x.Date == day)) continue;
                var h = Quarter(Math.Clamp(l.Hours ?? 0, 0, most));
                if (h <= 0) continue;
                left[day] -= h;
                var that = seen[t.Id].Where(s => s.Day == day).Select(s => s.What).FirstOrDefault();
                lines.Add(new(new(t.Id, t.Key, t.Title, t.Status), t.Project, day, h, Validation.Clean(l.Note, 300), that ?? seen[t.Id].Where(s => s.Day == null).Select(s => s.What).FirstOrDefault() ?? "You worked on it another day that week", that is not null));
            }
            return new(week, gaps, [.. lines.OrderBy(x => x.Date)], Validation.Clean(raw.Remark, 300));
        }, ct);
    }

    // ---------- What would help now ----------
    /// <summary>Two or three agents worth opening, by plain rules.</summary>
    public async Task<List<AiHint>> HintsAsync(CancellationToken ct)
    {
        var today = await facts.TodayAsync(ct); var week = WorkCalendar.WeekStart(today); var list = new List<AiHint>();
        var joined = WorkCalendar.LocalDate(await facts.WorkspaceAsync(ct), me.Member!.CreatedAt);
        var late = await Mine().CountAsync(t => t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.Status != TaskStatus.Waiting && t.DueDate < today, ct);
        if (late > 0) list.Add(new("risks", $"{Many(late, "task is", "tasks are")} late", "See a new date, owner or split for each."));
        // Today isn't over yet, so it doesn't count as missing. Last week still counts until it is sent.
        foreach (var w in new[] { week.AddDays(-7), week })
        {
            if (await SentAsync(w, ct)) continue;
            var missing = (await GapsAsync(w, today.AddDays(-1), ct)).Where(g => g.Date >= joined).Sum(g => g.Missing);
            if (missing < 2) continue;
            list.Add(new("hours", $"{missing:0.##}h missing {(w == week ? "this" : "last")} week", "Get a draft from your own task activity.", WeekStart: w));
            break;
        }
        if (me.Can(Perm.CreateTasks) && await db.Projects.AsNoTracking().Where(p => p.ArchivedAt == null && !db.Tasks.Any(t => t.ProjectId == p.Id)).OrderByDescending(p => p.CreatedAt).Select(p => new { p.Id, p.Name }).FirstOrDefaultAsync(ct) is { } empty)
            list.Add(new("plan", $"{empty.Name} has no tasks", "Turn its goal into a first plan.", empty.Id));
        if (list.Count < 3 && await facts.Live.AnyAsync(t => t.AssigneeMemberId == me.Id && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled, ct)) list.Add(new("day", "Plan your day", "What to do first, and a standup update."));
        if (list.Count < 3) list.Add(new("notes", "Notes to tasks", "Paste meeting notes and get the tasks in them."));
        if (list.Count < 3) list.Add(new("ask", "Ask about the work", "Who has room? What changed this week?"));
        return [.. list.Take(3)];
    }
}
