using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record WorkspaceSettings(string Name, string TimeZone, string HoursVisibility, decimal DailyHours,
    decimal OvertimeThresholdHours, int WorkDays, string TimesheetDueDay, string TimesheetDueTime,
    bool WeeklyReportEnabled, string WeeklyReportDay, string WeeklyReportTime, string WeeklyReportAudience,
    bool FestivalThemesEnabled, bool AllowThemeOptOut, string[] DisabledFestivals, string? NewProjects = null, string? ProgramFiles = null);

public record MemberDto(Guid Id, Guid UserId, string Name, string Email, string Role, string Status, string Title,
    Guid? ReportsToMemberId, Guid? BackupApproverMemberId, Guid? TeamId, Guid? OfficeId, decimal WeeklyHours,
    string AvatarColor, string? Phone, bool WhatsAppOptIn);

public record InviteRequest(string[] Emails, string? Role, Guid? ReportsToMemberId, decimal? WeeklyHours, Guid? TeamId, Guid? OfficeId);
public record UpdateMemberRequest(string? Role, string? Title, Guid? ReportsToMemberId, Guid? BackupApproverMemberId,
    Guid? TeamId, Guid? OfficeId, decimal? WeeklyHours, bool ClearManager = false,
    bool ClearTeam = false, bool ClearOffice = false, bool ClearBackupApprover = false);
public record ProfileRequest(string? Name, string? Phone, bool? WhatsAppOptIn, bool? ThemeOptOut);
public record TeamRequest(string Name, string? Color, Guid? HeadMemberId);
public record OfficeRequest(string City, string StateCode);
public record HolidayRequest(string Name, DateOnly Date, Guid? OfficeId, bool IsDayOff, string? FestivalKey);
public record ThemeDto(string Key, string Name, string Background, string Pattern, string[] Garland, string Accent, string Greeting);

public static class WorkspaceEndpoints
{
    private static readonly string[] AvatarColors = ["#CDBEFF", "#FFD54A", "#8DE5BE", "#F7A8D0", "#FF8A65"];

    public static MemberDto ToDto(Member m, bool showPhone) => new(m.Id, m.NameHidden && m.Status != MemberStatus.Active ? Guid.Empty : m.UserId, m.ShownName, m.User?.Email ?? "",
        m.Role.ToString(), m.Status.ToString(), m.Title, m.ReportsToMemberId, m.BackupApproverMemberId, m.TeamId,
        m.OfficeId, m.WeeklyHours, m.AvatarColor, showPhone ? m.Phone : null, m.WhatsAppOptIn);

    public static WorkspaceSettings ToSettings(Workspace w) => new(w.Name, w.TimeZone, w.HoursVisibility.ToString(),
        w.DailyHours, w.OvertimeThresholdHours, w.WorkDays, w.TimesheetDueDay.ToString(), w.TimesheetDueTime.ToString("HH:mm"),
        w.WeeklyReportEnabled, w.WeeklyReportDay.ToString(), w.WeeklyReportTime.ToString("HH:mm"),
        w.WeeklyReportAudience.ToString(), w.FestivalThemesEnabled, w.AllowThemeOptOut,
        w.DisabledFestivals.Split(',', StringSplitOptions.RemoveEmptyEntries), w.DefaultProjectVisibility.ToString(), w.ProgramFiles.ToString()); // set under Roles and permissions

    /// <summary>Would this manager give the person asking more to see: themselves, or someone in their own line?</summary>
    private static bool Raises(CurrentMember me, IReadOnlyCollection<Member> all, Guid manager) => manager == me.Id || OrgChart.Below(all, me.Id).Contains(manager);
    private static IResult OwnManager() => Results.Problem("Only an owner or admin can make you, or someone in your team, a person's manager or stand-in.", statusCode: 403, title: "NOT_ALLOWED");

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        g.MapGet("/workspace", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
            Results.Ok(ToSettings(await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct))));

        g.MapPut("/workspace", async (WorkspaceSettings s, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Settings) is { } no) return no;
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            if (Names.Refuse(s.Name, "name", w.Name) is { } badName) return badName;
            w.Name = Names.Clean(s.Name, 120) is { Length: > 0 } n ? n : w.Name;
            if (TimeZoneInfo.TryFindSystemTimeZoneById(s.TimeZone, out _)) w.TimeZone = s.TimeZone;
            if (Enum.TryParse<HoursVisibility>(s.HoursVisibility, out var hv) && Enum.IsDefined(hv) && hv != w.HoursVisibility)
            {
                // Someone given the settings switch must not be able to open everyone's hours to themselves with it.
                if (!me.IsAdmin) return Results.Problem("Only an owner or admin can change who sees hours.", statusCode: 403, title: "NOT_ALLOWED");
                w.HoursVisibility = hv;
                Perm.HoursSettingChanged(w);
            }
            w.DailyHours = Math.Clamp(s.DailyHours, 1, 24);
            w.OvertimeThresholdHours = Math.Clamp(s.OvertimeThresholdHours, 1, 168);
            w.WorkDays = s.WorkDays & 0b1111111;
            if (Enum.TryParse<DayOfWeek>(s.TimesheetDueDay, out var dd) && Enum.IsDefined(dd)) w.TimesheetDueDay = dd;
            if (TimeOnly.TryParse(s.TimesheetDueTime, out var dt)) w.TimesheetDueTime = dt;
            w.WeeklyReportEnabled = s.WeeklyReportEnabled;
            if (Enum.TryParse<DayOfWeek>(s.WeeklyReportDay, out var rd) && Enum.IsDefined(rd)) w.WeeklyReportDay = rd;
            if (TimeOnly.TryParse(s.WeeklyReportTime, out var rt)) w.WeeklyReportTime = rt;
            if (Enum.TryParse<ReportAudience>(s.WeeklyReportAudience, out var ra) && Enum.IsDefined(ra)) w.WeeklyReportAudience = ra;
            w.FestivalThemesEnabled = s.FestivalThemesEnabled;
            w.AllowThemeOptOut = s.AllowThemeOptOut;
            w.DisabledFestivals = string.Join(',', (s.DisabledFestivals ?? []).Where(k => FestivalCatalog.Find(k) is not null));
            if (Enum.TryParse<ProgramFiles>(s.ProgramFiles, out var pf) && Enum.IsDefined(pf)) w.ProgramFiles = pf;
            audit.Log(me.UserId, "workspace.settings_changed", "Workspace", w.Id, $"hoursVisibility={w.HoursVisibility}, programFiles={w.ProgramFiles}");
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToSettings(w));
        });

        // ---------- People ----------
        g.MapGet("/members", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var list = await db.Members.AsNoTracking().Include(m => m.User)
                .Where(m => m.Status != MemberStatus.Removed).ToListAsync(ct);
            list = [.. list.OrderBy(m => m.ShownName, StringComparer.CurrentCultureIgnoreCase)];
            // A guest gets the names of the people they work with, and nothing about how the company is organised.
            if (await Viewer.KnownPeopleAsync(db, me, ct) is { } known)
                return Results.Ok(list.Where(m => known.Contains(m.Id)).Select(m => m.Id == me.Id ? ToDto(m, true)
                    : ToDto(m, false) with { Name = m.ShownName == m.User!.Name ? m.User.Name : Member.NotJoined, Email = "", ReportsToMemberId = null, BackupApproverMemberId = null, TeamId = null, OfficeId = null, WeeklyHours = 0, WhatsAppOptIn = false }));
            return Results.Ok(list.Select(m => ToDto(m, me.Can(Perm.ManagePeople) || m.Id == me.Id)));
        });

        g.MapPost("/members/invite", async (InviteRequest req, CurrentMember me, AppDbContext db, EmailOutbox outbox,
            Audit audit, IConfiguration config, BillingService billing, Leaving leaving, PlatformAdmins platform, EmailLinks links, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Invite) is { } no) return no;
            var role = Enum.TryParse<MemberRole>(req.Role, out var r) && Enum.IsDefined(r) ? r : MemberRole.Member;
            if (role == MemberRole.Owner || role > me.Member!.Role) return Results.Problem("You can't give a role higher than your own.", statusCode: 403);
            if (!await Refs.MemberAsync(db, req.ReportsToMemberId, ct)) return Refs.Invalid("reportsToMemberId", "That manager isn't in this workspace.");
            if (!me.IsAdmin && req.ReportsToMemberId is { } boss && Raises(me, await db.Members.AsNoTracking().ToListAsync(ct), boss)) return OwnManager();
            if (!await Refs.TeamAsync(db, req.TeamId, ct)) return Refs.Invalid("teamId", "That team doesn't exist.");
            if (!await Refs.OfficeAsync(db, req.OfficeId, ct)) return Refs.Invalid("officeId", "That office doesn't exist.");
            var emails = (req.Emails ?? []).Select(LoginCodeService.Normalize).Where(Validation.IsEmail).Distinct().Take(50).ToList();
            if (emails.Count == 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["emails"] = ["Add at least one valid email."] });
            if (SignUpRules.RefuseInvites(me.Workspace!, emails, platform) is { } notThese) return notThese;

            await using var turn = await db.Database.BeginTransactionAsync(ct);
            await InviteLimits.TakeTurnAsync(db, me.WorkspaceId, ct);
            // Only people who aren't here yet need a seat.
            var here = await db.Members.Where(m => m.Status != MemberStatus.Removed).Select(m => m.User!.Email).ToListAsync(ct);
            var plan = await billing.CurrentAsync(me.WorkspaceId, ct);
            if (plan.Seats is { } seats && here.Count + emails.Except(here).Count() > seats)
                return Results.Problem($"Your {PlanCatalog.Name(plan.Plan)} plan covers {seats} people and you have {here.Count}. Add seats under Settings, Plan & billing.", statusCode: 409, title: "SEATS_FULL");

            if (await InviteLimits.RefuseAsync(db, config, me.WorkspaceId, plan.Plan, [.. emails.Except(here)], ct) is { } limit) return limit;

            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var inviter = await db.Users.AsNoTracking().FirstAsync(u => u.Id == me.UserId, ct);
            var created = new List<Member>();
            var i = await db.Members.CountAsync(ct);
            foreach (var email in emails)
            {
                var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
                if (user is null) { user = new User { Email = email, Name = email.Split('@')[0] }; db.Users.Add(user); }
                else if (await db.Members.AnyAsync(m => m.UserId == user.Id && m.Status != MemberStatus.Removed, ct)) continue;

                var existing = await db.Members.FirstOrDefaultAsync(m => m.UserId == user.Id, ct);
                var member = existing ?? new Member { UserId = user.Id };
                if (existing is not null) await leaving.DropPlacesAsync(existing.Id, ct); // left before that was done when leaving
                member.Role = role; member.Status = MemberStatus.Invited; member.NameHidden = true; member.BackupApproverMemberId = null;
                member.InvitedAt = DateTimeOffset.UtcNow; member.InvitedByMemberId = me.Id; member.InviteRemindedAt = null;
                member.ReportsToMemberId = req.ReportsToMemberId; member.TeamId = req.TeamId; member.OfficeId = req.OfficeId;
                member.WeeklyHours = Math.Clamp(req.WeeklyHours ?? 40, 0, 80);
                member.AvatarColor = AvatarColors[i++ % AvatarColors.Length];
                if (existing is null) db.Members.Add(member);
                member.User = user;
                created.Add(member);
                var (subject, html) = EmailTemplates.Invitation(inviter.Name, ws.Name, role.ToString(), email,
                    links.Invitation(member.Id, email));
                outbox.Queue(email, subject, html, "invite");
                audit.Log(me.UserId, "member.invited", "Member", member.Id, role.ToString());
            }
            await db.SaveChangesAsync(ct);
            await turn.CommitAsync(ct);
            // Nothing about the person: whether the address has an account elsewhere, and under which name, is not for us to tell.
            return Results.Ok(created.Select(m => new { m.Id, m.User!.Email, role = m.Role.ToString() }));
        }).RequireRateLimiting("heavy");

        // The same invitation once more, for someone who was given work and never came.
        g.MapPost("/members/{id:guid}/invite-again", async (Guid id, CurrentMember me, AppDbContext db, BillingService billing, EmailOutbox outbox, EmailLinks links, IConfiguration config, PlatformAdmins platform, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Invite) is { } no) return no;
            await using var turn = await db.Database.BeginTransactionAsync(ct);
            await InviteLimits.TakeTurnAsync(db, me.WorkspaceId, ct);
            var m = await db.Members.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id && x.Status != MemberStatus.Removed, ct);
            if (m is null) return Results.NotFound();
            if (m.Status != MemberStatus.Invited) return Results.Problem("They have already joined.", statusCode: 409, title: "JOINED");
            if (m.Role > me.Member!.Role) return Results.Problem("You can't do this for someone above you.", statusCode: 403, title: "NOT_ALLOWED");
            if (SignUpRules.RefuseInvites(me.Workspace!, [m.User!.Email], platform) is { } notThese) return notThese;
            var last = m.InviteRemindedAt > m.InvitedAt ? m.InviteRemindedAt : m.InvitedAt;
            if (last > DateTimeOffset.UtcNow.AddHours(-1)) return Results.Problem("An invitation went out less than an hour ago. Ask them to look in their spam folder too.", statusCode: 409, title: "JUST_SENT");
            if (await InviteLimits.RefuseAsync(db, config, me.WorkspaceId, (await billing.CurrentAsync(me.WorkspaceId, ct)).Plan, [m.User.Email], ct) is { } limit) return limit;
            m.InvitedAt = DateTimeOffset.UtcNow; m.InvitedByMemberId = me.Id; m.InviteRemindedAt = null;
            var inviter = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
            var (subject, html) = EmailTemplates.Invitation(inviter, me.Workspace!.Name, m.Role.ToString(), m.User.Email, links.Invitation(m.Id, m.User.Email), reminder: true);
            outbox.Queue(m.User.Email, subject, html, "invite");
            audit.Log(me.UserId, "member.invited", "Member", m.Id, m.Role.ToString());
            await db.SaveChangesAsync(ct);
            await turn.CommitAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        g.MapPut("/members/{id:guid}", async (Guid id, UpdateMemberRequest req, CurrentMember me, AppDbContext db, Audit audit, Microsoft.AspNetCore.SignalR.IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            await using var turn = await db.Database.BeginTransactionAsync(ct);
            if (!await PeopleTurn.TakeAsync(db, me, ct)) return Results.Unauthorized();
            var all = await db.Members.Include(m => m.User).Where(m => m.Status != MemberStatus.Removed).ToListAsync(ct);
            var m = all.FirstOrDefault(x => x.Id == id);
            if (m is null) return Results.NotFound();

            if (!me.Can(Perm.ManagePeople))
            {
                // A manager may keep their own people's title and hours right, if the workspace lets managers do that. Nothing else.
                if (!Perm.ManagersEditLine(me.Workspace!) || m.Role > me.Member!.Role || !OrgChart.Line(all, me.Member).Contains(id)) return Perm.Denied(Perm.ManagePeople);
                if (req.Role is not null && req.Role != m.Role.ToString() || req.ReportsToMemberId is { } r1 && r1 != m.ReportsToMemberId || req.BackupApproverMemberId is { } r2 && r2 != m.BackupApproverMemberId
                    || req.TeamId is { } r3 && r3 != m.TeamId || req.OfficeId is { } r4 && r4 != m.OfficeId || req.ClearManager && m.ReportsToMemberId is not null
                    || req.ClearTeam && m.TeamId is not null || req.ClearOffice && m.OfficeId is not null || req.ClearBackupApprover && m.BackupApproverMemberId is not null)
                    return Results.Problem("You can change the job title and weekly hours of your own team. Ask an owner or admin for the rest.", statusCode: 403, title: "NOT_ALLOWED");
            }
            // An admin can't change an owner, and so on down.
            if (m.Role > me.Member!.Role) return Results.Problem("You can't change someone above you.", statusCode: 403, title: "NOT_ALLOWED");

            // Being someone's manager or stand-in opens their hours, time off and projects. Only owners and admins may arrange that for themselves.
            var wantsBoss = req.ClearManager ? null : req.ReportsToMemberId ?? m.ReportsToMemberId;
            if (!me.IsAdmin && wantsBoss != m.ReportsToMemberId)
            {
                if (id == me.Id || OrgChart.Below(all, id).Contains(me.Id)) return Results.Problem("Only an owner or admin can change who you, or the people above you, report to.", statusCode: 403, title: "NOT_ALLOWED");
                if (wantsBoss is { } to && Raises(me, all, to)) return OwnManager();
            }
            if (!me.IsAdmin && req.BackupApproverMemberId == me.Id && !req.ClearBackupApprover && m.BackupApproverMemberId != me.Id) return OwnManager();

            var roleWas = m.Role;
            if (req.Role is not null && Enum.TryParse<MemberRole>(req.Role, out var role) && Enum.IsDefined(role) && role != m.Role)
            {
                if (role > me.Member.Role) return Results.Problem("You can't give a role higher than your own.", statusCode: 403, title: "NOT_ALLOWED");
                if (m.Role == MemberRole.Owner && all.Count(x => x.Role == MemberRole.Owner && x.Status == MemberStatus.Active) == 1)
                    return Results.Problem("The workspace needs at least one owner.", statusCode: 409);
                audit.Log(me.UserId, "member.role_changed", "Member", m.Id, $"{m.ShownName}: {m.Role} to {role}");
                m.Role = role;
            }
            if (req.ReportsToMemberId is { } rt && all.All(x => x.Id != rt)) return Refs.Invalid("reportsToMemberId", "That manager isn't in this workspace.");
            if (req.ReportsToMemberId is { } g && g != m.ReportsToMemberId && all.First(x => x.Id == g).Role == MemberRole.Guest) return Refs.Invalid("reportsToMemberId", "A guest can't manage people.");
            if (req.BackupApproverMemberId is { } ba && all.All(x => x.Id != ba)) return Refs.Invalid("backupApproverMemberId", "That person isn't in this workspace.");
            if (!await Refs.TeamAsync(db, req.TeamId, ct)) return Refs.Invalid("teamId", "That team doesn't exist.");
            if (!await Refs.OfficeAsync(db, req.OfficeId, ct)) return Refs.Invalid("officeId", "That office doesn't exist.");
            var newManager = req.ClearManager ? null : req.ReportsToMemberId ?? m.ReportsToMemberId;
            if (OrgChart.WouldLoop(all, m.Id, newManager)) return Results.Problem("That would make a loop in the org chart.", statusCode: 409);
            m.ReportsToMemberId = newManager;
            if (req.ClearBackupApprover) m.BackupApproverMemberId = null; else if (req.BackupApproverMemberId is { } b && b != m.Id) m.BackupApproverMemberId = b;
            if (req.Title is not null) m.Title = Validation.Clean(req.Title, 80);
            if (req.ClearTeam) m.TeamId = null; else if (req.TeamId is not null) m.TeamId = req.TeamId;
            if (req.ClearOffice) m.OfficeId = null; else if (req.OfficeId is not null) m.OfficeId = req.OfficeId;
            if (req.WeeklyHours is { } h) m.WeeklyHours = Math.Clamp(h, 0, 80);
            audit.Log(me.UserId, "member.updated", "Member", m.Id);
            await db.SaveChangesAsync(ct);
            await turn.CommitAsync(ct);
            await LiveChats.RecheckAsync(db, hub, me.WorkspaceId, ct);
            if (m.Role != roleWas) LiveConnections.End(m.Id);
            return Results.Ok(ToDto(m, me.Can(Perm.ManagePeople) || m.Id == me.Id));
        });

        // What still hangs on someone, shown before they are removed.
        g.MapGet("/members/{id:guid}/handover", async (Guid id, CurrentMember me, AppDbContext db, Leaving leaving, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePeople) is { } no) return no;
            var m = await db.Members.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Status != MemberStatus.Removed, ct);
            if (m is null) return Results.NotFound();
            if (m.Role > me.Member!.Role) return Results.Problem("You can't remove someone above you.", statusCode: 403, title: "NOT_ALLOWED");
            return Results.Ok(await leaving.LookAsync(m, ct));
        });

        g.MapDelete("/members/{id:guid}", async (Guid id, Guid? tasksTo, Guid? projectsTo, CurrentMember me, AppDbContext db, Leaving leaving, Notifier notify, Audit audit, Microsoft.AspNetCore.SignalR.IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (!await PeopleTurn.TakeAsync(db, me, ct)) return Results.Unauthorized();
            if (me.Refuse(Perm.ManagePeople) is { } no) return no;
            if (id == me.Id) return Results.Problem("You can't remove yourself. Ask another owner or admin.", statusCode: 403);
            var m = await db.Members.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();
            if (m.Role > me.Member!.Role) return Results.Problem("You can't remove someone above you.", statusCode: 403, title: "NOT_ALLOWED");
            if (m.Status == MemberStatus.Removed) return Results.NoContent();
            foreach (var (to, field) in new[] { (tasksTo, "tasksTo"), (projectsTo, "projectsTo") })
                if (to is { } t && (t == id || await db.Members.AsNoTracking().FirstOrDefaultAsync(x => x.Id == t && x.Status == MemberStatus.Active, ct) is not { } who || field == "projectsTo" && who.Role == MemberRole.Guest))
                    return Refs.Invalid(field, field == "tasksTo" ? "Pick someone who has joined." : "Pick someone who has joined and isn't a guest.");
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var name = m.ShownName;
            var done = await leaving.RemoveAsync(ws, m, me, tasksTo, projectsTo, ct);
            string Tasks() => $"{done.Tasks} task{(done.Tasks == 1 ? "" : "s")}"; string Projects() => $"{done.Projects} project{(done.Projects == 1 ? "" : "s")}";
            // One notice for each person, whatever they receive. The names of tasks stay in the app.
            var parts = new List<(Guid To, string What, string Link)>();
            if (tasksTo is { } a && done.Tasks > 0) parts.Add((a, Tasks(), $"/tasks?assignee={a}"));
            if (projectsTo is { } b && done.Projects > 0) parts.Add((b, Projects(), "/projects"));
            foreach (var p in parts.Where(p => p.To != me.Id).GroupBy(p => p.To))
                await notify.NotifyAsync(p.Key, "handover", $"You now look after the work of {name}", string.Join(" and ", p.Select(x => x.What)), p.First().Link,
                    mail: n => new Mail(EmailTopic.Tasks, n.Title, EmailTemplates.Notification(n.Kind, n.Title, n.Body, notify.App + n.Link)), ct: ct);
            audit.Log(me.UserId, "member.removed", "Member", m.Id, $"{name}{(done.Tasks + done.Projects > 0 ? $", handed over {string.Join(" and ", new[] { done.Tasks > 0 ? Tasks() : "", done.Projects > 0 ? Projects() : "" }.Where(x => x.Length > 0))}" : "")}");
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            LiveSessions.EndMember(m.Id);
            await LiveChats.RecheckAsync(db, hub, me.WorkspaceId, ct);
            LiveConnections.End(id);
            return Results.Ok(done);
        });

        // People who left. Those whose details were erased are not among them.
        g.MapGet("/members/former", async (CurrentMember me, AppDbContext db, CancellationToken ct) => me.Refuse(Perm.ManagePeople) is { } no ? no
            : Results.Ok(await db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Removed && !m.User!.Email.EndsWith(Erasure.Nobody)).OrderBy(m => m.NameHidden ? m.User!.Email : m.User!.Name)
                .Select(m => new { m.Id, Name = m.NameHidden ? m.User!.Email : m.User!.Name, m.User!.Email, role = m.Role.ToString(), m.Title, m.AvatarColor }).ToListAsync(ct)));

        // They get an invitation again and are back once they sign in. Their tasks and hours are still theirs; projects and chats are given anew.
        g.MapPost("/members/{id:guid}/restore", async (Guid id, CurrentMember me, AppDbContext db, BillingService billing, EmailOutbox outbox, EmailLinks links, Leaving leaving, IConfiguration config, PlatformAdmins platform, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePeople) is { } no) return no;
            await using var turn = await db.Database.BeginTransactionAsync(ct);
            await InviteLimits.TakeTurnAsync(db, me.WorkspaceId, ct);
            var m = await db.Members.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id && x.Status == MemberStatus.Removed, ct);
            if (m is null || m.User!.Email.EndsWith(Erasure.Nobody)) return Results.NotFound();
            if (m.Role > me.Member!.Role) return Results.Problem("You can't bring back someone above you.", statusCode: 403, title: "NOT_ALLOWED");
            if (SignUpRules.RefuseInvites(me.Workspace!, [m.User.Email], platform) is { } notThese) return notThese;
            var plan = await billing.CurrentAsync(me.WorkspaceId, ct);
            var here = await db.Members.CountAsync(x => x.Status != MemberStatus.Removed, ct);
            if (plan.Seats is { } seats && here + 1 > seats) return Results.Problem($"Your {PlanCatalog.Name(plan.Plan)} plan covers {seats} people and you have {here}. Add seats under Settings, Plan & billing.", statusCode: 409, title: "SEATS_FULL");
            if (await InviteLimits.RefuseAsync(db, config, me.WorkspaceId, plan.Plan, [m.User.Email], ct) is { } limit) return limit;
            m.Status = MemberStatus.Invited; m.InvitedAt = DateTimeOffset.UtcNow; m.InvitedByMemberId = me.Id; m.InviteRemindedAt = null;
            if (m.ReportsToMemberId is { } boss && !await db.Members.AnyAsync(x => x.Id == boss && x.Status != MemberStatus.Removed, ct)) m.ReportsToMemberId = null;
            m.BackupApproverMemberId = null;
            await leaving.DropPlacesAsync(m.Id, ct); // left before that was done when leaving
            var inviter = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
            var (subject, html) = EmailTemplates.Invitation(inviter, me.Workspace!.Name, m.Role.ToString(), m.User.Email, links.Invitation(m.Id, m.User.Email));
            outbox.Queue(m.User.Email, subject, html, "invite");
            audit.Log(me.UserId, "member.brought_back", "Member", m.Id, m.ShownName);
            m.NameHidden = true;
            await db.SaveChangesAsync(ct);
            await turn.CommitAsync(ct);
            return Results.Ok(ToDto(m, true));
        }).RequireRateLimiting("heavy");

        g.MapPut("/me/profile", async (ProfileRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var m = await db.Members.Include(x => x.User).FirstAsync(x => x.Id == me.Id, ct);
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            if (Names.Refuse(req.Name, "name", m.User!.Name) is { } badName) return badName;
            if (Names.Clean(req.Name, 120) is { Length: > 0 } newName) m.User.Name = newName;
            if (req.Phone is not null)
            {
                var phone = new string(req.Phone.Where(c => char.IsDigit(c) || c == '+').ToArray());
                if (phone.Length > 0 && (phone.Length < 8 || phone.Length > 16)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["phone"] = ["Use the full number with country code, e.g. +91 98765 43210."] });
                m.Phone = phone.Length == 0 ? null : phone;
            }
            if (req.WhatsAppOptIn is { } w) m.WhatsAppOptIn = w && m.Phone is not null;
            if (req.ThemeOptOut is { } t && ws.AllowThemeOptOut) m.ThemeOptOut = t;
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(m, true));
        });

        // ---------- Teams, offices, holidays ----------
        g.MapGet("/teams", async (CurrentMember me, AppDbContext db, CancellationToken ct) => Results.Ok(me.IsGuest ? [] : await db.Teams.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)));
        g.MapPost("/teams", async (TeamRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            if (Validation.Required(req.Name, "name", "Give the team a name.") is { } bad) return bad;
            if (Names.Refuse(req.Name, "name") is { } badName) return badName;
            if (!await Refs.MemberAsync(db, req.HeadMemberId, ct)) return Refs.Invalid("headMemberId", "That person isn't in this workspace.");
            var t = new Team { Name = Names.Clean(req.Name, 60), Color = Validation.Color(req.Color, "#CDBEFF"), HeadMemberId = req.HeadMemberId };
            db.Teams.Add(t); await db.SaveChangesAsync(ct);
            return Results.Ok(t);
        });
        g.MapPut("/teams/{id:guid}", async (Guid id, TeamRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            var t = await db.Teams.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!await Refs.MemberAsync(db, req.HeadMemberId, ct)) return Refs.Invalid("headMemberId", "That person isn't in this workspace.");
            if (Names.Refuse(req.Name, "name", t.Name) is { } badName) return badName;
            if (Names.Clean(req.Name, 60) is { Length: > 0 } teamName) t.Name = teamName;
            t.Color = Validation.Color(req.Color, t.Color); t.HeadMemberId = req.HeadMemberId;
            await db.SaveChangesAsync(ct);
            return Results.Ok(t);
        });
        g.MapDelete("/teams/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            await db.Members.Where(m => m.TeamId == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.TeamId, (Guid?)null), ct);
            await db.Teams.Where(t => t.Id == id).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        g.MapGet("/offices", async (CurrentMember me, AppDbContext db, CancellationToken ct) => Results.Ok(me.IsGuest ? [] : await db.Offices.AsNoTracking().OrderBy(o => o.City).ToListAsync(ct)));
        g.MapPost("/offices", async (OfficeRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            if (Validation.Required(req.City, "city", "Add the city.") is { } bad) return bad;
            var o = new Office { City = Validation.Clean(req.City, 60), StateCode = Validation.Clean(req.StateCode, 3).ToUpperInvariant() };
            db.Offices.Add(o); await db.SaveChangesAsync(ct);
            return Results.Ok(o);
        });
        g.MapDelete("/offices/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            await db.Members.Where(m => m.OfficeId == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.OfficeId, (Guid?)null), ct);
            await db.Holidays.Where(h => h.OfficeId == id).ExecuteDeleteAsync(ct);
            await db.Offices.Where(o => o.Id == id).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        g.MapGet("/holidays", async (int? year, AppDbContext db, CancellationToken ct) =>
        {
            var q = db.Holidays.AsNoTracking();
            if (year is { } y) q = q.Where(h => h.Date.Year == y);
            return Results.Ok(await q.OrderBy(h => h.Date).ToListAsync(ct));
        });
        g.MapPost("/holidays", async (HolidayRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            if (Validation.Required(req.Name, "name", "Name the holiday.") is { } bad) return bad;
            if (!await Refs.OfficeAsync(db, req.OfficeId, ct)) return Refs.Invalid("officeId", "That office doesn't exist.");
            var h = new Holiday { Name = Validation.Clean(req.Name, 80), Date = req.Date, OfficeId = req.OfficeId, IsDayOff = req.IsDayOff,
                FestivalKey = FestivalCatalog.Find(req.FestivalKey)?.Key };
            db.Holidays.Add(h); await db.SaveChangesAsync(ct);
            return Results.Ok(h);
        });
        g.MapDelete("/holidays/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            await db.Holidays.Where(h => h.Id == id).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // ---------- Festival themes ----------
        g.MapGet("/festivals", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var off = ws.DisabledFestivals.Split(',', StringSplitOptions.RemoveEmptyEntries);
            return Results.Ok(FestivalCatalog.All.Select(f => new { f.Key, f.Name, f.StateCodes, f.Garland, Enabled = !off.Contains(f.Key) }));
        });

        // The theme for today, for this person's office. Null when there's no festival, it's switched off, or they opted out.
        g.MapGet("/theme", async (DateOnly? date, CurrentMember me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            if (!ws.FestivalThemesEnabled || (ws.AllowThemeOptOut && me.Member!.ThemeOptOut)) return Results.Ok<ThemeDto?>(null);
            var today = date ?? WorkCalendar.Today(ws, clock);
            var office = me.Member!.OfficeId;
            var near = await db.Holidays.AsNoTracking().Where(x => (x.OfficeId == null || x.OfficeId == office) && x.Date >= today && x.Date <= today.AddDays(7)).OrderBy(x => x.Date).ToListAsync(ct);
            var off = ws.DisabledFestivals.Split(',');
            // A workspace without the big festivals in its own list (one brought over from the earlier product, for example) goes by the national one.
            near = [.. near.Concat(HolidayLists.Festivals(today, today.AddDays(7)).Where(f => !near.Any(n => n.FestivalKey == f.FestivalKey)).Select(f => new Holiday { Name = f.Name, Date = f.Date, IsDayOff = false, FestivalKey = f.FestivalKey })).OrderBy(x => x.Date)];
            var h = near.FirstOrDefault(x => FestivalCatalog.Find(x.FestivalKey) is { } k && !off.Contains(k.Key) && WorkCalendar.FestivalShows(ws.WorkDays, x.Date, near.Where(d => d.IsDayOff).Select(d => d.Date).ToHashSet(), today));
            if (FestivalCatalog.Find(h?.FestivalKey) is not { } f) return Results.Ok<ThemeDto?>(null);
            return Results.Ok<ThemeDto?>(new ThemeDto(f.Key, f.Name, f.Background, f.Pattern, f.Garland, f.Accent, f.Greeting));
        });
    }
}
