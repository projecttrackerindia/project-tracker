using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Features;

public record OwnerPasskeyBody(JsonElement Answer, string? Name);
public record OwnerCodeBody(string? Code);

/// <summary>Signing in to the owner's console, and its keys. The emailed code comes first, on the ordinary sign-in page (AuthEndpoints, verify).</summary>
public static class OwnerEndpoints
{
    private static IResult Again() => Results.Problem("Please sign in again.", statusCode: 401, title: "OWNER_SIGN_IN");
    private static IResult StepUp() => Results.Problem("Please confirm that it's you.", statusCode: 403, title: "STEP_UP");
    private static IResult Refused(string text) => Results.Problem(text, statusCode: 400);

    /// <summary>
    /// A request to the console: the owner's cookie and nothing else counts. The extra header can't be sent by another site. People without
    /// the cookie get "not found": they needn't learn that this exists.
    /// </summary>
    private static async Task<IResult?> CheckAsync(HttpContext http, bool signedIn)
    {
        if (!http.Request.Cookies.ContainsKey(OwnerAuth.Cookie)) return Results.NotFound();
        if (http.Request.Headers[OwnerAuth.Header] != "1") return Results.NotFound();
        var auth = http.RequestServices.GetRequiredService<OwnerAuth>();
        if (await auth.FindAsync(http, http.RequestAborted) is not { } found) return Again();
        if (signedIn && !auth.IsIn(found.Session)) return Again();
        var me = http.RequestServices.GetRequiredService<CurrentOwner>();
        (me.Session, me.Email) = found;
        await auth.TouchAsync(found.Session, http.RequestAborted);
        return null;
    }

    /// <summary>For everything in the console. Changing something, or taking a list away, needs a passkey used in the last minutes.</summary>
    public static async ValueTask<object?> Guard(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        if (await CheckAsync(http, signedIn: true) is { } no) return no;
        var sp = http.RequestServices;
        var takes = !HttpMethods.IsGet(http.Request.Method) || (http.Request.Path.Value ?? "").EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        if (takes && !sp.GetRequiredService<OwnerAuth>().IsFresh(sp.GetRequiredService<CurrentOwner>().Session!)) return StepUp();
        return await BillingEndpoints.Guarded(ctx, next);
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/platform/session").RequireRateLimiting("session").AddEndpointFilter(async (ctx, next) => await CheckAsync(ctx.HttpContext, signedIn: false) ?? await next(ctx));

        // What the console shows: the next step of signing in, or the console itself.
        g.MapGet("", async (CurrentOwner me, OwnerAuth auth, AppDbContext db, CancellationToken ct) => Results.Ok(new
        {
            state = auth.IsIn(me.Session!) ? "in" : await db.Set<OwnerPasskey>().AnyAsync(k => k.UserId == me.UserId, ct) ? "passkey" : auth.MayAdd(me.Session!) ? "add" : "key",
            email = me.Email, mayAdd = auth.MayAdd(me.Session!), endsAt = me.Session!.ExpiresAt,
        }));

        g.MapPost("/ask", async (CurrentOwner me, OwnerAuth auth, CancellationToken ct) =>
            await auth.AskAsync(me.Session!, ct) is { } o ? Results.Content(o, "application/json") : Refused("There is no passkey yet.")).RequireRateLimiting("auth");
        g.MapPost("/use", async (OwnerPasskeyBody req, HttpContext http, CurrentOwner me, OwnerAuth auth, CancellationToken ct) =>
            await auth.UseAsync(http, me.Session!, me.Email, req.Answer, ct) ? Results.NoContent() : Refused("That passkey wasn't accepted. Please try again.")).RequireRateLimiting("auth");
        g.MapPost("/recover", async (OwnerCodeBody req, HttpContext http, CurrentOwner me, OwnerAuth auth, CancellationToken ct) =>
            await auth.RecoverAsync(http, me.Session!, me.Email, req.Code, ct) ? Results.NoContent() : Refused("That recovery code is wrong or was used already.")).RequireRateLimiting("auth");
        g.MapPost("/setup", async (OwnerCodeBody req, CurrentOwner me, OwnerAuth auth, CancellationToken ct) =>
            await auth.SetUpAsync(me.Session!, req.Code, ct) ? Results.NoContent() : Refused("That key is wrong or has run out. Make a new one on the server.")).RequireRateLimiting("auth");

        g.MapPost("/passkeys/ask", async (CurrentOwner me, OwnerAuth auth, CancellationToken ct) =>
            auth.MayAdd(me.Session!) ? Results.Content(await auth.AskNewAsync(me.Session!, me.Email, ct), "application/json") : auth.IsIn(me.Session!) ? StepUp() : Results.NotFound()).RequireRateLimiting("auth");
        g.MapPost("/passkeys", async (OwnerPasskeyBody req, HttpContext http, CurrentOwner me, OwnerAuth auth, CancellationToken ct) =>
            !auth.MayAdd(me.Session!) ? auth.IsIn(me.Session!) ? StepUp() : Results.NotFound()
            : await auth.AddAsync(http, me.Session!, me.Email, req.Answer, req.Name, ct) is { } codes ? Results.Ok(new { recoveryCodes = codes }) : Refused("The passkey couldn't be added. Please try again.")).RequireRateLimiting("auth");
        g.MapPost("/sign-out", async (HttpContext http, CurrentOwner me, OwnerAuth auth, CancellationToken ct) =>
        {
            await auth.EndAsync(me.Session!, others: false, ct);
            http.Response.Cookies.Delete(OwnerAuth.Cookie, new CookieOptions { Path = "/api" });
            return Results.NoContent();
        });

        var s = app.MapGroup("/api/platform/security").AddEndpointFilter(Guard);
        s.MapGet("", async (CurrentOwner me, AppDbContext db, PlatformAdmins platform, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow(); var idle = now - OwnerAuth.Idle;
            return Results.Ok(new
            {
                email = me.Email, admins = platform.All, recoveryCodesLeft = await db.Set<OwnerRecoveryCode>().CountAsync(c => c.UserId == me.UserId && c.UsedAt == null, ct),
                passkeys = await db.Set<OwnerPasskey>().Where(k => k.UserId == me.UserId).OrderBy(k => k.CreatedAt).Select(k => new { k.Id, k.Name, k.CreatedAt, k.LastUsedAt }).ToListAsync(ct),
                sessions = await db.Set<OwnerSession>().Where(x => x.UserId == me.UserId && x.RevokedAt == null && x.SecondStepAt != null && x.ExpiresAt > now && x.LastUsedAt > idle).OrderByDescending(x => x.LastUsedAt)
                    .Select(x => new { x.Id, x.Device, x.CreatedAt, x.LastUsedAt, current = x.Id == me.Session!.Id }).ToListAsync(ct),
            });
        });
        s.MapDelete("/passkeys/{id:guid}", async (Guid id, CurrentOwner me, OwnerAuth auth, AppDbContext db, CancellationToken ct) =>
        {
            var key = await db.Set<OwnerPasskey>().FirstOrDefaultAsync(k => k.Id == id && k.UserId == me.UserId, ct);
            if (key is null) return Results.NotFound();
            if (await db.Set<OwnerPasskey>().CountAsync(k => k.UserId == me.UserId, ct) == 1) return Results.Problem("This is your only passkey. Add another one first.", statusCode: 409);
            db.Remove(key); auth.Log(me.Session!, "platform.passkey_removed", key.Name); await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        s.MapPost("/recovery-codes", async (CurrentOwner me, OwnerAuth auth, CancellationToken ct) => Results.Ok(new { recoveryCodes = await auth.RenewCodesAsync(me.Session!, me.Email, ct) }));
        s.MapPost("/end-others", async (CurrentOwner me, OwnerAuth auth, CancellationToken ct) => { await auth.EndAsync(me.Session!, others: true, ct); return Results.NoContent(); });
    }
}
