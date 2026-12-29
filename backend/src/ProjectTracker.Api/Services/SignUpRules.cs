using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

/// <summary>
/// Which addresses can open an account or be invited, and how many workspaces one person can open. gmail.com and other free mailboxes are
/// fine: many small firms use them. People who already have an account are never turned away by these rules.
/// </summary>
public static partial class SignUpRules
{
    public const string NotHere = "This address can't be used here.";
    public const int WorkspacesPerInbox = 3;

    /// <summary>What is wrong with an address for a new account, or null.</summary>
    public static string? Problem(string email)
    {
        if (email.Any(c => c > 127)) return "Please use an email address with plain letters, a to z.";
        if (!Shape().IsMatch(email)) return "That address doesn't look complete. Use one such as you@company.in.";
        var domain = email[(email.LastIndexOf('@') + 1)..];
        if (Unreachable.Contains(domain[(domain.LastIndexOf('.') + 1)..])) return "We can't send email to that address. Use one such as you@company.in.";
        // The domain itself and everything under it.
        for (var d = domain; d.Contains('.'); d = d[(d.IndexOf('.') + 1)..])
            if (Throwaway.Contains(d)) return "Temporary email addresses can't be used. Use your work address, or a mailbox you will keep.";
        return null;
    }

    /// <summary>The mailbox behind an address, for counting only.</summary>
    public static string Inbox(string email)
    {
        var at = email.LastIndexOf('@');
        if (at < 1) return email;
        string name = email[..at], domain = email[(at + 1)..];
        if (name.IndexOf('+') is > 0 and var plus) name = name[..plus];
        if (domain is "gmail.com" or "googlemail.com") { name = name.Replace(".", ""); domain = "gmail.com"; }
        return $"{name}@{domain}";
    }

    /// <summary>Null when this mailbox may open one more. Call inside a transaction: requests at the same moment wait for each other.</summary>
    public static async Task<IResult?> TooManyAsync(AppDbContext db, string inbox, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({"signup:" + inbox}, 0))", ct);
        var n = await db.Members.IgnoreQueryFilters().CountAsync(m => m.User!.Inbox == inbox && m.Role == MemberRole.Owner && m.Status == MemberStatus.Active, ct);
        return n < WorkspacesPerInbox ? null
            : Results.Problem($"This mailbox already has {n} workspaces. Sign in to one of them, or write to support@projecttracker.in if you need more.", statusCode: 409, title: "TOO_MANY_WORKSPACES");
    }

    /// <summary>For invitations: the company's own rule, and addresses that can never sign in here.</summary>
    public static IResult? RefuseInvites(Workspace ws, IReadOnlyCollection<string> emails, PlatformAdmins platform)
    {
        if (emails.Any(platform.Has)) return Refs.Invalid("emails", NotHere);
        foreach (var e in emails) if (Problem(e) is { } why) return Refs.Invalid("emails", emails.Count == 1 ? why : $"{e}: {why}");
        var only = Domains(ws.InviteDomains);
        if (only.Length == 0) return null;
        var no = emails.Where(e => !only.Contains(e[(e.LastIndexOf('@') + 1)..])).ToList();
        return no.Count == 0 ? null : Refs.Invalid("emails", $"Your workspace only allows addresses at {string.Join(", ", only)}. An owner can change this under Settings, Security.");
    }

    public static string[] Domains(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public static bool IsDomain(string d) => d.Length <= 200 && Shape().IsMatch("a@" + d);

    [GeneratedRegex(@"^[a-z0-9!#$%&'*+/=?^_`{|}~-]+(\.[a-z0-9!#$%&'*+/=?^_`{|}~-]+)*@([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+([a-z]{2,}|xn--[a-z0-9-]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    private static readonly HashSet<string> Unreachable = ["local", "localhost", "localdomain", "internal", "intranet", "lan", "home", "corp", "invalid", "arpa", "onion"];

    /// <summary>Well-known temporary mailboxes, chosen by hand and kept short. It stops the lazy ones; the limits stop the rest.</summary>
    private static readonly HashSet<string> Throwaway = [.. """
        mailinator.com mailinator.net guerrillamail.com guerrillamail.net guerrillamail.org guerrillamail.biz guerrillamail.info guerrillamailblock.com sharklasers.com grr.la pokemail.net spam4.me
        10minutemail.com 10minutemail.net 20minutemail.com temp-mail.org temp-mail.io tempmail.com tempmail.net tempmailo.com tempail.com tempr.email minutemailbox.com
        yopmail.com yopmail.net yopmail.fr trashmail.com trashmail.net trashmail.de throwawaymail.com throwaway.email getnada.com dispostable.com maildrop.cc mailnesia.com
        mailcatch.com mintemail.com mytemp.email moakt.com fakeinbox.com fakemail.net emailondeck.com discard.email discardmail.com spamgourmet.com mailsac.com inboxkitten.com
        burnermail.io mohmal.com emailfake.com tempinbox.com mail-temp.com 33mail.com harakirimail.com mailexpire.com
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
}

/// <summary>Who a request comes from, for limits. A home or office has one IPv4 address, but millions of IPv6 ones: those count by network.</summary>
public static class ClientIp
{
    public static string Key(HttpContext http)
    {
        if (http.Connection.RemoteIpAddress is not { } ip) return "unknown";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? new IPAddress([.. ip.GetAddressBytes()[..8], .. new byte[8]]) + "/64" : ip.ToString();
    }
}
