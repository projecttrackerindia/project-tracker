using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using ProjectTracker.Api.Services.Files;

namespace ProjectTracker.Api.Features;

public record AttachmentDto(Guid Id, string Name, string ContentType, long Size, bool Protected, DateTimeOffset? ExpiresAt, bool Expired,
    string State, string Note, string RealType, bool HasThumb, bool RulesOnly, Guid UploaderMemberId, DateTimeOffset CreatedAt);
public record StartUploadRequest(string? Name, long Size, string? Type, Guid? ConversationId, Guid? TaskId, bool Locked = false, int? ExpiresInDays = null);
public record FinishUploadRequest(string? Sha256);
/// <param name="Have">SHA-256 of the parts that are already here, by number.</param>
public record UploadDto(Guid Id, long Size, int PartBytes, int Parts, Dictionary<int, string> Have, string State);
public record FileRowDto(AttachmentDto File, string Place, string Link, bool CanRemove);

/// <summary>
/// Files in chats and on tasks. A file is started, sent in parts of 5 MB that can be repeated and continued, finished, and then checked.
/// Until the check is done only its sender sees it. It is always sent as a plain download, never as a page of our site.
/// </summary>
public static partial class FileEndpoints
{
    public const long MaxBytes = 99L * 1024 * 1024;
    /// <summary>What locking in the browser adds: a short start and 28 bytes for each piece.</summary>
    private const int LockExtra = 64 * 1024;
    private const int UnfinishedEach = 20, OldTabBytes = 25 * 1024 * 1024;
    private const string TooBig = "Files can be up to 99 MB.";

    internal static async Task<AttachmentDto> ToDto(Attachment a, IFieldCipher cipher, CancellationToken ct) =>
        new(a.Id, await cipher.DecryptAsync(a.WorkspaceId, a.NameCipher, ct), a.ContentType, a.Size, a.Protected, a.ExpiresAt, a.ExpiresAt <= DateTimeOffset.UtcNow,
            a.State.ToString(), a.CheckMessage, a.RealType, a.HasThumb, a.CheckedBy is "" or FileChecker.RulesOnly, a.UploaderMemberId, a.CreatedAt);

    /// <summary>Just the file name: no folders, no control or text-direction characters that could disguise the ending.</summary>
    internal static string CleanName(string? name)
    {
        var s = (name ?? "").Replace('\\', '/');
        s = Shorten(Validation.Clean(s[(s.LastIndexOf('/') + 1)..], 1000, multiline: false)).Trim().TrimEnd('.', ' ');
        s = string.Concat(s.Select(c => "<>:\"|?*".Contains(c) ? '_' : c));
        return s.Length == 0 ? "file" : s;
        // The ending says what a file is, so a long name is cut before it, not through it.
        static string Shorten(string n)
        {
            var end = Path.GetExtension(n);
            return n.Length <= 150 ? n : end.Length is > 0 and < 20 ? n[..(150 - end.Length)] + end : n[..150];
        }
    }

    [GeneratedRegex("^[a-z0-9.+-]+/[a-z0-9.+-]+$", RegexOptions.IgnoreCase)] private static partial Regex MimeType();

    private static IResult Bad(string message) => Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [message] });
    private static long Quota(IConfiguration config) => config.GetValue("Files:WorkspaceQuotaMb", 5120L) * 1024 * 1024;

    // ---------- Who may do what. The only place that decides it. ----------
    /// <summary>Chats this person is in, and tasks they can see. The sender also sees what isn't sent yet.</summary>
    private static IQueryable<Attachment> Seen(AppDbContext db, Guid me) => db.Attachments.Where(a =>
        a.TaskId != null ? db.Tasks.Any(t => t.Id == a.TaskId)
            : (a.MessageId != null || a.UploaderMemberId == me) && db.ConversationMembers.Any(c => c.ConversationId == a.ConversationId && c.MemberId == me));

    private static async Task<bool> MayAddAsync(AppDbContext db, Guid me, Guid? conversationId, Guid? taskId, CancellationToken ct) =>
        taskId is { } t ? conversationId is null && await db.Tasks.AnyAsync(x => x.Id == t, ct)
            : conversationId is { } c && await db.ConversationMembers.AnyAsync(x => x.ConversationId == c && x.MemberId == me, ct);

    /// <summary>The sender. On a task also whoever can change the task; in a project's chat also its lead and admins, if they are in it. Never someone else's direct messages.</summary>
    private static async Task<bool> MayRemoveAsync(AppDbContext db, CurrentMember me, Attachment a, CancellationToken ct)
    {
        if (a.UploaderMemberId == me.Id) return true;
        if (a.TaskId is { } tid) return await db.Tasks.AsNoTracking().Include(t => t.Project).FirstOrDefaultAsync(t => t.Id == tid, ct) is { } t && WorkEndpoints.CanEdit(me, t, t.Project!);
        return await db.Conversations.AnyAsync(c => c.Id == a.ConversationId && c.Kind == ConversationKind.Project && (me.IsAdmin || db.Projects.Any(p => p.Id == c.ProjectId && p.LeadMemberId == me.Id)), ct);
    }

    private static async Task<(Attachment? file, IResult? bad)> NewAsync(StartUploadRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, IConfiguration config, CancellationToken ct)
    {
        if (!await MayAddAsync(db, me.Id, req.ConversationId, req.TaskId, ct)) return (null, Results.NotFound());
        // Judged on the name exactly as it was sent: cleaning it would hide the trick.
        if (FileRules.NameTrick(req.Name ?? "") is { } trick) return (null, Bad(trick));
        if (req.Size <= 0) return (null, Bad("That file is empty."));
        if (req.Size > MaxBytes + (req.Locked ? LockExtra : 0)) return (null, Bad(TooBig));
        if (req.ExpiresInDays is { } d and not (1 or 7 or 30)) return (null, Bad("Pick 1, 7 or 30 days."));
        if (await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).CountAsync(a => a.UploaderMemberId == me.Id && a.State == FileState.Uploading, ct) >= UnfinishedEach) return (null, Bad("You have many unfinished uploads. Finish or cancel some first."));
        // Unfinished files count with their full size, so what was started can also be finished.
        if (await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).SumAsync(a => a.Size, ct) + req.Size > Quota(config)) return (null, Bad("Your workspace is out of file space. Remove old files, or write to support@projecttracker.in for more."));
        var a = new Attachment
        {
            WorkspaceId = me.WorkspaceId, ConversationId = req.ConversationId, TaskId = req.TaskId, UploaderMemberId = me.Id, Size = req.Size, Protected = req.Locked,
            ContentType = req.Type is { Length: <= 100 } t && MimeType().IsMatch(t) ? t.ToLowerInvariant() : "application/octet-stream",
            ExpiresAt = req.ExpiresInDays is { } days ? DateTimeOffset.UtcNow.AddDays(days) : null,
            NameCipher = await cipher.EncryptAsync(me.WorkspaceId, CleanName(req.Name), ct),
            State = FileState.Uploading, PartBytes = FileVault.PartBytes, KeyId = await cipher.ActiveKeyIdAsync(me.WorkspaceId, ct),
        };
        db.Attachments.Add(a);
        return (a, null);
    }

    private static Task<Attachment?> MineAsync(AppDbContext db, CurrentMember me, Guid id, CancellationToken ct) =>
        db.Attachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.UploaderMemberId == me.Id, ct);

    /// <summary>Notes a stored part. False if the file was finished or cancelled while the part was on its way.</summary>
    private static async Task<bool> KeepPartAsync(AppDbContext db, FileVault vault, Attachment a, int n, Guid blob, byte[] sha, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Holds the file's row, so finishing waits for this, or this finds it finished.
        var open = await db.Attachments.Where(x => x.Id == a.Id && x.State == FileState.Uploading).ExecuteUpdateAsync(s => s.SetProperty(x => x.State, FileState.Uploading), ct) == 1;
        if (!open) { await tx.RollbackAsync(ct); await vault.DeletePartAsync(a, blob, ct); return false; }
        var old = await db.FileParts.Where(p => p.AttachmentId == a.Id && p.Number == n).Select(p => (Guid?)p.Blob).FirstOrDefaultAsync(ct);
        await db.FileParts.Where(p => p.AttachmentId == a.Id && p.Number == n).ExecuteDeleteAsync(ct);
        db.FileParts.Add(new FilePart { AttachmentId = a.Id, Number = n, Blob = blob, Sha256 = sha });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        if (old is { } o) await vault.DeletePartAsync(a, o, ct);
        return true;
    }

    /// <summary>All parts are here: starts the check and waits a moment, as small files are done at once.</summary>
    private static async Task<IResult> FinishAsync(AppDbContext db, FileVault vault, FileChecker checker, IFieldCipher cipher, Attachment a, string? sha256, CancellationToken ct)
    {
        if (a.State == FileState.Uploading)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var mine = await db.Attachments.Where(x => x.Id == a.Id && x.State == FileState.Uploading).ExecuteUpdateAsync(s => s.SetProperty(x => x.State, FileState.Checking), ct);
            if (mine == 1)
            {
                var parts = await db.FileParts.AsNoTracking().Where(p => p.AttachmentId == a.Id).OrderBy(p => p.Number).ToListAsync(ct);
                if (parts.Count != FileVault.PartsOf(a.Size)) return Results.Problem("Some parts of the file are still missing.", statusCode: 409, title: "PARTS_MISSING"); // rolls back
                // The parts are each checked on arrival; this makes sure they are all of one and the same file.
                if (sha256 is not null && !string.Equals(sha256, Convert.ToHexString(SHA256.HashData([.. parts.SelectMany(p => p.Sha256!)])), StringComparison.OrdinalIgnoreCase))
                    return Results.Problem("The file changed while it was being sent. Please send it again.", statusCode: 409, title: "FILE_CHANGED");
                if (a.Protected && !await LooksLockedAsync(vault, a, parts, ct)) return Bad("That file isn't locked. Please lock it again.");
                await db.FileParts.Where(p => p.AttachmentId == a.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Sha256, (byte[]?)null), ct);
                await tx.CommitAsync(ct);
            }
        }
        await Task.WhenAny(checker.CheckAsync(a.WorkspaceId, a.Id), Task.Delay(2500, ct));
        var now = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == a.Id, ct);
        return now is null ? Results.NotFound() : Results.Ok(await ToDto(now, cipher, ct));
    }

    /// <summary>
    /// "Locked" skips the check, so it has to really be one of our locked files: the size has to be exactly what locking makes of the size
    /// written in it, and no program may find an archive in it. What is inside a real one is looked at in the browser that opens it.
    /// </summary>
    private static async Task<bool> LooksLockedAsync(FileVault vault, Attachment a, List<FilePart> parts, CancellationToken ct)
    {
        const int Piece = 4 * 1024 * 1024, Head = 7 + 16 + 8; // as in app/src/chat/secure.ts: name, salt and size, then 28 bytes more for each piece
        if (a.Size < 52) return false;
        var start = new byte[Head];
        if (!await vault.CopyToAsync(a, parts, new MemoryStream(start), 0, Head, ct)) return false;
        if (start.AsSpan().StartsWith("PTLOCK2"u8))
        {
            var plain = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(start.AsSpan(23));
            if (plain is 0 or > MaxBytes || a.Size != Head + (long)plain + ((long)plain + Piece - 1) / Piece * 28) return false;
        }
        else if (!start.AsSpan().StartsWith("PTLOCK1"u8)) return false; // the first layout, from tabs opened long ago, doesn't say its size
        await using var file = await vault.OpenAsync(a, parts, ct);
        return file is not null && await Archives.ZipAsync(new FileReader(file, a.Size), ct) is not { Entries.Count: > 0 };
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // ---------- Sending ----------
        g.MapPost("/uploads", async (StartUploadRequest req, CurrentMember me, AppDbContext db, IFieldCipher cipher, IConfiguration config, CancellationToken ct) =>
        {
            // Starts in one workspace wait for each other, so together they can't go over the space or the number allowed.
            await using var turn = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({me.WorkspaceId.ToString()}, 7))", ct);
            var (a, bad) = await NewAsync(req, me, db, cipher, config, ct);
            if (a is null) return bad!;
            await db.SaveChangesAsync(ct);
            await turn.CommitAsync(ct);
            return Results.Ok(new UploadDto(a.Id, a.Size, a.PartBytes, FileVault.PartsOf(a.Size), [], a.State.ToString()));
        }).RequireRateLimiting("files");

        g.MapGet("/uploads/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            if (await MineAsync(db, me, id, ct) is not { PartBytes: > 0 } a) return Results.NotFound();
            var have = await db.FileParts.AsNoTracking().Where(p => p.AttachmentId == id).ToDictionaryAsync(p => p.Number, p => p.Sha256 is null ? "" : Convert.ToHexStringLower(p.Sha256), ct);
            return Results.Ok(new UploadDto(a.Id, a.Size, a.PartBytes, FileVault.PartsOf(a.Size), have, a.State.ToString()));
        });

        // The body is the part's bytes; its SHA-256 comes in a header. Sending a part again replaces it.
        g.MapPut("/uploads/{id:guid}/parts/{n:int}", async (Guid id, int n, [FromHeader(Name = "X-Part-Sha256")] string? sha256, HttpRequest http, CurrentMember me, AppDbContext db, FileVault vault, CancellationToken ct) =>
        {
            if (await MineAsync(db, me, id, ct) is not { } a) return Results.NotFound();
            if (a.State != FileState.Uploading) return Results.Problem("This file is already finished.", statusCode: 409, title: "FINISHED");
            if (n < 0 || n >= FileVault.PartsOf(a.Size)) return Bad("There is no such part.");
            if (sha256 is not { Length: 64 } || !sha256.All(char.IsAsciiHexDigit)) return Bad("The part's checksum is missing.");
            if (http.ContentLength is { } l && l != FileVault.PartLength(a, n)) return Bad("That part has the wrong size.");
            var sha = Convert.FromHexString(sha256);
            Guid blob;
            try { blob = await vault.PutPartAsync(a, n, http.Body, sha, ct); }
            catch (PartMismatchException e) { return Bad(e.Message); }
            return await KeepPartAsync(db, vault, a, n, blob, sha, ct) ? Results.NoContent() : Results.Problem("This file is already finished.", statusCode: 409, title: "FINISHED");
        }).RequireRateLimiting("parts").WithMetadata(new RequestSizeLimitAttribute(FileVault.PartBytes + 1024));

        // A small preview made in the sender's browser, for pictures.
        g.MapPut("/uploads/{id:guid}/thumb", async (Guid id, HttpRequest http, CurrentMember me, AppDbContext db, FileVault vault, CancellationToken ct) =>
        {
            if (await MineAsync(db, me, id, ct) is not { State: FileState.Uploading, Protected: false } a) return Results.NotFound();
            using var buffer = new MemoryStream();
            await http.Body.CopyToAsync(buffer, ct);
            if (!Thumbs.IsPlainJpeg(buffer.GetBuffer().AsSpan(0, (int)buffer.Length))) return Bad("That preview can't be used.");
            await vault.PutThumbAsync(a, buffer.ToArray(), ct);
            await db.Attachments.Where(x => x.Id == id && x.State == FileState.Uploading).ExecuteUpdateAsync(s => s.SetProperty(x => x.HasThumb, true), ct);
            return Results.NoContent();
        }).RequireRateLimiting("parts").WithMetadata(new RequestSizeLimitAttribute(Thumbs.MaxBytes));

        g.MapPost("/uploads/{id:guid}/finish", async (Guid id, FinishUploadRequest req, CurrentMember me, AppDbContext db, FileVault vault, FileChecker checker, IFieldCipher cipher, CancellationToken ct) =>
            await MineAsync(db, me, id, ct) is { } a ? await FinishAsync(db, vault, checker, cipher, a, req.Sha256 ?? "", ct) : Results.NotFound());

        g.MapDelete("/uploads/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, FileVault vault, CancellationToken ct) =>
        {
            // Once it is sent, or on a task, it is removed like any other file.
            if (await MineAsync(db, me, id, ct) is not { } a || await db.Attachments.Where(x => x.Id == id && x.State == FileState.Uploading).ExecuteDeleteAsync(ct) == 0) return Results.NotFound();
            await vault.DeleteAsync(a, ct);
            return Results.NoContent();
        });

        // The way tabs opened before uploads in parts still use: the whole file, up to 25 MB, in one request.
        g.MapPost("/conversations/{id:guid}/attachments", async (Guid id, string name, string? type, bool? locked, int? expiresInDays, HttpRequest http,
            CurrentMember me, AppDbContext db, IFieldCipher cipher, FileVault vault, FileChecker checker, IConfiguration config, CancellationToken ct) =>
        {
            if (http.ContentLength is not { } size) return Results.Problem("The file's size is missing.", statusCode: 411);
            if (size > OldTabBytes) return Bad("Reload this page to send files up to 99 MB.");
            Attachment a;
            await using (var turn = await db.Database.BeginTransactionAsync(ct))
            {
                await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({me.WorkspaceId.ToString()}, 7))", ct);
                var (made, bad) = await NewAsync(new StartUploadRequest(name, size, type, id, null, locked == true, expiresInDays), me, db, cipher, config, ct);
                if (made is null) return bad!;
                await db.SaveChangesAsync(ct);
                await turn.CommitAsync(ct);
                a = made;
            }
            db.ChangeTracker.Clear();
            for (var n = 0; n < FileVault.PartsOf(size); n++)
            {
                var part = new byte[FileVault.PartLength(a, n)];
                await http.Body.ReadExactlyAsync(part, ct);
                var sha = SHA256.HashData(part);
                await KeepPartAsync(db, vault, a, n, await vault.PutPartAsync(a, n, new MemoryStream(part), sha, ct), sha, ct);
            }
            var done = await FinishAsync(db, vault, checker, cipher, a, null, ct);
            if (await MineAsync(db, me, a.Id, ct) is { State: FileState.Blocked } no) return Bad(no.CheckMessage);
            return done;
        }).RequireRateLimiting("files").WithMetadata(new RequestSizeLimitAttribute(OldTabBytes + 1024));

        // ---------- Reading ----------
        // Decrypted as it is sent, 64 KB at a time. Understands Range, so a broken download goes on where it stopped.
        g.MapGet("/attachments/{id:guid}", async (Guid id, HttpContext http, CurrentMember me, AppDbContext db, IFieldCipher cipher, IBlobStore blobs, FileVault vault, FileChecker checker, IVirusScanner scanner, CancellationToken ct) =>
        {
            var a = await Seen(db, me.Id).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.State != FileState.Uploading, ct);
            if (a is null) return Results.NotFound();
            if (a.ExpiresAt <= DateTimeOffset.UtcNow) return Results.Problem("This file has expired.", statusCode: 410);
            if (a.State == FileState.Blocked) return Results.Problem("This file was blocked and erased.", statusCode: 410);
            if (a.State == FileState.Checking && a.UploaderMemberId != me.Id) return Results.Problem("This file is still being checked. Try again in a moment.", statusCode: 409, title: "CHECKING");
            // The engine learns daily: a recent file is looked at again, behind the download.
            if (scanner.Configured && !a.Protected && a.CheckedAt < DateTimeOffset.UtcNow.AddDays(-1) && a.CreatedAt > DateTimeOffset.UtcNow.AddDays(-30)) _ = checker.CheckAsync(a.WorkspaceId, a.Id);

            var name = FileRules.SaveAs(await cipher.DecryptAsync(a.WorkspaceId, a.NameCipher, ct));
            var h = http.Response.Headers;
            h.ContentSecurityPolicy = "sandbox; default-src 'none'; frame-ancestors 'none'";
            if (a.PartBytes == 0)
                return await blobs.GetAsync(FileVault.Folder(a), ct) is { } box
                    ? Results.File(await cipher.DecryptBytesAsync(a.WorkspaceId, box, ct), "application/octet-stream", name, enableRangeProcessing: true) : Results.NotFound();

            var parts = await db.FileParts.AsNoTracking().Where(p => p.AttachmentId == id).ToListAsync(ct);
            if (parts.Count != FileVault.PartsOf(a.Size)) return Results.NotFound();
            long from = 0, end = a.Size;
            if (RangeHeaderValue.TryParse(http.Request.Headers.Range, out var range) && range is { Unit: "bytes", Ranges.Count: 1 })
            {
                var r = range.Ranges.First();
                (from, end) = r.From is { } f ? (f, Math.Min((r.To ?? long.MaxValue - 1) + 1, a.Size)) : (Math.Max(0, a.Size - r.To!.Value), a.Size);
                if (from >= end) { h.ContentRange = $"bytes */{a.Size}"; return Results.StatusCode(416); }
                http.Response.StatusCode = 206; h.ContentRange = $"bytes {from}-{end - 1}/{a.Size}";
            }
            var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment"); disposition.SetHttpFileName(name);
            h.ContentDisposition = disposition.ToString(); h.AcceptRanges = "bytes"; h.ETag = $"\"{a.Id:N}\"";
            http.Response.ContentType = "application/octet-stream"; http.Response.ContentLength = end - from;
            if (!await vault.CopyToAsync(a, parts, http.Response.Body, from, end, ct))
            {
                if (http.Response.HasStarted) { http.Abort(); return Results.Empty; }
                http.Response.Clear();
                return Results.NotFound();
            }
            return Results.Empty;
        }).RequireRateLimiting("downloads");

        g.MapGet("/attachments/{id:guid}/thumb", async (Guid id, CurrentMember me, AppDbContext db, FileVault vault, CancellationToken ct) =>
        {
            var a = await Seen(db, me.Id).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.HasThumb && (x.State == FileState.Ready || x.State == FileState.Careful || x.State == FileState.Checking && x.UploaderMemberId == me.Id), ct);
            if (a is null || a.ExpiresAt <= DateTimeOffset.UtcNow || await vault.GetThumbAsync(a, ct) is not { } jpeg) return Results.NotFound();
            return Results.File(jpeg, "image/jpeg");
        });

        // ---------- Lists ----------
        // Newest first. Names are encrypted, so a search opens them here, a page at a time; next continues from the oldest one looked at.
        g.MapGet("/files", async (Guid? conversationId, Guid? projectId, Guid? taskId, string? q, string? kind, DateTimeOffset? before, CurrentMember me, AppDbContext db, IFieldCipher cipher, CancellationToken ct) =>
        {
            var all = Seen(db, me.Id).AsNoTracking().Where(a => a.State != FileState.Uploading && (a.TaskId != null || a.MessageId != null));
            if (taskId is { } t) all = all.Where(a => a.TaskId == t);
            if (conversationId is { } c) all = all.Where(a => a.ConversationId == c);
            if (projectId is { } p) all = all.Where(a => db.Tasks.Any(x => x.Id == a.TaskId && x.ProjectId == p) || db.Conversations.Any(x => x.Id == a.ConversationId && x.ProjectId == p));
            if (taskId is null) all = all.Where(a => a.State != FileState.Blocked && (a.ExpiresAt == null || a.ExpiresAt > DateTimeOffset.UtcNow));
            var words = (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(8).ToArray();
            const int Page = 40, Look = 2000;
            var found = new List<(Attachment A, AttachmentDto D)>();
            DateTimeOffset? next = null;
            var rows = await all.Where(a => before == null || a.CreatedAt < before).OrderByDescending(a => a.CreatedAt).Take(taskId is null ? Look : 500).ToListAsync(ct);
            foreach (var a in rows)
            {
                if (taskId is null && found.Count == Page) { next = found[^1].A.CreatedAt; break; }
                var d = await ToDto(a, cipher, ct);
                if (words.All(w => d.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)) && (string.IsNullOrEmpty(kind) || KindOf(d.Name) == kind)) found.Add((a, d));
            }
            if (next is null && rows.Count == Look) next = rows[^1].CreatedAt;

            var taskIds = found.Select(f => f.A.TaskId).OfType<Guid>().Distinct().ToList();
            var tasks = await db.Tasks.AsNoTracking().Include(x => x.Project).Where(x => taskIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            var chatIds = found.Select(f => f.A.ConversationId).OfType<Guid>().Distinct().ToList();
            var chats = await db.Conversations.AsNoTracking().Where(x => chatIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            var projectIds = chats.Values.Select(x => x.ProjectId).OfType<Guid>().Distinct().ToList();
            var projects = await db.Projects.AsNoTracking().Where(x => projectIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            return Results.Ok(new
            {
                items = found.Select(f =>
                {
                    if (f.A.TaskId is { } tid)
                    {
                        var x = tasks[tid];
                        return new FileRowDto(f.D, $"{x.Project!.Key}-{x.Number} · {x.Title}", $"/tasks/{tid}", f.A.UploaderMemberId == me.Id || WorkEndpoints.CanEdit(me, x, x.Project));
                    }
                    var chat = chats[f.A.ConversationId!.Value];
                    var project = chat.ProjectId is { } pid ? projects.GetValueOrDefault(pid) : null;
                    return new FileRowDto(f.D, chat.Kind == ConversationKind.Direct ? "Direct message" : project?.Name ?? PeopleEndpoints.GroupName(chat), $"/messages?c={chat.Id}",
                        f.A.UploaderMemberId == me.Id || chat.Kind == ConversationKind.Project && (me.IsAdmin || project?.LeadMemberId == me.Id));
                }),
                next,
            });
        });

        g.MapGet("/files/space", async (CurrentMember me, AppDbContext db, IVirusScanner scanner, IConfiguration config, CancellationToken ct) => Results.Ok(new
        {
            // Guests: what they may send, not how much the company keeps.
            used = me.IsGuest ? (long?)null : await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).SumAsync(a => a.Size, ct),
            files = me.IsGuest ? (int?)null : await db.Attachments.CountAsync(a => a.Size > 0 && a.State != FileState.Uploading, ct), quota = me.IsGuest ? (long?)null : Quota(config), maxFile = MaxBytes,
            programs = (await db.Workspaces.Where(w => w.Id == me.WorkspaceId).Select(w => w.ProgramFiles).FirstAsync(ct)).ToString(), antivirus = scanner.Configured,
        }));

        // ---------- Removing ----------
        g.MapDelete("/attachments/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, FileVault vault, IFieldCipher cipher, Audit audit, IHubContext<ChatHub> hub, CancellationToken ct) =>
        {
            var a = await Seen(db, me.Id).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a is null) return Results.NotFound();
            if (!await MayRemoveAsync(db, me, a, ct)) return Results.Problem("Only the person who added this file, or whoever runs the project, can remove it.", statusCode: 403);
            await db.Attachments.Where(x => x.Id == id).ExecuteDeleteAsync(ct); // its parts go with it
            await vault.DeleteAsync(a, ct);
            if (a.UploaderMemberId != me.Id) audit.Log(me.UserId, "file.removed", "File", a.Id, $"{a.Size / 1024} KB");
            if (a.MessageId is { } mid && await db.Messages.FirstOrDefaultAsync(m => m.Id == mid && m.DeletedAt == null, ct) is { } m)
            {
                // A message that was only this file goes too.
                var empty = m.Sticker is null && m.CallUrlCipher is null && !await db.Attachments.AnyAsync(x => x.MessageId == mid, ct) && (await cipher.DecryptAsync(m.WorkspaceId, m.BodyCipher, ct)).Length == 0;
                if (empty) m.DeletedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                await hub.Clients.Group(m.ConversationId.ToString()).SendAsync(empty ? "deleted" : "changed", empty ? new { m.Id } : await PeopleEndpoints.ForEveryoneAsync(db, m, (await PeopleEndpoints.ToDtos([m], db, cipher, ct))[0], ct), ct);
            }
            else await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static string KindOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".heic" or ".heif" or ".bmp" or ".svg" or ".psd" or ".ai" or ".fig" => "pictures",
        ".pdf" or ".doc" or ".docx" or ".odt" or ".rtf" or ".txt" or ".md" or ".xls" or ".xlsx" or ".ods" or ".csv" or ".ppt" or ".pptx" or ".odp" or ".docm" or ".xlsm" or ".pptm" => "documents",
        ".mp4" or ".mov" or ".webm" or ".mkv" or ".avi" or ".mp3" or ".wav" or ".m4a" or ".ogg" or ".aac" or ".flac" or ".opus" => "media",
        _ => "other",
    };
}
