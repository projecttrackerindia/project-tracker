using System.Net;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Services;

public sealed record PersonWeek(Guid MemberId, string Name, decimal Hours, decimal Expected, int Done, int Late, bool Overtime, string Timesheet);
public sealed record DueItem(string Title, string Person, DateOnly Due);
public sealed record WeeklyReport(Guid WorkspaceId, string WorkspaceName, DateOnly WeekStart, decimal Hours, decimal Capacity,
    int Done, int DoneLastWeek, int Late, int DueNextWeek, IReadOnlyList<PersonWeek> People, IReadOnlyList<DueItem> NextWeek,
    IReadOnlyList<string> Summary);

/// <summary>Builds the Friday report and the short plain-language summary used on Home and in the email.</summary>
public sealed class WeeklyReportService(AppDbContext db, HoursCalculator hours)
{
    /// <param name="known">The active people with their users and hours of that week, when the caller already has them.</param>
    public async Task<WeeklyReport> BuildAsync(Workspace ws, DateOnly weekStart, DateOnly today, CancellationToken ct, (List<Member> People, Dictionary<Guid, WeekHours> Week)? known = null)
    {
        var members = known?.People ?? await db.Members.AsNoTracking().Include(m => m.User).Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
        var week = known?.Week ?? await hours.WeekAsync(ws, members, weekStart, ct);
        var from = new DateTimeOffset(weekStart.ToDateTime(TimeOnly.MinValue), WorkCalendar.Zone(ws).GetUtcOffset(DateTime.UtcNow)).ToUniversalTime();
        var to = from.AddDays(7); var before = from.AddDays(-7);
        // Counted in the database: a workspace can have many thousands of tasks.
        var tasks = db.Tasks.AsNoTracking().Where(t => t.Project!.ArchivedAt == null);
        var open = tasks.Where(t => t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled);
        var done = await tasks.Where(t => t.AssigneeMemberId != null && t.CompletedAt >= from && t.CompletedAt < to).GroupBy(t => t.AssigneeMemberId!.Value).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var late = await open.Where(t => t.AssigneeMemberId != null && t.Status != TaskStatus.Waiting && t.DueDate < today).GroupBy(t => t.AssigneeMemberId!.Value).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var sheets = await db.Timesheets.AsNoTracking().Where(s => s.WeekStart == weekStart).ToDictionaryAsync(s => s.MemberId, ct);

        var people = members.Select(m =>
        {
            var w = week[m.Id];
            return new PersonWeek(m.Id, m.User!.Name, w.Logged, w.Expected,
                done.GetValueOrDefault(m.Id), late.GetValueOrDefault(m.Id), w.Overtime, (sheets.GetValueOrDefault(m.Id)?.Status ?? TimesheetStatus.Draft).ToString());
        }).OrderByDescending(p => p.Hours).ToList();

        DateOnly nextStart = weekStart.AddDays(7), nextEnd = weekStart.AddDays(13);
        var next = open.Where(t => t.DueDate >= nextStart && t.DueDate <= nextEnd);
        var nextWeek = (await next.OrderBy(t => t.DueDate).ThenBy(t => t.SortOrder).Take(8).Select(t => new { t.Title, t.AssigneeMemberId, Due = t.DueDate!.Value }).ToListAsync(ct))
            .ToList();
        // Also people who were added but haven't signed in yet: the work is theirs all the same.
        var ids = nextWeek.Where(t => t.AssigneeMemberId != null).Select(t => t.AssigneeMemberId!.Value).Distinct().ToList();
        var names = await db.Members.AsNoTracking().Where(m => ids.Contains(m.Id)).Select(m => new { m.Id, m.User!.Name }).ToDictionaryAsync(m => m.Id, m => m.Name, ct);
        var coming = nextWeek.Select(t => new DueItem(t.Title, t.AssigneeMemberId is { } a && names.TryGetValue(a, out var n) ? n : "Unassigned", t.Due)).ToList();
        var lateProjects = await db.Projects.Where(p => p.ArchivedAt == null && p.EndDate < today && (open.Any(t => t.ProjectId == p.Id) || !tasks.Any(t => t.ProjectId == p.Id))).OrderBy(p => p.EndDate).Select(p => p.Name).ToListAsync(ct);
        var report = new WeeklyReport(ws.Id, ws.Name, weekStart, people.Sum(p => p.Hours), people.Sum(p => p.Expected),
            // Every task counts, also the ones nobody has yet or whose person hasn't joined. The same numbers as Home and Tasks.
            await tasks.CountAsync(t => t.CompletedAt >= from && t.CompletedAt < to, ct), await tasks.CountAsync(t => t.CompletedAt >= before && t.CompletedAt < from, ct), await open.CountAsync(t => t.Status != TaskStatus.Waiting && t.DueDate < today, ct),
            await next.CountAsync(ct), people, coming, []);
        return report with { Summary = Summarize(report, lateProjects) };
    }

    private const string MissingSuffix = " sent yet.";
    public const string OvertimeSuffix = " worked more than the overtime line.";

    /// <summary>
    /// The report as one viewer may see it under the workspace's hours-privacy setting: only people they may see,
    /// hours totals from those people, and no one else's name in the overtime sentence. Task counts stay workspace-wide.
    /// </summary>
    public static WeeklyReport Restrict(WeeklyReport r, IReadOnlySet<Guid> visible)
    {
        if (r.People.All(p => visible.Contains(p.MemberId))) return r;
        var people = r.People.Where(p => visible.Contains(p.MemberId)).ToList();
        var summary = r.Summary.Where(l => !l.EndsWith(OvertimeSuffix) && !l.EndsWith(MissingSuffix)).ToList();
        var over = people.Where(p => p.Overtime).ToList();
        if (over.Count > 0) summary.Insert(Math.Min(2, summary.Count), OvertimeLine(over));
        // Someone who sees only themselves isn't told how others are doing.
        if (people.Count > 1 && MissingLine(people) is { } missing) summary.Add(missing);
        return r with { People = people, Hours = people.Sum(p => p.Hours), Capacity = people.Sum(p => p.Expected), Summary = summary };
    }

    private static string? MissingLine(IReadOnlyCollection<PersonWeek> people) =>
        people.Count(p => p.Timesheet is "Draft" or "Returned") is > 0 and var n ? $"{n} timesheet{(n == 1 ? " isn't" : "s aren't")}{MissingSuffix}" : null;

    private static string OvertimeLine(IReadOnlyCollection<PersonWeek> over) =>
        string.Join(", ", over.Take(5).Select(p => $"{p.Name.Split(' ')[0]} ({p.Hours:0.##}h)")) + (over.Count > 5 ? $" and {over.Count - 5} more" : "") + OvertimeSuffix;

    /// <summary>Plain, rule-based sentences: what went well and what needs attention.</summary>
    public static List<string> Summarize(WeeklyReport r, IReadOnlyList<string> lateProjects)
    {
        var lines = new List<string>();
        var diff = r.Done - r.DoneLastWeek;
        lines.Add(diff > 0 ? $"{r.Done} tasks done, {diff} more than last week." : diff < 0 ? $"{r.Done} tasks done, {-diff} fewer than last week." : $"{r.Done} tasks done, the same as last week.");
        if (lateProjects.Count > 0) lines.Add($"{(lateProjects.Count > 2 ? $"{lateProjects[0]}, {lateProjects[1]} and {lateProjects.Count - 2} more" : string.Join(" and ", lateProjects))} {(lateProjects.Count == 1 ? "is" : "are")} past the end date.");
        var over = r.People.Where(p => p.Overtime).ToList();
        if (over.Count > 0) lines.Add(OvertimeLine(over));
        if (MissingLine(r.People) is { } missing) lines.Add(missing);
        return lines;
    }

    public static string RenderHtml(WeeklyReport r, string appUrl)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        const string font = "font-family:'Segoe UI',Arial,Helvetica,sans-serif;";
        static string Tile(string color, string number, string label) =>
            $"""<td width="25%" valign="top" style="padding:0 3px"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="{color}" style="background-color:{color};border-radius:12px"><tr><td class="pt-num" style="{font}padding:14px 12px 0 12px;font-size:24px;line-height:28px;font-weight:bold;color:#111111">{E(number)}</td></tr><tr><td style="{font}padding:2px 12px 14px 12px;font-size:12px;line-height:16px;color:#111111">{E(label)}</td></tr></table></td>""";
        static string Cell(string text, bool number = false, string style = "", string css = "pt-ink") =>
            $"""<td class="{css} pt-cell"{(number ? " align=\"right\"" : "")} style="{font}padding:10px 6px;border-bottom:1px solid #E4E4E0;font-size:14px;line-height:20px;color:#111111;{style}">{E(text)}</td>""";
        static string Head(string text, bool number = false) =>
            $"""<th class="pt-soft pt-cell" align="{(number ? "right" : "left")}" style="{font}padding:0 6px 6px 6px;border-bottom:1px solid #111111;font-size:12px;line-height:16px;font-weight:normal;color:#5C5C5C">{E(text)}</th>""";
        static string Heading(string text) => EmailTemplates.Heading(text);
        static string Table(string rows) => EmailTemplates.Row($"""<table width="100%" cellpadding="0" cellspacing="0" border="0">{rows}</table>""");

        // A very long table is cut off by mail readers, so the email shows the first 60 and the page has everyone.
        var people = string.Concat(r.People.Take(60).Select(p => $"<tr>{Cell(p.Name)}{Cell($"{p.Hours:0.##}", true, p.Overtime ? "color:#B3261E;font-weight:bold;" : "", p.Overtime ? "pt-bad" : "pt-ink")}{Cell(p.Done.ToString(), true)}{Cell(p.Late.ToString(), true, p.Late > 0 ? "color:#B3261E;font-weight:bold;" : "", p.Late > 0 ? "pt-bad" : "pt-ink")}</tr>"));
        if (r.People.Count > 60) people += $"<tr>{Cell($"{r.People.Count - 60} more in the full report", false, "color:#5C5C5C;", "pt-soft")}{Cell("")}{Cell("")}{Cell("")}</tr>";
        var due = string.Concat(r.NextWeek.Select(d => $"<tr>{Cell(d.Title)}{Cell(d.Person, false, "color:#5C5C5C;", "pt-soft")}{Cell($"{d.Due:ddd d MMM}", true)}</tr>"));
        var title = r.Late > 0 || r.People.Any(p => p.Overtime) ? "A busy week. A few things to fix." : "A good week.";
        var summary = string.Join(" ", r.Summary);
        return EmailTemplates.Shell("Weekly report", EmailTemplates.Mint, "chart", title, summary,
            EmailTemplates.Row($"{E(r.WorkspaceName)} &middot; {r.WeekStart:d MMM} to {r.WeekStart.AddDays(6):d MMM}", style: "font-size:14px;color:#5C5C5C;", css: "pt-soft") +
            EmailTemplates.Row($"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"><tr>{Tile("#CDBEFF", $"{r.Hours:0.##}h", "logged")}{Tile("#8DE5BE", r.Done.ToString(), "tasks done")}{Tile("#FF8A65", r.Late.ToString(), "overdue")}{Tile("#FFD54A", r.DueNextWeek.ToString(), "due next")}</tr></table>""", "0 29px 20px 29px") +
            EmailTemplates.Paragraph(summary) +
            Heading("People") + Table($"<tr>{Head("Person")}{Head("Hours", true)}{Head("Done", true)}{Head("Late", true)}</tr>{people}") +
            Heading("Due next week") + (due.Length == 0 ? EmailTemplates.Paragraph("Nothing is due.") : Table(due)) +
            EmailTemplates.Button("Open the full report", appUrl + "/report"),
            "You get this every week as part of this workspace. An admin chooses the day under Settings.");
    }
}

/// <summary>Every minute: sends the Friday report and timesheet reminders when each workspace's local time comes round.</summary>
public sealed class SchedulerWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SchedulerWorker> log, IConfiguration config) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await RunOnceAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "Scheduler round failed"); }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        List<Guid> ids;
        using (var scope = scopes.CreateScope())
            ids = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Workspaces.AsNoTracking().Where(w => w.SuspendedAt == null).Select(w => w.Id).ToListAsync(ct);

        foreach (var id in ids)
            // One workspace in trouble must not keep the others from their reports and reminders.
            try { await WorkspaceAsync(id, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogError(ex, "Scheduler failed for workspace {Ws}", id); }
    }

    private async Task WorkspaceAsync(Guid id, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<TenantContext>().Set(id);
        var db = sp.GetRequiredService<AppDbContext>();
        var ws = await db.Workspaces.FirstAsync(w => w.Id == id, ct);
        var now = WorkCalendar.LocalNow(ws, clock);
        var today = DateOnly.FromDateTime(now.DateTime);
        var weekStart = WorkCalendar.WeekStart(today);
        var time = TimeOnly.FromDateTime(now.DateTime);

        if (ws.WeeklyReportEnabled && today.DayOfWeek == ws.WeeklyReportDay && time >= ws.WeeklyReportTime && ws.LastWeeklyReportWeek != weekStart)
            await SendWeeklyAsync(sp, db, ws, weekStart, today, ct);

        if (today.DayOfWeek == ws.TimesheetDueDay && time >= ws.TimesheetDueTime.AddHours(-2) && time < ws.TimesheetDueTime)
            await RemindTimesheetsAsync(sp, db, ws, weekStart, ct);

        // Mornings only: after a long stop, yesterday's list isn't sent at night.
        if (time >= DigestTime && time < DigestTime.AddHours(4) && ws.LastDigestDate != today && WorkCalendar.IsWorkDay(ws, today))
            await SendDigestsAsync(sp, db, ws, today, ct);
        if (time >= DigestTime && time < DigestTime.AddHours(9) && WorkCalendar.IsWorkDay(ws, today)) await RemindInvitedAsync(sp, db, ws, ct);
        await sp.GetRequiredService<HoursToday>().AskAsync(ws, sp.GetRequiredService<TenantContext>(), sp.GetRequiredService<Notifier>(), ct);
        if (time >= Repeats.From) await Repeats.MakeAsync(scopes, id, today, log, ct);
    }

    private static readonly TimeOnly DigestTime = new(8, 30);

    /// <summary>One list a person each work day: what is late, due today, and due up to the next work day. Nobody who is off, and never an empty one.</summary>
    private static async Task SendDigestsAsync(IServiceProvider sp, AppDbContext db, Workspace ws, DateOnly today, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Whoever marks the day first sends, also with more than one API instance.
        if (await db.Workspaces.Where(w => w.Id == ws.Id && (w.LastDigestDate == null || w.LastDigestDate < today)).ExecuteUpdateAsync(s => s.SetProperty(w => w.LastDigestDate, today), ct) == 0) return;
        var app = sp.GetRequiredService<EmailLinks>().App;
        var outbox = sp.GetRequiredService<EmailOutbox>();
        var next = today.AddDays(1);
        while (!WorkCalendar.IsWorkDay(ws, next)) next = next.AddDays(1);
        var tasks = await db.Tasks.AsNoTracking().Include(t => t.Project!.Members)
            .Where(t => t.AssigneeMemberId != null && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.Status != TaskStatus.Waiting && t.DueDate <= next && t.Project!.ArchivedAt == null)
            .OrderBy(t => t.DueDate).ThenByDescending(t => t.Priority).ToListAsync(ct);
        var ids = tasks.Select(t => t.AssigneeMemberId!.Value).Distinct().ToList();
        var off = await db.Holidays.AsNoTracking().Where(h => h.IsDayOff && h.Date == today).Select(h => h.OfficeId).ToListAsync(ct);
        var away = await db.LeaveRequests.AsNoTracking().Where(l => l.Status == LeaveStatus.Approved && (l.Type == LeaveType.Leave || l.Type == LeaveType.Sick) && l.StartDate <= today && l.EndDate >= today).Select(l => l.MemberId).ToListAsync(ct);
        var everyone = await db.Members.AsNoTracking().ToListAsync(ct);
        foreach (var m in await db.Members.AsNoTracking().Include(m => m.User).Where(m => ids.Contains(m.Id) && m.Status == MemberStatus.Active).ToListAsync(ct))
        {
            if (m.EmailOff.HasFlag(EmailTopic.Digest) || away.Contains(m.Id) || off.Any(o => o == null || o == m.OfficeId)) continue;
            // Someone who can't open a project any more doesn't read about it here.
            var mine = ProjectAccess.Seen(m, tasks.Where(t => t.AssigneeMemberId == m.Id), everyone);
            if (mine.Count == 0) continue;
            DigestSection Part(string heading, string color, IEnumerable<TaskItem> list, int show)
            {
                var all = list.ToList();
                return new(heading, color, [.. all.Take(show).Select(t => MailGroups.Line(t, app))], Math.Max(0, all.Count - show));
            }
            var parts = new[]
            {
                Part("Late", EmailTemplates.Coral, mine.Where(t => t.DueDate < today), 5), Part("Due today", EmailTemplates.Yellow, mine.Where(t => t.DueDate == today), 8),
                Part(next == today.AddDays(1) ? "Due tomorrow" : $"Due by {next:dddd}", EmailTemplates.Lavender, mine.Where(t => t.DueDate > today), 8),
            }.Where(s => s.Tasks.Count > 0).ToList();
            var (subject, html) = EmailTemplates.Digest(m.User!.Name.Split(' ')[0], today, parts, app);
            outbox.Queue(m, new Mail(EmailTopic.Digest, subject, html));
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>One reminder, three days after an invitation nobody used. Invitations from before this existed have no date and get none.</summary>
    private static async Task RemindInvitedAsync(IServiceProvider sp, AppDbContext db, Workspace ws, CancellationToken ct)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow, due = now.AddDays(-3), old = now.AddDays(-14);
        var waiting = await db.Members.Include(m => m.User).Where(m => m.Status == MemberStatus.Invited && m.InviteRemindedAt == null && m.InvitedAt <= due && m.InvitedAt > old).Take(50).ToListAsync(ct);
        if (waiting.Count == 0) return;
        var links = sp.GetRequiredService<EmailLinks>();
        var outbox = sp.GetRequiredService<EmailOutbox>();
        foreach (var m in waiting)
        {
            // Claimed one by one, so two API instances can't both remind the same person.
            if (await db.Members.Where(x => x.Id == m.Id && x.InviteRemindedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.InviteRemindedAt, now), ct) == 0) continue;
            var inviter = await db.Members.Where(x => x.Id == m.InvitedByMemberId && x.Status == MemberStatus.Active).Select(x => x.User!.Name).FirstOrDefaultAsync(ct) ?? "Your team";
            var (subject, html) = EmailTemplates.Invitation(inviter, ws.Name, m.Role.ToString(), m.User!.Email, links.Invitation(m.Id, m.User.Email), reminder: true);
            outbox.Queue(m.User.Email, subject, html);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task SendWeeklyAsync(IServiceProvider sp, AppDbContext db, Workspace ws, DateOnly weekStart, DateOnly today, CancellationToken ct)
    {
        var report = await sp.GetRequiredService<WeeklyReportService>().BuildAsync(ws, weekStart, today, ct);
        var html = WeeklyReportService.RenderHtml(report, config["App:PublicUrl"] ?? "http://localhost:5173");
        var outbox = sp.GetRequiredService<EmailOutbox>();
        var recipients = await db.Members.AsNoTracking().Include(m => m.User).Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
        var appUrl = config["App:PublicUrl"] ?? "http://localhost:5173";
        var tenant = sp.GetRequiredService<TenantContext>();
        var everything = report;
        foreach (var m in recipients)
        {
            // Someone kept out of a team-only project gets a report that was counted without it.
            await Viewer.HideAsync(db, tenant, m, ct);
            report = tenant.HiddenProjects.Length == 0 ? everything : await sp.GetRequiredService<WeeklyReportService>().BuildAsync(ws, weekStart, today, ct);
            // Never more than the hours-privacy setting lets this person see, whatever the report audience says.
            var visible = HoursPrivacy.Visible(ws, m, recipients);
            var wantsTeam = Perm.Has(ws, m.Role, Perm.SeeReport) && (ws.WeeklyReportAudience == ReportAudience.Everyone || m.Role >= MemberRole.Lead);
            var seesAll = visible.Count == recipients.Count && tenant.HiddenProjects.Length == 0;
            if (m.EmailOff.HasFlag(EmailTopic.Weekly)) continue;
            if (wantsTeam && seesAll) outbox.Queue(m, new Mail(EmailTopic.Weekly, $"{ws.Name} this week: {report.Hours:0.##}h logged, {report.Done} done, {report.Late} late", html));
            else
            {
                var mine = WeeklyReportService.Restrict(report, wantsTeam ? visible : new HashSet<Guid> { m.Id });
                outbox.Queue(m, new Mail(EmailTopic.Weekly, wantsTeam ? $"Weekly report for your team in {ws.Name}" : $"Your week in {ws.Name}", WeeklyReportService.RenderHtml(mine, appUrl)));
            }
        }
        tenant.Hide([], []);
        ws.LastWeeklyReportWeek = weekStart;
        await db.SaveChangesAsync(ct);
        log.LogInformation("Weekly report queued for workspace {Ws}", ws.Id);
    }

    private static async Task RemindTimesheetsAsync(IServiceProvider sp, AppDbContext db, Workspace ws, DateOnly weekStart, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow.AddHours(-12);
        var link = TimeEndpoints.ReminderLink(weekStart); // a reminder about last week doesn't count
        var sent = await db.Notifications.Where(n => n.Kind == "timesheet-reminder" && n.CreatedAt > since && (n.Link == "/my-work" || n.Link == TimeEndpoints.WeekCard || n.Link == link)).Select(n => n.RecipientMemberId).ToListAsync(ct);
        var done = await db.Timesheets.Where(t => t.WeekStart == weekStart && (t.Status == TimesheetStatus.Submitted || t.Status == TimesheetStatus.Approved))
            .Select(t => t.MemberId).ToListAsync(ct);
        var due = await db.Members.Where(m => m.Status == MemberStatus.Active && !done.Contains(m.Id) && !sent.Contains(m.Id) && m.WeeklyHours > 0).ToListAsync(ct);
        var notify = sp.GetRequiredService<Notifier>();
        var whatsapp = sp.GetRequiredService<IWhatsAppSender>();
        var week = await sp.GetRequiredService<HoursCalculator>().WeekAsync(ws, due, weekStart, ct);
        foreach (var m in due)
        {
            var w = week[m.Id];
            await notify.NotifyAsync(m.Id, "timesheet-reminder", $"Your timesheet is due at {ws.TimesheetDueTime:h:mm tt}", w.Expected > 0 ? $"{w.Logged:0.##}h of {w.Expected:0.##}h saved. Check your week and send it." : "Check your week and send it.", TimeEndpoints.WeekCard, email: true, ct: ct);
            if (m.WhatsAppOptIn && m.Phone is { } phone)
                try { await whatsapp.SendTemplateAsync(phone, "timesheet_reminder", [ws.TimesheetDueTime.ToString("h:mm tt")], ct); }
                catch { /* WhatsApp is best effort; the in-app reminder is already there */ }
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Data retention (DPDP Act: keep personal data only as long as needed). Runs once a day:
/// sign-in codes after 1 day, expired or revoked sessions after 7 days, delivered emails after 30 days,
/// deleted tasks after 30 days, read notifications and closed chat reports after 90 days, audit entries and assistant usage counts after 1 year.
/// </summary>
public sealed class RetentionWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<RetentionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try { await RunOnceAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "Retention round failed"); }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var n = 0;
        n += await db.LoginCodes.IgnoreQueryFilters().Where(c => c.ExpiresAt < now.AddDays(-1)).ExecuteDeleteAsync(ct);
        n += await db.RefreshTokens.IgnoreQueryFilters().Where(t => t.ExpiresAt < now.AddDays(-7) || (t.RevokedAt != null && t.RevokedAt < now.AddDays(-7))).ExecuteDeleteAsync(ct);
        var over = DateTimeOffset.UtcNow.AddDays(-7); // sign-ins go by the server's own clock everywhere, like the tokens they give out
        n += await db.SignInSessions.Where(s => s.EndsAt < over || s.RevokedAt < over).ExecuteDeleteAsync(ct);
        n += await db.Set<OwnerSession>().Where(x => x.ExpiresAt < over || x.RevokedAt < over).ExecuteDeleteAsync(ct);
        n += await db.SignInTickets.Where(t => t.ExpiresAt < now).ExecuteDeleteAsync(ct);
        n += await db.KnownBrowsers.Where(b => b.LastUsedAt < now.AddDays(-365)).ExecuteDeleteAsync(ct);
        n += await db.SecondSteps.Where(s => s.ConfirmedAt == null && s.CreatedAt < now.AddDays(-1)).ExecuteDeleteAsync(ct); // begun and never finished
        n += await db.OutboxEmails.IgnoreQueryFilters().Where(e => (e.SentAt != null && e.SentAt < now.AddDays(-30)) || e.CreatedAt < now.AddDays(-30)).ExecuteDeleteAsync(ct);
        n += await db.Notifications.IgnoreQueryFilters().Where(x => x.ReadAt != null && x.ReadAt < now.AddDays(-90)).ExecuteDeleteAsync(ct);
        n += await db.Notifications.IgnoreQueryFilters().Where(x => x.ClearedAt < now.AddDays(-1)).ExecuteDeleteAsync(ct);
        n += await db.Set<PushDevice>().IgnoreQueryFilters().Where(d => d.LastUsedAt < now.AddDays(-30)).ExecuteDeleteAsync(ct);
        n += await db.Set<ChatReport>().IgnoreQueryFilters().Where(r => r.ClosedAt < now.AddDays(-90)).ExecuteDeleteAsync(ct);
        n += await db.AuditLogs.IgnoreQueryFilters().Where(a => a.CreatedAt < now.AddYears(-1)).ExecuteDeleteAsync(ct);
        n += await db.AiUsage.IgnoreQueryFilters().Where(u => u.Day < DateOnly.FromDateTime(now.AddYears(-1).UtcDateTime)).ExecuteDeleteAsync(ct);
        // Expired files, and files that were added to a chat but never sent. Unfinished uploads go every minute (FileSweeper).
        var vault = scope.ServiceProvider.GetRequiredService<ProjectTracker.Api.Services.Files.FileVault>();
        n += await TaskBin.EmptyAsync(db, scope.ServiceProvider.GetRequiredService<ProjectTracker.Api.Services.Files.FileVault>(), now, ct);
        foreach (var a in await db.Attachments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => (a.ExpiresAt < now && a.Size > 0) || (a.MessageId == null && a.TaskId == null && a.CreatedAt < now.AddDays(-1))).Take(5000).ToListAsync(ct))
        {
            await vault.DeleteAsync(a, ct);
            // A sent file keeps its row, so the chat can say it expired; its size stops counting.
            n += a.MessageId is null && a.TaskId is null
                ? await db.Attachments.IgnoreQueryFilters().Where(x => x.Id == a.Id).ExecuteDeleteAsync(ct)
                : await db.Attachments.IgnoreQueryFilters().Where(x => x.Id == a.Id && x.Size > 0).ExecuteUpdateAsync(s => s.SetProperty(x => x.Size, 0), ct);
        }
        n += await Erasure.RunDueAsync(scopes, clock, log, ct);
        if (n > 0) log.LogInformation("Retention removed {Count} old rows", n);
        return n;
    }
}
