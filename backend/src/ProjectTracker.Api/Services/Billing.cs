using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

public sealed class BillingOptions
{
    public string RazorpayKeyId { get; set; } = "";
    public string RazorpayKeySecret { get; set; } = "";
    /// <summary>Optional. Razorpay's notices make changes show at once; without them a regular check picks the changes up.</summary>
    public string RazorpayWebhookSecret { get; set; } = "";
    /// <summary>Our own GST number. GST is charged only when this is set: an unregistered business must not collect it.</summary>
    public string Gstin { get; set; } = "";
    public decimal GstPercent { get; set; } = 18;
    public bool Enabled => RazorpayKeyId.Length > 0 && RazorpayKeySecret.Length > 0;
    public bool Live => RazorpayKeyId.StartsWith("rzp_live_");
    public decimal Gst => Gstin.Length > 0 ? GstPercent : 0;
}

public record PlanInfo(string Id, string Name, int Monthly, int Yearly);

/// <summary>Rupees per person per month, before GST. Keep in step with website/lib/site.ts.</summary>
public static class PlanCatalog
{
    public const int FreeSeats = 5;
    public const int MaxSeats = 1000;
    public static readonly PlanInfo[] Paid = [new("team", "Team", 249, 199), new("business", "Business", 499, 399)];
    public static readonly string[] Order = ["free", "team", "business", "enterprise"];
    public static string Name(string id) => char.ToUpperInvariant(id[0]) + id[1..];
    public static PlanInfo? Find(string? id) => Paid.FirstOrDefault(p => p.Id == id);
    /// <summary>One person for one whole cycle, tax included, in paise.</summary>
    public static long PerSeatPaise(PlanInfo p, string period, decimal gst) =>
        (long)Math.Round((period == "yearly" ? p.Yearly * 12 : p.Monthly) * (100 + gst), MidpointRounding.AwayFromZero);
}

/// <summary>What a workspace may use right now. Seats is null when there is no limit.</summary>
public record Entitlement(string Plan, int? Seats, DateTimeOffset? Until, string Source);

public record Quote(string Plan, string Period, int Seats, long CyclePaise, long DueNowPaise, DateTimeOffset? StartsAt, bool AppliesNow);

public record RemoteSubscription(string Status, DateTimeOffset? CurrentEnd, int PaidCount);
public record RemotePayment(string Id, long AmountPaise, DateTimeOffset PaidAt);

public interface IRazorpay
{
    Task<string> CreatePlanAsync(string name, string period, long perSeatPaise, CancellationToken ct);
    Task<(string id, string payUrl)> CreateSubscriptionAsync(string planId, int seats, string period, DateTimeOffset? startsAt, long upfrontPaise, Dictionary<string, string> notes, CancellationToken ct);
    Task<RemoteSubscription> GetSubscriptionAsync(string id, CancellationToken ct);
    Task<List<RemotePayment>> GetPaymentsAsync(string subscriptionId, CancellationToken ct);
    Task CancelAsync(string id, bool atCycleEnd, CancellationToken ct);
}

public sealed class BillingException(string message) : Exception(message);

/// <summary>Razorpay's REST API. The keys stay on the server; people pay on Razorpay's own page, so no card or UPI detail ever reaches us.</summary>
public sealed class Razorpay(HttpClient http, BillingOptions options, ILogger<Razorpay> log) : IRazorpay
{
    public static bool SignatureMatches(string secret, byte[] body, string? given)
    {
        if (secret.Length == 0 || string.IsNullOrEmpty(given)) return false;
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(given.Trim().ToLowerInvariant()));
    }

    public async Task<string> CreatePlanAsync(string name, string period, long perSeatPaise, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, "plans", new { period, interval = 1, item = new { name, amount = perSeatPaise, currency = "INR" } }, ct)).GetProperty("id").GetString()!;

    public async Task<(string id, string payUrl)> CreateSubscriptionAsync(string planId, int seats, string period, DateTimeOffset? startsAt, long upfrontPaise, Dictionary<string, string> notes, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["plan_id"] = planId, ["quantity"] = seats, ["total_count"] = period == "yearly" ? 10 : 120, ["customer_notify"] = 1,
            ["expire_by"] = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds(), ["notes"] = notes,
        };
        if (startsAt is { } at)
        {
            body["start_at"] = at.ToUnixTimeSeconds();
            if (at < DateTimeOffset.UtcNow.AddDays(2)) body["expire_by"] = at.AddMinutes(-5).ToUnixTimeSeconds();
        }
        if (upfrontPaise > 0) body["addons"] = new[] { new { item = new { name = "Upgrade for the rest of this cycle", amount = upfrontPaise, currency = "INR" } } };
        var r = await SendAsync(HttpMethod.Post, "subscriptions", body, ct);
        return (r.GetProperty("id").GetString()!, r.GetProperty("short_url").GetString()!);
    }

    public async Task<RemoteSubscription> GetSubscriptionAsync(string id, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Get, $"subscriptions/{Uri.EscapeDataString(id)}", null, ct);
        return new(r.GetProperty("status").GetString()!, Time(r, "current_end"), r.TryGetProperty("paid_count", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0);
    }

    public async Task<List<RemotePayment>> GetPaymentsAsync(string subscriptionId, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Get, $"invoices?subscription_id={Uri.EscapeDataString(subscriptionId)}&count=100", null, ct);
        return [.. r.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("status").GetString() == "paid" && i.TryGetProperty("payment_id", out var p) && p.ValueKind == JsonValueKind.String)
            .Select(i => new RemotePayment(i.GetProperty("payment_id").GetString()!, i.GetProperty("amount").GetInt64(), Time(i, "paid_at") ?? DateTimeOffset.UtcNow))];
    }

    public Task CancelAsync(string id, bool atCycleEnd, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"subscriptions/{Uri.EscapeDataString(id)}/cancel", new { cancel_at_cycle_end = atCycleEnd ? 1 : 0 }, ct);

    private static DateTimeOffset? Time(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds(v.GetInt64()) : null;

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, "https://api.razorpay.com/v1/" + path);
        if (body is not null) req.Content = JsonContent.Create(body);
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.RazorpayKeyId}:{options.RazorpayKeySecret}")));
        try
        {
            using var res = await http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode) return JsonDocument.Parse(text).RootElement.Clone();
            log.LogError("Razorpay {Method} {Path} answered {Status}: {Body}", method, path.Split('?')[0], (int)res.StatusCode, text.Length > 300 ? text[..300] : text);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogError(ex, "Razorpay {Method} {Path} could not be reached", method, path.Split('?')[0]);
        }
        throw new BillingException("The payment service didn't answer as expected. Nothing was charged by this step. Please try again in a minute.");
    }
}

/// <summary>
/// Plans, seats and payment state. Razorpay is the record of truth: every change re-reads the subscription from it, so
/// notices that arrive twice, late or out of order can't leave a wrong plan behind.
/// </summary>
public sealed class BillingService(AppDbContext db, IRazorpay razorpay, BillingOptions options, TimeProvider clock, ILogger<BillingService> log, EmailOutbox outbox, EmailLinks links)
{
    private static readonly string[] Over = ["cancelled", "completed", "expired"];

    public static bool Entitles(Subscription s, DateTimeOffset now) => s.Status switch
    {
        // Moving down (or sideways) waits for the running cycle to end; moving up was paid for at once.
        "authenticated" => s.StartsAt is { } at && (s.UpfrontPaise > 0 || at <= now) && at.AddDays(3) > now,
        "active" or "pending" => s.UpfrontPaise > 0 || s.StartsAt is null || s.StartsAt <= now,
        "cancelled" or "completed" => s.PaidThrough > now && (s.UpfrontPaise > 0 || s.StartsAt is null || s.StartsAt <= now),
        _ => false,
    };

    public static Entitlement Resolve(Workspace w, IEnumerable<Subscription> subs, DateTimeOffset now)
    {
        var all = subs.Where(s => Entitles(s, now)).Select(s => new Entitlement(s.Plan, s.Seats, s.PaidThrough ?? s.StartsAt, "paid")).ToList();
        if (w.GrantedPlan is { } g && (w.GrantedUntil is null || w.GrantedUntil > now)) all.Add(new(g, w.GrantedSeats, w.GrantedUntil, "granted"));
        return all.OrderByDescending(e => Array.IndexOf(PlanCatalog.Order, e.Plan)).ThenByDescending(e => e.Seats ?? int.MaxValue).FirstOrDefault()
            ?? new("free", PlanCatalog.FreeSeats, null, "free");
    }

    public async Task<Entitlement> CurrentAsync(Guid workspaceId, CancellationToken ct) => Resolve(
        await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == workspaceId, ct),
        await db.Subscriptions.AsNoTracking().Where(s => s.WorkspaceId == workspaceId).ToListAsync(ct), clock.GetUtcNow());

    /// <summary>The subscription that is running and will renew, if any.</summary>
    private async Task<Subscription?> RunningAsync(Guid workspaceId, CancellationToken ct) =>
        (await db.Subscriptions.Where(s => s.WorkspaceId == workspaceId && (s.Status == "active" || s.Status == "pending" || s.Status == "authenticated" || s.Status == "cancelled"))
            .OrderByDescending(s => s.CreatedAt).ToListAsync(ct)).FirstOrDefault(s => Entitles(s, clock.GetUtcNow()));

    public async Task<Quote> QuoteAsync(Guid workspaceId, PlanInfo plan, string period, int seats, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var cycle = PlanCatalog.PerSeatPaise(plan, period, options.Gst) * seats;
        var old = await RunningAsync(workspaceId, ct);
        var ends = old?.Status == "authenticated" ? old.StartsAt : old?.PaidThrough;
        // Nothing paid ahead (or nearly used up): a plain new subscription, charged now.
        if (old is null || ends is not { } end || end < now.AddHours(6)) return new(plan.Id, period, seats, cycle, cycle, null, true);

        // Already paid until `end`: only the difference for the days left is due now, and the new price starts then.
        static decimal PerDay(long paise, string p) => paise / (p == "yearly" ? 365m : 30m);
        var up = (long)Math.Ceiling((PerDay(cycle, period) - PerDay(old.AmountPaise, old.Period)) * (decimal)(end - now).TotalDays);
        var better = up >= 100 && seats >= old.Seats && Array.IndexOf(PlanCatalog.Order, plan.Id) >= Array.IndexOf(PlanCatalog.Order, old.Plan);
        return new(plan.Id, period, seats, cycle, better ? up : 0, end, better);
    }

    public async Task<(string url, Quote quote)> CheckoutAsync(Guid workspaceId, PlanInfo plan, string period, int seats, CancellationToken ct)
    {
        var quote = await QuoteAsync(workspaceId, plan, period, seats, ct);
        // The same unpaid choice again (a second click, a closed window): reuse its page so nobody can pay twice.
        var open = await db.Subscriptions.Where(s => s.WorkspaceId == workspaceId && s.Status == "created").ToListAsync(ct);
        foreach (var o in open) await SyncAsync(o, ct);
        if (open.Any(o => o.Status is "authenticated" or "active")) throw new BillingException("A payment you just made went through. Reload this page to see your plan.");
        var now = clock.GetUtcNow();
        var same = open.FirstOrDefault(o => o.Status == "created" && o.Plan == plan.Id && o.Period == period && o.Seats == seats
            && o.AmountPaise == quote.CyclePaise && o.StartsAt?.ToUnixTimeSeconds() == quote.StartsAt?.ToUnixTimeSeconds() && o.CreatedAt > now.AddHours(-12));
        if (same is not null) return (same.PayUrl, quote with { DueNowPaise = same.StartsAt is null ? same.AmountPaise : same.UpfrontPaise });
        foreach (var o in open.Where(o => o.Status == "created")) await CancelAsync(o, false, ct);

        var perSeat = quote.CyclePaise / seats;
        var key = $"{options.RazorpayKeyId}:{plan.Id}:{period}:{perSeat}";
        var known = await db.ProviderPlans.FindAsync([key], ct);
        if (known is null)
        {
            var name = $"Project Tracker {plan.Name}, {period}, per person{(options.Gst > 0 ? $" (incl. {options.Gst:0.##}% GST)" : "")}";
            db.ProviderPlans.Add(known = new ProviderPlan { Key = key, ProviderId = await razorpay.CreatePlanAsync(name, period, perSeat, ct) });
            await db.SaveChangesAsync(ct);
        }
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == workspaceId, ct);
        var notes = new Dictionary<string, string> { ["app"] = "project-tracker-v2", ["workspace"] = workspaceId.ToString(), ["plan"] = plan.Id };
        if (ws.BillingName.Length > 0) notes["company"] = ws.BillingName;
        if (ws.BillingGstin.Length > 0) notes["gstin"] = ws.BillingGstin;
        var upfront = quote.StartsAt is null ? 0 : quote.DueNowPaise;
        var (id, url) = await razorpay.CreateSubscriptionAsync(known.ProviderId, seats, period, quote.StartsAt, upfront, notes, ct);
        db.Subscriptions.Add(new Subscription
        {
            WorkspaceId = workspaceId, ProviderId = id, Plan = plan.Id, Period = period, Seats = seats, AmountPaise = quote.CyclePaise,
            StartsAt = quote.StartsAt, UpfrontPaise = upfront, PayUrl = url, CreatedAt = now,
        });
        await db.SaveChangesAsync(ct);
        return (url, quote);
    }

    /// <summary>Stops renewal. What is already paid for stays usable to its last day.</summary>
    public async Task<int> CancelRenewalAsync(Guid workspaceId, CancellationToken ct)
    {
        var n = 0;
        foreach (var s in await db.Subscriptions.Where(s => s.WorkspaceId == workspaceId && !s.CancelAtPeriodEnd
                     && (s.Status == "active" || s.Status == "pending" || s.Status == "authenticated" || s.Status == "halted")).ToListAsync(ct))
        {
            await CancelAsync(s, s.Status == "active", ct); n++;
        }
        return n;
    }

    private async Task CancelAsync(Subscription s, bool atCycleEnd, CancellationToken ct)
    {
        await razorpay.CancelAsync(s.ProviderId, atCycleEnd, ct);
        if (atCycleEnd) s.CancelAtPeriodEnd = true;
        else
        {
            // Cancelled before its first full charge, but the move up was paid: it still covers the days up to then.
            if (s.Status == "authenticated" && s.UpfrontPaise > 0) s.PaidThrough = s.StartsAt;
            s.Status = "cancelled";
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task SyncWorkspaceAsync(Guid workspaceId, CancellationToken ct)
    {
        foreach (var s in await db.Subscriptions.Where(s => s.WorkspaceId == workspaceId && !Over.Contains(s.Status)).OrderBy(s => s.CreatedAt).ToListAsync(ct))
            await SyncAsync(s, ct);
    }

    public async Task SyncProviderAsync(string providerId, CancellationToken ct)
    {
        // Notices about subscriptions made by another product on the same Razorpay account are not ours: ignored.
        if (await db.Subscriptions.FirstOrDefaultAsync(s => s.ProviderId == providerId, ct) is { } s) await SyncAsync(s, ct);
    }

    public async Task<int> SyncDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        DateTimeOffset recent = now.AddHours(-6), justMade = now.AddDays(-3), quick = now.AddMinutes(-10);
        var due = await db.Subscriptions.Where(s => !Over.Contains(s.Status)
            && (s.SyncedAt == null || s.SyncedAt < recent || (s.Status == "created" && s.CreatedAt > justMade && s.SyncedAt < quick))).OrderBy(s => s.CreatedAt).Take(200).ToListAsync(ct);
        foreach (var s in due)
        {
            try { await SyncAsync(s, ct); }
            catch (BillingException ex) { log.LogWarning("Subscription {Id} could not be checked: {Reason}", s.Id, ex.Message); }
        }
        return due.Count;
    }

    /// <summary>A receipt for each new payment, and a note when a renewal fails or stops. Saved together with the payment, so it goes out once.</summary>
    private async Task TellOwnersAsync(Subscription s, string was, CancellationToken ct)
    {
        var recent = clock.GetUtcNow().AddDays(-3);
        var paid = db.ChangeTracker.Entries<Payment>().Where(e => e.State == EntityState.Added && e.Entity.SubscriptionId == s.Id && e.Entity.PaidAt > recent).Sum(e => e.Entity.AmountPaise);
        var failed = s.Status != was && (s.Status is "pending" or "halted");
        if (paid == 0 && !failed) return;
        var name = await db.Workspaces.Where(w => w.Id == s.WorkspaceId).Select(w => w.Name).FirstOrDefaultAsync(ct) ?? ""; // empty: closed and deleted since, so there is nobody to tell
        var owners = await db.Members.IgnoreQueryFilters().Where(m => m.WorkspaceId == s.WorkspaceId && m.Role == MemberRole.Owner && m.Status == MemberStatus.Active).Select(m => m.User!.Email).ToListAsync(ct);
        foreach (var to in owners)
        {
            if (paid > 0) { var (subject, html) = EmailTemplates.Paid(name, PlanCatalog.Name(s.Plan), s.Seats, s.Period, paid, s.PaidThrough, links.App); outbox.Queue(to, subject, html); }
            if (failed) { var (subject, html) = EmailTemplates.PaymentFailed(name, PlanCatalog.Name(s.Plan), s.Status == "halted", s.PaidThrough, links.App); outbox.Queue(to, subject, html); }
        }
    }

    private async Task SyncAsync(Subscription s, CancellationToken ct)
    {
        var remote = await razorpay.GetSubscriptionAsync(s.ProviderId, ct);
        var was = s.Status;
        s.Status = remote.Status;
        s.SyncedAt = clock.GetUtcNow();
        // Only a paid cycle moves the date: while a renewal is being retried Razorpay already shows the next cycle's end.
        if (remote.Status == "active" && remote.PaidCount > 0 && remote.CurrentEnd is { } end) s.PaidThrough = end;
        if (remote.Status == "authenticated" && s.UpfrontPaise > 0) s.PaidThrough = s.StartsAt;
        if (remote.Status is not "created")
        {
            var known = await db.Payments.Where(p => p.SubscriptionId == s.Id).Select(p => p.ProviderPaymentId).ToListAsync(ct);
            foreach (var p in (await razorpay.GetPaymentsAsync(s.ProviderId, ct)).Where(p => !known.Contains(p.Id)).DistinctBy(p => p.Id))
                db.Payments.Add(new Payment { WorkspaceId = s.WorkspaceId, SubscriptionId = s.Id, ProviderPaymentId = p.Id, AmountPaise = p.AmountPaise, PaidAt = p.PaidAt });
        }
        await TellOwnersAsync(s, was, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { foreach (var e in db.ChangeTracker.Entries<OutboxEmail>().Where(e => e.State == EntityState.Added).ToList()) e.State = EntityState.Detached; foreach (var e in db.ChangeTracker.Entries<Payment>().Where(e => e.State == EntityState.Added).ToList()) e.State = EntityState.Detached; await db.SaveChangesAsync(ct); } // a notice and a page load stored the same payment together

        // The new choice is confirmed: the ones it replaces must not renew.
        if (s.Status is "authenticated" or "active")
            foreach (var old in await db.Subscriptions.Where(o => o.WorkspaceId == s.WorkspaceId && o.Id != s.Id && o.CreatedAt < s.CreatedAt && !o.CancelAtPeriodEnd
                         && (o.Status == "active" || o.Status == "pending" || o.Status == "authenticated" || o.Status == "halted")).ToListAsync(ct))
                await CancelAsync(old, old.Status == "active", ct);
    }
}

/// <summary>Checks paid workspaces against Razorpay a few times a day, and unfinished payments every ten minutes.</summary>
public sealed class BillingWorker(IServiceScopeFactory scopes, BillingOptions options, ILogger<BillingWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try { using var scope = scopes.CreateScope(); await scope.ServiceProvider.GetRequiredService<BillingService>().SyncDueAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "Billing check failed"); }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
