using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

/// <summary>Tasks that come back: which dates, and making the next one when its time comes.</summary>
public static class Repeats
{
    /// <summary>New ones appear in the morning, not at midnight.</summary>
    public static readonly TimeOnly From = new(6, 0);
    public const int MaxLead = 14;

    /// <summary>The first date by the rule after this day.</summary>
    public static DateOnly After(TaskRepeat r, DateOnly day, Func<DateOnly, bool> works)
    {
        if (r.Every == RepeatEvery.Day) return day.AddDays(1);
        if (r.Every == RepeatEvery.Week)
        {
            for (var d = day.AddDays(1); d <= day.AddDays(7); d = d.AddDays(1)) if ((r.Days & WorkCalendar.DayFlag(d.DayOfWeek)) != 0) return d;
            return day.AddDays(7);
        }
        var first = new DateOnly(day.Year, day.Month, 1);
        return In(first) is var now && now > day ? now : In(first.AddMonths(1));

        DateOnly In(DateOnly month)
        {
            var last = month.AddMonths(1).AddDays(-1);
            if (r.MonthDay > 0) return month.AddDays(Math.Min(r.MonthDay, last.Day) - 1);
            for (var d = last; d >= month; d = d.AddDays(-1)) if (works(d)) return d;
            return last;
        }
    }

    /// <summary>A date on a day off moves to the next work day.</summary>
    public static DateOnly WorkDay(DateOnly day, Func<DateOnly, bool> works)
    {
        for (var d = day; d <= day.AddDays(31); d = d.AddDays(1)) if (works(d)) return d;
        return day;
    }

    /// <summary>
    /// What is due to appear today: its date, and the date after it to wait for. Null when it isn't time yet. After a long stop only the
    /// newest one is made, never one for each date that was missed.
    /// </summary>
    public static (DateOnly Due, DateOnly Next)? Ready(TaskRepeat r, DateOnly today, Func<DateOnly, bool> works)
    {
        bool Time(DateOnly d) => WorkDay(d, works).AddDays(-r.LeadDays) <= today;
        if (!Time(r.Next)) return null;
        var date = r.Next;
        while (After(r, date, works) is var next && Time(next)) date = next;
        return (WorkDay(date, works), After(r, date, works));
    }

    /// <summary>Which days are worked, holidays of the whole company and of this person's office included.</summary>
    public static async Task<Func<DateOnly, bool>> WorksAsync(AppDbContext db, Workspace ws, Guid? person, CancellationToken ct)
    {
        var office = await db.Members.AsNoTracking().Where(m => m.Id == person).Select(m => m.OfficeId).FirstOrDefaultAsync(ct);
        var off = (await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && (h.OfficeId == null || h.OfficeId == office)).Select(h => h.Date).ToListAsync(ct)).ToHashSet();
        return d => WorkCalendar.IsWorkDay(ws, d) && !off.Contains(d);
    }

    /// <summary>Later ones look like this task does now.</summary>
    public static async Task CopyAsync(AppDbContext db, TaskRepeat r, TaskItem t, CancellationToken ct)
    {
        (r.ProjectId, r.Title, r.Description, r.Priority, r.AssigneeMemberId, r.EstimateHours) = (t.ProjectId, t.Title, t.Description, t.Priority, t.AssigneeMemberId, t.EstimateHours);
        r.SpanDays = t.StartDate is { } a && t.DueDate is { } b ? b.DayNumber - a.DayNumber : null;
        r.Steps = await db.ChecklistItems.AsNoTracking().Where(c => c.TaskId == t.Id).OrderBy(c => c.SortOrder).Select(c => c.Text).ToArrayAsync(ct);
        r.LabelIds = await db.TaskLabels.AsNoTracking().Where(l => l.TaskId == t.Id).Select(l => l.LabelId).ToArrayAsync(ct);
    }

    /// <summary>Ends a series. The tasks already made stay as ordinary ones. The caller saves.</summary>
    public static async Task StopAsync(AppDbContext db, Guid repeatId, CancellationToken ct)
    {
        foreach (var t in await db.Tasks.IgnoreQueryFilters([.. AppDbContext.AlsoDeleted, .. AppDbContext.AlsoHidden]).Where(t => t.RepeatId == repeatId).ToListAsync(ct)) t.RepeatId = null;
        if (await db.TaskRepeats.FirstOrDefaultAsync(r => r.Id == repeatId, ct) is { } r) db.TaskRepeats.Remove(r);
    }

    /// <summary>Makes what is due in one workspace. Each in its own transaction, so one that fails doesn't hold up the rest.</summary>
    public static async Task MakeAsync(IServiceScopeFactory scopes, Guid workspace, DateOnly today, ILogger log, CancellationToken ct)
    {
        List<Guid> waiting;
        using (var scope = scopes.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(workspace);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var soon = today.AddDays(MaxLead);
            // While a project is archived its repeats wait; when it comes back they go on from there.
            waiting = await db.TaskRepeats.Where(r => r.Next <= soon && db.Projects.Any(p => p.Id == r.ProjectId && p.ArchivedAt == null)).Select(r => r.Id).ToListAsync(ct);
        }
        foreach (var id in waiting)
            try
            {
                using var scope = scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<TenantContext>().Set(workspace);
                await OneAsync(scope.ServiceProvider, workspace, id, today, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogError(ex, "Repeating task {Id} could not be made", id); }
    }

    private static async Task OneAsync(IServiceProvider sp, Guid workspace, Guid id, DateOnly today, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var r = await db.TaskRepeats.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return;
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == workspace, ct);
        if (Ready(r, today, await WorksAsync(db, ws, r.AssigneeMemberId, ct)) is not { } made) return;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Whoever moves the date on makes the task, also with more than one server.
        if (await db.TaskRepeats.Where(x => x.Id == id && x.Next == r.Next).ExecuteUpdateAsync(s => s.SetProperty(x => x.Next, made.Next), ct) == 0) return;
        var p = await db.Projects.FirstAsync(x => x.Id == r.ProjectId, ct);
        // Nobody who left or can't open the project any more.
        var who = r.AssigneeMemberId is { } a && (await ProjectAccess.WhoSeesAsync(db, p.Id, ct)).Contains(a) ? r.AssigneeMemberId : null;
        var t = new TaskItem
        {
            ProjectId = p.Id, Project = p, Number = p.NextTaskNumber++, Title = r.Title, Description = r.Description, Priority = r.Priority, AssigneeMemberId = who, CreatedByMemberId = r.CreatedByMemberId,
            DueDate = made.Due, StartDate = r.SpanDays is { } n ? made.Due.AddDays(-n) : null, EstimateHours = r.EstimateHours, RepeatId = r.Id,
            SortOrder = Numbers.After(await db.Tasks.MaxAsync(x => (double?)x.SortOrder, ct) ?? 0),
            Checklist = [.. r.Steps.Select((s, i) => new ChecklistItem { Text = s, SortOrder = i + 1 })],
        };
        db.Tasks.Add(t);
        foreach (var l in await db.Labels.Where(l => r.LabelIds.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)) db.TaskLabels.Add(new TaskLabel { TaskId = t.Id, LabelId = l });
        if (who is { } to)
        {
            var notify = sp.GetRequiredService<Notifier>();
            await notify.NotifyAsync(to, "assigned", $"Time for {t.Title} again", $"{p.Name} · due {made.Due:ddd d MMM}", $"/tasks/{t.Id}", mail: _ => MailGroups.TaskMail([t], [], notify.App), about: About.This(t), ct: ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
