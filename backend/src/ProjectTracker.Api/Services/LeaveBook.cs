using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;

namespace ProjectTracker.Api.Services;

/// <summary>One allowance of one person in one leave year. Left is empty for leave without a limit.</summary>
public sealed record LeaveBalance(string Kind, string Label, decimal Allowance, decimal Carried, decimal Corrections, decimal Taken, decimal Waiting, decimal? Left);

/// <summary>
/// Leave allowances: gives them, carries them over and says what is left. The allowances of the running year always follow the
/// rules, so changing a rule corrects this year; corrections by hand and days carried over are never touched again.
/// </summary>
public sealed class LeaveBook(AppDbContext db, TimeProvider clock)
{
    public static readonly LeaveKind[] Kinds = Enum.GetValues<LeaveKind>();
    public static string Label(LeaveKind k) => k switch { LeaveKind.Paid => "Paid leave", LeaveKind.Casual => "Casual leave", LeaveKind.Sick => "Sick leave", LeaveKind.CompOff => "Comp-off", _ => "Unpaid leave" };

    /// <summary>Null for work from home: that is not leave.</summary>
    public static LeaveKind? KindOf(LeaveRequest l) => l.Type == LeaveType.WorkFromHome ? null : l.Kind ?? (l.Type == LeaveType.Sick ? LeaveKind.Sick : LeaveKind.Paid);

    public static DateOnly YearOf(LeavePolicy p, DateOnly day) => new(day.Month >= p.YearStartMonth ? day.Year : day.Year - 1, p.YearStartMonth, 1);

    /// <summary>The working days of a request that fall inside a span.</summary>
    public static decimal DaysWithin(Workspace ws, LeaveRequest l, DateOnly from, DateOnly to, IEnumerable<Holiday> holidays, Guid? officeId) =>
        l.StartDate > to || l.EndDate < from ? 0 : LeaveEndpoints.WorkingDays(ws, new LeaveRequest { Type = l.Type, StartDate = l.StartDate < from ? from : l.StartDate, EndDate = l.EndDate > to ? to : l.EndDate }, holidays, officeId);

    /// <summary>What the rule gives one person in the year so far. Someone who joined during the year gets the months from then on, to the nearest half day.</summary>
    public static IEnumerable<(string Key, decimal Days)> Due(LeaveRule r, DateOnly year, DateOnly today, DateOnly? joined)
    {
        if (!r.Active || r.DaysPerYear <= 0 || r.Kind == LeaveKind.Unpaid) yield break;
        var first = joined is { } j && j > year ? (j.Year - year.Year) * 12 + j.Month - year.Month : 0; // months missed
        if (first >= 12) yield break;
        if (!r.Monthly) { yield return ($"{r.Kind}:{year:yyyy-MM}:year", first == 0 ? r.DaysPerYear : Math.Round(r.DaysPerYear * (12 - first) / 12 * 2, MidpointRounding.AwayFromZero) / 2); yield break; }
        for (var m = first; m < 12 && year.AddMonths(m) <= today; m++)
            // Cut from the running total, so twelve months always add up to exactly the year.
            yield return ($"{r.Kind}:{year:yyyy-MM}:{year.AddMonths(m):yyyy-MM}", Math.Round(r.DaysPerYear * (m + 1) / 12, 2) - Math.Round(r.DaysPerYear * m / 12, 2));
    }

    public async Task<LeavePolicy?> PolicyAsync(CancellationToken ct) => await db.Set<LeavePolicy>().AsNoTracking().FirstOrDefaultAsync(ct) is { On: true } p ? p : null;

    /// <summary>Brings this year's allowances up to date. Safe to run any number of times, also at the same moment.</summary>
    public async Task CreditAsync(Workspace ws, CancellationToken ct, bool force = false)
    {
        var today = WorkCalendar.Today(ws, clock);
        if (await db.Set<LeavePolicy>().AsNoTracking().FirstOrDefaultAsync(ct) is not { On: true } policy || !force && policy.CreditedOn >= today) return;
        var own = db.Database.CurrentTransaction is null;
        await using var tx = own ? await db.Database.BeginTransactionAsync(ct) : null;
        // One at a time for a workspace: the second one finds everything in place.
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({"leave:" + ws.Id}, 0))", ct);
        var year = YearOf(policy, today);
        var rules = await db.Set<LeaveRule>().AsNoTracking().ToListAsync(ct);
        var people = await db.Members.AsNoTracking().Where(m => m.Status != MemberStatus.Removed && m.Role != MemberRole.Guest).ToListAsync(ct);
        var lines = await db.Set<LeaveLine>().Where(l => l.Year == year).ToListAsync(ct);
        var last = year.AddYears(-1);
        var before = rules.Any(r => r.Active && r.CarryOver > 0) && await db.Set<LeaveLine>().AnyAsync(l => l.Year == last, ct) ? await LeftAsync(ws, policy, people, last, ct) : [];
        foreach (var m in people)
        {
            var joined = WorkCalendar.LocalDate(ws, m.CreatedAt) is var d && d > policy.StartedOn ? d : (DateOnly?)null;
            var want = rules.SelectMany(r => Due(r, year, today, joined).Select(x => (r.Kind, x.Key, x.Days))).ToList();
            var had = lines.Where(l => l.MemberId == m.Id).ToDictionary(l => l.Key);
            foreach (var old in had.Values.Where(l => l.Reason == LeaveLineKind.Allowance && want.All(w => w.Key != l.Key))) db.Remove(old);
            foreach (var (kind, key, days) in want)
                if (!had.TryGetValue(key, out var line)) db.Add(new LeaveLine { MemberId = m.Id, Kind = kind, Year = year, Key = key, Days = days, Reason = LeaveLineKind.Allowance });
                else if (line.Days != days) line.Days = days;
            foreach (var r in rules.Where(r => r.Active && r.Kind != LeaveKind.Unpaid))
            {
                var key = $"{r.Kind}:{year:yyyy-MM}:carried";
                if (had.ContainsKey(key) || !before.TryGetValue((m.Id, r.Kind), out var left)) continue;
                // Days taken beyond the allowance come along in full; unused ones up to the limit.
                if (Math.Min(left, r.CarryOver) is var carry && carry != 0) db.Add(new LeaveLine { MemberId = m.Id, Kind = r.Kind, Year = year, Key = key, Days = carry, Reason = LeaveLineKind.CarriedOver });
            }
        }
        await db.SaveChangesAsync(ct);
        await db.Set<LeavePolicy>().ExecuteUpdateAsync(s => s.SetProperty(p => p.CreditedOn, today), ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    private async Task<Dictionary<(Guid, LeaveKind), decimal>> LeftAsync(Workspace ws, LeavePolicy policy, IReadOnlyCollection<Member> people, DateOnly year, CancellationToken ct) =>
        (await BalancesAsync(ws, policy, people, year, ct)).SelectMany(p => p.Value.Where(b => b.Left is not null).Select(b => (Key: (p.Key, Enum.Parse<LeaveKind>(b.Kind)), b.Left)))
            .ToDictionary(x => x.Key, x => x.Left!.Value);

    /// <summary>What each of these people has in one leave year. Holidays added later count at once: days are worked out when asked.</summary>
    public async Task<Dictionary<Guid, List<LeaveBalance>>> BalancesAsync(Workspace ws, LeavePolicy policy, IReadOnlyCollection<Member> people, DateOnly year, CancellationToken ct)
    {
        var end = year.AddYears(1).AddDays(-1);
        var ids = people.Select(p => p.Id).ToList();
        var rules = (await db.Set<LeaveRule>().AsNoTracking().ToListAsync(ct)).Where(r => r.Active).OrderBy(r => r.Kind).ToList();
        var lines = (await db.Set<LeaveLine>().AsNoTracking().Where(l => l.Year == year && ids.Contains(l.MemberId)).ToListAsync(ct)).ToLookup(l => (l.MemberId, l.Kind));
        var leave = (await db.LeaveRequests.AsNoTracking().Where(l => ids.Contains(l.MemberId) && l.StartDate <= end && l.EndDate >= year && (l.Status == LeaveStatus.Approved || l.Status == LeaveStatus.Pending)).ToListAsync(ct)).ToLookup(l => (l.MemberId, KindOf(l)));
        var holidays = await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && h.Date >= year && h.Date <= end).ToListAsync(ct);
        return people.ToDictionary(p => p.Id, p => rules.Select(r =>
        {
            var mine = lines[(p.Id, r.Kind)].ToList();
            decimal Sum(LeaveLineKind k) => mine.Where(l => l.Reason == k).Sum(l => l.Days);
            decimal Days(LeaveStatus s) => leave[(p.Id, r.Kind)].Where(l => l.Status == s).Sum(l => DaysWithin(ws, l, year, end, holidays, p.OfficeId));
            var taken = Days(LeaveStatus.Approved);
            return new LeaveBalance(r.Kind.ToString(), Label(r.Kind), Sum(LeaveLineKind.Allowance), Sum(LeaveLineKind.CarriedOver), Sum(LeaveLineKind.Correction), taken, Days(LeaveStatus.Pending),
                r.Kind == LeaveKind.Unpaid ? null : mine.Sum(l => l.Days) - taken);
        }).ToList());
    }
}
