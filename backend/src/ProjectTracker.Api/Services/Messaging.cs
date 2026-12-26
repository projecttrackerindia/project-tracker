using ProjectTracker.Api.Features;
using MailKit;
using System.Net;
using System.Net.Http.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using MimeKit.Utils;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

public interface IEmailSender
{
    /// <param name="unsubscribe">Address that turns this kind of email off, or empty for the ones that are always sent.</param>
    Task SendAsync(string to, string subject, string html, string unsubscribe, CancellationToken ct);
}

/// <summary>Development: emails are kept in the outbox table and shown in the log, never sent.</summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> log) : IEmailSender
{
    public Task SendAsync(string to, string subject, string html, string unsubscribe, CancellationToken ct)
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
    public async Task SendAsync(string to, string subject, string html, string unsubscribe, CancellationToken ct)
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
        if (unsubscribe.Length > 0)
        {
            // Mail apps show their own "Unsubscribe" button for these two (RFC 8058).
            msg.Headers.Add("List-Unsubscribe", $"<{unsubscribe}>"); msg.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }
        msg.Body = new BodyBuilder { HtmlBody = html, TextBody = EmailTemplates.PlainText(html) }.ToMessageBody();
        using var client = new SmtpClient();
        await client.ConnectAsync(options.Host, options.Port, SecureSocketOptions.StartTls, ct);
        if (!string.IsNullOrEmpty(options.User)) await client.AuthenticateAsync(options.User, options.Password, ct);
        await client.SendAsync(new SendRequest(msg), ct);
        await client.DisconnectAsync(true, ct);
    }
}

/// <summary>An email that goes with an in-app notification.</summary>
/// <param name="Group">Emails with the same group that are still waiting are sent as one. Data says what each is about (see MailGroups).</param>
/// <param name="Wait">How long to hold it back, so more of the same can join it.</param>
public sealed record Mail(EmailTopic Topic, string Subject, string Html, string Group = "", string Data = "", TimeSpan Wait = default);

/// <summary>Signed links that turn one kind of email off for one person without signing in. They can do nothing else.</summary>
public sealed class EmailLinks(AuthOptions auth, IConfiguration config)
{
    private readonly byte[] _key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(auth.CodePepper), "email-choices"u8);
    public string App { get; } = (config["App:PublicUrl"] ?? "http://localhost:5173").TrimEnd('/');

    /// <summary>Straight to one invitation. The number opens nothing by itself: the person signs in with their own address first.</summary>
    public string Invitation(Guid memberId, string email) => $"{App}/invitation/{memberId}?email={Uri.EscapeDataString(email)}";

    public string Token(Guid memberId, EmailTopic topic)
    {
        byte[] body = [.. memberId.ToByteArray(), (byte)topic];
        return Base64Url.EncodeToString([.. body, .. HMACSHA256.HashData(_key, body).AsSpan(0, 16)]);
    }

    public (Guid Member, EmailTopic Topic)? Read(string? token)
    {
        if (token is not { Length: 44 } || !Base64Url.IsValid(token)) return null;
        var raw = Base64Url.DecodeFromChars(token);
        if (raw.Length != 33 || !CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(_key, raw.AsSpan(0, 17)).AsSpan(0, 16), raw.AsSpan(17))) return null;
        return (new Guid(raw.AsSpan(0, 16)), (EmailTopic)raw[16]);
    }

    /// <summary>For the mail app's own button: takes the one-click POST, and sends a person who opens it to the page below.</summary>
    public string OneClick(Guid memberId, EmailTopic topic) => $"{App}/api/email/unsubscribe?t={Token(memberId, topic)}";
    public string Page(Guid memberId, EmailTopic topic) => $"{App}/unsubscribe?t={Token(memberId, topic)}";
}

/// <summary>Emails go through an outbox, so a slow mail server never slows a request and failures are retried.</summary>
public sealed class EmailOutbox(AppDbContext db, EmailLinks links, TenantContext tenant, AuthOptions auth)
{
    private Guid? From => tenant.HasTenant ? tenant.WorkspaceId : null;

    /// <summary>Codes, invitations, billing and privacy: always sent.</summary>
    /// <param name="kind">"invite" counts for the daily limits (InviteLimits).</param>
    public void Queue(string to, string subject, string html, string kind = "")
    {
        // Seen from the email itself, so no place that sends a code can forget to say so. What people typed is encoded and can't look like this.
        var code = EmailTemplates.HasCode(html);
        db.OutboxEmails.Add(new OutboxEmail { To = to, Subject = subject, HtmlBody = html, Kind = kind, FromWorkspace = From, Priority = code ? 1 : 0, ExpiresAt = code ? DateTimeOffset.UtcNow.AddMinutes(auth.CodeMinutes) : null });
    }

    /// <summary>Everything a person can turn off. Does nothing if they did, or if they haven't joined or have left.</summary>
    public bool Queue(Member to, Mail mail)
    {
        if (to.Status != MemberStatus.Active || to.User is null || to.EmailOff.HasFlag(mail.Topic)) return false;
        db.OutboxEmails.Add(new OutboxEmail
        {
            To = to.User.Email, Subject = mail.Subject, FromWorkspace = From, UnsubscribeUrl = links.OneClick(to.Id, mail.Topic),
            HtmlBody = EmailTemplates.WithChoices(mail.Html, mail.Topic, links.Page(to.Id, mail.Topic), links.App),
            GroupKey = mail.Group.Length == 0 ? "" : $"{mail.Group}:{to.Id}", Data = mail.Data,
            SendAfter = mail.Wait == default ? null : DateTimeOffset.UtcNow + mail.Wait,
        });
        return true;
    }
}

/// <summary>What a waiting email is about. Only ids and names: titles are read again when it is sent.</summary>
public sealed record MailItem(Guid TaskId, string By, Guid? NotificationId = null, bool Mention = false);

/// <summary>Turns the waiting emails of one group into the one that is sent, from how things are at that moment.</summary>
public sealed class MailGroups(AppDbContext db, EmailLinks links)
{
    public const string Tasks = "tasks", Comments = "comments", Moved = "moved";

    /// <returns>Null when there is nothing left to say: given to someone else, finished, or already read in the app.</returns>
    public async Task<(string Subject, string Html)?> ComposeAsync(string groupKey, IEnumerable<OutboxEmail> rows, CancellationToken ct)
    {
        var parts = groupKey.Split(':');
        var memberId = Guid.Parse(parts[^1]);
        if (parts[0] == Moved) return await MovedAsync(memberId, ct);
        var topic = parts[0] == Tasks ? EmailTopic.Tasks : EmailTopic.Comments;
        var m = await db.Members.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == memberId, ct);
        if (m is not { Status: MemberStatus.Active } || m.EmailOff.HasFlag(topic)) return null;
        var items = rows.SelectMany(r => JsonSerializer.Deserialize<MailItem[]>(r.Data) ?? []).ToList();
        var ids = items.Select(i => i.TaskId).Distinct().ToList();
        var tasks = await db.Tasks.IgnoreQueryFilters().AsNoTracking().Include(t => t.Project!.Members)
            .Where(t => ids.Contains(t.Id) && t.WorkspaceId == m.WorkspaceId && t.DeletedAt == null && t.Project!.ArchivedAt == null).ToListAsync(ct);
        // Things may have changed while the email waited: a project closed to this person stays out of it.
        tasks = ProjectAccess.Seen(m, tasks, await db.Members.IgnoreQueryFilters().AsNoTracking().Where(x => x.WorkspaceId == m.WorkspaceId).ToListAsync(ct));
        Mail? mail;
        if (topic == EmailTopic.Tasks)
        {
            tasks = [.. tasks.Where(t => t.AssigneeMemberId == memberId && t.Status != Domain.TaskStatus.Done && t.Status != Domain.TaskStatus.Cancelled).OrderBy(t => ids.IndexOf(t.Id))];
            var by = items.Where(i => tasks.Any(t => t.Id == i.TaskId)).Select(i => i.By).Distinct().ToList();
            mail = tasks.Count == 0 ? null : TaskMail(tasks, by, links.App);
        }
        else
        {
            var notes = items.Select(i => i.NotificationId).ToList();
            var unread = await db.Notifications.IgnoreQueryFilters().Where(n => notes.Contains(n.Id) && n.ReadAt == null).Select(n => n.Id).ToListAsync(ct);
            items = [.. items.Where(i => i.NotificationId is { } n && unread.Contains(n))];
            mail = items.Count == 0 || tasks.Count == 0 ? null : CommentMail(tasks[0], items, links.App);
        }
        return mail is null ? null : (mail.Subject, EmailTemplates.WithChoices(mail.Html, topic, links.Page(memberId, topic), links.App));
    }

    /// <summary>Someone who came over from the earlier product and hasn't signed in since. Looked at again when it is sent: whoever came in or left meanwhile gets nothing.</summary>
    private async Task<(string Subject, string Html)?> MovedAsync(Guid memberId, CancellationToken ct)
    {
        var m = await db.Members.IgnoreQueryFilters().AsNoTracking().Include(x => x.User).FirstOrDefaultAsync(x => x.Id == memberId && x.Status == MemberStatus.Invited && x.InvitedAt == null, ct);
        if (m?.User is null || await db.Members.IgnoreQueryFilters().AnyAsync(x => x.UserId == m.UserId && x.Status == MemberStatus.Active, ct)) return null;
        var team = await db.Members.IgnoreQueryFilters().AnyAsync(x => x.WorkspaceId == m.WorkspaceId && x.Status == MemberStatus.Active, ct);
        return team ? EmailTemplates.MovedTeam(await db.Workspaces.Where(w => w.Id == m.WorkspaceId).Select(w => w.Name).FirstAsync(ct), m.User.Email, links.App) : EmailTemplates.Moved(links.App);
    }

    /// <summary>Puts one such email in the queue for each address, once in a lifetime, to be sent at that time.</summary>
    /// <returns>What happened, a line for each address.</returns>
    public async Task<List<string>> QueueMovedAsync(IEnumerable<string> addresses, DateTimeOffset at, bool write, CancellationToken ct)
    {
        List<string> says = [];
        foreach (var to in addresses.Select(LoginCodeService.Normalize).Distinct())
        {
            var m = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(x => x.User!.Email == to && x.Status == MemberStatus.Invited && x.InvitedAt == null).OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            var key = $"{Moved}:{m?.Id}";
            if (m is null || await MovedAsync(m.Id, ct) is not { } mail) { says.Add($"NO     {to}: no account here that came over and is still unused"); continue; }
            if (await db.OutboxEmails.AnyAsync(e => e.GroupKey == key, ct)) { says.Add($"TWICE  {to}: already in the queue or sent"); continue; }
            if (write) db.OutboxEmails.Add(new OutboxEmail { To = to, Subject = mail.Subject, HtmlBody = "", GroupKey = key, SendAfter = at.ToUniversalTime(), FromWorkspace = m.WorkspaceId });
            says.Add($"{(write ? "QUEUED" : "WOULD ")} {to}: {mail.Subject}");
        }
        await db.SaveChangesAsync(ct);
        return says;
    }

    /// <summary>Takes back the ones that haven't been sent.</summary>
    public Task<int> CancelMovedAsync(CancellationToken ct) => db.OutboxEmails.Where(e => e.GroupKey.StartsWith(Moved + ":") && e.SentAt == null).ExecuteDeleteAsync(ct);

    public static TaskLine Line(TaskItem t, string app) => new(t.Title, t.Project!.Name, t.Project.Color, t.DueDate, t.Priority, $"{app}/tasks/{t.Id}");

    /// <summary>One email for the tasks someone was given in the same few minutes.</summary>
    public static Mail TaskMail(IReadOnlyList<TaskItem> tasks, IReadOnlyList<string> by, string app)
    {
        var (subject, html) = EmailTemplates.TasksGiven([.. tasks.Select(t => Line(t, app))], by, app);
        return new(EmailTopic.Tasks, subject, html, Tasks, JsonSerializer.Serialize(tasks.Select(t => new MailItem(t.Id, by.FirstOrDefault() ?? ""))), TimeSpan.FromMinutes(3));
    }

    /// <summary>One email a task, however many comments came in the same few minutes. Never the words themselves.</summary>
    public static Mail CommentMail(TaskItem task, IReadOnlyList<MailItem> items, string app)
    {
        var (subject, html) = EmailTemplates.Comments(Line(task, app), [.. items.Select(i => i.By).Distinct()], items.Count, items.Any(i => i.Mention));
        return new(EmailTopic.Comments, subject, html, $"{Comments}:{task.Id}", JsonSerializer.Serialize(items), TimeSpan.FromMinutes(5));
    }
}

/// <summary>
/// Sends what waits, in two lanes that don't wait for each other: codes, and everything else. Someone who can't sign in notices every
/// second; a pile of invitations or a slow mail server must never hold a code back.
/// </summary>
public sealed class OutboxWorker(IServiceScopeFactory scopes, IEmailSender sender, ILogger<OutboxWorker> log) : BackgroundService
{
    private const int Batch = 20, CodesAtOnce = 5, MaxAttempts = 8;

    protected override Task ExecuteAsync(CancellationToken stop) => Task.WhenAll(
        LaneAsync("codes", TimeSpan.FromSeconds(1), ct => CodesAsync(CodesAtOnce, ct), stop),
        LaneAsync("mail", TimeSpan.FromSeconds(5), MailAsync, stop));

    private async Task LaneAsync(string name, TimeSpan pause, Func<CancellationToken, Task> round, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await round(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "Outbox round failed ({Lane})", name); }
            await Task.Delay(pause, stop).ContinueWith(_ => { });
        }
    }

    /// <summary>One round of each lane, one after the other. For tests.</summary>
    public async Task RunOnceAsync(CancellationToken ct) { await CodesAsync(1, ct); await MailAsync(ct); }

    private async Task CodesAsync(int atOnce, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        List<Guid> ids;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // A code that no longer works only confuses whoever gets it.
            await db.OutboxEmails.Where(e => e.SentAt == null && e.ExpiresAt != null && e.ExpiresAt <= now).ExecuteDeleteAsync(ct);
            ids = await db.OutboxEmails.Where(e => e.Priority > 0 && e.SentAt == null && e.Attempts < MaxAttempts && (e.SendAfter == null || e.SendAfter <= now))
                .OrderBy(e => e.CreatedAt).Take(100).Select(e => e.Id).ToListAsync(ct);
        }
        // Each with its own database connection, so one slow address holds up only itself.
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = atOnce, CancellationToken = ct }, async (id, token) =>
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.OutboxEmails.FirstOrDefaultAsync(e => e.Id == id && e.SentAt == null && (e.ExpiresAt == null || e.ExpiresAt > DateTimeOffset.UtcNow), token) is { } e) await SendAsync(db, scope.ServiceProvider, e, [e], token);
        });
    }

    private async Task MailAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        // The first one of every workspace, then the second one of each, and so on: a workspace with hundreds waiting delays mostly itself.
        var ids = await db.Database.SqlQuery<Guid>($"""
            select w."Id" as "Value" from (
              select "Id", "CreatedAt", row_number() over (partition by "FromWorkspace" order by "CreatedAt") as turn from "OutboxEmails"
              where "SentAt" is null and "Priority" = 0 and "Attempts" < {MaxAttempts} and ("SendAfter" is null or "SendAfter" <= {now})) w
            order by w.turn, w."CreatedAt" limit {Batch}
            """).ToListAsync(ct);
        var batch = (await db.OutboxEmails.Where(e => ids.Contains(e.Id)).ToListAsync(ct)).OrderBy(e => ids.IndexOf(e.Id)).ToList();
        var handled = new HashSet<Guid>();
        foreach (var e in batch)
        {
            if (handled.Contains(e.Id)) continue;
            // Everything waiting in the same group goes now, as one email.
            var rows = e.GroupKey.Length == 0 ? [e]
                : await db.OutboxEmails.Where(x => x.GroupKey == e.GroupKey && x.SentAt == null && x.Attempts < MaxAttempts).OrderBy(x => x.CreatedAt).ToListAsync(ct);
            handled.UnionWith(rows.Select(r => r.Id));
            await SendAsync(db, scope.ServiceProvider, e, rows, ct);
        }
    }

    private async Task SendAsync(AppDbContext db, IServiceProvider sp, OutboxEmail e, List<OutboxEmail> rows, CancellationToken ct)
    {
        try
        {
            var (subject, html) = (e.Subject, e.HtmlBody);
            if (e.GroupKey.Length > 0)
            {
                if (await sp.GetRequiredService<MailGroups>().ComposeAsync(e.GroupKey, rows, ct) is not { } mail) { db.OutboxEmails.RemoveRange(rows); await db.SaveChangesAsync(ct); return; }
                (subject, html) = mail;
            }
            await sender.SendAsync(e.To, subject, html, e.UnsubscribeUrl, ct);
            foreach (var r in rows) { r.SentAt = DateTimeOffset.UtcNow; r.HtmlBody = ""; r.Data = ""; } // body erased once delivered: it can hold sign-in codes and reports
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            foreach (var r in rows)
            {
                r.Attempts++; r.LastError = Validation.Clean(ex.Message, 300);
                r.SendAfter = DateTimeOffset.UtcNow.AddSeconds(5 * Math.Pow(3, r.Attempts - 1)); // 5 seconds, then longer each time: about 90 minutes in all
                if (r.Attempts >= MaxAttempts) r.HtmlBody = ""; // given up: don't keep a body that may hold a code
            }
            log.LogWarning(ex, "Email {Id} failed (attempt {Attempt})", e.Id, e.Attempts); // no address in logs
        }
        await db.SaveChangesAsync(ct); // one at a time, so a crash can't send the whole batch again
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

/// <summary>What a notification is about, so it goes when the person can no longer open or decide it.</summary>
public readonly record struct About(Guid? Project = null, Guid? Task = null, Guid? Chat = null, Guid? Person = null, Guid? Target = null)
{
    public static About This(TaskItem t) => new(t.ProjectId, t.Id);
}

/// <summary>In-app notifications, plus an email for the ones worth it. Respects each person's email choices. Caller saves changes.</summary>
public sealed class Notifier(AppDbContext db, EmailOutbox outbox, EmailLinks links)
{
    public string App => links.App;

    /// <param name="email">Send the plain email for this kind.</param>
    /// <param name="mail">Or build a richer one; it gets the new notification.</param>
    public async Task NotifyAsync(Guid recipientMemberId, string kind, string title, string body, string link,
        bool email = false, Func<Notification, Mail>? mail = null, About about = default, CancellationToken ct = default)
    {
        var n = new Notification { RecipientMemberId = recipientMemberId, Kind = kind, Title = title, Body = body, Link = link,
            ProjectId = about.Project, TaskId = about.Task, ConversationId = about.Chat, AboutMemberId = about.Person, TargetId = about.Target };
        db.Notifications.Add(n);
        if (!email && mail is null) return;
        // Someone who hasn't joined yet (or has left) gets the notice in the app only.
        var to = await db.Members.AsNoTracking().Include(m => m.User).FirstOrDefaultAsync(m => m.Id == recipientMemberId && m.Status == MemberStatus.Active, ct);
        if (to is null) return;
        if (mail is not null) outbox.Queue(to, mail(n));
        else if (Topic(kind) is { } topic) outbox.Queue(to, new Mail(topic, title, EmailTemplates.Notification(kind, title, body, links.App + link)));
        else outbox.Queue(to.User!.Email, title, EmailTemplates.Notification(kind, title, body, links.App + link));
    }

    /// <summary>Which switch a kind of email belongs to. Null: always sent.</summary>
    private static EmailTopic? Topic(string kind) => kind switch
    {
        "privacy" => null,
        "assigned" => EmailTopic.Tasks,
        "mention" or "comment" or "message" => EmailTopic.Comments,
        "project" or "joined" => EmailTopic.Projects,
        _ => EmailTopic.Time,
    };
}
