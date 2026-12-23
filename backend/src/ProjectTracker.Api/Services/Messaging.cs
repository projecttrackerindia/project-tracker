using ProjectTracker.Api.Features;
using MailKit;
using System.Net;
using System.Net.Http.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;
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
}

/// <summary>Any SMTP provider (Google Workspace, Amazon SES, SendGrid, Zoho). Requires STARTTLS.</summary>
public sealed class SmtpEmailSender(SmtpOptions options) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string html, CancellationToken ct)
    {
        var msg = new MimeMessage();
        msg.From.Add(MailboxAddress.Parse(options.From));
        msg.To.Add(MailboxAddress.Parse(to));
        msg.Subject = subject;
        msg.Body = new BodyBuilder { HtmlBody = html }.ToMessageBody();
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
        var to = await db.Members.AsNoTracking().Where(m => m.Id == recipientMemberId)
            .Select(m => m.User!.Email).FirstOrDefaultAsync(ct);
        if (to is null) return;
        outbox.Queue(to, title, EmailTemplates.Simple(title, body, AppUrl + link, "Open Project Tracker"));
    }
}

public static class EmailTemplates
{
    private static string E(string s) => WebUtility.HtmlEncode(s);

    public static string Shell(string inner) => $"""
        <!doctype html><html><body style="margin:0;background:#ECECE8;font-family:Inter,Arial,sans-serif;color:#111111">
        <div style="max-width:620px;margin:0 auto;padding:24px">
        <div style="background:#FFFFFF;border-radius:28px;overflow:hidden">{inner}</div>
        <p style="font-size:12px;color:#4A4A4A;text-align:center;margin-top:16px">Project Tracker</p>
        </div></body></html>
        """;

    public static string Header(string kicker, string title) => $"""
        <div style="background:#111111;color:#FFFFFF;border-radius:0 0 28px 28px;padding:26px 28px 30px">
        <table role="presentation" cellpadding="0" cellspacing="0" style="margin-bottom:18px"><tr>
        <td style="width:30px;height:30px;border-radius:8px;background:#9A6EF0;background-image:linear-gradient(135deg,#7B4FE8,#B78CF7);color:#FFFFFF;font-size:18px;font-weight:800;text-align:center;line-height:30px">&#10003;</td>
        <td style="padding-left:10px;font-size:16px;font-weight:700;color:#FFFFFF">Project Tracker</td>
        </tr></table>
        <div style="font-size:13px;color:#A3A3A3">{E(kicker)}</div>
        <div style="font-size:32px;font-weight:800;letter-spacing:-1px;line-height:1.1;margin-top:8px">{E(title)}</div>
        </div>
        """;

    public static string Button(string text, string url) =>
        $"""<a href="{E(url)}" style="display:inline-block;background:#111111;color:#FFFFFF;text-decoration:none;font-weight:600;padding:14px 22px;border-radius:999px">{E(text)}</a>""";

    public static string Simple(string title, string body, string url, string button) => Shell(
        Header("Update", title) +
        $"""<div style="padding:24px 28px 28px"><p style="font-size:15px;line-height:1.6">{E(body)}</p>{Button(button, url)}</div>""");

    public static string LoginCode(string code) => Shell(
        Header("Sign in", "Your sign-in code") +
        $"""<div style="padding:24px 28px 28px"><div style="font-size:40px;font-weight:800;letter-spacing:8px">{E(code)}</div><p style="font-size:14px;color:#4A4A4A">It works for 10 minutes. If you didn't ask for it, you can ignore this email.</p></div>""");
}
