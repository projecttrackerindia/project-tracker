using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

/// <summary>A task as the assistant sees it. Hours logged on it are left out: they could tell one person's hours.</summary>
public sealed record TaskFact(string Key, string Title, string Project, string Status, string Priority, string? Owner, DateOnly? Start, DateOnly? Due, int? DaysLate, decimal? EstimateHours, string[]? WaitingFor, DateOnly? DoneOn);
public sealed record TaskLink(Guid Id, string Key, string Title, string Status);

/// <summary>
/// Everything the assistant may read, and the only place it is read. All of it goes through the workspace filter and the
/// hours-privacy rule, like the screens. There is no way here to reach messages, files or leave reasons, and nothing writes.
/// </summary>
public sealed partial class AiFacts(AppDbContext db, CurrentMember me, HoursCalculator hours, IFieldCipher cipher, TimeProvider clock)
{
    // Escapes < and >, so nothing people typed can close the <data> tag around it. Indian scripts stay readable (and cheap).
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };
    public static string Data(string name, object value) => $"<data name=\"{name}\">{JsonSerializer.Serialize(value, Json)}</data>\n";
    public static string Cut(string s, int max) => s.Length > max ? s[..max] + " (cut)" : s;

    private Workspace? _ws;
    private List<Member>? _people;
    public async Task<Workspace> WorkspaceAsync(CancellationToken ct) => _ws ??= await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
    public async Task<List<Member>> PeopleAsync(CancellationToken ct) => _people ??= [.. (await db.Members.AsNoTracking().Include(m => m.User).ToListAsync(ct))
        .Select(m => { if (m.ShownName != m.User!.Name) m.User = new User { Id = m.UserId, Email = m.User.Email, Name = m.ShownName }; return m; }).OrderBy(m => m.User!.Name)];
    public async Task<DateOnly> TodayAsync(CancellationToken ct) => WorkCalendar.Today(await WorkspaceAsync(ct), clock);

    public async Task<string> CalendarAsync(CancellationToken ct)
    {
        var ws = await WorkspaceAsync(ct); var today = await TodayAsync(ct);
        var off = await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && h.OfficeId == null && h.Date >= today && h.Date <= today.AddDays(60)).OrderBy(h => h.Date).Select(h => h.Date).ToListAsync(ct);
        var days = Enum.GetValues<DayOfWeek>().Where(d => (ws.WorkDays & WorkCalendar.DayFlag(d)) != 0);
        return $"Today is {today:yyyy-MM-dd}, a {today.DayOfWeek}. Work days: {string.Join(", ", days)}.{(off.Count > 0 ? $" Holidays: {string.Join(", ", off.Select(d => d.ToString("yyyy-MM-dd")))}." : "")}\n";
    }

    public async Task<List<TaskFact>> TasksAsync(IQueryable<TaskItem> q, CancellationToken ct)
    {
        var ws = await WorkspaceAsync(ct); var today = await TodayAsync(ct);
        var names = (await PeopleAsync(ct)).ToDictionary(m => m.Id, m => m.User!.Name);
        var rows = await q.AsNoTracking().Select(t => new { t, Project = t.Project!.Name, t.Project.Key }).ToListAsync(ct);
        var ids = rows.Select(r => r.t.Id).ToList();
        var waits = (await db.TaskDependencies.AsNoTracking().Where(d => ids.Contains(d.TaskId))
            .Join(db.Tasks.Where(x => x.Status != TaskStatus.Done && x.Status != TaskStatus.Cancelled), d => d.DependsOnTaskId, x => x.Id, (d, x) => new { d.TaskId, Key = x.Project!.Key + "-" + x.Number }).ToListAsync(ct)).ToLookup(x => x.TaskId, x => x.Key);
        return [.. rows.Select(r => new TaskFact($"{r.Key}-{r.t.Number}", r.t.Title, r.Project, r.t.Status.ToString(), r.t.Priority.ToString(),
            r.t.AssigneeMemberId is { } a ? names.GetValueOrDefault(a) : null, r.t.StartDate, r.t.DueDate,
            r.t.Status != TaskStatus.Done && r.t.Status != TaskStatus.Cancelled && r.t.Status != TaskStatus.Waiting && r.t.DueDate < today ? today.DayNumber - r.t.DueDate!.Value.DayNumber : null, r.t.EstimateHours,
            waits[r.t.Id].Any() ? [.. waits[r.t.Id]] : null, r.t.CompletedAt is { } c ? WorkCalendar.LocalDate(ws, c) : null))];
    }

    public IQueryable<TaskItem> Live => db.Tasks.Where(t => t.Project!.ArchivedAt == null);

    /// <summary>Late first, then by finish date. Goals are cut short, so a long list still fits whole in one lookup.</summary>
    public async Task<List<object>> ProjectsAsync(CancellationToken ct, bool lateOnly = false)
    {
        var names = (await PeopleAsync(ct)).ToDictionary(m => m.Id, m => m.User!.Name);
        var today = await TodayAsync(ct);
        return [.. (await WorkEndpoints.ProjectDtosAsync(db, me, db.Projects.Where(p => p.ArchivedAt == null).OrderBy(p => p.Name).Take(60), today, ct))
            .Where(p => !lateOnly || p.Health == "Late").OrderBy(p => p.Health != "Late").ThenBy(p => p.EndDate ?? DateOnly.MaxValue)
            .Select(p => new
            {
                p.Key, p.Name, goal = p.Goal.Length > 0 ? Cut(p.Goal, 80) : null, lead = p.LeadMemberId is { } l ? names.GetValueOrDefault(l) : null, p.StartDate, p.EndDate,
                p.OpenTasks, p.DoneTasks, percentDone = p.Progress, p.Health, daysLate = p.Health == "Late" ? today.DayNumber - p.EndDate!.Value.DayNumber : (int?)null,
            })];
    }

    public async Task<List<object>> CommentsAsync(Guid taskId, int count, int length, CancellationToken ct)
    {
        var names = (await PeopleAsync(ct)).ToDictionary(m => m.Id, m => m.User!.Name);
        var list = new List<object>();
        foreach (var c in (await db.Comments.AsNoTracking().Where(c => c.TaskId == taskId).OrderByDescending(c => c.CreatedAt).Take(count).ToListAsync(ct)).AsEnumerable().Reverse())
            list.Add(new { by = names.GetValueOrDefault(c.AuthorMemberId), on = WorkCalendar.LocalDate(await WorkspaceAsync(ct), c.CreatedAt), text = Cut(await cipher.DecryptAsync(c.WorkspaceId, c.BodyCipher, ct), length) });
        return list;
    }

    /// <summary>Turns task keys the model mentioned into links, keeping only tasks that exist in this workspace.</summary>
    public async Task<List<TaskLink>> LinksAsync(IEnumerable<string> keys, CancellationToken ct)
    {
        var want = keys.Select(k => KeyShape().Match(k)).Where(m => m.Success).Select(m => (p: m.Groups[1].Value, n: int.TryParse(m.Groups[2].Value, out var n) ? n : 0)).Distinct().Take(60).ToList();
        var projects = want.Select(w => w.p).Distinct().ToList(); var numbers = want.Select(w => w.n).Distinct().ToList();
        if (want.Count == 0) return [];
        var rows = await db.Tasks.AsNoTracking().Where(t => projects.Contains(t.Project!.Key) && numbers.Contains(t.Number))
            .Select(t => new { t.Id, t.Project!.Key, t.Number, t.Title, t.Status }).ToListAsync(ct);
        return [.. want.Select(w => rows.FirstOrDefault(r => r.Key == w.p && r.Number == w.n)).Where(r => r is not null).Select(r => new TaskLink(r!.Id, $"{r.Key}-{r.Number}", r.Title, r.Status.ToString()))];
    }
    public static IEnumerable<string> KeysIn(string text) => KeyShape().Matches(text).Select(m => m.Value);
    [GeneratedRegex(@"\b([A-Z][A-Z0-9]{1,9})-(\d{1,6})\b")] private static partial Regex KeyShape();

    // ---------- The tools for questions. Every one only reads. ----------
    private static JsonObject Tool(string name, string description, params (string name, string type, string description)[] fields)
    {
        var props = new JsonObject();
        foreach (var (n, t, d) in fields) props[n] = new JsonObject { ["type"] = t, ["description"] = d };
        return new() { ["name"] = name, ["description"] = description, ["input_schema"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(), ["additionalProperties"] = false } };
    }

    public static JsonArray Tools() => new(
        Tool("find_tasks", "Lists tasks with owner, status, due date, days late and which unfinished tasks they wait for. Use filters; leave out the ones you don't need. Most urgent first, 40 at most.",
            ("project", "string", "Project key or part of its name"), ("person", "string", "Part of the owner's name, 'me' for the person asking, or 'nobody' for tasks without an owner"),
            ("status", "string", "ToDo, InProgress, InReview, Waiting (for someone else), Done, Cancelled or Open (everything not done or cancelled). Open unless given"), ("late", "boolean", "Only tasks past their due date. The answer then also has the projects past their finish date"),
            ("waiting", "boolean", "Only tasks that wait for another unfinished task"), ("due_before", "string", "Due on or before this date, yyyy-mm-dd"), ("words", "string", "Words in the title")),
        Tool("get_task", "One task in full: description, checklist, comments, what it waits for and what waits for it.", ("key", "string", "The task key, such as MA-12")),
        Tool("list_projects", "Every running project with its goal, lead, dates, open and done tasks, health and days late. A project can be late while none of its tasks are."),
        Tool("workload", "For each person this week or next: open tasks, tasks due, estimated hours of work due, days away, and hours planned and logged where the person asking may see them. Use it for who has room. It is about load, never about how well someone works.",
            ("week", "string", "this or next. This week unless given")),
        Tool("what_changed", "Tasks added, finished or edited since a date. The app keeps no list of each edit, only when a task last changed.",
            ("since", "string", "yyyy-mm-dd"), ("project", "string", "Project key or part of its name")));

    public async Task<string> RunToolAsync(string name, JsonObject input, CancellationToken ct)
    {
        string S(string k) => input[k] is JsonValue v && v.TryGetValue<string>(out var s) ? Validation.Clean(s, 100) : "";
        bool B(string k) => input[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        DateOnly? D(string k) => DateOnly.TryParseExact(S(k), "yyyy-MM-dd", out var d) ? d : null;
        var today = await TodayAsync(ct);
        IQueryable<TaskItem> InProject(IQueryable<TaskItem> q)
        {
            var p = S("project"); if (p.Length == 0) return q;
            var like = Like(p); var key = p.ToUpperInvariant();
            return q.Where(t => t.Project!.Key == key || EF.Functions.ILike(t.Project.Name, like));
        }
        object result;
        switch (name)
        {
            case "find_tasks":
            {
                var q = InProject(Live);
                q = Enum.TryParse<TaskStatus>(S("status"), true, out var st) ? q.Where(t => t.Status == st) : q.Where(t => t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled);
                if (B("late")) q = q.Where(t => t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.Status != TaskStatus.Waiting && t.DueDate < today);
                if (D("due_before") is { } by) q = q.Where(t => t.DueDate <= by);
                if (B("waiting")) q = q.Where(t => db.TaskDependencies.Any(d => d.TaskId == t.Id && db.Tasks.Any(x => x.Id == d.DependsOnTaskId && x.Status != TaskStatus.Done && x.Status != TaskStatus.Cancelled)));
                if (S("words") is { Length: > 0 } w) { var like = Like(w); q = q.Where(t => EF.Functions.ILike(t.Title, like)); }
                if (S("person") is { Length: > 0 } who)
                {
                    if (who.Equals("nobody", StringComparison.OrdinalIgnoreCase)) q = q.Where(t => t.AssigneeMemberId == null);
                    else
                    {
                        var ids = who.Equals("me", StringComparison.OrdinalIgnoreCase) ? [me.Id] : (await PeopleAsync(ct)).Where(m => m.User!.Name.Contains(who, StringComparison.OrdinalIgnoreCase)).Select(m => m.Id).ToList();
                        if (ids.Count == 0) return "Nobody here has that name.";
                        q = q.Where(t => t.AssigneeMemberId != null && ids.Contains(t.AssigneeMemberId.Value));
                    }
                }
                result = new { total = await q.CountAsync(ct), tasks = await TasksAsync(q.OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenByDescending(t => t.Priority).Take(40), ct), lateProjects = B("late") && S("project").Length + S("person").Length == 0 ? await ProjectsAsync(ct, lateOnly: true) : null };
                break;
            }
            case "get_task":
            {
                if (await LinksAsync([S("key").ToUpperInvariant()], ct) is not [var link, ..]) return "There is no task with that key.";
                var t = await db.Tasks.AsNoTracking().Include(x => x.Checklist).FirstAsync(x => x.Id == link.Id, ct);
                result = new
                {
                    task = (await TasksAsync(db.Tasks.Where(x => x.Id == link.Id), ct))[0], description = Cut(t.Description, 2000),
                    checklist = t.Checklist.OrderBy(c => c.SortOrder).Take(40).Select(c => new { c.Text, c.Done }),
                    waitedForBy = await db.TaskDependencies.AsNoTracking().Where(d => d.DependsOnTaskId == link.Id).Join(db.Tasks, d => d.TaskId, x => x.Id, (d, x) => x.Project!.Key + "-" + x.Number + " " + x.Title).ToListAsync(ct),
                    comments = await CommentsAsync(link.Id, 15, 400, ct),
                };
                break;
            }
            case "list_projects": result = await ProjectsAsync(ct); break;
            case "workload": result = await WorkloadAsync(WorkCalendar.WeekStart(today).AddDays(S("week") == "next" ? 7 : 0), ct); break;
            case "what_changed":
            {
                var ws = await WorkspaceAsync(ct);
                var since = D("since") ?? today.AddDays(-7);
                var from = new DateTimeOffset(since.ToDateTime(TimeOnly.MinValue), WorkCalendar.Zone(ws).GetUtcOffset(since.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
                var q = InProject(Live);
                result = new
                {
                    since,
                    added = await TasksAsync(q.Where(t => t.CreatedAt >= from).OrderByDescending(t => t.CreatedAt).Take(20), ct),
                    finished = await TasksAsync(q.Where(t => t.CompletedAt >= from).OrderByDescending(t => t.CompletedAt).Take(20), ct),
                    edited = await TasksAsync(q.Where(t => t.UpdatedAt >= from && t.CreatedAt < from && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled).OrderByDescending(t => t.UpdatedAt).Take(20), ct),
                };
                break;
            }
            default: return "There is no such tool.";
        }
        return Cut(JsonSerializer.Serialize(result, Json), 9000);
    }

    private static string Like(string s) => "%" + s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    /// <summary>Who has room. Hours appear only for people whose hours this viewer may see. Everyone can already see who is away, never why.</summary>
    private async Task<object> WorkloadAsync(DateOnly week, CancellationToken ct)
    {
        var ws = await WorkspaceAsync(ct); var end = week.AddDays(6);
        var all = await PeopleAsync(ct);
        var active = all.Where(m => m.Status == MemberStatus.Active).Take(80).ToList();
        var logged = await hours.WeekAsync(ws, [.. active.Where(m => HoursPrivacy.CanSee(ws, me.Member!, m, all))], week, ct);
        var open = await Live.AsNoTracking().Where(t => t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.AssigneeMemberId != null).Select(t => new { Who = t.AssigneeMemberId!.Value, t.DueDate, t.EstimateHours }).ToListAsync(ct);
        var away = await db.LeaveRequests.AsNoTracking().Where(l => l.Status == LeaveStatus.Approved && l.Type != LeaveType.WorkFromHome && l.StartDate <= end && l.EndDate >= week)
            .Select(l => new { l.MemberId, l.StartDate, l.EndDate }).ToListAsync(ct);
        return new
        {
            weekStart = week,
            people = active.Select(m =>
            {
                var mine = open.Where(o => o.Who == m.Id).ToList(); var due = mine.Where(o => o.DueDate <= end).ToList();
                var h = logged.GetValueOrDefault(m.Id);
                return new
                {
                    m.User!.Name, title = m.Title.Length > 0 ? m.Title : null, openTasks = mine.Count, dueByWeekEnd = due.Count, estimatedHoursDue = due.Sum(o => o.EstimateHours ?? 0), dueWithoutEstimate = due.Count(o => o.EstimateHours is null),
                    away = away.Where(l => l.MemberId == m.Id).Select(l => new { from = l.StartDate, to = l.EndDate }).ToList() is { Count: > 0 } a ? a : null,
                    plannedHours = h?.Expected, loggedHours = h?.Logged, hours = h is null ? "not visible to the person asking" : null,
                };
            }),
        };
    }
}
