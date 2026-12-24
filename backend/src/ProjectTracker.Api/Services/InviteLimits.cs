using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;

namespace ProjectTracker.Api.Services;

/// <summary>
/// Seats and invitations. Whoever adds a person holds the workspace's turn until it is saved, so requests at the same moment can't pass the
/// seats together. Invitations are counted from the emails themselves: removing the person again doesn't give one back.
/// </summary>
public static class InviteLimits
{
    /// <summary>Call inside a transaction, before counting people. The turn ends with the transaction.</summary>
    public static Task TakeTurnAsync(AppDbContext db, Guid workspace, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({"seats:" + workspace}, 0))", ct);

    /// <summary>Null when all of these may be invited now. After <see cref="TakeTurnAsync"/>, in the same transaction.</summary>
    public static async Task<IResult?> RefuseAsync(AppDbContext db, IConfiguration config, Guid workspace, string plan, IReadOnlyCollection<string> emails, CancellationToken ct)
    {
        static IResult No(string why) => Results.Problem(why, statusCode: 429, title: "INVITE_LIMIT");
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        var most = plan == "free" ? config.GetValue("InviteLimits:FreePerDay", 30) : config.GetValue("InviteLimits:PaidPerDay", 300);
        var sent = await db.OutboxEmails.CountAsync(e => e.FromWorkspace == workspace && e.Kind == "invite" && e.CreatedAt > since, ct);
        if (sent + emails.Count > most)
            return No($"Your workspace can send {most} invitations a day{(sent < most ? $", and {most - sent} {(most - sent == 1 ? "is" : "are")} left today" : "")}. Please send the rest tomorrow.");
        // The same address may be invited from several workspaces at once. Always in the same order, so two requests can't wait for each other.
        foreach (var to in emails.Order(StringComparer.Ordinal))
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({"invite:" + to}, 0))", ct);
        var each = config.GetValue("InviteLimits:PerAddressPerDay", 3);
        var full = await db.OutboxEmails.Where(e => emails.Contains(e.To) && e.Kind == "invite" && e.CreatedAt > since).GroupBy(e => e.To).Where(g => g.Count() >= each).Select(g => g.Key).Take(3).ToListAsync(ct);
        return full.Count == 0 ? null : No($"We can't send more invitations to {string.Join(", ", full)} today. Please try again tomorrow, or ask them to look in their spam folder.");
    }
}
