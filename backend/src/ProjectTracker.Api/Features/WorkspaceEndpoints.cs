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

    public static MemberDto ToDto(Member m, bool showPhone) => new(m.Id, m.UserId, m.User?.Name ?? "", m.User?.Email ?? "",
        m.Role.ToString(), m.Status.ToString(), m.Title, m.ReportsToMemberId, m.BackupApproverMemberId, m.TeamId,
        m.OfficeId, m.WeeklyHours, m.AvatarColor, showPhone ? m.Phone : null, m.WhatsAppOptIn);

    public static WorkspaceSettings ToSettings(Workspace w) => new(w.Name, w.TimeZone, w.HoursVisibility.ToString(),
        w.DailyHours, w.OvertimeThresholdHours, w.WorkDays, w.TimesheetDueDay.ToString(), w.TimesheetDueTime.ToString("HH:mm"),
        w.WeeklyReportEnabled, w.WeeklyReportDay.ToString(), w.WeeklyReportTime.ToString("HH:mm"),
        w.WeeklyReportAudience.ToString(), w.FestivalThemesEnabled, w.AllowThemeOptOut,
        w.DisabledFestivals.Split(',', StringSplitOptions.RemoveEmptyEntries), w.DefaultProjectVisibility.ToString(), w.ProgramFiles.ToString()); // set under Roles and permissions

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        g.MapGet("/workspace", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
            Results.Ok(ToSettings(await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct))));

        g.MapPut("/workspace", async (WorkspaceSettings s, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Settings) is { } no) return no;
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            w.Name = Validation.Clean(s.Name, 120) is { Length: > 0 } n ? n : w.Name;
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
            if (Enum.TryParse<DayOfWeek>(s.TimesheetDueDay, out var dd)) w.TimesheetDueDay = dd;
            if (TimeOnly.TryParse(s.TimesheetDueTime, out var dt)) w.TimesheetDueTime = dt;
            w.WeeklyReportEnabled = s.WeeklyReportEnabled;
            if (Enum.TryParse<DayOfWeek>(s.WeeklyReportDay, out var rd)) w.WeeklyReportDay = rd;
            if (TimeOnly.TryParse(s.WeeklyReportTime, out var rt)) w.WeeklyReportTime = rt;
            if (Enum.TryParse<ReportAudience>(s.WeeklyReportAudience, out var ra)) w.WeeklyReportAudience = ra;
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
                .Where(m => m.Status != MemberStatus.Removed).OrderBy(m => m.User!.Name).ToListAsync(ct);
            // A guest gets the names of the people they work with, and nothing about how the company is organised.
            if (await Viewer.KnownPeopleAsync(db, me, ct) is { } known)
                return Results.Ok(list.Where(m => known.Contains(m.Id)).Select(m => m.Id == me.Id ? ToDto(m, true)
                    : ToDto(m, false) with { Email = "", ReportsToMemberId = null, BackupApproverMemberId = null, TeamId = null, OfficeId = null, WeeklyHours = 0, WhatsAppOptIn = false }));
            return Results.Ok(list.Select(m => ToDto(m, me.Can(Perm.ManagePeople) || m.Id == me.Id)));
        });

        g.MapPost("/members/invite", async (InviteRequest req, CurrentMember me, AppDbContext db, EmailOutbox outbox,
            Audit audit, IConfiguration config, BillingService billing, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Invite) is { } no) return no;
            var role = Enum.TryParse<MemberRole>(req.Role, out var r) && Enum.IsDefined(r) ? r : MemberRole.Member;
            if (role == MemberRole.Owner || role > me.Member!.Role) return Results.Problem("You can't give a role higher than your own.", statusCode: 403);
            if (!await Refs.MemberAsync(db, req.ReportsToMemberId, ct)) return Refs.Invalid("reportsToMemberId", "That manager isn't in this workspace.");
            if (!await Refs.TeamAsync(db, req.TeamId, ct)) return Refs.Invalid("teamId", "That team doesn't exist.");
            if (!await Refs.OfficeAsync(db, req.OfficeId, ct)) return Refs.Invalid("officeId", "That office doesn't exist.");
            var emails = (req.Emails ?? []).Select(LoginCodeService.Normalize).Where(Validation.IsEmail).Distinct().Take(50).ToList();
            if (emails.Count == 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["emails"] = ["Add at least one valid email."] });

            // Only people who aren't here yet need a seat.
            var here = await db.Members.Where(m => m.Status != MemberStatus.Removed).Select(m => m.User!.Email).ToListAsync(ct);
            var plan = await billing.CurrentAsync(me.WorkspaceId, ct);
            if (plan.Seats is { } seats && here.Count + emails.Except(here).Count() > seats)
                return Results.Problem($"Your {PlanCatalog.Name(plan.Plan)} plan covers {seats} people and you have {here.Count}. Add seats under Settings, Plan & billing.", statusCode: 409, title: "SEATS_FULL");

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
                member.Role = role; member.Status = MemberStatus.Invited;
                member.InvitedAt = DateTimeOffset.UtcNow; member.InvitedByMemberId = me.Id; member.InviteRemindedAt = null;
                member.ReportsToMemberId = req.ReportsToMemberId; member.TeamId = req.TeamId; member.OfficeId = req.OfficeId;
                member.WeeklyHours = Math.Clamp(req.WeeklyHours ?? 40, 0, 80);
                member.AvatarColor = AvatarColors[i++ % AvatarColors.Length];
                if (existing is null) db.Members.Add(member);
                member.User = user;
                created.Add(member);
                var (subject, html) = EmailTemplates.Invitation(inviter.Name, ws.Name, role.ToString(), email,
                    (config["App:PublicUrl"] ?? "http://localhost:5173") + "/sign-in?email=" + Uri.EscapeDataString(email));
                outbox.Queue(email, subject, html);
                audit.Log(me.UserId, "member.invited", "Member", member.Id, role.ToString());
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(created.Select(m => ToDto(m, true)));
        }).RequireRateLimiting("heavy");

        g.MapPut("/members/{id:guid}", async (Guid id, UpdateMemberRequest req, CurrentMember me, AppDbContext db, Audit audit, Microsoft.AspNetCore.SignalR.IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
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

            if (req.Role is not null && Enum.TryParse<MemberRole>(req.Role, out var role) && Enum.IsDefined(role) && role != m.Role)
            {
                if (role > me.Member.Role) return Results.Problem("You can't give a role higher than your own.", statusCode: 403, title: "NOT_ALLOWED");
                if (m.Role == MemberRole.Owner && all.Count(x => x.Role == MemberRole.Owner && x.Status == MemberStatus.Active) == 1)
                    return Results.Problem("The workspace needs at least one owner.", statusCode: 409);
                audit.Log(me.UserId, "member.role_changed", "Member", m.Id, $"{m.User!.Name}: {m.Role} to {role}");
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
            await LiveChats.RecheckAsync(db, hub, me.WorkspaceId, ct);
            return Results.Ok(ToDto(m, true));
        });

        g.MapDelete("/members/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, Audit audit, Microsoft.AspNetCore.SignalR.IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePeople) is { } no) return no;
            if (id == me.Id) return Results.Problem("You can't remove yourself. Ask another owner or admin.", statusCode: 403);
            var m = await db.Members.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();
            if (m.Role > me.Member!.Role) return Results.Problem("You can't remove someone above you.", statusCode: 403, title: "NOT_ALLOWED");
            m.Status = MemberStatus.Removed;
            // Their sessions for this workspace end now.
            await db.RefreshTokens.Where(r => r.UserId == m.UserId && r.WorkspaceId == m.WorkspaceId && r.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTimeOffset.UtcNow), ct);
            await db.Members.Where(x => x.ReportsToMemberId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReportsToMemberId, m.ReportsToMemberId), ct);
            audit.Log(me.UserId, "member.removed", "Member", m.Id);
            await db.SaveChangesAsync(ct);
            await LiveChats.RecheckAsync(db, hub, me.WorkspaceId, ct);
            return Results.NoContent();
        });

        g.MapPut("/me/profile", async (ProfileRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var m = await db.Members.Include(x => x.User).FirstAsync(x => x.Id == me.Id, ct);
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            if (!string.IsNullOrWhiteSpace(req.Name)) m.User!.Name = Validation.Clean(req.Name, 120);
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
            if (!await Refs.MemberAsync(db, req.HeadMemberId, ct)) return Refs.Invalid("headMemberId", "That person isn't in this workspace.");
            var t = new Team { Name = Validation.Clean(req.Name, 60), Color = Validation.Color(req.Color, "#CDBEFF"), HeadMemberId = req.HeadMemberId };
            db.Teams.Add(t); await db.SaveChangesAsync(ct);
            return Results.Ok(t);
        });
        g.MapPut("/teams/{id:guid}", async (Guid id, TeamRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            var t = await db.Teams.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (!await Refs.MemberAsync(db, req.HeadMemberId, ct)) return Refs.Invalid("headMemberId", "That person isn't in this workspace.");
            if (Validation.Clean(req.Name, 60) is { Length: > 0 } teamName) t.Name = teamName;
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
            // Show the theme on the day itself and the day before.
            var h = await db.Holidays.AsNoTracking()
                .Where(x => x.FestivalKey != null && (x.OfficeId == null || x.OfficeId == office)
                            && x.Date >= today && x.Date <= today.AddDays(1))
                .OrderBy(x => x.Date).FirstOrDefaultAsync(ct);
            var f = FestivalCatalog.Find(h?.FestivalKey);
            if (f is null || ws.DisabledFestivals.Split(',').Contains(f.Key)) return Results.Ok<ThemeDto?>(null);
            return Results.Ok<ThemeDto?>(new ThemeDto(f.Key, f.Name, f.Background, f.Pattern, f.Garland, f.Accent, f.Greeting));
        });
    }
}
