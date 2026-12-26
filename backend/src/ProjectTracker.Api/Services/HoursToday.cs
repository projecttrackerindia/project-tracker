using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

public sealed record TodayItem(Guid TaskId, string Title, string ProjectName, string ProjectColor, decimal Hours);
/// <summary>What today's hours could be. Ask: the working day is nearly over. Key: exactly this suggestion.</summary>
public sealed record TodaySuggestion(DateOnly Date, IReadOnlyList<TodayItem> Items, decimal Logged, decimal Target, bool Ask, Guid Key);
public sealed record TodayEntry(Guid TaskId, decimal Hours);

/// <summary>
/// "Today you worked on these three tasks. Right?" It looks only at what is on the tasks themselves: started, moved, commented on or finished
/// today. Nothing is saved until the person says yes, and they can change every number.
/// </summary>
public sealed class HoursToday(AppDbContext db, TimeProvider clock)
{
    private const int Most = 5;
    /// <summary>How long before the working day ends the question comes.</summary>
    public static readonly TimeSpan Before = TimeSpan.FromMinutes(30);

    /// <summary>One line for a notification. Tasks with the same name also say which project they are in.</summary>
    public static string Words(IReadOnlyList<TodayItem> items)
    {
        static string Short(string s, int n) => s.Length > n ? s[..(n - 1)].TrimEnd() + "…" : s;
        return string.Join(" · ", items.Select(i => $"{Short(i.Title, 40)}{(items.Count(x => x.Title == i.Title) > 1 ? $" ({Short(i.ProjectName, 30)})" : "")} {i.Hours:0.##}h"));
    }

    /// <summary>Null when there is nothing to ask: a day off, a week already sent, enough hours, or no task that was worked on. The caller has set which projects this person sees.</summary>
    public async Task<TodaySuggestion?> LookAsync(Workspace ws, Member m, CancellationToken ct)
    {
        var now = WorkCalendar.LocalNow(ws, clock);
        var today = DateOnly.FromDateTime(now.DateTime);
        if (m.WeeklyHours <= 0 || !WorkCalendar.IsWorkDay(ws, today) || await TimeEndpoints.WeekLockedAsync(db, m.Id, today, ct)) return null;
        if (await db.Holidays.AnyAsync(h => h.IsDayOff && h.Date == today && (h.OfficeId == null || h.OfficeId == m.OfficeId), ct)) return null;
        var leave = await db.LeaveRequests.Where(l => l.MemberId == m.Id && l.Status == LeaveStatus.Approved && l.StartDate <= today && l.EndDate >= today).Select(l => (LeaveType?)l.Type).FirstOrDefaultAsync(ct);
        var target = m.WeeklyHours / Enumerable.Range(0, 7).Count(i => (ws.WorkDays & 1 << i) != 0) * (1 - (leave is { } l ? HoursCalculator.AwayFraction(l) : 0));

        var entries = await db.TimeEntries.AsNoTracking().Where(e => e.MemberId == m.Id && e.Date == today).Select(e => new { e.TaskId, e.Minutes }).ToListAsync(ct);
        var timer = await db.RunningTimers.AsNoTracking().FirstOrDefaultAsync(r => r.MemberId == m.Id, ct);
        // A running timer counts what it has so far; its task is being measured already.
        var logged = (entries.Sum(e => e.Minutes) + (timer is null ? 0 : (decimal)Math.Max(0, (clock.GetUtcNow() - timer.StartedAt).TotalMinutes))) / 60m;
        var quarters = (int)Math.Floor((target - logged) * 4);
        if (quarters < 1) return null;

        var since = new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), now.Offset).ToUniversalTime();
        var known = entries.Where(e => e.TaskId != null).Select(e => e.TaskId!.Value).ToHashSet();
        if (timer is not null) known.Add(timer.TaskId);
        var items = await PickAsync(m.Id, since, since.AddDays(1), known, quarters, ct);
        if (items.Count == 0) return null;
        var end = (await db.Set<WorkHours>().AsNoTracking().FirstOrDefaultAsync(ct) ?? new WorkHours()).End;
        var key = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{today:O}|{string.Join('|', items.Select(i => $"{i.TaskId:N}:{i.Hours:0.00}"))}")).AsSpan(0, 16));
        return new(today, items, Math.Round(logged, 2), Math.Round(target, 2), now.TimeOfDay >= end.ToTimeSpan() - Before, key);
    }

    /// <summary>What this person most likely worked on between these two moments, sharing out the given quarters of an hour.</summary>
    internal async Task<List<TodayItem>> PickAsync(Guid who, DateTimeOffset since, DateTimeOffset until, HashSet<Guid> known, int quarters, CancellationToken ct)
    {
        var tasks = await db.Tasks.AsNoTracking().Include(t => t.Project)
            .Where(t => t.AssigneeMemberId == who && !known.Contains(t.Id) && t.Project!.ArchivedAt == null
                && (t.Status == TaskStatus.InProgress && t.CreatedAt < until || t.Status == TaskStatus.Done && t.CompletedAt >= since && t.CompletedAt < until
                    || db.TaskEvents.Any(e => e.TaskId == t.Id && e.MemberId == who && e.At >= since && e.At < until && e.Field == "status")
                    || db.Comments.Any(c => c.TaskId == t.Id && c.AuthorMemberId == who && c.CreatedAt >= since && c.CreatedAt < until)))
            .Select(t => new { Task = t, Touched = db.TaskEvents.Any(e => e.TaskId == t.Id && e.MemberId == who && e.At >= since && e.At < until) || db.Comments.Any(c => c.TaskId == t.Id && c.AuthorMemberId == who && c.CreatedAt >= since && c.CreatedAt < until) })
            .ToListAsync(ct);
        // Really touched that day comes first; a task that has only been in progress for weeks comes last.
        var pick = tasks.OrderByDescending(x => x.Touched).ThenBy(x => x.Task.DueDate ?? DateOnly.MaxValue).ThenBy(x => x.Task.Id).Take(Math.Min(Most, quarters)).Select(x => x.Task).ToList();
        // Whole quarters of an hour, as even as they go.
        return pick.Select((t, i) => new TodayItem(t.Id, t.Title, t.Project!.Name, t.Project.Color, (quarters / pick.Count + (i < quarters % pick.Count ? 1 : 0)) / 4m)).ToList();
    }

    /// <summary>Saves a day in one go: all of it or nothing. Pressed twice, it is saved once.</summary>
    /// <param name="only">From a notification: only if the suggestion is still exactly the one that was shown there.</param>
    public async Task<IResult> SaveAsync(Workspace ws, Member m, DateOnly date, IReadOnlyList<TodayEntry>? items, Guid? only, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({"hours:" + m.Id}, 0))", ct);
        if (await TimeEndpoints.WeekLockedAsync(db, m.Id, date, ct)) return Results.Problem("This week's timesheet is already sent.", statusCode: 409, title: "SENT");
        if (await LookAsync(ws, m, ct) is not { } now || now.Date != date) return Results.Problem("Today's hours are already saved.", statusCode: 409, title: "SAVED");
        if (only is { } key)
        {
            if (key != now.Key) return Results.Problem("Your day has changed since. Open My work to check the hours.", statusCode: 409, title: "CHANGED");
            items = [.. now.Items.Select(i => new TodayEntry(i.TaskId, i.Hours))];
        }
        items ??= [];
        if (items.Count is 0 or > 20 || items.Select(i => i.TaskId).Distinct().Count() != items.Count) return Refs.Invalid("items", "Pick the tasks you worked on.");
        if (items.Any(i => i.Hours <= 0 || Math.Round(i.Hours * 60) < 1)) return Refs.Invalid("items", "Enter the hours for each task.");
        if (items.Sum(i => i.Hours) + now.Logged > TimeEndpoints.MaxEntryMinutes / 60m) return Refs.Invalid("items", "That is more than 16 hours in one day.");
        var ids = items.Select(i => i.TaskId).ToList();
        var projects = await db.Tasks.Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.ProjectId }).ToDictionaryAsync(t => t.Id, t => t.ProjectId, ct);
        if (projects.Count != ids.Count) return Results.Problem("One of these tasks isn't there any more. Please check again.", statusCode: 409, title: "CHANGED");
        db.TimeEntries.AddRange(items.Select(i => new TimeEntry { MemberId = m.Id, TaskId = i.TaskId, ProjectId = projects[i.TaskId], Date = date, Minutes = (int)Math.Round(i.Hours * 60), Source = TimeSource.Manual }));
        await db.SaveChangesAsync(ct);
        await db.Notifications.Where(n => n.RecipientMemberId == m.Id && n.Kind == "hours" && n.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { hours = items.Sum(i => i.Hours), tasks = items.Count });
    }

    /// <summary>Asks everyone once a work day, shortly before the day ends. Only people who have something to answer.</summary>
    public async Task AskAsync(Workspace ws, TenantContext tenant, Notifier notify, CancellationToken ct)
    {
        var now = WorkCalendar.LocalNow(ws, clock); var today = DateOnly.FromDateTime(now.DateTime);
        if (ws.LastHoursAskDate == today || !WorkCalendar.IsWorkDay(ws, today)) return;
        var end = (await db.Set<WorkHours>().AsNoTracking().FirstOrDefaultAsync(ct) ?? new WorkHours()).End.ToTimeSpan();
        if (now.TimeOfDay < end - Before || now.TimeOfDay >= end + TimeSpan.FromHours(2)) return; // never in the middle of the night after a long stop
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Whoever marks the day first asks, also with more than one API instance.
        if (await db.Workspaces.Where(w => w.Id == ws.Id && (w.LastHoursAskDate == null || w.LastHoursAskDate < today)).ExecuteUpdateAsync(s => s.SetProperty(w => w.LastHoursAskDate, today), ct) == 0) return;
        foreach (var m in await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active && m.Role != MemberRole.Guest && m.WeeklyHours > 0).ToListAsync(ct))
        {
            await Viewer.HideAsync(db, tenant, m, ct);
            if (await LookAsync(ws, m, ct) is not { } s) continue;
            await notify.NotifyAsync(m.Id, "hours", s.Items.Count == 1 ? "Today you worked on 1 task. Right?" : $"Today you worked on {s.Items.Count} tasks. Right?", Words(s.Items), "/my-work?hours=today", about: new(Target: s.Key), ct: ct);
        }
        tenant.Hide([], []);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
