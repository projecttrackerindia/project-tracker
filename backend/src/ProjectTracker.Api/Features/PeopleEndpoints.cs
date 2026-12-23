using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using ProjectTracker.Api.Services.Files;

namespace ProjectTracker.Api.Features;

public record LeaveRequestBody(string Type, DateOnly StartDate, DateOnly EndDate, string? Reason);
public record LeaveDto(Guid Id, Guid MemberId, string Type, DateOnly StartDate, DateOnly EndDate, string Status,
    Guid? ApproverMemberId, string? Reason, decimal WorkingDays, bool CanDecide);
public record SendMessageRequest(string? Body, Guid? ParentMessageId, Guid? SharedTaskId, string? Sticker = null, Guid[]? AttachmentIds = null, Guid? ClientId = null,
    Guid[]? MentionIds = null, bool MentionAll = false, Guid? QuoteOf = null, Guid? ForwardOf = null);
public record EditMessageRequest(string Body);
public record ReactionRequest(string Emoji);
public record ReactionDto(string Emoji, Guid[] MemberIds);
public record DirectRequest(Guid MemberId);
public record ConversationDto(Guid Id, string Kind, Guid? ProjectId, Guid? OtherMemberId, string Title, string? Color,
    IEnumerable<Guid> MemberIds, int Unread, string Preview, DateTimeOffset LastAt,
    string Alerts = "All", DateTimeOffset? MutedUntil = null, IEnumerable<Guid>? AdminIds = null, bool Mentioned = false, int Pins = 0, bool CanManage = false);
/// <summary>The message being answered, as it is now.</summary>
public record QuoteDto(Guid Id, Guid AuthorMemberId, string Text, bool Deleted, Guid? ParentMessageId);
public record MessageDto(Guid Id, Guid ConversationId, Guid AuthorMemberId, string Body, Guid? ParentMessageId,
    object? SharedTask, DateTimeOffset CreatedAt, bool Deleted, int ReplyCount, DateTimeOffset? LastReplyAt, Guid[] Repliers,
    string? Sticker, string? CallUrl, AttachmentDto[] Attachments, ReactionDto[] Reactions, DateTimeOffset? EditedAt, Guid? ClientId = null,
    Guid[]? MentionIds = null, bool MentionsAll = false, QuoteDto? Quote = null, bool Forwarded = false, bool Pinned = false);

/// <summary>Live chat updates. Clients join only conversations they belong to; sending still goes through the REST API.</summary>
public sealed partial class ChatHub(AppDbContext db, TenantContext tenant) : Hub
{
    /// <summary>Each connection also listens for things meant for that one person, such as a call, on any page.</summary>
    public override async Task OnConnectedAsync()
    {
        if (Guid.TryParse(Context.User?.FindFirst(Claims.Member)?.Value, out var who)) await Groups.AddToGroupAsync(Context.ConnectionId, CallEndpoints.GroupPrefix + who);
        await base.OnConnectedAsync();
    }

    /// <summary>"Priya is typing". Only for the conversation this connection was let into; nothing is stored.</summary>
    public Task Typing(Guid conversationId) =>
        Context.Items.TryGetValue("joined", out var j) && j is Guid g && g == conversationId && Guid.TryParse(Context.User?.FindFirst(Claims.Member)?.Value, out var who)
            ? Clients.OthersInGroup(conversationId.ToString()).SendAsync("typing", new { conversationId, memberId = who })
            : Task.CompletedTask;

    // Hub calls run in their own scope, so the per-request CurrentMember isn't filled in here.
    // Identity comes from the connection's token claims, and the member is re-checked on every join.
    public async Task Join(Guid conversationId)
    {
        var user = Context.User;
        if (!Guid.TryParse(user?.FindFirst(Claims.Workspace)?.Value, out var ws) || !Guid.TryParse(user?.FindFirst(Claims.Member)?.Value, out var memberId))
            throw new HubException("Please sign in again.");
        tenant.Set(ws);
        var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.Id == memberId && m.Status == MemberStatus.Active);
        if (member is not null) await Viewer.HideAsync(db, tenant, member, Context.ConnectionAborted); // team-only projects apply to live chats too
        var allowed = member is not null
                      && await db.ConversationMembers.AnyAsync(c => c.ConversationId == conversationId && c.MemberId == memberId);
        if (!allowed) throw new HubException("Not a member of this conversation.");
        await Groups.AddToGroupAsync(Context.ConnectionId, conversationId.ToString());
        Context.Items["joined"] = conversationId;
        LiveChats.Joined(Context.ConnectionId, ws, memberId, conversationId);
        // Who doesn't share when they have read something doesn't hear it about others either.
        if (!member!.ReceiptsOff) await Groups.AddToGroupAsync(Context.ConnectionId, Receipts.Room(conversationId));
    }

    public async Task Leave(Guid conversationId)
    {
        LiveChats.Closed(Context.ConnectionId, conversationId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, conversationId.ToString());
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, Receipts.Room(conversationId));
    }
}

public static partial class PeopleEndpoints
{
    private static async Task<Workspace> WsAsync(AppDbContext db, CurrentMember me, CancellationToken ct) =>
        await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);

    /// <summary>True when the text has @ and the person's first name. Used by chat and task comments.</summary>
    public static bool Mentions(string text, string name) =>
        name.Split(' ')[0] is { Length: > 0 } first
        && System.Text.RegularExpressions.Regex.IsMatch(text, "@" + System.Text.RegularExpressions.Regex.Escape(first) + @"(?!\w)", System.Text.RegularExpressions.RegexOptions.IgnoreCase); // @Priyanka isn't Priya

    public static decimal WorkingDays(Workspace ws, LeaveRequest l, IEnumerable<Holiday> holidays, Guid? officeId)
    {
        var days = WorkCalendar.Days(l.StartDate, l.EndDate)
            .Count(d => WorkCalendar.IsWorkDay(ws, d) && !holidays.Any(h => h.IsDayOff && h.Date == d && (h.OfficeId == null || h.OfficeId == officeId)));
        return l.Type == LeaveType.HalfDay ? days * 0.5m : days;
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- Leave ----------
        // One month (year and month), or any range of up to 13 months (from and to). A range also has your own declined requests.
        g.MapGet("/leave", async (int? year, int? month, [FromQuery(Name = "from")] DateOnly? rangeFrom, [FromQuery(Name = "to")] DateOnly? rangeTo, CurrentMember me, AppDbContext db, IFieldCipher cipher, CancellationToken ct) =>
        {
            var ws = await WsAsync(db, me, ct);
            DateOnly from, to;
            var range = rangeFrom is not null || rangeTo is not null;
            if (range)
            {
                if (rangeFrom is not { Year: >= 2000 and <= 2100 } a || rangeTo is not { } b || b < a) return Refs.Invalid("to", "Pick a start and an end date.");
                if (b >= a.AddMonths(13)) return Refs.Invalid("to", "Ask for up to 13 months at a time.");
                (from, to) = (a, b);
            }
            else
            {
                if (year is null || month is null) return Refs.Invalid("month", "Pick a month.");
                from = new DateOnly(Math.Clamp(year.Value, 2000, 2100), Math.Clamp(month.Value, 1, 12), 1);
                to = from.AddMonths(1).AddDays(-1);
            }
            var members = await db.Members.AsNoTracking().ToDictionaryAsync(m => m.Id, ct);
            var holidays = await db.Holidays.AsNoTracking().Where(h => h.Date >= from.AddDays(-7) && h.Date <= to.AddDays(7)).ToListAsync(ct);
            var rows = await db.LeaveRequests.AsNoTracking()
                .Where(l => l.StartDate <= to && l.EndDate >= from && l.Status != LeaveStatus.Cancelled
                    && (l.Status != LeaveStatus.Declined || range && l.MemberId == me.Id))
                .OrderBy(l => l.StartDate).ToListAsync(ct);
            var list = new List<LeaveDto>();
            var may = ApprovalRouter.CanApprove(ws, me.Member!, members.Values, Perm.ApproveLeave);
            foreach (var l in rows)
            {
                var mine = l.MemberId == me.Id;
                if (me.IsGuest && !mine) continue; // guests don't see who in the company is away
                var decides = l.ApproverMemberId == me.Id || may.Contains(l.MemberId);
                var canDecide = l.Status == LeaveStatus.Pending && decides;
                // Everyone can see who's away. Pending requests and reasons only reach the person and whoever decides.
                if (l.Status == LeaveStatus.Pending && !mine && !canDecide) continue;
                var reason = (mine || canDecide) && l.ReasonCipher is { } rc ? await cipher.DecryptAsync(l.WorkspaceId, rc, ct) : null;
                // That someone is ill is only for them and whoever decides; to others they are simply away.
                list.Add(new LeaveDto(l.Id, l.MemberId, (l.Type == LeaveType.Sick && !mine && !decides ? LeaveType.Leave : l.Type).ToString(), l.StartDate, l.EndDate, l.Status.ToString(), l.ApproverMemberId,
                    reason, WorkingDays(ws, l, holidays, members[l.MemberId].OfficeId), canDecide));
            }
            return Results.Ok(new { leave = list, holidays = holidays.Where(h => h.Date >= from && h.Date <= to) });
        });

        g.MapPost("/leave", async (LeaveRequestBody req, CurrentMember me, AppDbContext db, ApprovalRouter router, IFieldCipher cipher,
            Notifier notify, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (!Enum.TryParse<LeaveType>(req.Type, out var type)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = ["Pick a type of time off."] });
            if (req.EndDate < req.StartDate) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["The end is before the start."] });
            if (type == LeaveType.HalfDay && req.EndDate != req.StartDate) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["A half day is a single day."] });
            if (req.EndDate.DayNumber - req.StartDate.DayNumber > 90) return Results.ValidationProblem(new Dictionary<string, string[]> { ["endDate"] = ["Ask for at most 90 days at a time."] });
            var ws = await WsAsync(db, me, ct);
            var overlap = await db.LeaveRequests.AnyAsync(l => l.MemberId == me.Id && l.StartDate <= req.EndDate && l.EndDate >= req.StartDate
                && (l.Status == LeaveStatus.Pending || l.Status == LeaveStatus.Approved), ct);
            if (overlap) return Results.Problem("You already have time off on some of these days.", statusCode: 409);

            var approver = await router.ApproverForAsync(me.Member!, ws, ct);
            var l = new LeaveRequest
            {
                MemberId = me.Id, Type = type, StartDate = req.StartDate, EndDate = req.EndDate, ApproverMemberId = approver.Id,
                ReasonCipher = string.IsNullOrWhiteSpace(req.Reason) ? null : await cipher.EncryptAsync(me.WorkspaceId, Validation.Clean(req.Reason, 500), ct),
            };
            var name = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Name).FirstAsync(ct);
            if (approver.Id == me.Id) { l.Status = LeaveStatus.Approved; l.DecidedAt = DateTimeOffset.UtcNow; }
            else await notify.NotifyAsync(approver.Id, "approve-leave", $"{name} asked {type switch { LeaveType.Sick => "for sick leave", LeaveType.HalfDay => "for a half day", LeaveType.WorkFromHome => "to work from home", _ => "for leave" }}",
                $"{req.StartDate:ddd d MMM}{(req.EndDate != req.StartDate ? $" – {req.EndDate:ddd d MMM}" : "")}", "/leave",
                // The email doesn't say which kind of leave: that can be about someone's health.
                mail: n => new Mail(EmailTopic.Time, $"{name} asked for time off", EmailTemplates.Notification("approve-leave", $"{name} asked for time off", n.Body, notify.App + "/leave")), ct: ct);
            db.LeaveRequests.Add(l);
            audit.Log(me.UserId, "leave.requested", "LeaveRequest", l.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { l.Id, status = l.Status.ToString(), approver = approver.Id });
        });

        async Task<IResult> DecideLeave(Guid id, ReviewRequest req, bool approve, CurrentMember me, AppDbContext db, ApprovalRouter router,
            Notifier notify, Audit audit, CancellationToken ct)
        {
            var l = await db.LeaveRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l is null) return Results.NotFound();
            if (l.Status != LeaveStatus.Pending) return Results.Problem("This request was already decided.", statusCode: 409);
            var requester = await db.Members.AsNoTracking().FirstAsync(m => m.Id == l.MemberId, ct);
            if ((l.ApproverMemberId != me.Id || me.IsGuest) && !await router.CanApproveAsync(me.Member!, requester, Perm.ApproveLeave, ct)) return Results.Problem("Only their manager or someone who approves for everyone can do this.", statusCode: 403, title: "NOT_ALLOWED");
            l.Status = approve ? LeaveStatus.Approved : LeaveStatus.Declined;
            l.DecidedAt = DateTimeOffset.UtcNow; l.ApproverMemberId = me.Id; l.DecisionNote = Validation.Clean(req.Note, 500);
            await notify.NotifyAsync(l.MemberId, approve ? "leave-approved" : "leave-declined",
                approve ? $"Your time off on {l.StartDate:d MMM} is approved" : $"Your time off on {l.StartDate:d MMM} was declined",
                l.DecisionNote, "/leave", mail: n => new Mail(EmailTopic.Time, n.Title, EmailTemplates.Notification(n.Kind, n.Title,
                    $"{l.StartDate:ddd d MMM}{(l.EndDate != l.StartDate ? $" – {l.EndDate:ddd d MMM}" : "")}{(l.DecisionNote.Length > 0 ? ". There is a note for you in the app." : "")}", notify.App + "/leave")), ct: ct);
            audit.Log(me.UserId, approve ? "leave.approved" : "leave.declined", "LeaveRequest", l.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { l.Id, status = l.Status.ToString() });
        }

        g.MapPost("/leave/{id:guid}/approve", (Guid id, ReviewRequest req, CurrentMember me, AppDbContext db, ApprovalRouter r, Notifier n, Audit a, CancellationToken ct)
            => DecideLeave(id, req, true, me, db, r, n, a, ct));
        g.MapPost("/leave/{id:guid}/decline", (Guid id, ReviewRequest req, CurrentMember me, AppDbContext db, ApprovalRouter r, Notifier n, Audit a, CancellationToken ct)
            => DecideLeave(id, req, false, me, db, r, n, a, ct));
        g.MapPost("/leave/{id:guid}/cancel", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var l = await db.LeaveRequests.FirstOrDefaultAsync(x => x.Id == id && x.MemberId == me.Id, ct);
            if (l is null) return Results.NotFound();
            l.Status = LeaveStatus.Cancelled; await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // ---------- Messages ----------
        g.MapGet("/conversations", async (CurrentMember me, AppDbContext db, IFieldCipher cipher, CancellationToken ct) =>
        {
            var convs = await db.Conversations.AsNoTracking().Include(c => c.Members)
                .Where(c => c.Members.Any(m => m.MemberId == me.Id)).ToListAsync(ct);
            var names = await db.Members.AsNoTracking().Select(m => new { m.Id, m.User!.Name }).ToDictionaryAsync(m => m.Id, m => m.Name, ct);
            var projectIds = convs.Where(c => c.ProjectId != null).Select(c => c.ProjectId!.Value).ToList();
            var projects = await db.Projects.AsNoTracking().Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            // The newest message and the unread count of every chat in one question each, however many chats there are.
            var newest = await db.Messages.FromSql($"""
                select m.* from "ConversationMembers" c cross join lateral (select * from "Messages" x where x."ConversationId" = c."ConversationId"
                  and x."DeletedAt" is null and x."ParentMessageId" is null order by x."CreatedAt" desc limit 1) m where c."MemberId" = {me.Id}
                """).AsNoTracking().ToDictionaryAsync(m => m.ConversationId, ct);
            var counts = await Unread(db, me.Id).GroupBy(m => m.ConversationId).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            var named = (await Unread(db, me.Id).Where(m => db.MessageMentions.Any(x => x.MessageId == m.Id && x.MemberId == me.Id)).Select(m => m.ConversationId).Distinct().ToListAsync(ct)).ToHashSet();
            var chatIds = convs.Select(c => c.Id).ToArray();
            var pins = await db.Messages.Where(m => m.PinnedAt != null && m.DeletedAt == null && chatIds.Contains(m.ConversationId)).GroupBy(m => m.ConversationId).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            var now = DateTimeOffset.UtcNow;
            var list = new List<ConversationDto>();
            foreach (var c in convs)
            {
                var last = newest.GetValueOrDefault(c.Id);
                var mine = c.Members.First(m => m.MemberId == me.Id);
                var unread = counts.GetValueOrDefault(c.Id);
                var other = c.Kind == ConversationKind.Direct ? c.Members.Select(m => m.MemberId).FirstOrDefault(id => id != me.Id) : (Guid?)null;
                var preview = last is null ? "" : $"{names.GetValueOrDefault(last.AuthorMemberId, "Someone").Split(' ')[0]}: {await Summary(last, db, cipher, ct)}";
                var title = c.Kind == ConversationKind.Project && c.ProjectId is { } pid && projects.TryGetValue(pid, out var p) ? p.Name
                    : other is { } o ? names.GetValueOrDefault(o, "") : c.Title;
                string? color = c.ProjectId is { } pid2 && projects.TryGetValue(pid2, out var p2) ? p2.Color : null;
                list.Add(new ConversationDto(c.Id, c.Kind.ToString(), c.ProjectId, other, title, color, c.Members.Select(m => m.MemberId),
                    unread, preview.Length > 80 ? preview[..80] + "…" : preview, last?.CreatedAt ?? c.CreatedAt,
                    ChatRules.Chosen(mine, c).ToString(), mine.MutedUntil > now ? mine.MutedUntil : null, c.Members.Where(m => m.IsAdmin).Select(m => m.MemberId), named.Contains(c.Id), pins.GetValueOrDefault(c.Id), ChatEndpoints.RunsGroup(c, me)));
            }
            return Results.Ok(list.OrderByDescending(x => x.LastAt));
        });

        // Only the number on the Messages menu: asked every minute by every open page. Muted chats count only where the person is mentioned.
        g.MapGet("/conversations/unread", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            return Results.Ok(new { unread = await Unread(db, me.Id).CountAsync(m => db.ConversationMembers.Any(c => c.ConversationId == m.ConversationId && c.MemberId == me.Id && c.Alerts != ChatAlerts.Off && (c.MutedUntil == null || c.MutedUntil <= now))
                || db.MessageMentions.Any(x => x.MessageId == m.Id && x.MemberId == me.Id), ct) });
        });

        g.MapPost("/conversations/direct", async (DirectRequest req, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (req.MemberId == me.Id) return Results.Problem("Pick someone else.", statusCode: 400);
            if (!await db.Members.AnyAsync(m => m.Id == req.MemberId && m.Status == MemberStatus.Active, ct)) return Results.NotFound();
            if (await Viewer.KnownPeopleAsync(db, me, ct) is { } known && !known.Contains(req.MemberId)) return Results.NotFound();
            var existing = await db.Conversations.Where(c => c.Kind == ConversationKind.Direct
                && c.Members.Any(m => m.MemberId == me.Id) && c.Members.Any(m => m.MemberId == req.MemberId)).Select(c => c.Id).FirstOrDefaultAsync(ct);
            if (existing != Guid.Empty) return Results.Ok(new { id = existing });
            var conv = new Conversation { Kind = ConversationKind.Direct,
                Members = [new ConversationMember { MemberId = me.Id }, new ConversationMember { MemberId = req.MemberId }] };
            db.Conversations.Add(conv); await db.SaveChangesAsync(ct);
            return Results.Ok(new { id = conv.Id });
        });

        static IQueryable<Message> Unread(AppDbContext db, Guid me) =>
            from c in db.ConversationMembers where c.MemberId == me
            from m in db.Messages where m.ConversationId == c.ConversationId && m.CreatedAt > c.LastReadAt && m.AuthorMemberId != me && m.DeletedAt == null
            select m;

        static async Task<string> Summary(Message m, AppDbContext db, IFieldCipher cipher, CancellationToken ct)
        {
            var text = await cipher.DecryptAsync(m.WorkspaceId, m.BodyCipher, ct);
            if (text.Length > 0) return text;
            if (m.CallUrlCipher is not null) return "started a call";
            if (m.Sticker is not null) return "sent a sticker";
            return await db.Attachments.AnyAsync(a => a.MessageId == m.Id, ct) ? "sent a file" : "";
        }

        // Fetching says that messages reached this person, not that they were read: see ReceiptEndpoints.
        g.MapGet("/conversations/{id:guid}/messages", async (Guid id, DateTimeOffset? before, DateTimeOffset? after, Guid? around, int? take, CurrentMember me, AppDbContext db, IFieldCipher cipher, Receipts receipts, CancellationToken ct) =>
        {
            if (!await db.ConversationMembers.AnyAsync(c => c.ConversationId == id && c.MemberId == me.Id, ct)) return Results.NotFound();
            var q = db.Messages.AsNoTracking().Where(m => m.ConversationId == id && m.ParentMessageId == null);
            var size = Math.Clamp(take ?? 50, 1, 200);
            // Around one message, as when it was found by searching: half before it, half after. Fewer on a side means that side ends there.
            if (around is { } mid)
            {
                if (await q.Where(m => m.Id == mid).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(ct) is not { } at) return Results.NotFound();
                var until = await q.Where(m => m.CreatedAt <= at && m.Id != mid).OrderByDescending(m => m.CreatedAt).Take(size / 2).ToListAsync(ct);
                var since = await q.Where(m => m.CreatedAt >= at && (m.CreatedAt > at || m.Id == mid)).OrderBy(m => m.CreatedAt).Take(size / 2 + 1).ToListAsync(ct);
                return Results.Ok(await ToDtos([.. until.AsEnumerable().Reverse(), .. since], db, cipher, ct));
            }
            if (after is { } later) return Results.Ok(await ToDtos(await q.Where(m => m.CreatedAt > later).OrderBy(m => m.CreatedAt).Take(size).ToListAsync(ct), db, cipher, ct));
            if (before is { } b) q = q.Where(m => m.CreatedAt < b);
            var msgs = (await q.OrderByDescending(m => m.CreatedAt).Take(size).ToListAsync(ct)).OrderBy(m => m.CreatedAt).ToList();
            if (before is null) await Receipts.FetchedAsync(db, me.Id, receipts, id, ct);
            return Results.Ok(await ToDtos(msgs, db, cipher, ct));
        });

        g.MapGet("/messages/{id:guid}/thread", async (Guid id, CurrentMember me, AppDbContext db, IFieldCipher cipher, CancellationToken ct) =>
        {
            var parent = await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
            if (parent is null || !await db.ConversationMembers.AnyAsync(c => c.ConversationId == parent.ConversationId && c.MemberId == me.Id, ct))
                return Results.NotFound();
            var replies = await db.Messages.AsNoTracking().Where(m => m.ParentMessageId == id).OrderBy(m => m.CreatedAt).ToListAsync(ct);
            var all = await ToDtos([parent, .. replies], db, cipher, ct);
            return Results.Ok(new { parent = all[0], replies = all.Skip(1), people = await ReceiptEndpoints.OthersAsync(db, me, parent.ConversationId, ct, id) });
        });

        g.MapPost("/conversations/{id:guid}/messages", async (Guid id, SendMessageRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher,
            Notifier notify, FileVault vault, IConfiguration config, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            var conv = await db.Conversations.Include(c => c.Members).FirstOrDefaultAsync(c => c.Id == id, ct);
            if (conv is null || conv.Members.All(m => m.MemberId != me.Id)) return Results.NotFound();
            // Sent again because the first answer got lost: it is already here.
            if (req.ClientId is { } once && await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.AuthorMemberId == me.Id && m.ClientId == once, ct) is { } had)
                return had.ConversationId == id ? Results.Ok((await ToDtos([had], db, cipher, ct))[0]) : Refs.Invalid("clientId", "That was used for another message.");
            // Forwarding copies what the message says now; the sender's page doesn't get to say what that was.
            Message? source = null;
            if (req.ForwardOf is { } of)
            {
                source = await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == of && m.DeletedAt == null && db.ConversationMembers.Any(c => c.ConversationId == m.ConversationId && c.MemberId == me.Id), ct);
                if (source is null) return Refs.Invalid("forwardOf", "That message isn't available any more.");
                if (source.CallUrlCipher is not null) return Refs.Invalid("forwardOf", "A call can't be forwarded. Start one in the other chat.");
                req = req with { Body = await cipher.DecryptAsync(source.WorkspaceId, source.BodyCipher, ct), Sticker = source.Sticker, AttachmentIds = null, SharedTaskId = null, QuoteOf = null, MentionIds = null, MentionAll = false };
            }
            if (req.QuoteOf is { } quoted && !await db.Messages.AnyAsync(m => m.Id == quoted && m.ConversationId == id && m.DeletedAt == null, ct)) return Refs.Invalid("quoteOf", "The message you are answering isn't here any more.");
            var fileIds = (req.AttachmentIds ?? []).Distinct().ToArray();
            if (source is null && req.Sticker is null && fileIds.Length == 0 && Validation.Required(req.Body, "body", "Write a message.") is { } bad) return bad;
            if (req.Sticker is not null && !StickerName().IsMatch(req.Sticker)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["sticker"] = ["That sticker isn't available."] });
            if (fileIds.Length > 10) return Results.ValidationProblem(new Dictionary<string, string[]> { ["attachmentIds"] = ["Send up to 10 files at a time."] });
            // Only the sender's own files, uploaded to this conversation and not sent before.
            var files = await db.Attachments.Where(a => fileIds.Contains(a.Id) && a.ConversationId == id && a.UploaderMemberId == me.Id && a.MessageId == null && a.State != FileState.Uploading).ToListAsync(ct);
            if (files.Count != fileIds.Length) return Results.ValidationProblem(new Dictionary<string, string[]> { ["attachmentIds"] = ["That file isn't available any more. Please add it again."] });
            if (files.Find(f => f.State == FileState.Blocked) is { } no) return Results.ValidationProblem(new Dictionary<string, string[]> { ["attachmentIds"] = [no.CheckMessage] });
            if (req.ParentMessageId is { } pid && !await db.Messages.AnyAsync(m => m.Id == pid && m.ConversationId == id && m.ParentMessageId == null, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["parentMessageId"] = ["You can only reply to a message in this conversation."] });
            if (req.SharedTaskId is { } tid)
            {
                if (await db.Tasks.Where(t => t.Id == tid).Select(t => (Guid?)t.ProjectId).FirstOrDefaultAsync(ct) is not { } tp) return Results.NotFound();
                if (!await AllSeeAsync(db, conv, tp, ct)) return Results.Problem("Not everyone in this chat can see that project, so its task can't be shared here.", statusCode: 409, title: "NOT_FOR_EVERYONE");
            }

            var body = Validation.Clean(req.Body ?? "", 4000);
            var people = await db.Members.AsNoTracking().Include(m => m.User).Where(m => conv.Members.Select(c => c.MemberId).Contains(m.Id)).ToListAsync(ct);
            var author = people.First(p => p.Id == me.Id).User!.Name;
            var sees = conv.ProjectId is { } cp ? await ProjectAccess.WhoSeesAsync(db, cp, ct) : null; // still in the chat's list, but the project was closed to them
            var others = people.Where(p => p.Id != me.Id && p.Status != MemberStatus.Removed && sees?.Contains(p.Id) != false).ToList();
            if (req.MentionIds?.Any(x => x != me.Id && others.All(o => o.Id != x)) == true) return Refs.Invalid("mentionIds", "Someone you mentioned isn't in this chat.");
            var named = source is not null ? [] : req.MentionAll ? others.Select(o => o.Id).ToHashSet() : ChatRules.Mentioned(body, [.. others.Select(o => (o.Id, o.User!.Name))], req.MentionIds);
            if (source is not null)
            {
                if (await db.Attachments.AnyAsync(a => a.MessageId == source.Id && a.State == FileState.Checking, ct)) return Refs.Invalid("forwardOf", "A file in that message is still being checked. Try again in a moment.");
                var quota = config.GetValue("Files:WorkspaceQuotaMb", 5120L) * 1024 * 1024;
                var more = await db.Attachments.Where(a => a.MessageId == source.Id).SumAsync(a => a.Size, ct);
                if (more > 0 && await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).SumAsync(a => a.Size, ct) + more > quota) return Refs.Invalid("forwardOf", "Your workspace is out of file space, so the files can't be copied.");
                files = await ChatEndpoints.CopyFilesAsync(source, id, me, db, vault, cipher, ct);
                if (body.Length == 0 && source.Sticker is null && files.Count == 0) return Refs.Invalid("forwardOf", "There is nothing left in that message to forward.");
                db.Attachments.AddRange(files);
            }
            var msg = new Message { ConversationId = id, AuthorMemberId = me.Id, ParentMessageId = req.ParentMessageId, QuotedMessageId = req.QuoteOf, Forwarded = source is not null, MentionsAll = req.MentionAll,
                ClientId = req.ClientId, SharedTaskId = req.SharedTaskId, Sticker = req.Sticker, BodyCipher = await cipher.EncryptAsync(me.WorkspaceId, body, ct) };
            db.Messages.Add(msg);
            foreach (var f in files) f.MessageId = msg.Id;

            db.MessageMentions.AddRange(named.Select(x => new MessageMention { MessageId = msg.Id, MemberId = x, ConversationId = id }));

            // Each person's own choice for this chat decides who is told. The message text isn't copied into the notification.
            var title = conv.Kind == ConversationKind.Project ? (await db.Projects.Where(p => p.Id == conv.ProjectId).Select(p => p.Name).FirstOrDefaultAsync(ct) ?? GroupName(conv)) : "a direct message";
            var link = $"/messages?c={id}";
            var level = conv.Members.ToDictionary(c => c.MemberId, c => ChatRules.Level(c, conv, DateTimeOffset.UtcNow));
            var told = others.Where(p => level[p.Id] == ChatAlerts.All || level[p.Id] == ChatAlerts.Mentions && named.Contains(p.Id)).Select(p => p.Id).ToList();
            if (conv.Kind == ConversationKind.Direct) foreach (var p in told) await notify.NotifyAsync(p, "message", $"{author} sent you a message", "", link, ct: ct);
            else
            {
                foreach (var p in told.Where(named.Contains)) await notify.NotifyAsync(p, "mention", $"{author} mentioned you in {title}", "", link, ct: ct);
                // One line a chat, brought to the top again: a busy group doesn't bury everything else.
                var rest = told.Where(p => !named.Contains(p)).ToList();
                var had1 = rest.Count == 0 ? [] : (await db.Notifications.Where(n => rest.Contains(n.RecipientMemberId) && n.Kind == "message" && n.Link == link && !n.Title.Contains(" started a call")).ToListAsync(ct))
                    .GroupBy(n => n.RecipientMemberId).ToDictionary(x => x.Key, x => x.MaxBy(n => n.CreatedAt)!);
                foreach (var p in rest)
                    if (had1.TryGetValue(p, out var line)) (line.Title, line.ReadAt, line.CreatedAt) = (line.ReadAt is null ? $"New messages in {title}" : $"{author} wrote in {title}", null, DateTimeOffset.UtcNow);
                    else await notify.NotifyAsync(p, "message", $"{author} wrote in {title}", "", link, ct: ct);
            }
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (req.ClientId is not null)
            {
                // The same message twice at the same moment: the other one was first.
                db.ChangeTracker.Clear();
                if (await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.AuthorMemberId == me.Id && m.ClientId == req.ClientId && m.ConversationId == id, ct) is not { } first) throw;
                return Results.Ok((await ToDtos([first], db, cipher, ct))[0]);
            }
            var dto = (await ToDtos([msg], db, cipher, ct))[0];
            await hub.Clients.Group(id.ToString()).SendAsync("message", dto, ct);
            await Receipts.AnnounceAsync(hub, msg, people.Where(p => p.Id != me.Id && p.Status == MemberStatus.Active && sees?.Contains(p.Id) != false).Select(p => p.Id), ct);
            return Results.Ok(dto);
        }).RequireRateLimiting("chat");

        g.MapPatch("/messages/{id:guid}", async (Guid id, EditMessageRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            var m = await db.Messages.FirstOrDefaultAsync(x => x.Id == id && x.AuthorMemberId == me.Id && x.DeletedAt == null && x.Sticker == null && x.CallUrlCipher == null, ct);
            if (m is null || !await db.ConversationMembers.AnyAsync(c => c.ConversationId == m.ConversationId && c.MemberId == me.Id, ct)) return Results.NotFound();
            if (Validation.Required(req.Body, "body", "Write a message.") is { } bad) return bad;
            m.BodyCipher = await cipher.EncryptAsync(me.WorkspaceId, Validation.Clean(req.Body, 4000), ct);
            m.EditedAt = DateTimeOffset.UtcNow;
            // Names that are marked follow the new text. Nobody is told again.
            var people = await db.ConversationMembers.Where(c => c.ConversationId == m.ConversationId && c.MemberId != me.Id).Join(db.Members.Where(x => x.Status != MemberStatus.Removed), c => c.MemberId, x => x.Id, (c, x) => new { x.Id, x.User!.Name }).ToListAsync(ct);
            var had = await db.MessageMentions.Where(x => x.MessageId == id).ToListAsync(ct);
            m.MentionsAll = m.MentionsAll && req.Body.Contains("@everyone", StringComparison.OrdinalIgnoreCase);
            if (!m.MentionsAll)
            {
                var named = m.Forwarded ? [] : ChatRules.Mentioned(req.Body, [.. people.Select(p => (p.Id, p.Name))], had.Select(x => x.MemberId).Where(x => people.Any(p => p.Id == x && req.Body.Contains("@" + p.Name, StringComparison.OrdinalIgnoreCase))));
                db.MessageMentions.RemoveRange(had.Where(x => !named.Contains(x.MemberId)));
                db.MessageMentions.AddRange(named.Where(x => had.All(h => h.MemberId != x)).Select(x => new MessageMention { MessageId = id, MemberId = x, ConversationId = m.ConversationId }));
            }
            await db.SaveChangesAsync(ct);
            var dto = (await ToDtos([m], db, cipher, ct))[0];
            // One copy goes to everyone, so a shared task some of them can't see (any more) stays out of it.
            var live = dto;
            if (m.SharedTaskId is not null && dto.SharedTask is not null)
            {
                var conv = await db.Conversations.AsNoTracking().Include(c => c.Members).FirstAsync(c => c.Id == m.ConversationId, ct);
                if (!await AllSeeAsync(db, conv, await db.Tasks.Where(t => t.Id == m.SharedTaskId).Select(t => t.ProjectId).FirstAsync(ct), ct)) live = dto with { SharedTask = null };
            }
            await hub.Clients.Group(m.ConversationId.ToString()).SendAsync("changed", live, ct);
            return Results.Ok(dto);
        }).RequireRateLimiting("chat");

        // Pressing the same emoji again takes it back.
        g.MapPost("/messages/{id:guid}/reactions", async (Guid id, ReactionRequest req, CurrentMember me, AppDbContext db, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            var m = await db.Messages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct);
            if (m is null || !await db.ConversationMembers.AnyAsync(c => c.ConversationId == m.ConversationId && c.MemberId == me.Id, ct)) return Results.NotFound();
            if (!IsEmoji(req.Emoji)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["emoji"] = ["Pick an emoji."] });
            var mine = await db.MessageReactions.FirstOrDefaultAsync(r => r.MessageId == id && r.MemberId == me.Id && r.Emoji == req.Emoji, ct);
            if (mine is not null) db.MessageReactions.Remove(mine);
            else if (await db.MessageReactions.CountAsync(r => r.MessageId == id && r.MemberId == me.Id, ct) >= 10) return Results.Problem("That's plenty of reactions from you on one message.", statusCode: 400);
            else db.MessageReactions.Add(new MessageReaction { MessageId = id, MemberId = me.Id, Emoji = req.Emoji });
            await db.SaveChangesAsync(ct);
            var all = Group(await db.MessageReactions.AsNoTracking().Where(r => r.MessageId == id).OrderBy(r => r.CreatedAt).ToListAsync(ct));
            await hub.Clients.Group(m.ConversationId.ToString()).SendAsync("reactions", new { id, reactions = all }, ct);
            return Results.Ok(all);
        }).RequireRateLimiting("chat");

        g.MapDelete("/messages/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, IFieldCipher cipher, FileVault vault, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            var m = await db.Messages.FirstOrDefaultAsync(x => x.Id == id && x.AuthorMemberId == me.Id, ct);
            if (m is null) return Results.NotFound();
            // Deleted text and files are erased, not hidden.
            foreach (var a in await db.Attachments.Where(a => a.MessageId == id).ToListAsync(ct))
            {
                await vault.DeleteAsync(a, ct);
                db.Attachments.Remove(a);
            }
            m.Sticker = null; m.CallUrlCipher = null; m.SharedTaskId = null; m.MentionsAll = false; m.PinnedAt = null; m.PinnedByMemberId = null; m.QuotedMessageId = null;
            db.MessageMentions.RemoveRange(await db.MessageMentions.Where(x => x.MessageId == id).ToListAsync(ct));
            db.MessageReactions.RemoveRange(await db.MessageReactions.Where(r => r.MessageId == id).ToListAsync(ct));
            m.BodyCipher = await cipher.EncryptAsync(me.WorkspaceId, "", ct);
            m.DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.Clients.Group(m.ConversationId.ToString()).SendAsync("deleted", new { m.Id }, ct);
            return Results.NoContent();
        });

        // ---------- Notifications ----------
        // Newest first, 100 at a time. Before continues from the oldest one shown; group is one of the filters on the page.
        g.MapGet("/notifications", async (string? kind, string? group, DateTimeOffset? before, int? take, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            var q = db.Notifications.AsNoTracking().Where(n => n.RecipientMemberId == me.Id).StillVisible(db, me.Id);
            if (!string.IsNullOrEmpty(kind)) q = q.Where(n => n.Kind.StartsWith(kind));
            q = group switch
            {
                "new" => q.Where(n => n.ReadAt == null),
                "time" => q.Where(n => n.Kind.Contains("timesheet")),
                "leave" => q.Where(n => n.Kind.Contains("leave")),
                "messages" => q.Where(n => n.Kind == "message"),
                "mentions" => q.Where(n => n.Kind == "mention" || n.Kind == "comment"),
                "tasks" => q.Where(n => n.Kind == "assigned" || n.Kind == "done" || n.Kind == "project" || n.Kind.StartsWith("task")),
                _ => q,
            };
            if (before is { } b) q = q.Where(n => n.CreatedAt < b);
            var size = Math.Clamp(take ?? 100, 1, 500);
            var items = await q.OrderByDescending(n => n.CreatedAt).Take(size + 1).ToListAsync(ct);
            return Results.Ok(new
            {
                unread = await db.Notifications.Where(n => n.RecipientMemberId == me.Id && n.ReadAt == null).StillVisible(db, me.Id).CountAsync(ct),
                items = items.Take(size), more = items.Count > size,
            });
        });
        g.MapPost("/notifications/{id:guid}/read", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            await db.Notifications.Where(n => n.Id == id && n.RecipientMemberId == me.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
            return Results.NoContent();
        });
        g.MapPost("/notifications/read-all", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            await db.Notifications.Where(n => n.RecipientMemberId == me.Id && n.ReadAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
            return Results.NoContent();
        });
    }

    internal static async Task<bool> AllSeeAsync(AppDbContext db, Conversation c, Guid project, CancellationToken ct)
    {
        var here = await db.Members.Where(m => m.Status != MemberStatus.Removed).Select(m => m.Id).ToListAsync(ct);
        return c.Members.Select(m => m.MemberId).Intersect(here).All((await ProjectAccess.WhoSeesAsync(db, project, ct)).Contains);
    }

    /// <summary>A group chat is a chat without a project: it goes by its own title.</summary>
    internal static string GroupName(Conversation c) => c.Title.Length > 0 ? c.Title : c.IsGroup ? "a group chat" : "a project";

    internal static async Task<List<MessageDto>> ToDtos(List<Message> msgs, AppDbContext db, IFieldCipher cipher, CancellationToken ct)
    {
        var ids = msgs.Select(m => m.Id).ToList();
        var replies = (await db.Messages.AsNoTracking().Where(m => m.ParentMessageId != null && ids.Contains(m.ParentMessageId.Value) && m.DeletedAt == null)
            .Select(m => new { Parent = m.ParentMessageId!.Value, m.CreatedAt, m.AuthorMemberId }).ToListAsync(ct)).GroupBy(m => m.Parent)
            .ToDictionary(x => x.Key, x => new { Count = x.Count(), Last = x.Max(m => m.CreatedAt), Who = x.Select(m => m.AuthorMemberId).Distinct().Take(3).ToList() });
        var taskIds = msgs.Where(m => m.SharedTaskId != null).Select(m => m.SharedTaskId!.Value).ToList();
        var tasks = await db.Tasks.AsNoTracking().Include(t => t.Project).Where(t => taskIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var reactions = (await db.MessageReactions.AsNoTracking().Where(r => ids.Contains(r.MessageId)).OrderBy(r => r.CreatedAt).ToListAsync(ct)).ToLookup(r => r.MessageId);
        var files = (await db.Attachments.AsNoTracking().Where(a => a.MessageId != null && ids.Contains(a.MessageId.Value)).OrderBy(a => a.CreatedAt).ToListAsync(ct)).ToLookup(a => a.MessageId!.Value);
        var named = (await db.MessageMentions.AsNoTracking().Where(x => ids.Contains(x.MessageId)).ToListAsync(ct)).ToLookup(x => x.MessageId, x => x.MemberId);
        var quoteIds = msgs.Where(m => m.QuotedMessageId != null).Select(m => m.QuotedMessageId!.Value).Distinct().ToList();
        var quotes = new Dictionary<Guid, QuoteDto>();
        foreach (var q in quoteIds.Count == 0 ? [] : await db.Messages.AsNoTracking().Where(m => quoteIds.Contains(m.Id)).ToListAsync(ct))
        {
            var text = q.DeletedAt is null ? await cipher.DecryptAsync(q.WorkspaceId, q.BodyCipher, ct) : "";
            if (text.Length > 200) text = text[..(char.IsLowSurrogate(text[200]) ? 199 : 200)] + "…";
            if (text.Length == 0 && q.DeletedAt is null) text = q.Sticker is not null ? "Sticker" : q.CallUrlCipher is not null ? "Call" : "File";
            quotes[q.Id] = new(q.Id, q.AuthorMemberId, text, q.DeletedAt is not null, q.ParentMessageId);
        }
        var result = new List<MessageDto>();
        foreach (var m in msgs)
        {
            var r = replies.GetValueOrDefault(m.Id);
            var gone = m.DeletedAt is not null;
            var attachments = new List<AttachmentDto>();
            if (!gone) foreach (var a in files[m.Id]) attachments.Add(await FileEndpoints.ToDto(a, cipher, ct));
            var t = m.SharedTaskId is { } tid ? tasks.GetValueOrDefault(tid) : null;
            result.Add(new MessageDto(m.Id, m.ConversationId, m.AuthorMemberId,
                m.DeletedAt is null ? await cipher.DecryptAsync(m.WorkspaceId, m.BodyCipher, ct) : "",
                m.ParentMessageId,
                t is null ? null : new { t.Id, key = $"{t.Project!.Key}-{t.Number}", t.Title, status = t.Status.ToString(), t.DueDate, t.AssigneeMemberId, t.EstimateHours },
                m.CreatedAt, gone, r?.Count ?? 0, r?.Last, r?.Who.ToArray() ?? [],
                gone ? null : m.Sticker,
                gone || m.CallUrlCipher is null ? null : await cipher.DecryptAsync(m.WorkspaceId, m.CallUrlCipher, ct),
                [.. attachments], gone ? [] : Group(reactions[m.Id]), m.EditedAt, m.ClientId,
                gone || m.MentionsAll ? [] : [.. named[m.Id]], !gone && m.MentionsAll, gone || m.QuotedMessageId is not { } qid ? null : quotes.GetValueOrDefault(qid), !gone && m.Forwarded, m.PinnedAt is not null));
        }
        return result;
    }

    private static ReactionDto[] Group(IEnumerable<MessageReaction> r) => [.. r.GroupBy(x => x.Emoji).Select(x => new ReactionDto(x.Key, [.. x.Select(y => y.MemberId)]))];

    /// <summary>One visible symbol, no letters or markup.</summary>
    internal static bool IsEmoji(string? e) => e is { Length: > 0 and <= 32 } && new System.Globalization.StringInfo(e).LengthInTextElements == 1
        && !e.Any(c => c < 0x80 && !char.IsAsciiDigit(c) && c is not ('#' or '*')) && !e.Any(char.IsLetter) && e.EnumerateRunes().Any(r => r.Value > 0x203B);

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z]{1,20}(-[a-z0-9]{1,16})?$")]
    private static partial System.Text.RegularExpressions.Regex StickerName();
}
