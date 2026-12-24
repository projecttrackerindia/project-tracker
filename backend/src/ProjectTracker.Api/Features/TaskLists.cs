using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

/// <summary>What a list of tasks can be narrowed down by. The same for the list, the board and the calendar.</summary>
public record TaskFilter(Guid? ProjectId, Guid? AssigneeId, bool? Mine, string? Status, bool? Overdue, bool? DueThisWeek, bool? Open, string? Q, DateOnly? From, DateOnly? To, Guid? ParentId = null, Guid? Label = null);
/// <summary>One heading of the list or column of the board: how many there are, and the first of them. Name and Color only for people and projects.</summary>
public record TaskGroupDto(string Key, string? Name, string? Color, int Count, IReadOnlyList<TaskDto> Items);
public record TaskGroupsDto(int Total, int Open, int Late, IReadOnlyList<TaskGroupDto> Groups);
/// <summary>Hidden holds, for each day with too many tasks to send, how many were left out.</summary>
public record TaskCalendarDto(IReadOnlyList<TaskDto> Items, IReadOnlyDictionary<string, int> Hidden, int Late, int DueThisWeek);

/// <summary>Long lists of tasks in small pieces, so a workspace with many thousands opens as fast as a new one.</summary>
public static class TaskLists
{
    /// <summary>The most rows one group sends, however often "Show more" is pressed.</summary>
    public const int MaxEach = 500;

    public static string Like(string text) => "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
    public static string[] Words(string? q) => (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6).ToArray();

    public static IQueryable<TaskItem> Search(IQueryable<TaskItem> tasks, string? q)
    {
        var words = Words(q);
        if (words.Length == 0) return tasks;
        foreach (var w in words)
        {
            var like = Like(w);
            // Only something with a number in it can be a task's key, such as DRA-12.
            tasks = w.Any(char.IsAsciiDigit)
                ? tasks.Where(t => EF.Functions.ILike(t.Title, like) || EF.Functions.ILike(t.Project!.Key + "-" + t.Number.ToString(), like))
                : tasks.Where(t => EF.Functions.ILike(t.Title, like));
        }
        return tasks;
    }

    public static IQueryable<TaskItem> Filter(AppDbContext db, CurrentMember me, TaskFilter f, DateOnly today)
    {
        var q = db.Tasks.Where(t => t.Project!.ArchivedAt == null);
        if (f.ProjectId is { } pid) q = q.Where(t => t.ProjectId == pid);
        if (f.ParentId is { } up) q = q.Where(t => t.ParentTaskId == up);
        if (f.Label is { } label) q = q.Where(t => db.TaskLabels.Any(l => l.TaskId == t.Id && l.LabelId == label));
        if (f.Mine == true) q = q.Where(t => t.AssigneeMemberId == me.Id);
        else if (f.AssigneeId is { } aid) q = q.Where(t => t.AssigneeMemberId == aid);
        if (Enum.TryParse<TaskStatus>(f.Status, out var st)) q = q.Where(t => t.Status == st);
        if (f.Open == true) q = q.Where(t => t.Status != TaskStatus.Done);
        if (f.Overdue == true) q = q.Where(t => t.Status != TaskStatus.Done && t.DueDate < today);
        if (f.DueThisWeek == true)
        {
            var end = WorkCalendar.WeekStart(today).AddDays(6);
            q = q.Where(t => t.Status != TaskStatus.Done && t.DueDate >= today && t.DueDate <= end);
        }
        // A task is on every day from its start to its due date.
        if (f.From is { } from) q = q.Where(t => t.DueDate >= from);
        if (f.To is { } to) q = q.Where(t => (t.StartDate ?? t.DueDate) <= to);
        return Search(q, f.Q);
    }

    /// <summary>Open work by due date with undated last, then finished work with the newest on top.</summary>
    public static IOrderedQueryable<TaskItem> InOrder(IQueryable<TaskItem> q) =>
        q.OrderBy(t => t.Status == TaskStatus.Done).ThenBy(t => t.Status == TaskStatus.Done ? null : t.DueDate)
            .ThenByDescending(t => t.CompletedAt).ThenBy(t => t.SortOrder).ThenBy(t => t.Id);

    private static readonly string[] Due = ["late", "today", "week", "later", "undated", "Done"];
    private static IQueryable<TaskItem> InGroup(IQueryable<TaskItem> q, string by, string key, DateOnly today)
    {
        var week = today.AddDays(7);
        if (by is "person") return key == "none" ? q.Where(t => t.AssigneeMemberId == null) : Guid.TryParse(key, out var m) ? q.Where(t => t.AssigneeMemberId == m) : q.Where(t => false);
        if (by is "project") return Guid.TryParse(key, out var p) ? q.Where(t => t.ProjectId == p) : q.Where(t => false);
        if (by is "due" && key != "Done")
        {
            q = q.Where(t => t.Status != TaskStatus.Done);
            return key switch
            {
                "late" => q.Where(t => t.DueDate < today), "today" => q.Where(t => t.DueDate == today), "week" => q.Where(t => t.DueDate > today && t.DueDate <= week),
                "later" => q.Where(t => t.DueDate > week), _ => q.Where(t => t.DueDate == null),
            };
        }
        return Enum.TryParse<TaskStatus>(key, out var st) ? q.Where(t => t.Status == st) : q.Where(t => false);
    }

    private static async Task<List<(string Key, string? Name, string? Color, int Count)>> CountAsync(AppDbContext db, CurrentMember me, IQueryable<TaskItem> q, string by, DateOnly today, CancellationToken ct)
    {
        if (by == "person")
        {
            var counts = await q.GroupBy(t => t.AssigneeMemberId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            var ids = counts.Where(c => c.Key != null).Select(c => c.Key!.Value).ToList();
            var guest = me.IsGuest;
            var names = await db.Members.AsNoTracking().Where(m => ids.Contains(m.Id) && m.Status != MemberStatus.Removed)
                .Select(m => new { m.Id, Name = !m.NameHidden || m.Status == MemberStatus.Active ? m.User!.Name : guest ? Member.NotJoined : m.User!.Email }).ToDictionaryAsync(m => m.Id, m => m.Name, ct);
            return [.. counts.Select(c => c.Key is { } id ? (Key: id.ToString(), Name: names.GetValueOrDefault(id, "Someone who left"), Color: (string?)null, c.Count) : (Key: "none", Name: (string?)"No one yet", Color: null, c.Count))
                .OrderBy(g => g.Key == "none").ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key)];
        }
        if (by == "project")
        {
            var counts = await q.GroupBy(t => t.ProjectId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            var ids = counts.Select(c => c.Key).ToList();
            var projects = await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.Name, p.Color }).ToDictionaryAsync(p => p.Id, ct);
            return [.. counts.Select(c => (Key: c.Key.ToString(), Name: (string?)projects[c.Key].Name, Color: (string?)projects[c.Key].Color, c.Count)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key)];
        }
        if (by == "due")
        {
            var week = today.AddDays(7);
            var counts = await q.GroupBy(t => t.Status == TaskStatus.Done ? 5 : t.DueDate == null ? 4 : t.DueDate < today ? 0 : t.DueDate == today ? 1 : t.DueDate <= week ? 2 : 3)
                .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            return [.. counts.OrderBy(c => c.Key).Select(c => (Due[c.Key], (string?)null, (string?)null, c.Count))];
        }
        var states = await q.GroupBy(t => t.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        return [.. states.OrderBy(c => c.Key).Select(c => (c.Key.ToString(), (string?)null, (string?)null, c.Count))];
    }

    /// <summary>"ToDo:100,Done:50" as sizes by group key.</summary>
    private static Dictionary<string, int> Sizes(string? text) => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Take(100).Select(x => x.Split(':'))
        .Where(x => x.Length == 2 && int.TryParse(x[1], out _)).GroupBy(x => x[0]).ToDictionary(g => g.Key, g => Math.Clamp(int.Parse(g.First()[1]), 1, MaxEach));

    public static void Map(RouteGroupBuilder g)
    {
        // The whole list as headings with counts, and the first rows of the first ones. Sizes asks for more rows of a group by its key.
        g.MapGet("/tasks/groups", async ([AsParameters] TaskFilter f, string? by, bool? board, int? each, string? sizes, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var today = await WorkEndpoints.TodayAsync(db, me, clock, ct);
            var q = Filter(db, me, f, today).AsNoTracking();
            var how = by is "person" or "project" or "due" && board != true ? by : "status";
            var groups = await CountAsync(db, me, q, how, today, ct);
            var size = Math.Clamp(each ?? (how is "status" or "due" ? 50 : 25), 1, 100);
            var asked = Sizes(sizes);
            var ids = new Dictionary<string, List<Guid>>();
            var sent = 0;
            foreach (var (key, _, _, count) in groups)
            {
                // Finished work starts folded, and so does everything after the first screens of a long list.
                var folded = board != true && (sent >= 200 || ids.Count >= 20 || how is "status" or "due" && key == "Done" && count > 5 && groups.Count > 1);
                if (!asked.TryGetValue(key, out var n)) { if (folded) continue; n = size; }
                var rows = InGroup(q, how, key, today);
                ids[key] = await (board == true ? rows.OrderBy(t => t.SortOrder).ThenBy(t => t.Id) : InOrder(rows)).Select(t => t.Id).Take(n).ToListAsync(ct);
                sent += ids[key].Count;
            }
            var all = ids.Values.SelectMany(x => x).ToList();
            var tasks = (await WorkEndpoints.ToDtosAsync(db, me, db.Tasks.Where(t => all.Contains(t.Id)), today, ct, brief: true)).ToDictionary(t => t.Id);
            var open = await q.CountAsync(t => t.Status != TaskStatus.Done, ct);
            var late = await q.CountAsync(t => t.Status != TaskStatus.Done && t.DueDate < today, ct);
            return Results.Ok(new TaskGroupsDto(groups.Sum(x => x.Count), open, late,
                [.. groups.Select(x => new TaskGroupDto(x.Key, x.Name, x.Color, x.Count, ids.TryGetValue(x.Key, out var list) ? [.. list.Where(tasks.ContainsKey).Select(id => tasks[id])] : []))]));
        });

        // Only the days on screen. A day with more tasks than fit sends the ones that matter most and says how many are left out.
        g.MapGet("/tasks/calendar", async ([AsParameters] TaskFilter f, bool? withLate, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (f.From is not { } from || f.To is not { } to || to < from || to.DayNumber - from.DayNumber > 100) return Refs.Invalid("to", "Ask for up to 100 days at a time.");
            var today = await WorkEndpoints.TodayAsync(db, me, clock, ct);
            var rows = await Filter(db, me, f, today).AsNoTracking().Where(t => t.DueDate != null).Select(t => new { t.Id, Due = t.DueDate!.Value, t.Status }).ToListAsync(ct);
            var hidden = new Dictionary<string, int>();
            var ids = rows.Select(r => r.Id).ToList();
            if (rows.Count > 300)
            {
                var perDay = to == from ? 300 : to.DayNumber - from.DayNumber <= 7 ? 12 : 7;
                ids = [];
                foreach (var day in rows.GroupBy(r => r.Due))
                {
                    var list = day.OrderBy(r => r.Status == TaskStatus.Done).ThenBy(r => r.Id).ToList();
                    ids.AddRange(list.Take(perDay).Select(r => r.Id));
                    if (list.Count > perDay) hidden[day.Key.ToString("yyyy-MM-dd")] = list.Count - perDay;
                }
            }
            var any = Filter(db, me, f with { From = null, To = null }, today).AsNoTracking().Where(t => t.Status != TaskStatus.Done);
            var overdue = any.Where(t => t.DueDate < today);
            if (withLate == true) ids = [.. ids.Union(await overdue.OrderByDescending(t => t.DueDate).Select(t => t.Id).Take(20).ToListAsync(ct))];
            var sunday = WorkCalendar.WeekStart(today).AddDays(6);
            return Results.Ok(new TaskCalendarDto(await WorkEndpoints.ToDtosAsync(db, me, db.Tasks.Where(t => ids.Contains(t.Id)), today, ct, brief: true), hidden,
                await overdue.CountAsync(ct), await any.CountAsync(t => t.DueDate >= today && t.DueDate <= sunday, ct)));
        });
    }
}
