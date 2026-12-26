using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

/// <summary>Dates in the workspace's own time zone (India by default).</summary>
public static class WorkCalendar
{
    /// <summary>Asked for at start-up (Program.cs), so a server without a time zone list refuses to start instead of quietly running 5½ hours behind.</summary>
    public static readonly TimeZoneInfo India = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public static TimeZoneInfo Zone(Workspace ws)
    {
        // One clock per workspace: every "today", week, deadline, report and reminder uses it. India when the name isn't known, never UTC.
        return TimeZoneInfo.TryFindSystemTimeZoneById(ws.TimeZone, out var zone) ? zone : India;
    }

    public static DateTimeOffset LocalNow(Workspace ws, TimeProvider clock) =>
        TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Zone(ws));

    public static DateOnly Today(Workspace ws, TimeProvider clock) => DateOnly.FromDateTime(LocalNow(ws, clock).DateTime);

    public static DateOnly LocalDate(Workspace ws, DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone(ws)).DateTime);

    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static bool IsWorkDay(Workspace ws, DateOnly day) => (ws.WorkDays & DayFlag(day.DayOfWeek)) != 0;

    public static int DayFlag(DayOfWeek d) => 1 << (((int)d + 6) % 7); // Monday = 1 ... Sunday = 64

    /// <summary>A festival look shows on the day itself and from the last working day before it, so people see it while they are at work.</summary>
    public static bool FestivalShows(int workDays, DateOnly festival, IReadOnlySet<DateOnly> daysOff, DateOnly today)
    {
        var first = festival.AddDays(-1);
        for (var i = 0; i < 6 && ((workDays & DayFlag(first.DayOfWeek)) == 0 || daysOff.Contains(first)); i++) first = first.AddDays(-1);
        return first <= today && today <= festival;
    }

    public static IEnumerable<DateOnly> Days(DateOnly from, DateOnly toInclusive)
    {
        for (var d = from; d <= toInclusive; d = d.AddDays(1)) yield return d;
    }
}

public sealed record WeekHours(Guid MemberId, DateOnly WeekStart, decimal Expected, decimal Logged,
    decimal[] PerDay, decimal DaysAway, bool Overtime)
{
    public decimal Utilization => Expected == 0 ? 0 : Math.Round(Logged / Expected, 2);
}

/// <summary>
/// Fair hours: a person's target drops for holidays at their office and approved leave,
/// so 18 hours in a week with two days of leave counts as 75% of 24, not 45% of 40.
/// </summary>
public sealed class HoursCalculator(AppDbContext db)
{
    public static decimal AwayFraction(LeaveType type) => type switch
    {
        LeaveType.Leave or LeaveType.Sick => 1m,
        LeaveType.HalfDay => 0.5m,
        _ => 0m, // working from home is still working
    };

    public async Task<Dictionary<Guid, WeekHours>> WeekAsync(Workspace ws, IReadOnlyCollection<Member> members,
        DateOnly weekStart, CancellationToken ct)
    {
        var weekEnd = weekStart.AddDays(6);
        var ids = members.Select(m => m.Id).ToList();
        var entries = await db.TimeEntries.AsNoTracking()
            .Where(e => ids.Contains(e.MemberId) && e.Date >= weekStart && e.Date <= weekEnd)
            .GroupBy(e => new { e.MemberId, e.Date })
            .Select(g => new { g.Key.MemberId, g.Key.Date, Minutes = g.Sum(x => x.Minutes) })
            .ToListAsync(ct);
        var byMember = entries.ToLookup(e => e.MemberId);
        var holidays = await db.Holidays.AsNoTracking()
            .Where(h => h.IsDayOff && h.Date >= weekStart && h.Date <= weekEnd).ToListAsync(ct);
        var leave = await db.LeaveRequests.AsNoTracking()
            .Where(l => ids.Contains(l.MemberId) && l.Status == LeaveStatus.Approved
                        && l.StartDate <= weekEnd && l.EndDate >= weekStart).ToListAsync(ct);
        var leaveOf = leave.ToLookup(l => l.MemberId);

        var workDays = WorkCalendar.Days(weekStart, weekEnd).Where(d => WorkCalendar.IsWorkDay(ws, d)).ToList();
        var result = new Dictionary<Guid, WeekHours>();
        foreach (var m in members)
        {
            var perDay = new decimal[7];
            foreach (var e in byMember[m.Id])
                perDay[e.Date.DayNumber - weekStart.DayNumber] = Math.Round(e.Minutes / 60m, 2);

            // The week somebody joins, the days before that aren't theirs to fill.
            var joined = WorkCalendar.LocalDate(ws, m.CreatedAt);
            decimal away = 0, before = 0;
            foreach (var day in workDays)
            {
                if (holidays.Any(h => h.Date == day && (h.OfficeId == null || h.OfficeId == m.OfficeId))) { away += 1; continue; }
                var l = leaveOf[m.Id].FirstOrDefault(l => l.StartDate <= day && l.EndDate >= day);
                var off = l is null ? 0 : AwayFraction(l.Type);
                away += off;
                if (day < joined && joined <= weekEnd) before += 1 - off;
            }

            var perDayTarget = workDays.Count == 0 ? 0 : m.WeeklyHours / workDays.Count;
            var whole = Math.Round(Math.Max(0, workDays.Count - away) * perDayTarget, 1);
            var expected = Math.Round(Math.Max(0, workDays.Count - away - before) * perDayTarget, 1);
            var logged = perDay.Sum();
            var overtimeLine = m.WeeklyHours == 0 ? ws.OvertimeThresholdHours
                : ws.OvertimeThresholdHours * (whole / m.WeeklyHours);
            result[m.Id] = new WeekHours(m.Id, weekStart, expected, logged, perDay, away, logged > overtimeLine);
        }
        return result;
    }
}

/// <summary>Who approves a person's leave and timesheets, following the org chart.</summary>
public sealed class ApprovalRouter(AppDbContext db, TimeProvider clock)
{
    public async Task<Member> ApproverForAsync(Member requester, Workspace ws, CancellationToken ct)
    {
        var members = await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
        var today = WorkCalendar.Today(ws, clock);
        var awayIds = await db.LeaveRequests.AsNoTracking()
            .Where(l => l.Status == LeaveStatus.Approved && l.StartDate <= today && l.EndDate >= today
                        && l.Type != LeaveType.WorkFromHome)
            .Select(l => l.MemberId).ToListAsync(ct);

        Member? Find(Guid? id) => id is null ? null : members.FirstOrDefault(m => m.Id == id);
        var visited = new HashSet<Guid> { requester.Id };
        var candidate = Find(requester.ReportsToMemberId);
        if (candidate is { Role: MemberRole.Guest }) candidate = null;
        while (candidate is not null && visited.Add(candidate.Id))
        {
            if (!awayIds.Contains(candidate.Id)) return candidate;
            // Manager is away: their backup, otherwise their own manager.
            var backup = Find(candidate.BackupApproverMemberId);
            if (backup is not null && backup.Id != requester.Id && !awayIds.Contains(backup.Id)) return backup;
            candidate = Find(candidate.ReportsToMemberId);
        }
        // No manager in the chart: the owner, then any admin. An owner with no one above approves their own.
        return members.Where(m => m.Id != requester.Id && m.Role >= MemberRole.Admin)
                   .OrderByDescending(m => m.Role).FirstOrDefault()
               // The owner hasn't signed in yet: it waits for them, instead of people approving their own.
               ?? (requester.Role == MemberRole.Owner ? null : await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Invited && m.Role == MemberRole.Owner).FirstOrDefaultAsync(ct))
               ?? requester;
    }

    /// <summary>
    /// People above in the reporting line, whoever stands in for one of them while they are away, and roles that may approve for
    /// everyone. Never oneself (except the owner, who has no one above). <paramref name="permission"/> is timesheets or leave.
    /// </summary>
    public async Task<bool> CanApproveAsync(Member approver, Member requester, string permission, CancellationToken ct)
    {
        if (approver.Id == requester.Id) return requester.Role == MemberRole.Owner;
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == approver.WorkspaceId, ct);
        return CanApprove(ws, approver, await db.Members.AsNoTracking().ToListAsync(ct), permission).Contains(requester.Id);
    }

    /// <summary>The same rule for a whole workspace at once: everyone this person may approve, never themselves.</summary>
    public static HashSet<Guid> CanApprove(Workspace ws, Member approver, IReadOnlyCollection<Member> all, string permission)
    {
        var ids = Perm.Has(ws, approver.Role, permission) ? all.Select(m => m.Id).ToHashSet() : OrgChart.Line(all, approver);
        ids.Remove(approver.Id);
        return ids;
    }
}

public static class OrgChart
{
    /// <summary>True when <paramref name="managerId"/> is anywhere above <paramref name="person"/> in the reporting line.</summary>
    public static async Task<bool> IsAboveAsync(AppDbContext db, Guid managerId, Member person, CancellationToken ct)
    {
        var map = await db.Members.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.ReportsToMemberId, ct);
        var seen = new HashSet<Guid>();
        var cur = person.ReportsToMemberId;
        while (cur is { } id && seen.Add(id))
        {
            if (id == managerId) return true;
            cur = map.GetValueOrDefault(id);
        }
        return false;
    }

    /// <summary>Everyone below a manager, directly or indirectly.</summary>
    public static HashSet<Guid> Below(IEnumerable<Member> members, Guid managerId)
    {
        var under = members.Where(m => m.ReportsToMemberId != null).ToLookup(m => m.ReportsToMemberId!.Value);
        var result = new HashSet<Guid>();
        var queue = new Queue<Guid>([managerId]);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var m in under[id].Where(m => result.Add(m.Id))) queue.Enqueue(m.Id);
        }
        return result;
    }

    /// <summary>
    /// The people someone manages today: everyone below them at any depth, and everyone below a manager who is away and named them
    /// as backup. Guests manage no one.
    /// </summary>
    public static HashSet<Guid> Line(IEnumerable<Member> members, Member viewer)
    {
        if (viewer.Role == MemberRole.Guest) return [];
        var list = members as IReadOnlyCollection<Member> ?? members.ToList();
        var ids = Below(list, viewer.Id);
        foreach (var away in viewer.StandsInFor) ids.UnionWith(Below(list, away));
        ids.Remove(viewer.Id);
        return ids;
    }

    /// <summary>Rejects a reporting line that would loop back on itself.</summary>
    public static bool WouldLoop(IEnumerable<Member> members, Guid personId, Guid? newManagerId) =>
        newManagerId is { } mgr && (mgr == personId || Below(members, personId).Contains(mgr));
}

/// <summary>Who may see whose hours. Everyone always sees their own.</summary>
public static class HoursPrivacy
{
    public static bool CanSee(Workspace ws, Member viewer, Member target, IEnumerable<Member> all) =>
        viewer.Id == target.Id
        || Perm.Has(ws, viewer.Role, Perm.SeeHours)
        || ws.HoursVisibility != HoursVisibility.AdminsOnly && OrgChart.Line(all, viewer).Contains(target.Id);

    /// <summary>Everyone whose hours this person may see, themselves included.</summary>
    public static HashSet<Guid> Visible(Workspace ws, Member viewer, IReadOnlyCollection<Member> all)
    {
        if (Perm.Has(ws, viewer.Role, Perm.SeeHours)) return all.Select(m => m.Id).ToHashSet();
        var ids = ws.HoursVisibility != HoursVisibility.AdminsOnly ? OrgChart.Line(all, viewer) : [];
        ids.Add(viewer.Id);
        return ids;
    }
}

public sealed record Festival(string Key, string Name, string[] StateCodes, string Background, string Pattern,
    string[] Garland, string Accent, string Greeting);

/// <summary>Festival themes change only the dark header and greeting. Status colours never change.</summary>
public static class FestivalCatalog
{
    public static readonly Festival[] All =
    [
        new("diwali", "Diwali", [], "#17110A", "rgba(255,176,32,0.16)", ["#FF9F1C", "#FFD23F", "#FF9F1C", "#E8457A"], "#FFB020", "Happy Diwali"),
        new("holi", "Holi", [], "#14101A", "rgba(255,77,157,0.16)", ["#FF4D9D", "#3DA5FF", "#FFD23F", "#7FB800"], "#FF4D9D", "Happy Holi"),
        new("onam", "Onam", ["KL"], "#0F1A12", "rgba(155,215,112,0.14)", ["#FFD23F", "#FF8A3D", "#9BD770"], "#FFD23F", "Happy Onam"),
        new("pongal", "Pongal", ["TN", "PY"], "#16120A", "rgba(255,200,60,0.15)", ["#FFC83C", "#7FB800", "#C1440E"], "#FFC83C", "Happy Pongal"),
        new("ganesh", "Ganesh Chaturthi", ["MH", "GA", "KA", "TS", "AP"], "#1A0F0A", "rgba(255,107,53,0.15)", ["#FF6B35", "#FFD23F", "#C1121F"], "#FF6B35", "Ganpati Bappa Morya"),
        new("ugadi", "Ugadi", ["KA", "AP", "TS"], "#0F160A", "rgba(127,184,0,0.15)", ["#7FB800", "#FFB400", "#F25C54"], "#FFB400", "Happy Ugadi"),
        new("durga", "Durga Puja", ["WB", "AS", "TR", "OD"], "#1A0A0C", "rgba(214,40,40,0.15)", ["#D62828", "#FFD23F", "#FFFFFF"], "#FFD23F", "Shubho Durga Puja"),
        new("bihu", "Bihu", ["AS"], "#0F140A", "rgba(193,68,14,0.15)", ["#C1440E", "#FFD23F", "#2E8B57"], "#FFD23F", "Happy Bihu"),
        new("eid", "Eid", [], "#0A1410", "rgba(46,139,87,0.16)", ["#2E8B57", "#FFD23F", "#FFFFFF"], "#9BD770", "Eid Mubarak"),
        new("christmas", "Christmas", [], "#0A140E", "rgba(214,40,40,0.14)", ["#1F8A4C", "#D62828", "#FFFFFF"], "#D62828", "Merry Christmas"),
    ];

    public static Festival? Find(string? key) => All.FirstOrDefault(f => f.Key == key);
}
