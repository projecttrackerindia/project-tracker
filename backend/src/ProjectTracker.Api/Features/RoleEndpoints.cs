using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record RolesRequest(Dictionary<string, string[]>? Roles, bool? ManagersSeeHours, bool? ManagersEditTeam, string? NewProjects);
public record AllProjectsRequest(string? Visibility);
public record TransferRequest(Guid MemberId, string? ConfirmName);

/// <summary>Settings, Roles and permissions. The rules themselves are in Services/Permissions.cs.</summary>
public static class RoleEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        g.MapGet("/roles", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
            me.IsAdmin ? Results.Ok(await ViewAsync(me, db, ct)) : OnlyAdmins());

        // Owners set every role but their own; admins set the roles below theirs, so nobody can give themselves more.
        g.MapPut("/roles", async (RolesRequest req, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (!me.IsAdmin) return OnlyAdmins();
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            var was = Perm.Roles.ToDictionary(r => r, r => Perm.For(w, r).ToHashSet());
            var (sawHours, edited, start) = (w.HoursVisibility != HoursVisibility.AdminsOnly, Perm.ManagersEditLine(w), w.DefaultProjectVisibility);
            var wanted = new Dictionary<MemberRole, HashSet<string>>();
            foreach (var (name, keys) in req.Roles ?? [])
            {
                if (!Enum.TryParse<MemberRole>(name, true, out var role) || !Enum.IsDefined(role)) return Refs.Invalid("roles", "There is no such role.");
                var set = (keys ?? []).ToHashSet();
                if (set.Any(k => Perm.All.All(p => p.Key != k))) return Refs.Invalid("roles", "There is no such permission.");
                if (role >= me.Member!.Role) // sent back unchanged is fine: the page always sends the whole table
                {
                    if (!set.SetEquals(was[role])) return Results.Problem(role == MemberRole.Owner ? "Owners can always do everything." : "Only an owner can change what admins can do.", statusCode: 403, title: "NOT_ALLOWED");
                    continue;
                }
                wanted[role] = set;
            }
            Perm.Save(w, wanted, req.ManagersSeeHours ?? sawHours, req.ManagersEditTeam ?? edited);
            if (Enum.TryParse<ProjectVisibility>(req.NewProjects, out var v) && Enum.IsDefined(v)) w.DefaultProjectVisibility = v;

            var changes = new List<string>();
            foreach (var r in Perm.Roles)
            {
                var now = Perm.For(w, r).ToHashSet();
                string Names(IEnumerable<string> k) => string.Join(", ", Perm.All.Where(p => k.Contains(p.Key)).Select(p => p.Label.ToLowerInvariant()));
                var (more, less) = (now.Except(was[r]).ToList(), was[r].Except(now).ToList());
                if (more.Count > 0) changes.Add($"{r}: can now {Names(more)}");
                if (less.Count > 0) changes.Add($"{r}: no longer {Names(less)}");
            }
            if (w.HoursVisibility != HoursVisibility.AdminsOnly != sawHours) changes.Add(sawHours ? "Managers no longer see their team's hours" : "Managers can see their team's hours");
            if (Perm.ManagersEditLine(w) != edited) changes.Add(edited ? "Managers no longer change titles and hours" : "Managers can change titles and hours of their team");
            if (w.DefaultProjectVisibility != start) changes.Add(w.DefaultProjectVisibility == ProjectVisibility.Team ? "New projects start as only their team" : "New projects start as everyone");
            foreach (var c in changes) audit.Log(me.UserId, "roles.changed", "Workspace", w.Id, c);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ViewAsync(me, db, ct));
        });

        // One switch for every project, archived ones too: for teams that worked with private projects before.
        g.MapPut("/roles/projects", async (AllProjectsRequest req, CurrentMember me, AppDbContext db, Audit audit, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            if (!me.IsAdmin) return OnlyAdmins();
            if (!Enum.TryParse<ProjectVisibility>(req.Visibility, out var v) || !Enum.IsDefined(v)) return Refs.Invalid("visibility", "Pick who can see the projects.");
            var n = await db.Projects.Where(p => p.Visibility != v).ExecuteUpdateAsync(s => s.SetProperty(p => p.Visibility, v), ct);
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            w.DefaultProjectVisibility = v;
            audit.Log(me.UserId, "roles.changed", "Workspace", w.Id, $"All projects are now for {(v == ProjectVisibility.Team ? "only their team" : "everyone")} ({n} changed)");
            await db.SaveChangesAsync(ct);
            await LiveChats.RecheckAsync(db, hub, me.WorkspaceId, ct);
            return Results.Ok(await ViewAsync(me, db, ct));
        });

        // The person hands over, and stays as an admin. They type the workspace name, so it can't happen by a slip.
        g.MapPost("/roles/transfer-ownership", async (TransferRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, CancellationToken ct) =>
        {
            await using var turn = await db.Database.BeginTransactionAsync(ct);
            if (!await PeopleTurn.TakeAsync(db, me, ct)) return Results.Unauthorized();
            if (me.Member!.Role != MemberRole.Owner) return Results.Problem("Only an owner can hand over the workspace.", statusCode: 403, title: "NOT_ALLOWED");
            var w = await db.Workspaces.AsNoTracking().FirstAsync(x => x.Id == me.WorkspaceId, ct);
            if (!string.Equals((req.ConfirmName ?? "").Trim(), w.Name.Trim(), StringComparison.OrdinalIgnoreCase)) return Refs.Invalid("confirmName", "Type the workspace name to confirm.");
            var to = await db.Members.Include(m => m.User).FirstOrDefaultAsync(m => m.Id == req.MemberId && m.Id != me.Id && m.Status == MemberStatus.Active, ct);
            if (to is null) return Refs.Invalid("memberId", "Pick someone who has already joined.");
            if (to.Role == MemberRole.Guest) return Refs.Invalid("memberId", "A guest can't own the workspace. Make them a member first.");
            var self = await db.Members.Include(m => m.User).FirstAsync(m => m.Id == me.Id, ct);
            to.Role = MemberRole.Owner; self.Role = MemberRole.Admin;
            audit.Log(me.UserId, "ownership.transferred", "Member", to.Id, $"{self.User!.Name} to {to.User!.Name}");
            await notify.NotifyAsync(to.Id, "ownership", $"You now own {w.Name}", $"{self.User.Name} handed the workspace over to you.", "/settings/roles", email: true, ct: ct);
            await db.SaveChangesAsync(ct);
            await turn.CommitAsync(ct);
            LiveConnections.End(to.Id, self.Id);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        // What one person can do and why, for their card. They can look at their own.
        g.MapGet("/members/{id:guid}/access", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var all = await db.Members.AsNoTracking().Where(m => m.Status != MemberStatus.Removed).ToListAsync(ct);
            var m = all.FirstOrDefault(x => x.Id == id);
            if (m is null) return Results.NotFound();
            if (id != me.Id && !me.Can(Perm.ManagePeople) && !OrgChart.Line(all, me.Member!).Contains(id)) return Perm.Denied(Perm.ManagePeople);
            var w = me.Workspace!;
            var line = m.Role == MemberRole.Guest ? [] : OrgChart.Below(all, id);
            return Results.Ok(new
            {
                role = m.Role.ToString(), meaning = Perm.Meaning(m.Role), manages = line, direct = line.Count == 0 ? 0 : all.Count(x => x.ReportsToMemberId == id),
                standsInFor = all.Where(x => x.BackupApproverMemberId == id).Select(x => x.Id),
                leads = await db.Projects.AsNoTracking().Where(p => p.LeadMemberId == id && p.ArchivedAt == null).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync(ct),
                can = Perm.All.Select(p => new { p.Key, p.Label, on = Perm.Has(w, m.Role, p.Key) }),
                managersSeeHours = w.HoursVisibility != HoursVisibility.AdminsOnly, managersEditTeam = Perm.ManagersEditLine(w),
            });
        });
    }

    private static IResult OnlyAdmins() => Results.Problem("Only owners and admins can open roles and permissions.", statusCode: 403, title: "NOT_ALLOWED");

    private static async Task<object> ViewAsync(CurrentMember me, AppDbContext db, CancellationToken ct)
    {
        var w = await db.Workspaces.AsNoTracking().FirstAsync(x => x.Id == me.WorkspaceId, ct);
        var people = await db.Members.Where(m => m.Status != MemberStatus.Removed).GroupBy(m => m.Role).Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var projects = await db.Projects.GroupBy(p => p.Visibility).Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        string[] logged = ["roles.changed", "member.role_changed", "ownership.transferred", "project.visibility_changed"];
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.WorkspaceId == me.WorkspaceId && logged.Contains(a.Action)).OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).Take(30)
            .Select(a => new { a.Id, a.Action, at = a.CreatedAt, detail = a.Details, by = db.Users.Where(u => u.Id == a.ActorUserId).Select(u => u.Name).FirstOrDefault() }).ToListAsync(ct);
        return new
        {
            permissions = Perm.All.Select(p => new { p.Key, p.Group, p.Label, p.Hint, lowest = p.Lowest.ToString(), p.Fixed }),
            roles = Perm.Roles.Select(r => new { name = r.ToString(), meaning = Perm.Meaning(r), people = people.GetValueOrDefault(r), editable = r < me.Member!.Role, can = Perm.For(w, r) }),
            managersSeeHours = w.HoursVisibility != HoursVisibility.AdminsOnly, managersEditTeam = Perm.ManagersEditLine(w),
            newProjects = w.DefaultProjectVisibility.ToString(),
            projects = new { everyone = projects.GetValueOrDefault(ProjectVisibility.Everyone), team = projects.GetValueOrDefault(ProjectVisibility.Team) },
            presets = Perm.Presets(), log,
        };
    }
}
