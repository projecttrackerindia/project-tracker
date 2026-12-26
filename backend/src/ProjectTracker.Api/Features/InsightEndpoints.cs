using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

public static class InsightEndpoints
{
    /// <summary>The most important true thing about the week, and where to act on it. It never says "nothing late" while something is.</summary>
    public static (string Text, string? Link, string? Action) Headline(int lateTasks, int lateProjects, int projects, int due, string? overloaded, decimal logged, decimal expected, DateOnly today)
    {
        static string N(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";
        if (lateTasks > 0 && lateProjects > 0) return ($"{N(lateTasks, "task")} and {N(lateProjects, "project")} are late.", "/tasks?overdue=1", "See late tasks");
        if (lateTasks > 0) return ($"{N(lateTasks, "task")} {(lateTasks == 1 ? "is" : "are")} late.", "/tasks?overdue=1", "See late tasks");
        if (lateProjects > 0) return (lateProjects == 1 ? "1 project is past its finish date." : $"{lateProjects} projects are past their finish dates.", "/projects?show=late", lateProjects == 1 ? "See it" : "See them");
        if (projects == 0) return ("Ready when you are.", null, null);
        if (overloaded is not null) return ($"Nothing is late, but {overloaded} has too much.", null, null);
        // From Thursday, a week without a single hour is worth saying.
        if (logged == 0 && expected > 0 && (today.DayOfWeek is DayOfWeek.Thursday or DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday)) return ("No hours logged this week.", "/time", "Log time");
        if (due > 0) return ($"{N(due, "task")} due this week.", "/tasks?dueThisWeek=1", due == 1 ? "See it" : "See them");
        return ("Nothing is late or due this week.", null, null);
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // Home: what needs attention, for the whole team (respecting who may see whose hours).
        g.MapGet("/dashboard", async (CurrentMember me, AppDbContext db, HoursCalculator hours, WeeklyReportService reports,
            ApprovalRouter router, TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var today = WorkCalendar.Today(ws, clock);
            var weekStart = WorkCalendar.WeekStart(today);
            var all = await db.Members.AsNoTracking().Include(m => m.User).Where(m => m.Status == MemberStatus.Active).ToListAsync(ct);
            var may = HoursPrivacy.Visible(ws, me.Member!, all);
            var visible = all.Where(m => may.Contains(m.Id)).ToList();
            var everyone = await hours.WeekAsync(ws, all, weekStart, ct);
            var week = visible.ToDictionary(m => m.Id, m => everyone[m.Id]);

            var late = db.Tasks.Where(t => t.Project!.ArchivedAt == null && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.Status != TaskStatus.Waiting && t.DueDate < today);
            var overdueCount = await late.CountAsync(ct);
            var overdue = await WorkEndpoints.ToDtosAsync(db, me, late.OrderBy(t => t.DueDate).ThenBy(t => t.Id).Take(3), today, ct);
            var weekEnd = weekStart.AddDays(6);
            var due = db.Tasks.Where(t => t.Project!.ArchivedAt == null && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.DueDate >= today && t.DueDate <= weekEnd);
            var dueCount = await due.CountAsync(ct);
            var nextDue = await due.MinAsync(t => t.DueDate, ct);
            // The page shows the few that need a look, and the count says how many there are. What ends soonest comes first, finished projects last.
            var active = db.Projects.Where(p => p.ArchivedAt == null);
            var projectCount = await active.CountAsync(ct);
            var projects = (await WorkEndpoints.ProjectDtosAsync(db, me, active.OrderBy(p => p.EndDate < today && db.Tasks.Any(t => t.ProjectId == p.Id) && !db.Tasks.Any(t => t.ProjectId == p.Id && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled))
                .ThenBy(p => p.EndDate).ThenBy(p => p.Name).Take(50), today, ct));
            // Late the way a project's own page says it: the finish date has passed and the work isn't all done.
            var lateProjectCount = await active.CountAsync(p => p.EndDate < today && (!db.Tasks.Any(t => t.ProjectId == p.Id) || db.Tasks.Any(t => t.ProjectId == p.Id && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled)), ct);
            var report = WeeklyReportService.Restrict(await reports.BuildAsync(ws, weekStart, today, ct, (all, everyone)), may);

            var busiest = visible.OrderByDescending(m => week[m.Id].Overtime).ThenByDescending(m => week[m.Id].Logged).Take(50).ToList();
            var shown = busiest.Select(m => m.Id).ToList();
            var running = (await db.RunningTimers.AsNoTracking().Where(r => shown.Contains(r.MemberId)).Join(db.Tasks, r => r.TaskId, t => t.Id, (r, t) => new { r.MemberId, t.Title }).ToListAsync(ct)).ToLookup(r => r.MemberId, r => r.Title);
            var inProgress = (await db.Tasks.AsNoTracking().Where(t => t.Status == TaskStatus.InProgress && t.AssigneeMemberId != null && shown.Contains(t.AssigneeMemberId.Value))
                .OrderByDescending(t => t.UpdatedAt).Select(t => new { t.AssigneeMemberId, t.Title }).ToListAsync(ct)).ToLookup(t => t.AssigneeMemberId, t => t.Title);
            var openCounts = await db.Tasks.AsNoTracking().Where(t => t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.AssigneeMemberId != null && shown.Contains(t.AssigneeMemberId.Value))
                .GroupBy(t => t.AssigneeMemberId!.Value).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            var team = busiest.Select(m => new
            {
                memberId = m.Id, name = m.User!.Name,
                working = running[m.Id].FirstOrDefault() ?? inProgress[m.Id].FirstOrDefault(),
                timerRunning = running.Contains(m.Id),
                hours = week[m.Id].Logged, expected = week[m.Id].Expected, overtime = week[m.Id].Overtime,
                openTasks = openCounts.GetValueOrDefault(m.Id),
            }).ToList();

            // "Needs you today": items with a one-tap action.
            var needs = new List<object>();
            var over = week.Values.Count(w => w.Overtime);
            foreach (var t in team.Where(t => t.overtime).Take(over > 3 ? 2 : 3))
                needs.Add(new { kind = "overload", tone = "coral", text = $"{t.name.Split(' ')[0]} logged {t.hours:0.##}h with {t.openTasks} tasks open.", action = "Review their tasks", link = $"/tasks?assignee={t.memberId}" });
            if (over > 3) needs.Add(new { kind = "overload", tone = "coral", text = $"{over - 2} more people logged more than the overtime line.", action = "See team hours", link = me.IsLeadOrAbove ? "/time?tab=team" : "/report" });
            var sheetsToReview = await db.Timesheets.AsNoTracking().Where(s => s.Status == TimesheetStatus.Submitted && s.ReviewerMemberId == me.Id).CountAsync(ct);
            if (sheetsToReview > 0) needs.Add(new { kind = "timesheets", tone = "yellow", text = $"{sheetsToReview} timesheet{(sheetsToReview == 1 ? " waits" : "s wait")} for your approval.", action = "Review now", link = "/time" });
            var leaveToDecide = await db.LeaveRequests.AsNoTracking().CountAsync(l => l.Status == LeaveStatus.Pending && l.ApproverMemberId == me.Id, ct);
            if (leaveToDecide > 0) needs.Add(new { kind = "leave", tone = "yellow", text = $"{leaveToDecide} leave request{(leaveToDecide == 1 ? " waits" : "s wait")} for you.", action = "Decide", link = "/leave" });
            var mayRemind = ApprovalRouter.CanApprove(ws, me.Member!, all, Perm.ApproveTimesheets);
            if (mayRemind.Count > 0)
            {
                var missing = report.People.Where(p => p.MemberId != me.Id && mayRemind.Contains(p.MemberId) && may.Contains(p.MemberId) && p.Timesheet is "Draft" or "Returned"
                    && today.DayOfWeek >= ws.TimesheetDueDay && p.Expected > 0).ToList();
                if (missing.Count > 0)
                {
                    var remind = (await TimeEndpoints.RemindersAsync(db, ws, me, weekStart, hours, clock, ct)).Due;
                    needs.Add(new { kind = "missing", tone = "yellow", text = missing.Count > 3 ? $"{missing.Count} people haven't sent timesheets." : $"{string.Join(" and ", missing.Select(p => p.Name.Split(' ')[0]))} haven't sent timesheets.", action = "Send reminder", link = "/time",
                        remind = missing.Where(p => remind.Contains(p.MemberId)).Select(p => p.MemberId) });
                }
            }

            var waiting = me.Can(Perm.Invite) ? await db.Members.AsNoTracking().CountAsync(m => m.Status == MemberStatus.Invited, ct) : 0;
            if (waiting > 0) needs.Add(new { kind = "invited", tone = "sand", text = waiting == 1 ? "1 person hasn't joined yet." : $"{waiting} people haven't joined yet.", action = "Send again", link = "/settings/team" });

            var logged = week.Values.Sum(w => w.Logged);
            var capacity = week.Values.Sum(w => w.Expected);
            var (headline, headlineLink, headlineAction) = Headline(overdueCount, lateProjectCount, projectCount, dueCount,
                team.FirstOrDefault(t => t.overtime)?.name.Split(' ')[0], logged, capacity, today);

            return Results.Ok(new
            {
                today, weekStart, headline, headlineLink, headlineAction, summary = report.Summary,
                overdueCount, oldestOverdueDays = overdue.Select(t => t.DaysLate).DefaultIfEmpty(0).Max(),
                overdue, dueThisWeek = dueCount, nextDue,
                hours = logged, capacity,
                done = report.Done, doneDiff = report.Done - report.DoneLastWeek,
                projects, projectCount, lateProjectCount, team, teamCount = visible.Count, needs,
            });
        });

        // My work: one person's day.
        g.MapGet("/my-work", async (CurrentMember me, AppDbContext db, HoursCalculator hours, TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var today = WorkCalendar.Today(ws, clock);
            var weekStart = WorkCalendar.WeekStart(today);
            var mine = await WorkEndpoints.ToDtosAsync(db, me, db.Tasks.Where(t => t.AssigneeMemberId == me.Id && t.Status != TaskStatus.Done && t.Status != TaskStatus.Cancelled && t.Project!.ArchivedAt == null), today, ct);
            var ordered = mine.OrderByDescending(t => t.IsLate).ThenByDescending(t => t.Status == "InProgress")
                .ThenBy(t => t.DueDate ?? DateOnly.MaxValue).ToList();
            var w = (await hours.WeekAsync(ws, [me.Member!], weekStart, ct))[me.Id];
            var from = new DateTimeOffset(weekStart.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var doneWeek = await db.Tasks.AsNoTracking().Where(t => t.AssigneeMemberId == me.Id && t.CompletedAt >= from).ToListAsync(ct);
            var onTime = doneWeek.Count == 0 ? 100 : (int)Math.Round(100.0 * doneWeek.Count(t => t.DueDate is null || WorkCalendar.LocalDate(ws, t.CompletedAt!.Value) <= t.DueDate) / doneWeek.Count);
            var sheet = await db.Timesheets.AsNoTracking().FirstOrDefaultAsync(s => s.MemberId == me.Id && s.WeekStart == weekStart, ct);
            var forYou = await (await Viewer.NoticesAsync(db, me, ct)).Where(n => n.ReadAt == null && (n.Kind == "mention" || n.Kind == "comment" || n.Kind == "message"))
                .OrderByDescending(n => n.CreatedAt).Take(5).ToListAsync(ct);
            var greeting = WorkCalendar.LocalNow(ws, clock).Hour switch { < 12 => "Morning", < 17 => "Afternoon", _ => "Evening" };
            return Results.Ok(new
            {
                greeting, today, weekStart, today3 = ordered.Take(3), allOpen = ordered.Count,
                week = new { perDay = w.PerDay, logged = w.Logged, expected = w.Expected, daysAway = w.DaysAway },
                doneThisWeek = doneWeek.Count, onTimePercent = onTime,
                timesheet = new { status = (sheet?.Status ?? TimesheetStatus.Draft).ToString(), id = sheet?.Id, note = sheet?.ReviewNote },
                forYou,
            });
        });

        g.MapGet("/reports/weekly", async (DateOnly? weekStart, CurrentMember me, AppDbContext db, WeeklyReportService reports, TimeProvider clock, IConfiguration config, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.SeeReport) is { } no) return no;
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var today = WorkCalendar.Today(ws, clock);
            var report = await reports.BuildAsync(ws, WorkCalendar.WeekStart(weekStart ?? today), today, ct);
            var all = await db.Members.AsNoTracking().ToListAsync(ct);
            // The preview shows only people this viewer may see.
            report = WeeklyReportService.Restrict(report, HoursPrivacy.Visible(ws, me.Member!, all));
            return Results.Ok(new { report, html = WeeklyReportService.RenderHtml(report, config["App:PublicUrl"] ?? "") });
        });

        g.MapPost("/reports/weekly/test", async (CurrentMember me, AppDbContext db, WeeklyReportService reports, EmailOutbox outbox, TimeProvider clock, IConfiguration config, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Settings) is { } no) return no;
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var today = WorkCalendar.Today(ws, clock);
            var report = WeeklyReportService.Restrict(await reports.BuildAsync(ws, WorkCalendar.WeekStart(today), today, ct),
                HoursPrivacy.Visible(ws, me.Member!, await db.Members.AsNoTracking().ToListAsync(ct)));
            var email = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Email).FirstAsync(ct);
            outbox.Queue(email, $"[Test] Weekly report for {ws.Name}", WeeklyReportService.RenderHtml(report, config["App:PublicUrl"] ?? ""));
            await db.SaveChangesAsync(ct);
            return Results.Accepted();
        }).RequireRateLimiting("heavy");

        // ---------- Privacy (India's DPDP Act: access, correction, erasure) ----------
        g.MapGet("/me/export", async (CurrentMember me, AppDbContext db, IFieldCipher cipher, Audit audit, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == me.UserId, ct);
            var files = new List<object>();
            foreach (var a in await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).AsNoTracking().Where(a => a.UploaderMemberId == me.Id && (a.MessageId != null || a.TaskId != null)).ToListAsync(ct))
                files.Add(new { a.Id, a.ConversationId, a.TaskId, name = await cipher.DecryptAsync(a.WorkspaceId, a.NameCipher, ct), a.Size, a.Protected, a.CreatedAt });
            var messages = new List<object>();
            foreach (var m in await db.Messages.IgnoreQueryFilters(AppDbContext.AlsoHidden).AsNoTracking().Where(m => m.AuthorMemberId == me.Id && m.DeletedAt == null).ToListAsync(ct))
                messages.Add(new { m.Id, m.ConversationId, m.CreatedAt, body = await cipher.DecryptAsync(m.WorkspaceId, m.BodyCipher, ct) });
            var comments = new List<object>();
            foreach (var c in await db.Comments.AsNoTracking().Where(c => c.AuthorMemberId == me.Id).ToListAsync(ct))
                comments.Add(new { c.Id, c.TaskId, c.CreatedAt, body = await cipher.DecryptAsync(c.WorkspaceId, c.BodyCipher, ct) });
            var leave = new List<object>();
            foreach (var l in await db.LeaveRequests.AsNoTracking().Where(l => l.MemberId == me.Id).ToListAsync(ct))
                leave.Add(new { l.Id, type = l.Type.ToString(), kind = LeaveBook.KindOf(l)?.ToString(), l.StartDate, l.EndDate, status = l.Status.ToString(),
                    reason = l.ReasonCipher is { } rc ? await cipher.DecryptAsync(l.WorkspaceId, rc, ct) : null });
            var allowance = new List<object>();
            foreach (var l in await db.Set<LeaveLine>().AsNoTracking().Where(l => l.MemberId == me.Id).OrderBy(l => l.CreatedAt).ToListAsync(ct))
                allowance.Add(new { kind = l.Kind.ToString(), l.Year, l.Days, reason = l.Reason.ToString(), note = l.NoteCipher is { } n ? await cipher.DecryptAsync(l.WorkspaceId, n, ct) : null, l.CreatedAt });
            audit.Log(me.UserId, "privacy.exported", "User", me.UserId);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new
            {
                exportedAt = DateTimeOffset.UtcNow,
                profile = new { user.Name, user.Email, user.CreatedAt, member = WorkspaceEndpoints.ToDto(me.Member!, true) },
                tasksAssigned = await db.Tasks.AsNoTracking().Where(t => t.AssigneeMemberId == me.Id || t.CreatedByMemberId == me.Id)
                    .Select(t => new { t.Id, t.Title, status = t.Status.ToString(), t.DueDate, t.CreatedAt }).ToListAsync(ct),
                taskChanges = await db.TaskEvents.AsNoTracking().Where(e => e.MemberId == me.Id && db.Tasks.Any(t => t.Id == e.TaskId)).OrderByDescending(e => e.Id).Take(5000).Select(e => new { e.TaskId, e.Field, e.At }).ToListAsync(ct),
                timeEntries = await db.TimeEntries.AsNoTracking().Where(e => e.MemberId == me.Id).OrderBy(e => e.Date)
                    .Select(e => new { e.Date, e.Minutes, e.Note, source = e.Source.ToString(), e.TaskId }).ToListAsync(ct),
                timesheets = await db.Timesheets.AsNoTracking().Where(s => s.MemberId == me.Id).ToListAsync(ct),
                chats = await db.ConversationMembers.AsNoTracking().Where(c => c.MemberId == me.Id)
                    .Select(c => new { c.ConversationId, alerts = c.Alerts.ToString(), c.MutedUntil, groupAdmin = c.IsAdmin, c.LastReadAt }).ToListAsync(ct),
                mentions = await db.MessageMentions.AsNoTracking().Where(x => x.MemberId == me.Id).Select(x => new { x.MessageId, x.ConversationId }).ToListAsync(ct),
                blocked = await db.Set<MemberBlock>().AsNoTracking().Where(b => b.MemberId == me.Id).Select(b => new { b.BlockedMemberId, b.CreatedAt }).ToListAsync(ct),
                reportsMade = await db.Set<ChatReport>().AsNoTracking().Where(r => r.ReporterMemberId == me.Id).Select(r => new { r.Reason, r.CreatedAt, r.ClosedAt }).ToListAsync(ct),
                leave, leaveAllowance = allowance, messages, comments, files,
                devices = (await Sessions.ListAsync(db, me.UserId, ct)).Select(x => new { x.Device, x.SignedInAt, x.LastUsedAt }),
                // Never the secret or the codes: this file may end up anywhere.
                secondStep = await db.SecondSteps.AsNoTracking().Where(s => s.UserId == me.UserId && s.ConfirmedAt != null).Select(s => new { on = true, since = s.ConfirmedAt, recoveryCodesLeft = db.RecoveryCodes.Count(c => c.UserId == me.UserId && c.UsedAt == null) }).FirstOrDefaultAsync(ct),
                knownBrowsers = await db.KnownBrowsers.AsNoTracking().Where(b => b.UserId == me.UserId).Select(b => new { b.CreatedAt, b.LastUsedAt }).ToListAsync(ct),
                notifications = await (await Viewer.NoticesAsync(db, me, ct)).ToListAsync(ct),
                assistantUse = await db.AiUsage.AsNoTracking().Where(u => u.MemberId == me.Id).OrderBy(u => u.Day).Select(u => new { u.Day, u.Requests }).ToListAsync(ct),
                consents = await db.ConsentRecords.AsNoTracking().Where(c => c.UserId == me.UserId).ToListAsync(ct),
                activity = await db.AuditLogs.AsNoTracking().Where(a => a.ActorUserId == me.UserId && a.WorkspaceId == me.WorkspaceId).OrderByDescending(a => a.CreatedAt).Take(500).ToListAsync(ct),
            });
        }).RequireRateLimiting("heavy");

        g.MapGet("/audit", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (!me.IsAdmin) return Results.Forbid();
            var rows = await db.AuditLogs.AsNoTracking().Where(a => a.WorkspaceId == me.WorkspaceId)
                .OrderByDescending(a => a.CreatedAt).Take(200).ToListAsync(ct);
            var actorIds = rows.Where(r => r.ActorUserId != null).Select(r => r.ActorUserId!.Value).Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => actorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
            return Results.Ok(rows.Select(r => new
            {
                r.Id, r.Action, at = r.CreatedAt, detail = r.Action == "platform.workspace_paused" ? "" : r.Details, r.TargetType, // why we paused it is a note to ourselves
                actorName = r.ActorUserId is { } a ? names.GetValueOrDefault(a) : "System",
            }));
        });
    }
}
