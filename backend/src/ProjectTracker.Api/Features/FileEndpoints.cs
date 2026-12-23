using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

/// <summary>Files in chats: uploaded first, then attached to a message. Only people in the conversation can download them.</summary>
public static class FileEndpoints
{
    public const int MaxBytes = 25 * 1024 * 1024;

    // Programs and scripts that run on a double-click. Source code and archives are fine.
    private static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".bat", ".cmd", ".com", ".scr", ".pif", ".ps1", ".vbs", ".vbe", ".wsf", ".wsh", ".hta", ".lnk", ".reg",
        ".jar", ".apk", ".ipa", ".dmg", ".pkg", ".app", ".cpl", ".msc", ".gadget", ".iso", ".img",
    };

    public static string BlobName(Attachment a) => $"{a.WorkspaceId:N}/{a.Id:N}";

    internal static async Task<AttachmentDto> ToDto(Attachment a, IFieldCipher cipher, CancellationToken ct) =>
        new(a.Id, await cipher.DecryptAsync(a.WorkspaceId, a.NameCipher, ct), a.ContentType, a.Size, a.Protected, a.ExpiresAt, a.ExpiresAt <= DateTimeOffset.UtcNow);

    /// <summary>Just the file name: no folders, no control or text-direction characters that could disguise the ending.</summary>
    internal static string CleanName(string? name)
    {
        var s = (name ?? "").Replace('\\', '/');
        s = Validation.Clean(s[(s.LastIndexOf('/') + 1)..], 150).Trim().TrimEnd('.', ' ');
        s = string.Concat(s.Select(c => "<>:\"|?*".Contains(c) ? '_' : c));
        return s.Length == 0 ? "file" : s;
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // The body is the file itself. locked=true means the browser already encrypted it with the sender's password.
        g.MapPost("/conversations/{id:guid}/attachments", async (Guid id, string name, string? type, bool? locked, int? expiresInDays, HttpRequest http,
            CurrentMember me, AppDbContext db, IFieldCipher cipher, IBlobStore blobs, IConfiguration config, CancellationToken ct) =>
        {
            if (!await db.ConversationMembers.AnyAsync(c => c.ConversationId == id && c.MemberId == me.Id, ct)) return Results.NotFound();
            IResult Bad(string message) => Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [message] });
            var clean = CleanName(name);
            if (Blocked.Contains(Path.GetExtension(clean))) return Bad("Programs can't be sent, to keep everyone safe. Zip it, or share a link instead.");
            if (expiresInDays is { } d and not (1 or 7 or 30)) return Bad("Pick 1, 7 or 30 days.");
            if (http.ContentLength > MaxBytes) return Bad("Files can be up to 25 MB.");

            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int n;
            while ((n = await http.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + n > MaxBytes) return Bad("Files can be up to 25 MB.");
                buffer.Write(chunk, 0, n);
            }
            if (buffer.Length == 0) return Bad("That file is empty.");
            var quota = config.GetValue("Files:WorkspaceQuotaMb", 5120L) * 1024 * 1024;
            if (await db.Attachments.IgnoreQueryFilters(AppDbContext.AlsoHidden).SumAsync(a => a.Size, ct) + buffer.Length > quota)
                return Bad("Your workspace is out of file space. Delete old files, or write to support@projecttracker.in for more.");

            var safeType = type is { Length: <= 100 } && System.Text.RegularExpressions.Regex.IsMatch(type, "^[a-z0-9.+-]+/[a-z0-9.+-]+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? type.ToLowerInvariant() : "application/octet-stream";
            var a = new Attachment
            {
                WorkspaceId = me.WorkspaceId, ConversationId = id, UploaderMemberId = me.Id, ContentType = safeType, Size = buffer.Length, Protected = locked == true,
                ExpiresAt = expiresInDays is { } days ? DateTimeOffset.UtcNow.AddDays(days) : null,
                NameCipher = await cipher.EncryptAsync(me.WorkspaceId, clean, ct),
            };
            await blobs.PutAsync(BlobName(a), await cipher.EncryptBytesAsync(me.WorkspaceId, buffer.ToArray(), ct), ct);
            db.Attachments.Add(a);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ToDto(a, cipher, ct));
        }).RequireRateLimiting("files").WithMetadata(new RequestSizeLimitAttribute(MaxBytes + 1024 * 1024));

        g.MapGet("/attachments/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, IFieldCipher cipher, IBlobStore blobs, CancellationToken ct) =>
        {
            var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a is null || (a.MessageId is null && a.UploaderMemberId != me.Id)
                || !await db.ConversationMembers.AnyAsync(c => c.ConversationId == a.ConversationId && c.MemberId == me.Id, ct)) return Results.NotFound();
            if (a.ExpiresAt <= DateTimeOffset.UtcNow) return Results.Problem("This file has expired.", statusCode: 410);
            if (await blobs.GetAsync(BlobName(a), ct) is not { } box) return Results.NotFound();
            // Always a plain download: nothing a teammate uploads is ever run or shown as a page by our own site.
            return Results.File(await cipher.DecryptBytesAsync(a.WorkspaceId, box, ct), "application/octet-stream", await cipher.DecryptAsync(a.WorkspaceId, a.NameCipher, ct));
        });

        // Removing a file before the message is sent.
        g.MapDelete("/attachments/{id:guid}", async (Guid id, CurrentMember me, AppDbContext db, IBlobStore blobs, CancellationToken ct) =>
        {
            var a = await db.Attachments.FirstOrDefaultAsync(x => x.Id == id && x.UploaderMemberId == me.Id && x.MessageId == null, ct);
            if (a is null) return Results.NotFound();
            await blobs.DeleteAsync(BlobName(a), ct);
            db.Attachments.Remove(a); await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }
}
