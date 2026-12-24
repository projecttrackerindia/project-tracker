using ProjectTracker.Api.Services.Files;
using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record EmailStartBody(string? Email);
public record EmailVerifyBody(string? Email, string? CurrentCode, string? NewCode);
public record ConfirmCodeBody(string? For);
public record ApproveErasureBody(string? Code);
public record CloseWorkspaceBody(string? Name, string? Code);

/// <summary>Someone's own account (devices, address, deletion) and the end of a workspace (download, closing, opening again).</summary>
public static class AccountEndpoints
{
    /// <summary>What still answers while a workspace is closed by its owner. Each checks that itself.</summary>
    public static readonly HashSet<string> WhileClosed = ["/api/workspace/closure", "/api/workspace/reopen", "/api/workspace/export"];
    private static readonly Dictionary<string, string> Confirmable = new() { ["erase"] = "approve a deletion", ["close"] = "close your workspace" };
    private static string Key(string what, Guid user) => $"confirm-{what}:{user:D}";
    private static bool IsOwner(CurrentMember me) => me.Member?.Role == MemberRole.Owner;
    private static IResult OwnersOnly() => Results.Problem("Only an owner of the workspace can do this.", statusCode: 403, title: "NOT_ALLOWED");
    private static IResult WrongCode(string field = "code") => Refs.Invalid(field, "That code is wrong or has expired. Ask for a new one.");

    public static void Map(WebApplication app)
    {
        // ---------- Devices ----------
        var s = app.MapGroup("/api/auth/sessions").RequireAuthorization("member").RequireRateLimiting("session");
        s.MapGet("", async (CurrentMember me, AppDbContext db, CancellationToken ct) =>
            Results.Ok((await Sessions.ListAsync(db, me.UserId, ct)).Select(x => new { x.Id, x.Device, x.SignedInAt, x.LastUsedAt, current = x.Id == me.SessionId })));
        s.MapDelete("/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (id == me.SessionId) return Results.Problem("This is the device you are using. Sign out from the menu instead.", statusCode: 409);
            if (await Sessions.EndAsync(db, me.UserId, id, null, ct) == 0) return Results.NotFound();
            audit.Log(me.UserId, "auth.device_signed_out"); await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        s.MapPost("/end-others", async (CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (me.SessionId is not { } mine) return Results.Problem("Reload the page and try again.", statusCode: 409);
            var n = await Sessions.EndAsync(db, me.UserId, null, mine, ct);
            audit.Log(me.UserId, "auth.other_devices_signed_out", details: $"{n}"); await db.SaveChangesAsync(ct);
            return Results.Ok(new { ended = n });
        });

        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- Another email address: a code to each, so neither a borrowed laptop nor a typing mistake can take the account ----------
        g.MapPost("/me/email/start", async (EmailStartBody req, CurrentMember me, AppDbContext db, LoginCodeService codes, EmailOutbox outbox, PlatformAdmins platform, CancellationToken ct) =>
        {
            var to = LoginCodeService.Normalize(req.Email ?? "");
            if (!Validation.IsEmail(to)) return Refs.Invalid("email", "Enter a valid email address.");
            if (platform.Has(to)) return Refs.Invalid("email", SignUpRules.NotHere);
            if (SignUpRules.Problem(to) is { } bad) return Refs.Invalid("email", bad);
            var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == me.UserId, ct);
            if (to == user.Email) return Refs.Invalid("email", "That is your address already.");
            // Counted on the account, so nobody can use this to write to many addresses.
            if (await codes.IssueAsync($"email-from:{me.UserId:D}", ct) is not { } first) return Results.Problem("You asked for several codes already. Please wait 15 minutes.", statusCode: 429);
            var (subject, html) = EmailTemplates.ConfirmCode("change your email address", first);
            outbox.Queue(user.Email, subject, html);
            // The answer here is the same whether or not the address has an account. Only its own mailbox learns the difference.
            if (await db.Users.AnyAsync(u => u.Email == to, ct)) (subject, html) = EmailTemplates.AddressInUse();
            else if (await codes.IssueAsync($"email-to:{me.UserId:D}:{to}", ct) is { } second) (subject, html) = EmailTemplates.NewAddressCode(second);
            else return Results.Accepted();
            outbox.Queue(to, subject, html);
            await db.SaveChangesAsync(ct);
            return Results.Accepted();
        }).RequireRateLimiting("heavy");

        g.MapPost("/me/email/verify", async (EmailVerifyBody req, CurrentMember me, AppDbContext db, LoginCodeService codes, EmailOutbox outbox, EmailLinks links, Audit audit, PlatformAdmins platform, CancellationToken ct) =>
        {
            var to = LoginCodeService.Normalize(req.Email ?? "");
            if (platform.Has(to)) return Refs.Invalid("email", SignUpRules.NotHere);
            string from = $"email-from:{me.UserId:D}", next = $"email-to:{me.UserId:D}:{to}";
            if (!Validation.IsEmail(to)) return Refs.Invalid("email", "Enter a valid email address.");
            // Looked at first and used up only together, so a slip in one of them doesn't cost the other.
            if (!await codes.VerifyAsync(from, req.CurrentCode ?? "", ct, use: false)) return WrongCode("currentCode");
            if (!await codes.VerifyAsync(next, req.NewCode ?? "", ct, use: false)) return WrongCode("newCode");
            if (!await codes.VerifyAsync(from, req.CurrentCode!, ct) || !await codes.VerifyAsync(next, req.NewCode!, ct)) return WrongCode("newCode");
            var user = await db.Users.FirstAsync(u => u.Id == me.UserId, ct);
            var old = user.Email;
            user.Email = to; user.Inbox = SignUpRules.Inbox(to);
            var (subject, html) = EmailTemplates.AddressChanged(to, links.App);
            outbox.Queue(old, subject, html);
            audit.Log(me.UserId, "account.email_changed", "User", me.UserId);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return WrongCode("newCode"); } // someone signed up with it in the same minute
            // Codes sent to the old address must not open the account any more, nor any other device.
            await db.LoginCodes.Where(c => c.Email == old).ExecuteDeleteAsync(ct);
            await Sessions.EndAsync(db, me.UserId, null, me.SessionId, ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        // ---------- Deleting an account ----------
        g.MapGet("/me/delete-request", async (CurrentMember me, AppDbContext db, CancellationToken ct) => Results.Ok(await MineAsync(db, me.UserId, ct)));

        g.MapPost("/me/delete-request", async (CurrentMember me, AppDbContext db, TenantContext tenant, Erasure erasure, Audit audit, EmailOutbox outbox, EmailLinks links, TimeProvider clock, CancellationToken ct) =>
        {
            if (await db.DataRequests.AnyAsync(r => r.UserId == me.UserId && r.Kind == "Erasure" && r.CompletedAt == null, ct)) return Results.Accepted();
            var places = await db.Members.IgnoreQueryFilters().AsNoTracking().Include(m => m.User).Where(m => m.UserId == me.UserId && m.Status == MemberStatus.Active).ToListAsync(ct);
            foreach (var p in places)
                if (await erasure.OnlyOwnerAsync(p, ct))
                    return Results.Problem($"You are the only owner of {await db.Workspaces.Where(w => w.Id == p.WorkspaceId).Select(w => w.Name).FirstAsync(ct)}. Hand it over under Roles & permissions, or close it, and then ask again.", statusCode: 409, title: "ONLY_OWNER");
            var now = clock.GetUtcNow();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.DataRequests.Add(new DataRequest { UserId = me.UserId, Kind = "Erasure", CreatedAt = now });
            foreach (var p in places)
            {
                tenant.Set(p.WorkspaceId); // rows are saved one workspace at a time
                var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == p.WorkspaceId, ct);
                db.Add(new ErasureRequest { MemberId = p.Id, UserId = me.UserId, CreatedAt = now });
                foreach (var o in await db.Members.AsNoTracking().Include(m => m.User).Where(m => m.Role == MemberRole.Owner && m.Status == MemberStatus.Active && m.Id != p.Id).ToListAsync(ct))
                {
                    db.Notifications.Add(new Notification { RecipientMemberId = o.Id, Kind = "privacy", Title = $"{p.User!.Name} asked for their account to be deleted", Body = $"Please answer within {Erasure.AnswerDays} days.", Link = "/settings/privacy" });
                    var (subject, html) = EmailTemplates.ErasureAsked(p.User.Name, ws.Name, WorkCalendar.LocalDate(ws, now.AddDays(Erasure.AnswerDays)), links.App);
                    outbox.Queue(o.User!.Email, subject, html);
                }
                audit.Log(me.UserId, "privacy.erasure_requested", "User", me.UserId);
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return Results.Accepted();
        }).RequireRateLimiting("heavy");

        // Until it is carried out they can change their mind, in every workspace at once.
        g.MapDelete("/me/delete-request", async (CurrentMember me, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var n = await db.Set<ErasureRequest>().IgnoreQueryFilters().Where(r => r.UserId == me.UserId && r.DoneAt == null).ExecuteDeleteAsync(ct);
            var now = clock.GetUtcNow();
            await db.DataRequests.Where(r => r.UserId == me.UserId && r.Kind == "Erasure" && r.CompletedAt == null).ExecuteUpdateAsync(x => x.SetProperty(r => r.CompletedAt, now).SetProperty(r => r.Status, "Withdrawn"), ct);
            if (n > 0) { audit.Log(me.UserId, "privacy.erasure_withdrawn", "User", me.UserId); await db.SaveChangesAsync(ct); }
            return Results.NoContent();
        });

        // A fresh code for the two things that can't be undone.
        g.MapPost("/me/confirm-code", async (ConfirmCodeBody req, CurrentMember me, AppDbContext db, LoginCodeService codes, EmailOutbox outbox, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            if (req.For is null || !Confirmable.TryGetValue(req.For, out var what)) return Refs.Invalid("for", "There is nothing to confirm.");
            if (await codes.IssueAsync(Key(req.For, me.UserId), ct) is not { } code) return Results.Problem("You asked for several codes already. Please wait 15 minutes.", statusCode: 429);
            var (subject, html) = EmailTemplates.ConfirmCode(what, code);
            outbox.Queue(await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Email).FirstAsync(ct), subject, html);
            await db.SaveChangesAsync(ct);
            return Results.Accepted();
        }).RequireRateLimiting("heavy");

        // For owners: who asked, by when to answer, and exactly what would go and what stays.
        g.MapGet("/privacy/requests", async (CurrentMember me, AppDbContext db, Erasure erasure, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            var list = new List<object>();
            foreach (var r in await db.Set<ErasureRequest>().AsNoTracking().Where(r => r.DoneAt == null).OrderBy(r => r.CreatedAt).Take(50).ToListAsync(ct))
                if (await db.Members.AsNoTracking().Include(m => m.User).FirstOrDefaultAsync(m => m.Id == r.MemberId, ct) is { } m)
                    list.Add(new { r.Id, r.MemberId, m.User!.Name, m.User.Email, r.CreatedAt, answerBy = r.CreatedAt.AddDays(Erasure.AnswerDays), r.ApprovedAt, r.EraseAfter, mine = m.Id == me.Id, plan = await erasure.PlanAsync(m, ct) });
            return Results.Ok(list);
        });

        g.MapPost("/privacy/requests/{id:guid}/approve", async (Guid id, ApproveErasureBody req, CurrentMember me, AppDbContext db, LoginCodeService codes, EmailOutbox outbox, EmailLinks links, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            var r = await db.Set<ErasureRequest>().FirstOrDefaultAsync(x => x.Id == id && x.DoneAt == null, ct);
            if (r is null) return Results.NotFound();
            if (r.ApprovedAt is not null) return Results.Problem("This was approved already.", statusCode: 409);
            if (!await codes.VerifyAsync(Key("erase", me.UserId), req.Code ?? "", ct)) return WrongCode();
            r.ApprovedAt = clock.GetUtcNow(); r.EraseAfter = r.ApprovedAt.Value.AddDays(Erasure.GraceDays);
            var to = await db.Users.Where(u => u.Id == r.UserId).Select(u => u.Email).FirstAsync(ct);
            var (subject, html) = EmailTemplates.ErasureApproved(me.Workspace!.Name, WorkCalendar.LocalDate(me.Workspace, r.EraseAfter.Value), links.App);
            outbox.Queue(to, subject, html);
            audit.Log(me.UserId, "privacy.erasure_approved", "Member", r.MemberId);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { r.EraseAfter });
        }).RequireRateLimiting("heavy");

        g.MapPost("/privacy/requests/{id:guid}/undo", async (Guid id, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            var n = await db.Set<ErasureRequest>().Where(x => x.Id == id && x.DoneAt == null).ExecuteUpdateAsync(x => x.SetProperty(r => r.ApprovedAt, (DateTimeOffset?)null).SetProperty(r => r.EraseAfter, (DateTimeOffset?)null), ct);
            if (n == 0) return Results.NotFound();
            audit.Log(me.UserId, "privacy.erasure_approval_undone", "ErasureRequest", id); await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // ---------- Closing a workspace ----------
        // Everyone may know that it is closed and until when; what is in it is counted for owners only.
        g.MapGet("/workspace/closure", async (CurrentMember me, AppDbContext db, Erasure erasure, CancellationToken ct) =>
        {
            var c = await db.Set<WorkspaceClosure>().AsNoTracking().FirstOrDefaultAsync(ct);
            return Results.Ok(new { closed = c is not null, deleteAfter = c?.DeleteAfter, owner = IsOwner(me), counts = IsOwner(me) ? await erasure.CountAsync(ct) : null });
        });

        g.MapPost("/workspace/close", async (CloseWorkspaceBody req, CurrentMember me, AppDbContext db, LoginCodeService codes, BillingService billing, BillingOptions pay, EmailOutbox outbox, EmailLinks links, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            if (!string.Equals((req.Name ?? "").Trim(), w.Name.Trim(), StringComparison.OrdinalIgnoreCase)) return Refs.Invalid("name", "Type the workspace name to confirm.");
            if (!await codes.VerifyAsync(Key("close", me.UserId), req.Code ?? "", ct)) return WrongCode();
            // Money first: a workspace that can't be opened must not go on being paid for.
            if (pay.Enabled)
                try { await billing.CancelRenewalAsync(w.Id, ct); }
                catch (BillingException ex) { return Results.Problem($"{ex.Message} The workspace is still open.", statusCode: 409); }
            var now = clock.GetUtcNow();
            w.SuspendedAt = now; w.SuspendedReason = Erasure.ClosedReason;
            var c = new WorkspaceClosure { WorkspaceId = w.Id, ClosedAt = now, DeleteAfter = now.AddDays(Erasure.CloseDays) };
            db.Add(c);
            foreach (var to in await db.Members.Where(m => m.Role == MemberRole.Owner && m.Status == MemberStatus.Active).Select(m => m.User!.Email).ToListAsync(ct))
            { var (subject, html) = EmailTemplates.WorkspaceClosed(w.Name, WorkCalendar.LocalDate(w, c.DeleteAfter), links.App); outbox.Queue(to, subject, html); }
            audit.Log(me.UserId, "workspace.closed", "Workspace", w.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { c.DeleteAfter });
        }).RequireRateLimiting("heavy");

        g.MapPost("/workspace/reopen", async (CurrentMember me, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            var now = clock.GetUtcNow();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await db.Set<WorkspaceClosure>().Where(c => c.DeleteAfter > now).ExecuteDeleteAsync(ct) == 0) return Results.Problem("This workspace isn't closed, or its time is over.", statusCode: 409);
            await db.Workspaces.Where(w => w.Id == me.WorkspaceId && w.SuspendedReason == Erasure.ClosedReason).ExecuteUpdateAsync(x => x.SetProperty(w => w.SuspendedAt, (DateTimeOffset?)null).SetProperty(w => w.SuspendedReason, ""), ct);
            audit.Log(me.UserId, "workspace.reopened", "Workspace", me.WorkspaceId);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("heavy");

        g.MapGet("/workspace/export", async (HttpContext http, CurrentMember me, AppDbContext db, IFieldCipher cipher, FileVault vault, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (!IsOwner(me)) return OwnersOnly();
            audit.Log(me.UserId, "workspace.exported", "Workspace", me.WorkspaceId);
            await db.SaveChangesAsync(ct);
            var name = $"workspace-{WorkCalendar.Today(me.Workspace!, clock):yyyy-MM-dd}.zip";
            return Results.Stream(async stream => await WorkspaceExport.WriteAsync(stream, me, db, cipher, vault, ct), "application/zip", name);
        }).RequireRateLimiting("export");
    }

    private static async Task<object> MineAsync(AppDbContext db, Guid user, CancellationToken ct)
    {
        var asked = await db.DataRequests.AsNoTracking().Where(r => r.UserId == user && r.Kind == "Erasure" && r.CompletedAt == null).Select(r => (DateTimeOffset?)r.CreatedAt).FirstOrDefaultAsync(ct);
        var places = await db.Set<ErasureRequest>().IgnoreQueryFilters().AsNoTracking().Where(r => r.UserId == user).Join(db.Workspaces, r => r.WorkspaceId, w => w.Id, (r, w) => new { w.Name, r.CreatedAt, r.ApprovedAt, r.EraseAfter, r.DoneAt }).OrderBy(x => x.Name).ToListAsync(ct);
        return new { asked, answerBy = asked?.AddDays(Erasure.AnswerDays), workspaces = asked is null ? [] : places.Where(p => p.CreatedAt >= asked).Select(p => new { p.Name, approved = p.ApprovedAt is not null, p.EraseAfter, done = p.DoneAt is not null }) };
    }
}

/// <summary>
/// Everything in a workspace as one zip, written straight into the download: spreadsheets, and the chats and files of the owner who asks.
/// Private chats between other people are left out and said so: owning a company is no right to read them.
/// </summary>
public static class WorkspaceExport
{
    /// <summary>The web server only takes writes that can wait, and the zip library closes its entries with small ones that can't: those are held back until the next one that can.</summary>
    private sealed class Patient(Stream to) : Stream
    {
        private readonly MemoryStream held = new();
        private async ValueTask PassOnAsync(CancellationToken ct) { if (held.Length == 0) return; await to.WriteAsync(held.GetBuffer().AsMemory(0, (int)held.Length), ct); held.SetLength(0); }
        public override void Write(byte[] buffer, int offset, int count) => held.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => held.Write(buffer);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { await PassOnAsync(ct); await to.WriteAsync(buffer, ct); }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override void Flush() { }
        public override async Task FlushAsync(CancellationToken ct) { await PassOnAsync(ct); await to.FlushAsync(ct); }
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    public static async Task WriteAsync(Stream to, CurrentMember me, AppDbContext db, IFieldCipher cipher, FileVault vault, CancellationToken ct)
    {
        var patient = new Patient(to);
        await FillAsync(patient, me, db, cipher, vault, ct);
        await patient.FlushAsync(ct);
    }

    private static async Task FillAsync(Stream to, CurrentMember me, AppDbContext db, IFieldCipher cipher, FileVault vault, CancellationToken ct)
    {
        await using var zip = await ZipArchive.CreateAsync(to, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct);
        var ws = me.WorkspaceId;
        var people = await db.Members.AsNoTracking().Include(m => m.User).ToDictionaryAsync(m => m.Id, ct);
        string Who(Guid? id) => id is { } i && people.TryGetValue(i, out var m) ? m.User!.Name : "";
        static string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd") ?? "";
        static string At(DateTimeOffset? d) => d?.ToString("yyyy-MM-dd HH:mm 'UTC'") ?? "";
        static string Num(decimal? n) => n?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        async Task Sheet(string name, string head, IAsyncEnumerable<string[]> rows)
        {
            await using var entry = await zip.CreateEntry(name + ".csv", CompressionLevel.Fastest).OpenAsync(ct);
            await using var w = new StreamWriter(entry, new UTF8Encoding(true));
            await w.WriteLineAsync(head);
            await foreach (var r in rows.WithCancellation(ct)) await w.WriteLineAsync(string.Join(',', r.Select(Csv.Cell)));
        }
        async Task Text(string name, string text) { await using var e = await zip.CreateEntry(name, CompressionLevel.Fastest).OpenAsync(ct); await e.WriteAsync(Encoding.UTF8.GetBytes(text), ct); }

        await Text("READ ME.txt", $"""
            Everything in {me.Workspace!.Name}, downloaded by {Who(me.Id)}.

            The .csv files open in Excel and Google Sheets.
            Messages, and files in chats: only from chats that {Who(me.Id)} is in. Private chats between other people are not included.
            Files locked with a password are still locked, and need that password in Project Tracker to open.
            Reasons people gave for time off are not included.
            """);
        await Sheet("people", "Name,Email,Role,Job title,Status,Manager,Hours a week", people.Values.OrderBy(m => m.User!.Name).Select(m => new[] { m.User!.Name, m.User.Email.EndsWith(Erasure.Nobody) ? "" : m.User.Email, m.Role.ToString(), m.Title, m.Status.ToString(), Who(m.ReportsToMemberId), Num(m.WeeklyHours) }).ToAsyncEnumerable());
        var projects = await db.Projects.AsNoTracking().OrderBy(p => p.Name).ToDictionaryAsync(p => p.Id, ct);
        await Sheet("projects", "Key,Name,Goal,Lead,Starts,Ends,Hours budget,Archived", projects.Values.Select(p => new[] { p.Key, p.Name, p.Goal, Who(p.LeadMemberId), Day(p.StartDate), Day(p.EndDate), Num(p.HoursBudget), p.ArchivedAt is null ? "" : "Yes" }).ToAsyncEnumerable());
        await Sheet("tasks", "Task,Title,Details,Project,Status,Priority,Person,Starts,Due,Estimate,Finished,Checklist", db.Tasks.AsNoTracking().Include(t => t.Checklist).OrderBy(t => t.ProjectId).ThenBy(t => t.Number).AsAsyncEnumerable()
            .Select(t => new[] { $"{projects[t.ProjectId].Key}-{t.Number}", t.Title, t.Description, projects[t.ProjectId].Name, t.Status.ToString(), t.Priority.ToString(), Who(t.AssigneeMemberId), Day(t.StartDate), Day(t.DueDate), Num(t.EstimateHours), At(t.CompletedAt), string.Join("\n", t.Checklist.OrderBy(c => c.SortOrder).Select(c => $"[{(c.Done ? "x" : " ")}] {c.Text}")) }));
        var keys = await db.Tasks.AsNoTracking().Select(t => new { t.Id, t.ProjectId, t.Number }).ToDictionaryAsync(t => t.Id, t => $"{projects[t.ProjectId].Key}-{t.Number}", ct);
        async IAsyncEnumerable<string[]> Comments() { await foreach (var c in db.Comments.AsNoTracking().OrderBy(c => c.CreatedAt).AsAsyncEnumerable()) yield return [keys.GetValueOrDefault(c.TaskId, ""), Who(c.AuthorMemberId), At(c.CreatedAt), await cipher.DecryptAsync(ws, c.BodyCipher, ct)]; }
        await Sheet("comments", "Task,Person,When,Comment", Comments());
        await Sheet("hours", "Person,Date,Hours,Project,Task,Note", db.TimeEntries.AsNoTracking().OrderBy(e => e.Date).AsAsyncEnumerable()
            .Select(e => new[] { Who(e.MemberId), Day(e.Date), Num(Math.Round(e.Minutes / 60m, 2)), e.ProjectId is { } p && projects.TryGetValue(p, out var x) ? x.Name : "", e.TaskId is { } t ? keys.GetValueOrDefault(t, "") : "", e.Note }));
        await Sheet("time off", "Person,Kind,From,To,Half day,Status", db.LeaveRequests.AsNoTracking().OrderBy(l => l.StartDate).AsAsyncEnumerable()
            .Select(l => new[] { Who(l.MemberId), LeaveBook.KindOf(l) is { } k ? LeaveBook.Label(k) : "Work from home", Day(l.StartDate), Day(l.EndDate), l.Type == LeaveType.HalfDay ? "Yes" : "", l.Status.ToString() }));
        await Sheet("holidays", "Date,Name,Day off", db.Holidays.AsNoTracking().OrderBy(h => h.Date).AsAsyncEnumerable().Select(h => new[] { Day(h.Date), h.Name, h.IsDayOff ? "Yes" : "" }));

        var chats = await db.Conversations.AsNoTracking().Where(c => c.Members.Any(m => m.MemberId == me.Id)).Include(c => c.Members).ToListAsync(ct);
        var names = chats.ToDictionary(c => c.Id, c => c.Kind == ConversationKind.Direct ? "Direct: " + string.Join(", ", c.Members.Where(m => m.MemberId != me.Id).Select(m => Who(m.MemberId))) : c.ProjectId is { } p && projects.TryGetValue(p, out var x) ? x.Name : c.Title);
        var mine = names.Keys.ToList();
        async IAsyncEnumerable<string[]> Messages() { await foreach (var m in db.Messages.AsNoTracking().Where(m => mine.Contains(m.ConversationId) && m.DeletedAt == null).OrderBy(m => m.CreatedAt).AsAsyncEnumerable()) yield return [names[m.ConversationId], Who(m.AuthorMemberId), At(m.CreatedAt), await cipher.DecryptAsync(ws, m.BodyCipher, ct)]; }
        await Sheet("messages", "Chat,Person,When,Message", Messages());
        var parts = (await db.FileParts.AsNoTracking().ToListAsync(ct)).ToLookup(p => p.AttachmentId);
        foreach (var a in await db.Attachments.AsNoTracking().Where(a => (a.TaskId != null ? db.Tasks.Any(t => t.Id == a.TaskId) : a.ConversationId != null && mine.Contains(a.ConversationId.Value) && a.MessageId != null)
            && a.Size > 0 && (a.State == FileState.Ready || a.State == FileState.Careful)).OrderBy(a => a.CreatedAt).ToListAsync(ct))
        {
            await using var plain = await vault.OpenAsync(a, [.. parts[a.Id]], ct);
            if (plain is null) continue;
            var file = await cipher.DecryptAsync(ws, a.NameCipher, ct);
            // Our own id in front keeps two files with one name apart, and nothing a name contains can lead out of the folder.
            await using var e = await zip.CreateEntry($"files/{a.Id.ToString("N")[..8]}-{FileEndpoints.CleanName(file)}{(a.Protected ? ".locked" : "")}", CompressionLevel.NoCompression).OpenAsync(ct);
            await plain.CopyToAsync(e, ct);
        }
    }
}
