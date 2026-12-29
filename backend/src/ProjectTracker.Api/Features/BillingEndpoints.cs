using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record PlanChoice(string Plan, string Period, int Seats);
public record BillingDetails(string? Name, string? Gstin);

public static partial class BillingEndpoints
{
    [GeneratedRegex("^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$")] private static partial Regex GstinShape();

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/billing").RequireAuthorization("member").AddEndpointFilter(async (ctx, next) =>
            ctx.HttpContext.RequestServices.GetRequiredService<CurrentMember>().Refuse(Perm.Billing) is { } no ? no : await Guarded(ctx, next));

        g.MapGet("", async (CurrentMember me, AppDbContext db, BillingService billing, BillingOptions opts, CancellationToken ct) =>
            Results.Ok(await ViewAsync(me.WorkspaceId, db, billing, opts, ct)));

        // Asks Razorpay for the latest state; the page calls this while someone is paying.
        g.MapPost("/refresh", async (CurrentMember me, AppDbContext db, BillingService billing, BillingOptions opts, CancellationToken ct) =>
        {
            if (opts.Enabled) await billing.SyncWorkspaceAsync(me.WorkspaceId, ct);
            return Results.Ok(await ViewAsync(me.WorkspaceId, db, billing, opts, ct));
        }).RequireRateLimiting("files");

        g.MapPut("/details", async (BillingDetails req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var gstin = Validation.Clean(req.Gstin, 15).ToUpperInvariant();
            if (gstin.Length > 0 && !GstinShape().IsMatch(gstin)) return Refs.Invalid("gstin", "That GSTIN doesn't look right. It has 15 letters and numbers.");
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            w.BillingName = Validation.Clean(req.Name, 160); w.BillingGstin = gstin;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/quote", async (PlanChoice req, CurrentMember me, AppDbContext db, BillingService billing, CancellationToken ct) =>
            await CheckAsync(req, db, ct) is { } bad ? bad : Results.Ok(await billing.QuoteAsync(me.WorkspaceId, PlanCatalog.Find(req.Plan)!, req.Period, req.Seats, ct)));

        g.MapPost("/checkout", async (PlanChoice req, CurrentMember me, AppDbContext db, BillingService billing, BillingOptions opts, Audit audit, CancellationToken ct) =>
        {
            if (!opts.Enabled) return Results.Problem("Online payment isn't switched on yet. Write to support@projecttracker.in and we will set up your plan.", statusCode: 409);
            if (await CheckAsync(req, db, ct) is { } bad) return bad;
            var (url, quote) = await billing.CheckoutAsync(me.WorkspaceId, PlanCatalog.Find(req.Plan)!, req.Period, req.Seats, ct);
            audit.Log(me.UserId, "billing.checkout_started", "Workspace", me.WorkspaceId, $"{req.Plan}, {req.Period}, {req.Seats} people");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { url, quote });
        }).RequireRateLimiting("heavy");

        g.MapPost("/cancel", async (CurrentMember me, AppDbContext db, BillingService billing, BillingOptions opts, Audit audit, CancellationToken ct) =>
        {
            if (!opts.Enabled) return Results.Problem("Write to support@projecttracker.in to change your plan.", statusCode: 409);
            if (await billing.CancelRenewalAsync(me.WorkspaceId, ct) == 0) return Results.Problem("There is nothing that would renew.", statusCode: 409);
            audit.Log(me.UserId, "billing.renewal_cancelled", "Workspace", me.WorkspaceId);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ViewAsync(me.WorkspaceId, db, billing, opts, ct));
        }).RequireRateLimiting("heavy");

        // Razorpay tells us something changed. The content is only used to know which subscription to look up again.
        app.MapPost("/api/webhooks/razorpay", async (HttpRequest http, BillingService billing, BillingOptions opts, CancellationToken ct) =>
        {
            if (!opts.Enabled || opts.RazorpayWebhookSecret.Length == 0) return Results.NotFound();
            using var ms = new MemoryStream();
            await http.Body.CopyToAsync(ms, ct);
            var body = ms.ToArray();
            if (!Razorpay.SignatureMatches(opts.RazorpayWebhookSecret, body, http.Headers["X-Razorpay-Signature"])) return Results.Unauthorized();
            string? id = null;
            try
            {
                var payload = JsonDocument.Parse(body).RootElement.GetProperty("payload");
                if (payload.TryGetProperty("subscription", out var s)) id = s.GetProperty("entity").GetProperty("id").GetString();
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return Results.BadRequest(); }
            // A failure here answers 5xx, and Razorpay sends the notice again later.
            if (id is not null) await billing.SyncProviderAsync(id, ct);
            return Results.Ok();
        }).AllowAnonymous();
    }

    /// <summary>Payment-service trouble becomes a plain message instead of an error page.</summary>
    public static async ValueTask<object?> Guarded(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        try { return await next(ctx); }
        catch (BillingException ex) { return Results.Problem(ex.Message, statusCode: 502); }
    }

    private static async Task<IResult?> CheckAsync(PlanChoice req, AppDbContext db, CancellationToken ct)
    {
        if (PlanCatalog.Find(req.Plan) is null) return Refs.Invalid("plan", "Choose Team or Business.");
        if (req.Period is not ("monthly" or "yearly")) return Refs.Invalid("period", "Choose monthly or yearly.");
        var people = await db.Members.CountAsync(m => m.Status != MemberStatus.Removed, ct);
        if (req.Seats < people) return Refs.Invalid("seats", $"You have {people} people, including invitations. Choose at least {people} seats, or remove someone first.");
        if (req.Seats > PlanCatalog.MaxSeats) return Refs.Invalid("seats", $"For more than {PlanCatalog.MaxSeats} people, write to support@projecttracker.in.");
        return null;
    }

    private static async Task<object> ViewAsync(Guid ws, AppDbContext db, BillingService billing, BillingOptions opts, CancellationToken ct)
    {
        var w = await db.Workspaces.AsNoTracking().FirstAsync(x => x.Id == ws, ct);
        var subs = await db.Subscriptions.AsNoTracking().Where(s => s.WorkspaceId == ws && s.Status != "created" && s.Status != "expired").OrderByDescending(s => s.CreatedAt).Take(5).ToListAsync(ct);
        return new
        {
            online = opts.Enabled, testMode = opts.Enabled && !opts.Live, gstPercent = opts.Gst, sellerGstin = opts.Gstin,
            plans = PlanCatalog.Paid, freeSeats = PlanCatalog.FreeSeats, maxSeats = PlanCatalog.MaxSeats,
            current = await billing.CurrentAsync(ws, ct),
            people = await db.Members.CountAsync(m => m.Status != MemberStatus.Removed, ct),
            billingName = w.BillingName, gstin = w.BillingGstin,
            subscriptions = subs.Select(s => new { s.Id, s.Plan, s.Period, s.Seats, s.AmountPaise, s.Status, s.StartsAt, s.PaidThrough, s.CancelAtPeriodEnd }),
            payments = await db.Payments.AsNoTracking().Where(p => p.WorkspaceId == ws).OrderByDescending(p => p.PaidAt).Take(24)
                .Select(p => new { id = p.ProviderPaymentId, p.AmountPaise, p.PaidAt }).ToListAsync(ct),
        };
    }
}
