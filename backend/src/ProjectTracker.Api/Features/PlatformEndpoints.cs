using System.Text;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record GrantRequest(string? Plan, int? Seats, DateOnly? Until);
public record SuspendRequest(string? Reason);
public record PlatformSettingsRequest(bool SignUpsOpen, string? Announcement, bool? AssistantOn = null);

/// <summary>
/// The owner's panel, for the people who run the product (Platform:Admins). It shows accounts, plans, payments and health.
/// It never returns tasks, messages, files, hours, questions to the assistant or anything else customers write.
/// </summary>
public static class PlatformEndpoints
{
    public static void Map(WebApplication app)
    {
        // Everyone signed in: the announcement banner.
        app.MapGet("/api/announcement", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok(new { text = await db.PlatformSettings.AsNoTracking().Where(s => s.Key == "announcement").Select(s => s.Value).FirstOrDefaultAsync(ct) ?? "" })).RequireAuthorization("member");

        // Not a member's sign-in: the console has its own, with a passkey (Security/OwnerAuth.cs).
        var g = app.MapGroup("/api/platform").AddEndpointFilter(OwnerEndpoints.Guard);

        CallEndpoints.MapHost(g);

        g.MapGet("/overview", async (AppDbContext db, MeetHost calls, BillingOptions opts, AiOptions ai, AiMeter meter, Services.Files.VirusScanner scanner, TimeProvider clock, IConfiguration config, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            DateTimeOffset day = now.AddDays(-1), week = now.AddDays(-7), month = now.AddDays(-30), eight = now.AddDays(-56);
            var spaces = await db.Workspaces.AsNoTracking().ToListAsync(ct);
            var subs = await db.Subscriptions.AsNoTracking().ToListAsync(ct);
            var bySpace = subs.ToLookup(s => s.WorkspaceId);
            var plans = spaces.Select(w => BillingService.Resolve(w, bySpace[w.Id], now)).ToList();
            // Monthly value, tax included, of what will renew.
            var renewing = subs.Where(s => s.Status is "active" or "pending" or "authenticated" && !s.CancelAtPeriodEnd);
            var stuck = now.AddMinutes(-15);
            return Results.Ok(new
            {
                workspaces = spaces.Count, suspended = spaces.Count(w => w.SuspendedAt != null), newWorkspaces = spaces.Count(w => w.CreatedAt > month),
                people = await db.Members.IgnoreQueryFilters().Where(m => m.Status == MemberStatus.Active).Select(m => m.UserId).Distinct().CountAsync(ct),
                activeWorkspaces = await db.AuditLogs.Where(a => a.CreatedAt > week && a.WorkspaceId != null && !a.Action.StartsWith("platform.")).Select(a => a.WorkspaceId).Distinct().CountAsync(ct),
                plans = PlanCatalog.Order.Select(p => new { plan = p, count = plans.Count(e => e.Plan == p) }),
                paying = plans.Count(e => e.Source == "paid"),
                monthlyPaise = renewing.Sum(s => s.Period == "yearly" ? s.AmountPaise / 12 : s.AmountPaise),
                collectedPaise = await db.Payments.Where(p => p.PaidAt > month).SumAsync(p => (long?)p.AmountPaise, ct) ?? 0,
                failedPayments = subs.Count(s => s.Status is "pending" or "halted"),
                signUps = Enumerable.Range(0, 8).Select(i => new { from = eight.AddDays(i * 7), count = spaces.Count(w => w.CreatedAt > eight.AddDays(i * 7) && w.CreatedAt <= eight.AddDays(i * 7 + 7)) }),
                fileBytes = await db.Attachments.IgnoreQueryFilters().SumAsync(a => (long?)a.Size, ct) ?? 0,
                assistant = new
                {
                    configured = ai.Configured, refused = AnthropicClient.Refused, on = !await meter.SwitchedOffAsync(ct), budgetUsd = ai.MonthlyBudgetUsd, spentUsd = await meter.SpentAsync(ct) / 1_000_000m,
                    requests = await db.AiUsage.IgnoreQueryFilters().Where(u => u.Day >= meter.MonthStart).SumAsync(u => (int?)u.Requests, ct) ?? 0,
                    workspaces = spaces.Count(w => w.AiEnabledAt != null),
                },
                health = new
                {
                    database = true,
                    scanner = scanner.State, filesOnRulesOnly = scanner.Configured ? await db.Attachments.IgnoreQueryFilters().CountAsync(a => a.CheckedBy == Services.Files.FileChecker.RulesOnly && !a.Protected && a.Size > 0 && a.CreatedAt > week && a.CreatedAt < stuck, ct) : 0,
                    emailsWaiting = await db.OutboxEmails.CountAsync(e => e.SentAt == null && e.CreatedAt < stuck, ct),
                    emailsSentToday = await db.OutboxEmails.CountAsync(e => e.SentAt > day, ct),
                    lastEmailError = await db.OutboxEmails.Where(e => e.SentAt == null && e.LastError != "").OrderByDescending(e => e.CreatedAt).Select(e => e.LastError).FirstOrDefaultAsync(ct) ?? "",
                    payments = !opts.Enabled ? "off" : opts.Live ? "live" : "test",
                    paymentNotices = opts.RazorpayWebhookSecret.Length > 0,
                    gst = opts.Gstin.Length > 0,
                    encryption = config["Encryption:Provider"] == "GcpKms" ? "Google Cloud KMS" : "Local key",
                    calls = await calls.ViewAsync(ct),
                    openPrivacyRequests = await db.DataRequests.CountAsync(r => r.CompletedAt == null, ct),
                },
            });
        });

        g.MapGet("/workspaces", async (string? q, string? plan, int? page, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            var term = Validation.Clean(q, 100).ToLowerInvariant();
            var query = db.Workspaces.AsNoTracking();
            if (term.Length > 0)
                query = query.Where(w => w.Name.ToLower().Contains(term) || db.Members.IgnoreQueryFilters().Any(m => m.WorkspaceId == w.Id && m.User!.Email.Contains(term)));
            var rows = await query.OrderByDescending(w => w.CreatedAt).Take(2000).ToListAsync(ct);
            var subs = (await db.Subscriptions.AsNoTracking().ToListAsync(ct)).ToLookup(s => s.WorkspaceId);
            var all = rows.Select(w => (w, e: BillingService.Resolve(w, subs[w.Id], now)))
                .Where(x => plan is null or "" || (plan == "suspended" ? x.w.SuspendedAt != null : x.e.Plan == plan)).ToList();
            const int size = 25;
            var slice = all.Skip(Math.Max(0, page ?? 0) * size).Take(size).ToList();
            var ids = slice.Select(x => x.w.Id).ToList();
            var members = (await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => ids.Contains(m.WorkspaceId) && m.Status != MemberStatus.Removed)
                .Select(m => new { m.WorkspaceId, m.Role, m.CreatedAt, m.User!.Email }).ToListAsync(ct)).ToLookup(m => m.WorkspaceId);
            var seen = await db.AuditLogs.AsNoTracking().Where(a => a.WorkspaceId != null && ids.Contains(a.WorkspaceId.Value) && !a.Action.StartsWith("platform."))
                .GroupBy(a => a.WorkspaceId!.Value).Select(x => new { x.Key, At = x.Max(a => a.CreatedAt) }).ToDictionaryAsync(x => x.Key, x => x.At, ct);
            return Results.Ok(new
            {
                total = all.Count, size,
                items = slice.Select(x => new
                {
                    x.w.Id, x.w.Name, x.w.CreatedAt, suspended = x.w.SuspendedAt != null, x.e.Plan, x.e.Seats, x.e.Source,
                    people = members[x.w.Id].Count(), owner = members[x.w.Id].OrderByDescending(m => m.Role).ThenBy(m => m.CreatedAt).FirstOrDefault()?.Email ?? "",
                    lastActiveAt = seen.TryGetValue(x.w.Id, out var at) ? at : (DateTimeOffset?)null,
                }),
            });
        });

        g.MapGet("/workspaces/{id:guid}", async (Guid id, CurrentOwner me, AppDbContext db, AiMeter meter, TimeProvider clock, CancellationToken ct) =>
        {
            var w = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            Log(db, me, "platform.workspace_opened", null, w.Name, id); // names and addresses of its people are shown
            await db.SaveChangesAsync(ct);
            var subs = await db.Subscriptions.AsNoTracking().Where(s => s.WorkspaceId == id).OrderByDescending(s => s.CreatedAt).ToListAsync(ct);
            return Results.Ok(new
            {
                w.Id, w.Name, w.CreatedAt, w.SuspendedAt, w.SuspendedReason, w.GrantedPlan, w.GrantedSeats, w.GrantedUntil, w.BillingName, w.BillingGstin,
                current = BillingService.Resolve(w, subs, clock.GetUtcNow()),
                assistantOn = w.AiEnabledAt != null,
                assistantRequests = await db.AiUsage.IgnoreQueryFilters().Where(u => u.WorkspaceId == id && u.Day >= meter.MonthStart).SumAsync(u => (int?)u.Requests, ct) ?? 0,
                assistantCostUsd = (await db.AiUsage.IgnoreQueryFilters().Where(u => u.WorkspaceId == id && u.Day >= meter.MonthStart).SumAsync(u => (long?)u.CostMicroUsd, ct) ?? 0) / 1_000_000m,
                people = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => m.WorkspaceId == id && m.Status != MemberStatus.Removed)
                    .OrderByDescending(m => m.Role).ThenBy(m => m.User!.Name).Take(500)
                    .Select(m => new { m.UserId, m.User!.Name, m.User.Email, role = m.Role.ToString(), status = m.Status.ToString() }).ToListAsync(ct),
                projects = await db.Projects.IgnoreQueryFilters().CountAsync(p => p.WorkspaceId == id, ct),
                tasks = await db.Tasks.IgnoreQueryFilters().CountAsync(t => t.WorkspaceId == id && t.DeletedAt == null, ct),
                fileBytes = await db.Attachments.IgnoreQueryFilters().Where(a => a.WorkspaceId == id).SumAsync(a => (long?)a.Size, ct) ?? 0,
                subscriptions = subs.Where(s => s.Status is not ("created" or "expired")).Select(s => new { s.Id, s.ProviderId, s.Plan, s.Period, s.Seats, s.AmountPaise, s.Status, s.StartsAt, s.PaidThrough, s.CancelAtPeriodEnd }),
                payments = await db.Payments.AsNoTracking().Where(p => p.WorkspaceId == id).OrderByDescending(p => p.PaidAt).Take(50).Select(p => new { id = p.ProviderPaymentId, p.AmountPaise, p.PaidAt }).ToListAsync(ct),
            });
        });

        g.MapPut("/workspaces/{id:guid}/grant", async (Guid id, GrantRequest req, CurrentOwner me, AppDbContext db, CancellationToken ct) =>
        {
            var w = await db.Workspaces.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            var plan = string.IsNullOrEmpty(req.Plan) ? null : req.Plan;
            if (plan is not null && (plan == "free" || !PlanCatalog.Order.Contains(plan))) return Refs.Invalid("plan", "Choose Team, Business or Enterprise.");
            if (req.Seats is < 1 or > 100_000) return Refs.Invalid("seats", "Enter a number of people, or leave it empty for no limit.");
            w.GrantedPlan = plan; w.GrantedSeats = plan is null ? null : req.Seats;
            // To the end of that day in India.
            w.GrantedUntil = plan is null || req.Until is not { } d ? null : new DateTimeOffset(d.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromMinutes(330)).ToUniversalTime();
            Log(db, me, "platform.plan_given", id, plan is null ? "removed" : $"{plan}, {(req.Seats?.ToString() ?? "no limit")} people, {(req.Until is { } u ? $"until {u:yyyy-MM-dd}" : "no end date")}");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/workspaces/{id:guid}/suspend", async (Guid id, SuspendRequest req, CurrentOwner me, AppDbContext db, CancellationToken ct) =>
        {
            var w = await db.Workspaces.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            if (Validation.Required(req.Reason, "reason", "Write down why, for your own records.") is { } bad) return bad;
            w.SuspendedAt = DateTimeOffset.UtcNow; w.SuspendedReason = Validation.Clean(req.Reason, 300);
            Log(db, me, "platform.workspace_paused", id, w.SuspendedReason);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/workspaces/{id:guid}/reactivate", async (Guid id, CurrentOwner me, AppDbContext db, CancellationToken ct) =>
        {
            var w = await db.Workspaces.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            w.SuspendedAt = null; w.SuspendedReason = "";
            await db.Set<WorkspaceClosure>().IgnoreQueryFilters().Where(c => c.WorkspaceId == id).ExecuteDeleteAsync(ct); // and it won't be deleted
            Log(db, me, "platform.workspace_reopened", id, "");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/workspaces/{id:guid}/billing/refresh", async (Guid id, BillingService billing, BillingOptions opts, CancellationToken ct) =>
        {
            if (!opts.Enabled) return Results.Problem("Online payment is off.", statusCode: 409);
            await billing.SyncWorkspaceAsync(id, ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        g.MapPost("/workspaces/{id:guid}/billing/cancel", async (Guid id, CurrentOwner me, AppDbContext db, BillingService billing, BillingOptions opts, CancellationToken ct) =>
        {
            if (!opts.Enabled) return Results.Problem("Online payment is off.", statusCode: 409);
            if (await billing.CancelRenewalAsync(id, ct) == 0) return Results.Problem("There is nothing that would renew.", statusCode: 409);
            Log(db, me, "platform.renewal_cancelled", id, "");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        g.MapGet("/users", async (string? q, AppDbContext db, CancellationToken ct) =>
        {
            var term = Validation.Clean(q, 100).ToLowerInvariant();
            var users = await db.Users.AsNoTracking().Where(u => !u.Email.EndsWith(Erasure.Nobody) && (term == "" || u.Email.Contains(term) || u.Name.ToLower().Contains(term)))
                .OrderByDescending(u => u.CreatedAt).Take(50).ToListAsync(ct);
            var ids = users.Select(u => u.Id).ToList();
            var spaces = (await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => ids.Contains(m.UserId) && m.Status != MemberStatus.Removed)
                .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new { m.UserId, w.Id, w.Name, role = m.Role.ToString(), status = m.Status.ToString() }).ToListAsync(ct)).ToLookup(m => m.UserId);
            var now = DateTimeOffset.UtcNow;
            var sessions = await db.SignInSessions.Where(r => ids.Contains(r.UserId) && r.RevokedAt == null && r.EndsAt > now).GroupBy(r => r.UserId).Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
            var second = await db.SecondSteps.Where(s => ids.Contains(s.UserId) && s.ConfirmedAt != null).Select(s => s.UserId).ToListAsync(ct);
            return Results.Ok(users.Select(u => new { u.Id, u.Name, u.Email, u.CreatedAt, secondStep = second.Contains(u.Id), sessions = sessions.GetValueOrDefault(u.Id), workspaces = spaces[u.Id].Select(s => new { s.Id, s.Name, s.role, s.status }) }));
        });

        g.MapPost("/users/{id:guid}/sign-out", async (Guid id, CurrentOwner me, AppDbContext db, CancellationToken ct) =>
        {
            var n = await Sessions.EndAsync(db, id, null, null, ct); // at once, live connections too
            Log(db, me, "platform.user_signed_out", null, $"{n} sessions", id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { sessions = n });
        });

        // For someone who lost the phone and the recovery codes. They still need their mailbox to sign in, and an email tells them.
        g.MapPost("/users/{id:guid}/second-step/remove", async (Guid id, CurrentOwner me, AppDbContext db, SecondSteps second, EmailOutbox outbox, EmailLinks links, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user is null || !await db.SecondSteps.AnyAsync(s => s.UserId == id && s.ConfirmedAt != null, ct)) return Results.NotFound();
            await second.RemoveAsync(id, ct);
            await Sessions.EndAsync(db, id, null, null, ct);
            var (subject, html) = EmailTemplates.SecondStepChanged("support", links.App);
            outbox.Queue(user.Email, subject, html);
            Log(db, me, "platform.second_step_removed", null, "", id);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        g.MapGet("/payments", async (AppDbContext db, CancellationToken ct) => Results.Ok(await PaymentRows(db).Take(200).ToListAsync(ct)));
        g.MapGet("/payments.csv", async (CurrentOwner me, AppDbContext db, CancellationToken ct) =>
        {
            var sb = new StringBuilder("Paid at (IST),Workspace,Company,GSTIN,Plan,Period,People,Amount (INR),Razorpay payment\n");
            foreach (var p in await PaymentRows(db).Take(20_000).ToListAsync(ct))
                sb.AppendLine(string.Join(',', new[] { p.PaidAt.ToOffset(TimeSpan.FromMinutes(330)).ToString("yyyy-MM-dd HH:mm"), p.Workspace, p.Company, p.Gstin, p.Plan, p.Period, p.Seats.ToString(),
                    (p.AmountPaise / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), p.Id }.Select(Cell)));
            Log(db, me, "platform.payments_exported", null, "");
            await db.SaveChangesAsync(ct);
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"payments-{DateTime.UtcNow:yyyy-MM-dd}.csv");
        }).RequireRateLimiting("heavy");

        // The owner of each workspace answers. When they don't in time, it is approved from here, with the same days to change one's mind.
        g.MapGet("/privacy-requests", async (AppDbContext db, CancellationToken ct) =>
        {
            var rows = await (from r in db.DataRequests.AsNoTracking() join u in db.Users on r.UserId equals u.Id into us from u in us.DefaultIfEmpty()
                orderby r.CompletedAt != null, r.CreatedAt select new { r.Id, r.UserId, r.Kind, r.CreatedAt, r.CompletedAt, Name = u == null ? "Deleted" : u.Name, Email = u == null ? "" : u.Email }).Take(200).ToListAsync(ct);
            var ids = rows.Select(r => r.UserId).ToList();
            var places = (await db.Set<ErasureRequest>().IgnoreQueryFilters().AsNoTracking().Where(e => ids.Contains(e.UserId) && e.DoneAt == null).ToListAsync(ct)).ToLookup(e => e.UserId);
            return Results.Ok(rows.Select(r => new { r.Id, r.Kind, r.CreatedAt, r.CompletedAt, r.Name, r.Email, due = r.CreatedAt.AddDays(Erasure.AnswerDays),
                waiting = places[r.UserId].Count(e => e.ApprovedAt == null), eraseAfter = places[r.UserId].Max(e => e.EraseAfter) }));
        });
        g.MapPost("/privacy-requests/{id:guid}/approve", async (Guid id, CurrentOwner me, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var r = await db.DataRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.CompletedAt == null, ct);
            if (r is null) return Results.NotFound();
            var now = clock.GetUtcNow();
            if (r.CreatedAt.AddDays(Erasure.AnswerDays - Erasure.GraceDays) > now) return Results.Problem($"The workspace's owner has until {r.CreatedAt.AddDays(Erasure.AnswerDays - Erasure.GraceDays).ToOffset(TimeSpan.FromMinutes(330)):d MMM} to answer.", statusCode: 409);
            var n = await db.Set<ErasureRequest>().IgnoreQueryFilters().Where(e => e.UserId == r.UserId && e.DoneAt == null && e.ApprovedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.ApprovedAt, now).SetProperty(e => e.EraseAfter, now.AddDays(Erasure.GraceDays)), ct);
            if (n == 0) return Results.Problem("Every workspace has answered already.", statusCode: 409);
            Log(db, me, "platform.erasure_approved", null, $"{n} workspace{(n == 1 ? "" : "s")}", r.UserId);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapGet("/settings", async (AppDbContext db, CancellationToken ct) =>
        {
            var s = await db.PlatformSettings.AsNoTracking().ToDictionaryAsync(x => x.Key, x => x.Value, ct);
            return Results.Ok(new { signUpsOpen = s.GetValueOrDefault("signUps") != "closed", announcement = s.GetValueOrDefault("announcement") ?? "", assistantOn = s.GetValueOrDefault(AiMeter.SwitchKey) != "off" });
        });
        g.MapPut("/settings", async (PlatformSettingsRequest req, CurrentOwner me, AppDbContext db, CancellationToken ct) =>
        {
            var text = Validation.Clean(req.Announcement, 240);
            foreach (var (key, value) in new[] { ("signUps", req.SignUpsOpen ? "open" : "closed"), ("announcement", text), (AiMeter.SwitchKey, req.AssistantOn is { } on ? on ? "on" : "off" : null) })
            {
                if (value is null) continue;
                var row = await db.PlatformSettings.FindAsync([key], ct);
                if (row is null) db.PlatformSettings.Add(new PlatformSetting { Key = key, Value = value }); else row.Value = value;
            }
            Log(db, me, "platform.settings_changed", null, $"sign-ups {(req.SignUpsOpen ? "open" : "closed")}; announcement {(text.Length > 0 ? "on" : "off")}{(req.AssistantOn is { } a ? $"; assistant {(a ? "on" : "off")}" : "")}");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapGet("/audit", async (AppDbContext db, CancellationToken ct) =>
        {
            var rows = await db.AuditLogs.AsNoTracking().Where(a => a.Action.StartsWith("platform.")).OrderByDescending(a => a.CreatedAt).Take(200).ToListAsync(ct);
            var actors = rows.Select(r => r.ActorUserId).OfType<Guid>().Distinct().ToList();
            var spaces = rows.Select(r => r.WorkspaceId).OfType<Guid>().Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => actors.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Email, ct);
            var wsNames = await db.Workspaces.AsNoTracking().Where(w => spaces.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Name, ct);
            return Results.Ok(rows.Select(r => new { r.Id, r.Action, at = r.CreatedAt, detail = r.Details, actor = r.ActorUserId is { } a ? names.GetValueOrDefault(a) : "", workspace = r.WorkspaceId is { } w ? wsNames.GetValueOrDefault(w) : "" }));
        });
    }

    private sealed record PaymentRow(string Id, DateTimeOffset PaidAt, long AmountPaise, Guid WorkspaceId, string Workspace, string Company, string Gstin, string Plan, string Period, int Seats);
    private static IQueryable<PaymentRow> PaymentRows(AppDbContext db) =>
        from p in db.Payments.AsNoTracking()
        join s in db.Subscriptions on p.SubscriptionId equals s.Id
        join x in db.Workspaces on p.WorkspaceId equals x.Id into ws from w in ws.DefaultIfEmpty() // a deleted workspace leaves its payments
        orderby p.PaidAt descending
        select new PaymentRow(p.ProviderPaymentId, p.PaidAt, p.AmountPaise, p.WorkspaceId, w == null ? "Deleted workspace" : w.Name, w == null ? "" : w.BillingName, w == null ? "" : w.BillingGstin, s.Plan, s.Period, s.Seats);

    /// <summary>Quoted, and never started by a character that a spreadsheet would run as a formula.</summary>
    private static string Cell(string v) => "\"" + (v.Length > 0 && "=+-@\t\r".Contains(v[0]) ? "'" + v : v).Replace("\"", "\"\"") + "\"";

    /// <summary>Kept with the customer's workspace when it concerns one, so its admins see in their own activity log what we did.</summary>
    internal static void Log(AppDbContext db, CurrentOwner me, string action, Guid? workspaceId, string details, Guid? target = null) =>
        db.AuditLogs.Add(new AuditLog { WorkspaceId = workspaceId, ActorUserId = me.UserId, Action = action, TargetType = workspaceId is null ? "Platform" : "Workspace", TargetId = (target ?? workspaceId)?.ToString() ?? "", Details = details });
}
