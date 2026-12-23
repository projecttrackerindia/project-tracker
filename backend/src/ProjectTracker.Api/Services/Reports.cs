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
    public async Task<WeeklyReport> BuildAsync(Workspace ws, DateOnly weekStart, DateOnly today, CancellationToken ct)
    {
        var members = await db.Members.AsNoTracking().Include(m => m.User).Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
        var week = await hours.WeekAsync(ws, members, weekStart, ct);
        var from = new DateTimeOffset(weekStart.ToDateTime(TimeOnly.MinValue), WorkCalendar.Zone(ws).GetUtcOffset(DateTime.UtcNow));
        var to = from.AddDays(7);
        var tasks = await db.Tasks.AsNoTracking().Include(t => t.Project).Where(t => t.Project!.ArchivedAt == null).ToListAsync(ct);
        var sheets = await db.Timesheets.AsNoTracking().Where(s => s.WeekStart == weekStart).ToDictionaryAsync(s => s.MemberId, ct);

        var people = members.Select(m =>
        {
            var w = week[m.Id];
            return new PersonWeek(m.Id, m.User!.Name, w.Logged, w.Expected,
                tasks.Count(t => t.AssigneeMemberId == m.Id && t.CompletedAt >= from && t.CompletedAt < to),
                tasks.Count(t => t.AssigneeMemberId == m.Id && t.Status != TaskStatus.Done && t.DueDate < today),
                w.Overtime, (sheets.GetValueOrDefault(m.Id)?.Status ?? TimesheetStatus.Draft).ToString());
        }).OrderByDescending(p => p.Hours).ToList();

        var nextStart = weekStart.AddDays(7);
        var nextWeek = tasks.Where(t => t.Status != TaskStatus.Done && t.DueDate >= nextStart && t.DueDate <= nextStart.AddDays(6))
            .OrderBy(t => t.DueDate).Take(8)
            .Select(t => new DueItem(t.Title, members.FirstOrDefault(m => m.Id == t.AssigneeMemberId)?.User?.Name ?? "Unassigned", t.DueDate!.Value)).ToList();
        var doneLast = tasks.Count(t => t.CompletedAt >= from.AddDays(-7) && t.CompletedAt < from);
        var report = new WeeklyReport(ws.Id, ws.Name, weekStart, people.Sum(p => p.Hours), people.Sum(p => p.Expected),
            people.Sum(p => p.Done), doneLast, people.Sum(p => p.Late),
            tasks.Count(t => t.Status != TaskStatus.Done && t.DueDate >= nextStart && t.DueDate <= nextStart.AddDays(6)),
            people, nextWeek, []);
        return report with { Summary = Summarize(report, tasks, today) };
    }

    public const string OvertimeSuffix = " worked more than the overtime line.";

    /// <summary>
    /// The report as one viewer may see it under the workspace's hours-privacy setting: only people they may see,
    /// hours totals from those people, and no one else's name in the overtime sentence. Task counts stay workspace-wide.
    /// </summary>
    public static WeeklyReport Restrict(WeeklyReport r, IReadOnlySet<Guid> visible)
    {
        if (r.People.All(p => visible.Contains(p.MemberId))) return r;
        var people = r.People.Where(p => visible.Contains(p.MemberId)).ToList();
        var summary = r.Summary.Where(l => !l.EndsWith(OvertimeSuffix)).ToList();
        var over = people.Where(p => p.Overtime).ToList();
        if (over.Count > 0) summary.Insert(Math.Min(2, summary.Count), OvertimeLine(over));
        return r with { People = people, Hours = people.Sum(p => p.Hours), Capacity = people.Sum(p => p.Expected), Summary = summary };
    }

    private static string OvertimeLine(IEnumerable<PersonWeek> over) =>
        string.Join(", ", over.Select(p => $"{p.Name.Split(' ')[0]} ({p.Hours:0.##}h)")) + OvertimeSuffix;

    /// <summary>Plain, rule-based sentences: what went well and what needs attention.</summary>
    public static List<string> Summarize(WeeklyReport r, List<TaskItem> tasks, DateOnly today)
    {
        var lines = new List<string>();
        var diff = r.Done - r.DoneLastWeek;
        lines.Add(diff > 0 ? $"{r.Done} tasks done, {diff} more than last week." : diff < 0 ? $"{r.Done} tasks done, {-diff} fewer than last week." : $"{r.Done} tasks done, the same as last week.");
        var lateProjects = tasks.Where(t => t.Project!.EndDate < today && t.Status != TaskStatus.Done).Select(t => t.Project!.Name).Distinct().Take(2).ToList();
        if (lateProjects.Count > 0) lines.Add($"{string.Join(" and ", lateProjects)} {(lateProjects.Count == 1 ? "is" : "are")} past the end date.");
        var over = r.People.Where(p => p.Overtime).ToList();
        if (over.Count > 0) lines.Add(OvertimeLine(over));
        var missing = r.People.Count(p => p.Timesheet is "Draft" or "Returned");
        if (missing > 0) lines.Add($"{missing} timesheet{(missing == 1 ? " isn't" : "s aren't")} sent yet.");
        return lines;
    }

    public static string RenderHtml(WeeklyReport r, string appUrl)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        const string font = "font-family:'Segoe UI',Arial,Helvetica,sans-serif;";
        static string Tile(string color, string number, string label) =>
            $"""<td width="25%" valign="top" style="padding:0 3px"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="{color}" style="background-color:{color};border-radius:12px"><tr><td class="pt-num" style="{font}padding:14px 12px 0 12px;font-size:24px;line-height:28px;font-weight:bold;color:#111111">{E(number)}</td></tr><tr><td style="{font}padding:2px 12px 14px 12px;font-size:12px;line-height:16px;color:#111111">{E(label)}</td></tr></table></td>""";
        static string Cell(string text, bool number = false, string style = "") =>
            $"""<td{(number ? " align=\"right\"" : "")} style="{font}padding:10px 6px;border-bottom:1px solid #E4E4E0;font-size:14px;line-height:20px;color:#111111;{style}">{E(text)}</td>""";
        static string Head(string text, bool number = false) =>
            $"""<th align="{(number ? "right" : "left")}" style="{font}padding:0 6px 6px 6px;border-bottom:1px solid #111111;font-size:12px;line-height:16px;font-weight:normal;color:#5C5C5C">{E(text)}</th>""";
        static string Heading(string text) => EmailTemplates.Row(E(text), "6px 32px 10px 32px", "font-size:17px;line-height:24px;font-weight:bold;color:#111111;");
        static string Table(string rows) => EmailTemplates.Row($"""<table width="100%" cellpadding="0" cellspacing="0" border="0">{rows}</table>""");

        var people = string.Concat(r.People.Select(p => $"<tr>{Cell(p.Name)}{Cell($"{p.Hours:0.##}", true, p.Overtime ? "color:#B3261E;font-weight:bold;" : "")}{Cell(p.Done.ToString(), true)}{Cell(p.Late.ToString(), true, p.Late > 0 ? "color:#B3261E;font-weight:bold;" : "")}</tr>"));
        var due = string.Concat(r.NextWeek.Select(d => $"<tr>{Cell(d.Title)}{Cell(d.Person, false, "color:#5C5C5C;")}{Cell($"{d.Due:ddd d MMM}", true)}</tr>"));
        var title = r.Late > 0 || r.People.Any(p => p.Overtime) ? "A busy week. A few things to fix." : "A good week.";
        var summary = string.Join(" ", r.Summary);
        return EmailTemplates.Shell("Weekly report", "#8DE5BE", title, summary,
            EmailTemplates.Row($"{E(r.WorkspaceName)} &middot; {r.WeekStart:d MMM} to {r.WeekStart.AddDays(6):d MMM}", style: "font-size:14px;color:#5C5C5C;") +
            EmailTemplates.Row($"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"><tr>{Tile("#CDBEFF", $"{r.Hours:0.##}h", "logged")}{Tile("#8DE5BE", r.Done.ToString(), "tasks done")}{Tile("#FF8A65", r.Late.ToString(), "overdue")}{Tile("#FFD54A", r.DueNextWeek.ToString(), "due next")}</tr></table>""", "0 29px 20px 29px") +
            EmailTemplates.Paragraph(summary) +
            Heading("People") + Table($"<tr>{Head("Person")}{Head("Hours", true)}{Head("Done", true)}{Head("Late", true)}</tr>{people}") +
            Heading("Due next week") + (due.Length == 0 ? EmailTemplates.Paragraph("Nothing is due.") : Table(due)) +
            EmailTemplates.Button("Open the full report", appUrl + "/report"),
            "You get this every week as part of this workspace. An admin can change the day or turn it off under Settings, Weekly report.");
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
            ids = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Workspaces.AsNoTracking().Select(w => w.Id).ToListAsync(ct);

        foreach (var id in ids)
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
        }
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
            var visible = recipients.Where(x => HoursPrivacy.CanSee(ws, m, x, recipients)).Select(x => x.Id).ToHashSet();
            var wantsTeam = Perm.Has(ws, m.Role, Perm.SeeReport) && (ws.WeeklyReportAudience == ReportAudience.Everyone || m.Role >= MemberRole.Lead);
            var seesAll = visible.Count == recipients.Count && tenant.HiddenProjects.Length == 0;
            if (wantsTeam && seesAll) outbox.Queue(m.User!.Email, $"Weekly report · {report.Hours:0.##}h logged, {report.Done} done, {report.Late} late", html);
            else
            {
                var mine = WeeklyReportService.Restrict(report, wantsTeam ? visible : new HashSet<Guid> { m.Id });
                outbox.Queue(m.User!.Email, wantsTeam ? "Weekly report for your team" : "Your week in Project Tracker", WeeklyReportService.RenderHtml(mine, appUrl));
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
        var sent = await db.Notifications.Where(n => n.Kind == "timesheet-reminder" && n.CreatedAt > since && (n.Link == "/my-work" || n.Link == link)).Select(n => n.RecipientMemberId).ToListAsync(ct);
        var done = await db.Timesheets.Where(t => t.WeekStart == weekStart && (t.Status == TimesheetStatus.Submitted || t.Status == TimesheetStatus.Approved))
            .Select(t => t.MemberId).ToListAsync(ct);
        var due = await db.Members.Where(m => m.Status == MemberStatus.Active && !done.Contains(m.Id) && !sent.Contains(m.Id) && m.WeeklyHours > 0).ToListAsync(ct);
        var notify = sp.GetRequiredService<Notifier>();
        var whatsapp = sp.GetRequiredService<IWhatsAppSender>();
        foreach (var m in due)
        {
            await notify.NotifyAsync(m.Id, "timesheet-reminder", $"Your timesheet is due at {ws.TimesheetDueTime:h:mm tt}", "Check your week and send it.", "/my-work", email: true, ct: ct);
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
/// read notifications after 90 days, audit entries and assistant usage counts after 1 year.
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
        n += await db.OutboxEmails.IgnoreQueryFilters().Where(e => (e.SentAt != null && e.SentAt < now.AddDays(-30)) || e.CreatedAt < now.AddDays(-30)).ExecuteDeleteAsync(ct);
        n += await db.Notifications.IgnoreQueryFilters().Where(x => x.ReadAt != null && x.ReadAt < now.AddDays(-90)).ExecuteDeleteAsync(ct);
        n += await db.AuditLogs.IgnoreQueryFilters().Where(a => a.CreatedAt < now.AddYears(-1)).ExecuteDeleteAsync(ct);
        n += await db.AiUsage.IgnoreQueryFilters().Where(u => u.Day < DateOnly.FromDateTime(now.AddYears(-1).UtcDateTime)).ExecuteDeleteAsync(ct);
        // Expired files, and files that were added but never sent.
        var blobs = scope.ServiceProvider.GetRequiredService<IBlobStore>();
        foreach (var a in await db.Attachments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => (a.ExpiresAt < now && a.Size > 0) || (a.MessageId == null && a.CreatedAt < now.AddDays(-1))).Take(5000).ToListAsync(ct))
        {
            await blobs.DeleteAsync(ProjectTracker.Api.Features.FileEndpoints.BlobName(a), ct);
            // A sent file keeps its row, so the chat can say it expired; its size stops counting.
            n += a.MessageId is null
                ? await db.Attachments.IgnoreQueryFilters().Where(x => x.Id == a.Id).ExecuteDeleteAsync(ct)
                : await db.Attachments.IgnoreQueryFilters().Where(x => x.Id == a.Id && x.Size > 0).ExecuteUpdateAsync(s => s.SetProperty(x => x.Size, 0), ct);
        }
        if (n > 0) log.LogInformation("Retention removed {Count} old rows", n);
        return n;
    }
}
