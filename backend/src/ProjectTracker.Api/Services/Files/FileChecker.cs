using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services.Files;

/// <summary>
/// Looks at every file before anyone but its sender can open it: our own rules first, then the antivirus engine when there is one.
/// A few at a time, off the request. If the engine doesn't answer, our rules decide and the engine is asked again later (FileSweeper).
/// </summary>
public sealed class FileChecker(IServiceScopeFactory scopes, IFileInspector inspector, IVirusScanner scanner, IHubContext<ChatHub> hub, IConfiguration config, ILogger<FileChecker> log)
{
    public const string RulesOnly = "rules";
    private readonly ConcurrentDictionary<Guid, Lazy<Task>> _running = new();
    private readonly SemaphoreSlim _room = new(config.GetValue("Files:ChecksAtOnce", 3));

    /// <summary>Starts the check, or joins the one already running. Never throws.</summary>
    public Task CheckAsync(Guid workspaceId, Guid fileId) => _running.GetOrAdd(fileId, _ => new Lazy<Task>(() => Task.Run(async () =>
    {
        await _room.WaitAsync();
        try { using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5)); await RunAsync(workspaceId, fileId, limit.Token); }
        catch (Exception e) { log.LogWarning(e, "Checking file {File} failed", fileId); } // stays "Checking"; the sweeper tries again
        finally { _room.Release(); _running.TryRemove(fileId, out Lazy<Task>? _); }
    }))).Value;

    internal static bool NeverChecked(Attachment a) => a is { State: FileState.Ready, CheckedBy: "", Protected: false };

    private async Task RunAsync(Guid workspaceId, Guid fileId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<TenantContext>().Set(workspaceId);
        var db = sp.GetRequiredService<AppDbContext>();
        var vault = sp.GetRequiredService<FileVault>();
        var cipher = sp.GetRequiredService<IFieldCipher>();
        var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fileId, ct);
        if (a is null || a.Protected && a.State != FileState.Checking || a.State is FileState.Uploading or FileState.Blocked) return;
        var first = a.State == FileState.Checking;
        var old = NeverChecked(a); // from before files were checked here
        if (!first && !old && !scanner.Configured) return;
        var parts = await db.FileParts.AsNoTracking().Where(p => p.AttachmentId == fileId).ToListAsync(ct);
        await using var file = await vault.OpenAsync(a, parts, ct);
        if (file is null) { log.LogWarning("File {File} has no bytes to check", fileId); if (old) await db.Attachments.Where(x => x.Id == fileId && x.CheckedBy == "").ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckedBy, "missing"), ct); if (!first) return; }

        Task<string> NameAsync() => cipher.DecryptAsync(a.WorkspaceId, a.NameCipher, ct);
        async Task<FilePolicy> PolicyAsync() => new(await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.ProgramFiles).FirstAsync(ct));
        FileCheck said;
        if (file is null) said = new(FileVerdict.Blocked, "missing", "This file didn't arrive whole. Please send it again.", "", RulesOnly, DateTimeOffset.UtcNow);
        else if (a.Protected) { said = FileInspector.Locked(await NameAsync(), await PolicyAsync()); if (said.Verdict == FileVerdict.Unknown) said = said with { Verdict = FileVerdict.Clean }; } // its label says that nobody could look inside
        else if (!first && !old) // a later look: only the engine has learnt something new
        {
            var engine = await ScanAsync(file, a.Size, once: true, ct);
            if (engine.Verdict == FileVerdict.Unknown) return;
            said = engine.Verdict == FileVerdict.Blocked ? engine : new(a.State == FileState.Careful ? FileVerdict.Careful : FileVerdict.Clean, a.CheckCode, a.CheckMessage, a.RealType, engine.Engine, engine.CheckedAt);
        }
        else
        {
            try { said = await inspector.InspectAsync(file, await NameAsync(), a.Size, await PolicyAsync(), ct); }
            catch (Exception e) when (e is not (OperationCanceledException or FileNotFoundException))
            {
                log.LogWarning(e, "The inspector failed on file {File}", fileId);
                said = new(FileVerdict.Unknown, "unreadable", "", "", RulesOnly, DateTimeOffset.UtcNow);
            }
            if (said.Verdict == FileVerdict.Unknown) said = said with { Verdict = FileVerdict.Careful, Message = said.Message.Length > 0 ? said.Message : "We couldn't look inside this file. Open it only if you were expecting it." };
            if (said.Verdict != FileVerdict.Blocked && scanner.Configured)
            {
                var engine = await ScanAsync(file, a.Size, once: false, ct);
                if (engine.Verdict == FileVerdict.Blocked) said = engine;
                else if (engine.Verdict == FileVerdict.Careful && said.Verdict == FileVerdict.Clean) said = engine with { RealType = said.RealType };
                else if (engine.Verdict != FileVerdict.Unknown) said = said with { Engine = engine.Engine };
            }
        }
        // People have had an old file for a while: our own rules warn about it, and only a virus takes it away.
        if (old && said.Verdict == FileVerdict.Blocked && said.Engine == RulesOnly) said = said with { Verdict = FileVerdict.Careful, Message = "This file was sent before we checked files, and wouldn't be allowed now. Open it only if you know the sender and were expecting it." };
        await SaveAsync(a, said, first || old, db, vault, sp, ct);
    }

    /// <summary>The engine sleeps when unused and needs up to a minute to wake, so the first check asks a few times.</summary>
    private async Task<FileCheck> ScanAsync(Stream file, long size, bool once, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(once ? 0 : config.GetValue("Files:ScanWaitSeconds", 90));
        while (true)
        {
            try
            {
                file.Position = 0;
                var said = await scanner.ScanAsync(file, size, ct);
                if (said.Verdict != FileVerdict.Unknown || DateTimeOffset.UtcNow >= until) return said;
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning(e, "The antivirus engine didn't answer");
                if (DateTimeOffset.UtcNow >= until) return new(FileVerdict.Unknown, "off", "", "", RulesOnly, DateTimeOffset.UtcNow);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private async Task SaveAsync(Attachment a, FileCheck said, bool first, AppDbContext db, FileVault vault, IServiceProvider sp, CancellationToken ct)
    {
        var state = said.Verdict switch { FileVerdict.Blocked => FileState.Blocked, FileVerdict.Careful => FileState.Careful, _ => FileState.Ready };
        var gone = state == FileState.Blocked;
        string Fit(string s, int max) => s.Length > max ? s[..max] : s;
        var was = a.State;
        // Only if nobody cancelled or removed it in the meantime.
        var n = await db.Attachments.Where(x => x.Id == a.Id && x.State == was).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.State, state).SetProperty(x => x.Size, gone ? 0 : a.Size).SetProperty(x => x.HasThumb, !gone && a.HasThumb)
            .SetProperty(x => x.CheckCode, Fit(said.Code, 60)).SetProperty(x => x.CheckMessage, Fit(said.Message, 400)).SetProperty(x => x.RealType, Fit(said.RealType, 100))
            .SetProperty(x => x.CheckedBy, Fit(said.Engine, 100)).SetProperty(x => x.CheckedAt, said.CheckedAt), ct);
        if (n == 0) return;
        if (gone)
        {
            await db.FileParts.Where(p => p.AttachmentId == a.Id).ExecuteDeleteAsync(ct);
            await vault.DeleteAsync(a, ct);
            // What was wrong, never the name or the content.
            sp.GetRequiredService<Audit>().Log(await db.Members.Where(m => m.Id == a.UploaderMemberId).Select(m => (Guid?)m.UserId).FirstOrDefaultAsync(ct), "file.blocked", "File", a.Id, $"{Fit(said.Code, 60)}{(said.RealType.Length > 0 ? $", {Fit(said.RealType, 100)}" : "")}, {a.Size / 1024} KB");
            var link = a.TaskId is { } t ? $"/tasks/{t}" : $"/messages?c={a.ConversationId}";
            await sp.GetRequiredService<Notifier>().NotifyAsync(a.UploaderMemberId, "file", "A file you sent was blocked", said.Message, link,
                about: a.TaskId is { } on ? new(await db.Tasks.Where(x => x.Id == on).Select(x => (Guid?)x.ProjectId).FirstOrDefaultAsync(ct), on) : new(Chat: a.ConversationId), ct: ct);
            await db.SaveChangesAsync(ct);
        }
        if (!first && state == was) return;
        var now = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == a.Id, ct);
        if (now is not null) await TellAsync(now, sp.GetRequiredService<IFieldCipher>(), ct);
    }

    /// <summary>Everyone who has the file on screen sees its new state at once.</summary>
    public async Task TellAsync(Attachment a, IFieldCipher cipher, CancellationToken ct)
    {
        var what = new { a.ConversationId, a.MessageId, a.TaskId, file = await FileEndpoints.ToDto(a, cipher, ct) };
        await hub.Clients.Group(CallEndpoints.GroupPrefix + a.UploaderMemberId).SendAsync("file", what, ct);
        if (a.MessageId is not null) await hub.Clients.Group(a.ConversationId.ToString()!).SendAsync("file", what, ct);
    }
}

/// <summary>Every minute: checks that a restart interrupted, uploads nobody finished within a day, and files only our rules have seen.</summary>
public sealed class FileSweeper(IServiceScopeFactory scopes, FileChecker checker, IVirusScanner scanner, TimeProvider clock, ILogger<FileSweeper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await RunOnceAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "File round failed"); }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var vault = scope.ServiceProvider.GetRequiredService<FileVault>();
        var now = clock.GetUtcNow();
        var all = db.Attachments.IgnoreQueryFilters().AsNoTracking();
        foreach (var a in await all.Where(a => a.State == FileState.Uploading && a.CreatedAt < now.AddDays(-1)).Take(200).ToListAsync(ct))
        {
            if (await db.Attachments.IgnoreQueryFilters().Where(x => x.Id == a.Id && x.State == FileState.Uploading).ExecuteDeleteAsync(ct) > 0) await vault.DeleteAsync(a, ct);
        }
        var waiting = await all.Where(a => a.State == FileState.Checking).OrderBy(a => a.CreatedAt).Take(20).Select(a => new { a.WorkspaceId, a.Id }).ToListAsync(ct);
        waiting.AddRange(await all.Where(a => a.State == FileState.Ready && !a.Protected && a.CheckedBy == "" && a.Size > 0).OrderByDescending(a => a.CreatedAt).Take(20).Select(a => new { a.WorkspaceId, a.Id }).ToListAsync(ct));
        if (scanner.Configured)
            waiting.AddRange(await all.Where(a => (a.State == FileState.Ready || a.State == FileState.Careful) && !a.Protected && a.CheckedBy == FileChecker.RulesOnly && a.Size > 0 && a.CreatedAt > now.AddDays(-30))
                .OrderBy(a => a.CreatedAt).Take(5).Select(a => new { a.WorkspaceId, a.Id }).ToListAsync(ct));
        foreach (var w in waiting) await checker.CheckAsync(w.WorkspaceId, w.Id);
    }
}
