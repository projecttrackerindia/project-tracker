using ProjectTracker.Api.Features;
using MailKit;
using System.Net;
using System.Net.Http.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using MimeKit.Utils;
using System.Text.RegularExpressions;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string html, CancellationToken ct);
}

/// <summary>Development: emails are kept in the outbox table and shown in the log, never sent.</summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> log) : IEmailSender
{
    public Task SendAsync(string to, string subject, string html, CancellationToken ct)
    {
        // Local development only (production refuses to start without SMTP): show the sign-in code, since no email is sent.
        var code = System.Text.RegularExpressions.Regex.Match(html, @"letter-spacing:8px"">(\d{6})<");
        log.LogInformation("DEV EMAIL to {To}: {Subject}{Code}", to, subject, code.Success ? ": " + code.Groups[1].Value : "");
        return Task.CompletedTask;
    }
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "Project Tracker <no-reply@example.com>";
    public string ReplyTo { get; set; } = "support@projecttracker.in";
}

/// <summary>Any SMTP provider (Google Workspace, Amazon SES, SendGrid, Zoho). Requires STARTTLS.</summary>
public sealed class SmtpEmailSender(SmtpOptions options) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string html, CancellationToken ct)
    {
        var msg = new MimeMessage();
        var from = MailboxAddress.Parse(options.From);
        if (string.IsNullOrEmpty(from.Name)) from.Name = "Project Tracker";
        msg.From.Add(from);
        msg.To.Add(MailboxAddress.Parse(to));
        if (options.ReplyTo.Length > 0) msg.ReplyTo.Add(MailboxAddress.Parse(options.ReplyTo));
        msg.Subject = subject;
        msg.MessageId = MimeUtils.GenerateMessageId(from.Domain); // ours, not the container's made-up name
        msg.Headers.Add("Auto-Submitted", "auto-generated"); msg.Headers.Add("X-Auto-Response-Suppress", "All"); // no out-of-office replies
        msg.Body = new BodyBuilder { HtmlBody = html, TextBody = EmailTemplates.PlainText(html) }.ToMessageBody();
        using var client = new SmtpClient();
        await client.ConnectAsync(options.Host, options.Port, SecureSocketOptions.StartTls, ct);
        if (!string.IsNullOrEmpty(options.User)) await client.AuthenticateAsync(options.User, options.Password, ct);
        await client.SendAsync(new SendRequest(msg), ct);
        await client.DisconnectAsync(true, ct);
    }
}

/// <summary>Emails go through an outbox, so a slow mail server never slows a request and failures are retried.</summary>
public sealed class EmailOutbox(AppDbContext db)
{
    public void Queue(string to, string subject, string html) =>
        db.OutboxEmails.Add(new OutboxEmail { To = to, Subject = subject, HtmlBody = html });
}

public sealed class OutboxWorker(IServiceScopeFactory scopes, IEmailSender sender, ILogger<OutboxWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var batch = await db.OutboxEmails.Where(e => e.SentAt == null && e.Attempts < 8)
                    .OrderBy(e => e.CreatedAt).Take(20).ToListAsync(stop);
                foreach (var e in batch)
                {
                    try { await sender.SendAsync(e.To, e.Subject, e.HtmlBody, stop); e.SentAt = DateTimeOffset.UtcNow; e.HtmlBody = ""; } // body erased once delivered: it can hold sign-in codes and reports
                    catch (Exception ex)
                    {
                        e.Attempts++; e.LastError = Validation.Clean(ex.Message, 300);
                        if (e.Attempts >= 8) e.HtmlBody = ""; // given up: don't keep a body that may hold a code
                        log.LogWarning(ex, "Email {Id} failed (attempt {Attempt})", e.Id, e.Attempts); // no address in logs
                    }
                }
                await db.SaveChangesAsync(stop);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "Outbox round failed"); }
            await Task.Delay(TimeSpan.FromSeconds(5), stop).ContinueWith(_ => { });
        }
    }
}

public interface IWhatsAppSender
{
    /// <summary>Sends an approved WhatsApp message template with body parameters.</summary>
    Task SendTemplateAsync(string phoneE164, string template, IReadOnlyList<string> parameters, CancellationToken ct);
}

public sealed class LogWhatsAppSender(ILogger<LogWhatsAppSender> log) : IWhatsAppSender
{
    public Task SendTemplateAsync(string phone, string template, IReadOnlyList<string> p, CancellationToken ct)
    {
        log.LogInformation("DEV WHATSAPP {Template} to {Phone}", template, phone[..Math.Min(5, phone.Length)] + "…");
        return Task.CompletedTask;
    }
}

public sealed class WhatsAppOptions
{
    public string PhoneNumberId { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string ApiVersion { get; set; } = "v21.0";
    public string Language { get; set; } = "en";
}

/// <summary>WhatsApp Business Cloud API (Meta). Each message is charged by Meta; only opted-in people receive them.</summary>
public sealed class CloudApiWhatsAppSender(HttpClient http, WhatsAppOptions options) : IWhatsAppSender
{
    public async Task SendTemplateAsync(string phone, string template, IReadOnlyList<string> parameters, CancellationToken ct)
    {
        var url = $"https://graph.facebook.com/{options.ApiVersion}/{options.PhoneNumberId}/messages";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new("Bearer", options.AccessToken);
        req.Content = JsonContent.Create(new
        {
            messaging_product = "whatsapp",
            to = phone.TrimStart('+'),
            type = "template",
            template = new
            {
                name = template,
                language = new { code = options.Language },
                components = new[] { new { type = "body", parameters = parameters.Select(p => new { type = "text", text = p }).ToArray() } },
            },
        });
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
    }
}

public sealed class Audit(AppDbContext db, TenantContext tenant)
{
    public void Log(Guid? actorUserId, string action, string targetType = "", object? targetId = null, string details = "") =>
        db.AuditLogs.Add(new AuditLog
        {
            WorkspaceId = tenant.HasTenant ? tenant.WorkspaceId : null,
            ActorUserId = actorUserId, Action = action, TargetType = targetType,
            TargetId = targetId?.ToString() ?? "", Details = details,
        });
}

/// <summary>In-app notifications, plus an email for the important ones. Caller saves changes.</summary>
public sealed class Notifier(AppDbContext db, EmailOutbox outbox, IConfiguration config)
{
    private string AppUrl => config["App:PublicUrl"] ?? "http://localhost:5173";

    public async Task NotifyAsync(Guid recipientMemberId, string kind, string title, string body, string link,
        bool email = false, CancellationToken ct = default)
    {
        db.Notifications.Add(new Notification
        {
            RecipientMemberId = recipientMemberId, Kind = kind, Title = title, Body = body, Link = link,
        });
        if (!email) return;
        // Someone who hasn't joined yet (or has left) gets the notice in the app only.
        var to = await db.Members.AsNoTracking().Where(m => m.Id == recipientMemberId && m.Status == MemberStatus.Active)
            .Select(m => m.User!.Email).FirstOrDefaultAsync(ct);
        if (to is null) return;
        outbox.Queue(to, title, EmailTemplates.Notification(kind, title, body, AppUrl + link));
    }
}

/// <summary>
/// Every email the app sends. Outlook on Windows draws email with Word: it ignores padding, width and rounded corners on
/// divs and anything flexible. So the layout is only tables, with colours and spacing on the cells; rounded corners are a
/// bonus elsewhere. Links and colours never carry meaning alone, and nothing is loaded from the internet.
/// </summary>
public static class EmailTemplates
{
    private const string Font = "font-family:'Segoe UI',Arial,Helvetica,sans-serif;";
    private const string Support = "support@projecttracker.in";
    public static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>One row of the white card.</summary>
    public static string Row(string inner, string padding = "0 32px 20px 32px", string style = "") =>
        $"""<tr><td style="{Font}padding:{padding};font-size:15px;line-height:23px;color:#333333;{style}">{inner}</td></tr>""";

    public static string Paragraph(string text) => Row(E(text));

    /// <summary>A solid table button: the whole area is coloured in Outlook too.</summary>
    public static string Button(string text, string url) => Row(
        $"""<table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr><td bgcolor="#111111" align="center" style="background-color:#111111;border-radius:24px;padding:13px 26px;{Font}font-size:15px;line-height:20px;font-weight:bold"><a href="{E(url)}" style="color:#FFFFFF;text-decoration:none;{Font}font-size:15px;font-weight:bold"><span style="color:#FFFFFF">{E(text)}</span></a></td></tr></table>""", "4px 32px 28px 32px");

    /// <summary>A tinted box with label and value lines.</summary>
    public static string Facts(params (string label, string value)[] facts)
    {
        var rows = string.Concat(facts.Where(f => !string.IsNullOrWhiteSpace(f.value)).Select(f =>
            $"""<tr><td width="120" valign="top" style="{Font}padding:7px 0 7px 18px;font-size:13px;line-height:20px;color:#5C5C5C">{E(f.label)}</td><td valign="top" style="{Font}padding:7px 18px 7px 8px;font-size:15px;line-height:20px;color:#111111;font-weight:bold">{E(f.value)}</td></tr>"""));
        return rows.Length == 0 ? "" : Row($"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#F4F4F1" style="background-color:#F4F4F1;border-radius:14px"><tr><td colspan="2" height="8" style="font-size:0;line-height:8px">&nbsp;</td></tr>{rows}<tr><td colspan="2" height="8" style="font-size:0;line-height:8px">&nbsp;</td></tr></table>""");
    }

    /// <param name="label">What kind of email this is, on a coloured tag.</param>
    /// <param name="preview">The line inboxes show after the subject.</param>
    /// <param name="why">Why this person got it.</param>
    public static string Shell(string label, string color, string title, string preview, string body, string why) => $"""
        <!DOCTYPE html>
        <html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="color-scheme" content="light"><meta name="supported-color-schemes" content="light"><title>{E(title)}</title>
        <style>table,td{"{border-collapse:separate}"} @media (max-width:620px){"{.pt-card{width:100% !important}.pt-num{font-size:20px !important}}"}</style></head>
        <body bgcolor="#ECECE8" style="margin:0;padding:0;background-color:#ECECE8">
        <div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#ECECE8">{E(preview)}</div>
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#ECECE8" style="background-color:#ECECE8"><tr><td align="center" style="padding:28px 12px">
        <table role="presentation" class="pt-card" width="600" cellpadding="0" cellspacing="0" border="0" bgcolor="#FFFFFF" style="width:600px;max-width:600px;background-color:#FFFFFF;border-radius:20px">
        <tr><td bgcolor="#111111" style="background-color:#111111;border-radius:20px 20px 0 0;padding:20px 32px">
        <table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr>
        <td width="32" height="32" align="center" valign="middle" bgcolor="#8A5CF0" style="width:32px;height:32px;background-color:#8A5CF0;border-radius:8px;font-family:'Segoe UI Symbol',Arial,sans-serif;font-size:17px;line-height:32px;font-weight:bold;color:#FFFFFF">&#10003;</td>
        <td valign="middle" style="{Font}padding-left:12px;font-size:17px;line-height:32px;font-weight:bold;color:#FFFFFF">Project Tracker</td>
        </tr></table></td></tr>
        <tr><td style="padding:30px 32px 0 32px"><table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr><td bgcolor="{color}" style="background-color:{color};border-radius:12px;padding:4px 12px;{Font}font-size:12px;line-height:18px;font-weight:bold;color:#111111">{E(label)}</td></tr></table></td></tr>
        <tr><td style="{Font}padding:14px 32px 14px 32px;font-size:26px;line-height:33px;font-weight:bold;color:#111111">{E(title)}</td></tr>
        {body}
        <tr><td style="padding:0 32px"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"><tr><td height="1" bgcolor="#E4E4E0" style="background-color:#E4E4E0;font-size:0;line-height:1px">&nbsp;</td></tr></table></td></tr>
        <tr><td style="{Font}padding:16px 32px 24px 32px;font-size:12px;line-height:18px;color:#5C5C5C">{E(why)} Need help? Write to <a href="mailto:{Support}" style="color:#111111">{Support}</a>.</td></tr>
        </table></td></tr></table></body></html>
        """;

    public static string LoginCode(string code) => Shell("Sign in", "#CDBEFF", "Your sign-in code", "Use it within 10 minutes to sign in to Project Tracker.",
        Paragraph("Type this code on the sign-in page:") +
        Row($"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#F4F4F1" style="background-color:#F4F4F1;border-radius:14px"><tr><td align="center" style="padding:20px 12px;font-family:Consolas,'Courier New',monospace;font-size:38px;line-height:46px;font-weight:bold;color:#111111;letter-spacing:8px">{E(code)}</td></tr></table>""") +
        Paragraph("It works for 10 minutes and only once. We will never ask you for it by phone, chat or email."),
        "You got this because someone asked to sign in with this address. If it wasn't you, ignore this email: nobody can get in without the code.");

    public static string Welcome(string name, string workspace, string appUrl) => Shell("Welcome", "#8DE5BE", $"{workspace} is ready", "Three steps to get your team going.",
        Paragraph($"Hello {name}, your workspace is set up and you are its owner. Most teams start like this:") +
        Facts(("Step 1", "Create your first project"), ("Step 2", "Invite your team"), ("Step 3", "Choose when the weekly report goes out")) +
        Button("Open your workspace", appUrl + "/welcome"),
        "You got this because you created a workspace on Project Tracker.");

    public static string Invitation(string inviter, string workspace, string role, string email, string url) => Shell("Invitation", "#CDBEFF", $"Join {workspace}", $"{inviter} invited you to work together on Project Tracker.",
        Paragraph($"{inviter} invited you to {workspace} on Project Tracker, where the team keeps its projects, tasks, hours and messages.") +
        Facts(("Workspace", workspace), ("Your role", role), ("Sign in with", email)) +
        Button("Accept and sign in", url) +
        Row("There is no password to set. We email you a code when you sign in.", style: "font-size:13px;line-height:20px;color:#5C5C5C;"),
        $"You got this because {inviter} entered your email address. If you don't know them, you can ignore it.");

    /// <summary>Emails that go with an in-app notification.</summary>
    public static string Notification(string kind, string title, string body, string url)
    {
        var (label, color, factLabel, button) = kind switch
        {
            "assigned" => ("New task", "#CDBEFF", "Project", "Open the task"),
            "approve-leave" => ("Leave request", "#FFD54A", "Dates", "Review the request"),
            "leave-approved" => ("Leave approved", "#8DE5BE", "Note", "Open leave"),
            "leave-declined" => ("Leave declined", "#FF8A65", "Note", "Open leave"),
            "approve-timesheet" => ("Timesheet to approve", "#FFD54A", "Period", "Review the timesheet"),
            "timesheet-approved" => ("Timesheet approved", "#8DE5BE", "Note", "Open your timesheet"),
            "timesheet-returned" => ("Timesheet sent back", "#FF8A65", "Note", "Fix and send again"),
            "timesheet-reminder" => ("Reminder", "#FFD54A", "What to do", "Check my week"),
            "privacy" => ("Privacy request", "#FF8A65", "What to do", "Open settings"),
            _ => ("Update", "#CDBEFF", "Details", "Open Project Tracker"),
        };
        return Shell(label, color, title, body.Length > 0 ? body : "Open Project Tracker to see it.", Facts((factLabel, body)) + Button(button, url),
            "You got this because you are part of this workspace on Project Tracker.");
    }

    /// <summary>The same content without layout, for text-only readers. Mail filters also trust an email more when it has one.</summary>
    public static string PlainText(string html)
    {
        var t = Regex.Replace(html, "(?s)<head.*?</head>|<div style=\"display:none.*?</div>", "");
        t = Regex.Replace(t, "(?s)<a href=\"(?:mailto:)?([^\"]+)\"[^>]*>(.*?)</a>", m => { var text = Regex.Replace(m.Groups[2].Value, "<[^>]+>", ""); return text == m.Groups[1].Value ? text : $"{text}: {m.Groups[1].Value}"; });
        t = Regex.Replace(t, "\\s*\\n\\s*", " ");
        t = Regex.Replace(t, "</t[dh]>\\s*<t([dh])", "  <t$1");
        t = Regex.Replace(t, "</tr>|<br ?/?>", "\n");
        t = WebUtility.HtmlDecode(Regex.Replace(t, "<[^>]+>", "")).Replace('\u00A0', ' ');
        return Regex.Replace(string.Join("\n", t.Split('\n').Select(l => Regex.Replace(l, " {3,}", "  ").Trim())), "\n{3,}", "\n\n").Trim() + "\n";
    }
}
