using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services.Files;

/// <summary>
/// Our own rules: what a file really is, whether its name is honest, and whether something in it would run when it is opened.
/// Reads pieces, never the whole file; unpacks only into small limited buffers in memory; stops after <see cref="Limits.Time"/>.
/// Whatever is wrong with a file, the answer is a verdict, not an error. "Couldn't finish" is never called clean.
/// </summary>
public sealed class FileInspector(FileInspector.Limits? limits = null) : IFileInspector
{
    /// <param name="Unpacked">All bytes unpacked while checking one file.</param>
    public sealed record Limits(TimeSpan Time, long Unpacked, int Depth = 3)
    {
        public static readonly Limits Default = new(TimeSpan.FromSeconds(20), 256L << 20);
    }

    private const long Bomb = 10L << 30; // no honest archive of 99 MB unpacks to more than 10 GB
    private const int Window = 1 << 20, Part = 8 << 20, LongestTag = 32 << 10;
    private readonly Limits _limits = limits ?? Limits.Default;

    private sealed class Run(FilePolicy policy, long unpacked)
    {
        public FilePolicy Policy => policy;
        public long Left = unpacked;
        public FileCheck? Worst;
        public string Type = "application/octet-stream";

        public void Say(FileVerdict v, string code, string message)
        {
            // Blocked beats Careful beats Clean; the first reason of the worst kind is the one people read.
            if (Worst is null || Rank(v) > Rank(Worst.Verdict)) Worst = new(v, code, message, "", "rules", default);
        }
        private static int Rank(FileVerdict v) => v switch { FileVerdict.Blocked => 3, FileVerdict.Careful => 2, FileVerdict.Unknown => 1, _ => 0 };
        public bool Blocked => Worst?.Verdict == FileVerdict.Blocked;
    }

    /// <summary>For files locked in the sender's browser: only the name can be judged here.</summary>
    public static FileCheck Locked(string name, FilePolicy policy)
    {
        var run = new Run(policy, 0);
        JudgeName(name, run, "", locked: true);
        return Finish(run) with { Verdict = run.Worst?.Verdict ?? FileVerdict.Unknown, Code = run.Worst?.Code ?? "locked", Message = run.Worst?.Message ?? "Locked by the sender, so it can't be checked. Open it only if you know them and were expecting it." };
    }

    public async Task<FileCheck> InspectAsync(Stream seekableOrBuffered, string name, long size, FilePolicy policy, CancellationToken ct)
    {
        if (!seekableOrBuffered.CanSeek) throw new ArgumentException("The inspector needs a stream that can seek.", nameof(seekableOrBuffered));
        var run = new Run(policy, _limits.Unpacked);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(_limits.Time);
        try
        {
            JudgeName(name, run, "", locked: false);
            run.Type = await LookAsync(new FileReader(seekableOrBuffered, size), name, 0, "", run, stop.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            run.Say(FileVerdict.Careful, "unfinished", "This file is so complicated that we couldn't check all of it. Open it only if you know the sender.");
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException or FormatException or NotSupportedException or EndOfStreamException)
        {
            run.Say(FileVerdict.Careful, "damaged", "Part of this file is damaged, so we couldn't check all of it. Open it only if you know the sender.");
        }
        return Finish(run);
    }

    private static FileCheck Finish(Run run) => (run.Worst ?? new(FileVerdict.Clean, "ok", "", "", "rules", default)) with { RealType = run.Type, CheckedAt = DateTimeOffset.UtcNow };

    /// <summary>A name for a sentence: short, and without marks that could disturb the sentence itself.</summary>
    internal static string Shown(string name)
    {
        var s = string.Concat(name[(name.Replace('\\', '/').LastIndexOf('/') + 1)..].Where(c => !char.IsControl(c) && c is not (>= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')));
        return s.Length <= 60 ? s : s[..40] + "…" + s[^15..];
    }

    // ---------- Names and programs ----------

    /// <param name="where">Empty for the file itself, else " in photos.zip".</param>
    private static void JudgeName(string name, Run run, string where, bool locked)
    {
        if (FileRules.NameTrick(name) is { } trick) { run.Say(FileVerdict.Blocked, "disguised", trick); return; }
        var ending = FileRules.Ending(name); var kind = FileRules.KindOf(ending);
        if (kind.Runs()) Program(run, kind, where.Length > 0 ? $"“{Shown(name)}”{where}" : "This", locked);
        else if (where.Length == 0 && FileRules.RunsOnDoubleClick.Contains(ending))
            run.Say(FileVerdict.Careful, "code", "This is program code. Reading it is safe; it is saved with .txt added so that it can't start by itself.");
        else if (where.Length == 0 && kind == FileKind.MacroDocument)
            run.Say(FileVerdict.Careful, "macro", "This document can hold macros, which are small programs. Don't press “Enable content” unless you know the sender and were expecting it.");
    }

    private static void Program(Run run, FileKind kind, string what, bool locked)
    {
        var is_ = kind switch { FileKind.Script => "is a script that runs on a computer", FileKind.Shortcut => "is a shortcut that can start a program", _ => "is a program or installer" };
        if (run.Policy.Programs == ProgramFiles.Warn || (locked && run.Policy.Programs != ProgramFiles.NotAllowed))
            run.Say(FileVerdict.Careful, "program", $"{what} {is_}. Open it only if you know the sender and were expecting it.");
        else
            run.Say(FileVerdict.Blocked, "program", $"{what} {is_}. To keep everyone safe it can't be sent here. " +
                (run.Policy.Programs == ProgramFiles.NotAllowed ? "Share a link to where it can be downloaded instead." : "Put it in a zip with a password if it is really needed."));
    }

    // ---------- What is it, really? ----------

    private async Task<string> LookAsync(FileReader f, string name, int depth, string where, Run run, CancellationToken ct)
    {
        var head = await f.AtAsync(0, FileRules.HeadBytes, ct);
        var ending = FileRules.Ending(name); var said = FileRules.KindOf(ending);
        if (IsEicar(head)) { run.Say(FileVerdict.Blocked, "virus", $"{(where.Length > 0 ? $"“{Shown(name)}”{where}" : "This file")} is the standard virus test file, so it was refused."); return "text/plain"; }

        var magic = FileRules.Recognise(head);
        if (magic is null && f.Size > 512 && (await f.AtAsync(f.Size - 512, 4, ct)).AsSpan().SequenceEqual("koly"u8)) magic = new(0, [], "application/x-apple-diskimage", FileKind.Program, "a disk image");
        if (magic is not null && magic.Kind.Runs())
        {
            if (!said.Runs() && said != FileKind.Other) Disguised(run, name, magic.Plain, where);
            else if (!said.Runs()) Program(run, magic.Kind, where.Length > 0 ? $"“{Shown(name)}”{where}" : "This", false);
            return magic.Type;
        }

        switch (magic?.Type)
        {
            case FileRules.Zip: return await ZipAsync(f, name, said, depth, where, run, ct);
            case FileRules.Ole: return await OleAsync(f, name, ending, run, ct);
            case FileRules.Pdf:
                await PdfAsync(f, run, ct);
                if (await Archives.ZipAsync(f, ct) is { Entries.Count: > 0 }) run.Say(FileVerdict.Careful, "embedded", "This PDF has another file inside it. Don't open the inner file unless you were expecting it.");
                return FileRules.Pdf;
            case FileRules.Rtf: await TextAsync(f, FileRules.RichText, run, ct); return FileRules.Rtf;
            case FileRules.OneNote: await OneNoteAsync(f, run, ct); return FileRules.OneNote;
            case "application/vnd.rar": Judge(await Archives.RarAsync(f, ct), name, f.Size, run); return magic.Type;
            case "application/gzip": await GzipAsync(f, name, depth, run, ct); return magic.Type;
            case "application/x-tar": await TarAsync(f.Slice(0, f.Size), name, run, ct); return magic.Type;
        }
        if (magic is { Kind: FileKind.Archive })
        {
            run.Say(FileVerdict.Careful, "archive-unread", "We can't look inside this kind of archive. Open it only if you know the sender, or ask them for a .zip.");
            return magic.Type;
        }
        if (magic is { Kind: FileKind.Image or FileKind.Media }) 
        {
            if (magic.Kind == FileKind.Image && head.AsSpan(0, Math.Min(head.Length, 1024)).IndexOf("%PDF-"u8) > 0) run.Say(FileVerdict.Blocked, "two-in-one", $"{Shown(name)} is a picture and a PDF in one, which is how harmful files are hidden, so it was refused.");
            await GluedAsync(f, name, run, ct);
            return magic.Type;
        }

        // No known first bytes, but programs that open zips read them from the end: a few bytes in front don't hide one.
        if (await Archives.ZipAsync(f, ct) is { Entries.Count: > 0 }) return await ZipAsync(f, name, said, depth, where, run, ct);

        // Is it text?
        var text = Plain(head.AsSpan(0, Math.Min(head.Length, 4096)));
        var start = text.TrimStart('\u00ef', '\u00bb', '\u00bf', '\u00ff', '\u00fe', ' ', '\t', '\r', '\n');
        var drawing = ending is "svg" or "svgz" || (start.StartsWith('<') && start.Contains("<svg", StringComparison.OrdinalIgnoreCase) && !start.Contains("<html", StringComparison.OrdinalIgnoreCase));
        var page = !drawing && (said == FileKind.Page || new[] { "<!doctype html", "<html", "<script", "<head", "<body", "<hta:", "<iframe" }.Any(t => start.StartsWith(t, StringComparison.OrdinalIgnoreCase)));
        if (drawing) { await TextAsync(f, FileRules.Drawing, run, ct); return "image/svg+xml"; }
        if (page)
        {
            if (said.LooksHarmless() && said != FileKind.Text) Disguised(run, name, "a web page", where);
            await TextAsync(f, FileRules.WebPage, run, ct);
            return "text/html";
        }
        if (ending is "xls" or "doc" or "xml" && start.Contains("mso-application", StringComparison.OrdinalIgnoreCase))
            await TextAsync(f, [new("macro", FileVerdict.Careful, OldXmlMacros, "This document has macros in it, which are small programs. Don't press “Enable content” unless you know the sender and were expecting it.")], run, ct);
        if (ending is "csv" or "tsv" or "xls" or "txt" && f.Size > 0) await TextAsync(f, FileRules.Sheet, run, ct);
        return head.Length == 0 || head.AsSpan(0, Math.Min(head.Length, 4096)).IndexOf((byte)0) < 0 || text.Length * 2 >= Math.Min(head.Length, 4096) && head is [0xff, 0xfe, ..] or [0xfe, 0xff, ..] ? "text/plain" : "application/octet-stream";
    }

    private static readonly System.Text.RegularExpressions.Regex OldXmlMacros = new("macrospresent|editdata\\.mso|vbaproject", System.Text.RegularExpressions.RegexOptions.NonBacktracking | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static bool IsEicar(byte[] head) => head.AsSpan().StartsWith(FileRules.Eicar) && head.Length <= 8192 && head.AsSpan(FileRules.Eicar.Length).IndexOfAnyExcept(" \t\r\n\u001a"u8) < 0;

    private static void Disguised(Run run, string name, string really, string where) =>
        run.Say(FileVerdict.Blocked, "disguised", $"This file is really {really}, but its name says {Shown(name)}{where}. It was refused.");

    /// <summary>Bytes as text, one letter per byte. Two-byte text (UTF-16) becomes readable by leaving the zeros out.</summary>
    private static string Plain(ReadOnlySpan<byte> b) => Encoding.Latin1.GetString(b).Replace("\0", "");

    private static async Task TextAsync(FileReader f, IReadOnlyList<FileRules.TextRule> rules, Run run, CancellationToken ct)
    {
        await foreach (var (_, b) in f.WindowsAsync(Window, 1024, f.Size, ct))
        {
            var text = Plain(b);
            foreach (var r in rules) if (r.Pattern.IsMatch(text)) run.Say(r.Verdict, r.Code, r.Message);
            if (run.Blocked) return;
        }
    }

    /// <summary>A picture or video with an archive glued behind it is two files in one. The second one is what an attacker wants to get through.</summary>
    private static async Task GluedAsync(FileReader f, string name, Run run, CancellationToken ct)
    {
        if (await Archives.ZipAsync(f, ct) is { Entries.Count: > 0 })
            run.Say(FileVerdict.Blocked, "two-in-one", $"There is an archive hidden behind the end of {Shown(name)}. Send the archive on its own instead.");
    }

    private static async Task OneNoteAsync(FileReader f, Run run, CancellationToken ct)
    {
        var inner = Convert.FromHexString("E716E3BD65261145A4C48D4D0B7A9EAC"); // marks a file kept inside the notes
        await foreach (var (_, b) in f.WindowsAsync(Window, 1024, f.Size, ct))
            for (var at = 0; b.AsSpan(at).IndexOf(inner) is >= 0 and var i; at += i + 1)
            {
                var data = b.AsSpan(at + i); data = data[Math.Min(36, data.Length)..];
                if (FileRules.Recognise(data) is { } m && m.Kind.Runs() || Plain(data[..Math.Min(512, data.Length)]).Contains("<script", StringComparison.OrdinalIgnoreCase))
                { run.Say(FileVerdict.Blocked, "program-inside", "These notes have a program inside them, so they were refused."); return; }
                if (data.Length > 0 && FileRules.Recognise(data)?.Kind != FileKind.Image)
                    run.Say(FileVerdict.Careful, "embedded", "These notes have another file inside them. Don't open the inner file unless you were expecting it.");
            }
    }

    // ---------- Archives ----------

    /// <summary>Unpacks one entry into memory, at most <paramref name="limit"/> bytes of it.</summary>
    private static async Task<byte[]> UnpackAsync(FileReader f, Entry e, int limit, Run run, CancellationToken ct)
    {
        if (e.Locked || e.Method is not (0 or 8) || run.Left <= 0) return [];
        if (await Archives.LocalAsync(f, e, ct) is not { } local) return [];
        return await FillAsync(e.Method == 0 ? f.Slice(local.At, e.Packed) : new DeflateStream(f.Slice(local.At, e.Packed), CompressionMode.Decompress), limit, run, ct);
    }

    private static async Task<byte[]> FillAsync(Stream from, int limit, Run run, CancellationToken ct)
    {
        await using var s = from;
        limit = (int)Math.Min(limit, run.Left);
        using var to = new MemoryStream(Math.Min(limit, 4096)); var b = new byte[Math.Min(limit, 81_920)];
        try
        {
            while (to.Length < limit)
            {
                var n = await s.ReadAsync(b.AsMemory(0, (int)Math.Min(b.Length, limit - to.Length)), ct);
                if (n == 0) break;
                to.Write(b, 0, n);
            }
        }
        catch (InvalidDataException) { run.Say(FileVerdict.Careful, "damaged", "Part of this file is damaged, so we couldn't check all of it. Open it only if you know the sender."); }
        run.Left -= to.Length;
        return to.ToArray();
    }

    private async Task<string> ZipAsync(FileReader f, string name, FileKind said, int depth, string where, Run run, CancellationToken ct)
    {
        var list = await Archives.ZipAsync(f, ct);
        if (list is null) { run.Say(FileVerdict.Careful, "damaged", "This archive is damaged or incomplete, so we couldn't check all of it. Open it only if you know the sender."); return FileRules.Zip; }
        var names = list.Entries.Select(e => e.Name.Replace('\\', '/').TrimStart('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Has(string n) => names.Contains(n);

        // Some programs are zips.
        var app = Has("AndroidManifest.xml") && Has("classes.dex") ? "an Android app"
            : Has("AppxManifest.xml") || Has("AppxMetadata/AppxBundleManifest.xml") ? "a Windows app"
            : Has("META-INF/MANIFEST.MF") && names.Any(n => n.EndsWith(".class", StringComparison.OrdinalIgnoreCase)) ? "a Java program"
            : names.Any(n => n.StartsWith("Payload/", StringComparison.OrdinalIgnoreCase) && n.Contains(".app/", StringComparison.OrdinalIgnoreCase)) ? "an iPhone app" : null;
        if (app is not null)
        {
            if (said.LooksHarmless()) Disguised(run, name, app, where);
            else if (!FileRules.KindOf(FileRules.Ending(name)).Runs()) Program(run, FileKind.Program, where.Length > 0 ? $"“{Shown(name)}”{where}" : "This", false);
            return "application/vnd.android.package-archive";
        }

        Judge(list, name, f.Size, run);
        if (run.Blocked) return FileRules.Zip;
        if (Has("[Content_Types].xml")) return await OfficeAsync(f, list, names, name, run, ct);
        if (names.Any(n => n.StartsWith("Basic/", StringComparison.Ordinal) || n.StartsWith("Scripts/", StringComparison.Ordinal)) && Has("content.xml") && Has("mimetype")) Macro(run);

        // Inside an archive: is every file what its name says, on both lists of names?
        var looked = 0;
        foreach (var e in list.Entries.OrderBy(e => e.At))
        {
            if (e.Folder || e.Size == 0) continue;
            if (++looked > 10_000 || run.Left <= 0)
            {
                run.Say(FileVerdict.Careful, "unfinished", "This archive has so many files that we couldn't look at each one. Open it only if you know the sender."); break;
            }
            if (await Archives.LocalAsync(f, e, ct) is { } local && local.Name.Length > 0 && local.Name != e.Name && FileRules.KindOf(FileRules.Ending(local.Name)).Runs() && !FileRules.KindOf(FileRules.Ending(e.Name)).Runs())
            { run.Say(FileVerdict.Blocked, "disguised", $"This archive shows one name for a file and unpacks another: {Shown(local.Name)}. It was refused."); return FileRules.Zip; }
            if (e.Locked) continue;
            if (e.Method is not (0 or 8)) run.Say(FileVerdict.Careful, "archive-unread", $"“{Shown(e.Name)}” in {Shown(name)} is packed in a way we can't look into. Open it only if you know the sender.");
            var kind = FileRules.KindOf(FileRules.Ending(e.Name));
            var inside = $" in {Shown(name)}";
            var nested = kind == FileKind.Archive || FileRules.Ending(e.Name) is "pdf" or "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "svg" or "rtf" or "one" || kind == FileKind.MacroDocument;
            var head = await UnpackAsync(f, e, 1024, run, ct);
            if (IsEicar(head)) { run.Say(FileVerdict.Blocked, "virus", $"“{Shown(e.Name)}”{inside} is the standard virus test file, so it was refused."); return FileRules.Zip; }
            var magic = FileRules.Recognise(head);
            if (magic is not null && magic.Kind.Runs())
            {
                if (kind.LooksHarmless() || kind == FileKind.Archive) { Disguised(run, e.Name, magic.Plain, inside); return FileRules.Zip; }
                if (kind is FileKind.Other) Program(run, magic.Kind, $"“{Shown(e.Name)}”{inside}", false);
            }
            else if (nested || magic?.Kind == FileKind.Archive)
            {
                if (depth + 1 >= _limits.Depth) { if (magic?.Kind == FileKind.Archive && kind == FileKind.Archive) run.Say(FileVerdict.Blocked, "too-deep", "This is an archive inside an archive inside an archive. That is how harmful files are hidden, so it was refused. Send the inner files in one zip."); continue; }
                if (kind == FileKind.MacroDocument) Macro(run);
                if (e.Size > Part * 2) { run.Say(FileVerdict.Careful, "archive-unread", $"“{Shown(e.Name)}”{inside} is too big for us to look into. Open it only if you know the sender."); continue; }
                var all = await UnpackAsync(f, e, Part * 2, run, ct);
                await LookAsync(new FileReader(new MemoryStream(all, writable: false), all.Length), e.Name, depth + 1, inside, run, ct);
            }
            if (run.Blocked) return FileRules.Zip;
        }
        return FileRules.Zip;
    }

    private static void Macro(Run run) => run.Say(FileVerdict.Careful, "macro", "This document has macros in it, which are small programs. Don't press “Enable content” unless you know the sender and were expecting it.");

    /// <summary>Everything a list of names and sizes can tell.</summary>
    private static void Judge(Listing list, string archive, long size, Run run)
    {
        if (list.HeadersLocked) { run.Say(FileVerdict.Careful, "archive-locked", "This archive is locked with a password and even hides its list of files, so we couldn't check it. Open it only if you know the sender."); return; }
        double full = list.Entries.Sum(e => (double)e.Size), packed = Math.Max(1, list.Entries.Sum(e => (double)e.Packed));
        if (list.Overlaps || full > Bomb || (full > 500L << 20 && full / Math.Min(packed, size) > 400))
        { run.Say(FileVerdict.Blocked, "bomb", "This archive would unpack to far more than it should and could fill up a computer, so it was refused."); return; }

        var files = list.Entries.Where(e => !e.Folder).ToList();
        // A project's own build scripts are normal among its source code. A zip that holds little besides a script is how scripts are sent to victims.
        var project = files.Count >= 5 && files.Count(e => FileRules.KindOf(FileRules.Ending(e.Name)) is FileKind.Code or FileKind.Text) >= 3;
        foreach (var e in files)
        {
            var ending = FileRules.Ending(e.Name); var kind = FileRules.KindOf(ending);
            if (project && FileRules.FineInProjects.Contains(ending))
                run.Say(FileVerdict.Careful, "scripts-inside", $"This archive has scripts in it, such as {Shown(e.Name)}. Don't run them unless you know what they do.");
            else if (!project && files.Count <= 3 && ending is "js" or "mjs" or "py" or "pyw")
                run.Say(!e.Locked && files.Count == 1 && ending == "js" && run.Policy.Programs != ProgramFiles.Warn ? FileVerdict.Blocked : FileVerdict.Careful, "scripts-inside", $"This archive holds a script, {Shown(e.Name)}, that can run when it is opened. Send it without the zip instead.");
            else JudgeName(e.Name, run, $" in {Shown(archive)}", e.Locked);
            if (run.Blocked) return;
        }
        if (files.Any(e => e.Locked)) run.Say(FileVerdict.Careful, "archive-locked", "This archive is locked with a password, so we couldn't check the files in it. Open it only if you know the sender.");
        if (!list.Whole) run.Say(FileVerdict.Careful, "unfinished", "We couldn't read the whole list of files in this archive. Open it only if you know the sender.");
    }

    private async Task GzipAsync(FileReader f, string name, int depth, Run run, CancellationToken ct)
    {
        await using (var s = new GZipStream(f.Slice(0, f.Size), CompressionMode.Decompress))
        {
            byte[] head;
            try { var b = new byte[1024]; var n = await s.ReadAtLeastAsync(b, b.Length, throwOnEndOfStream: false, ct); head = b[..n]; }
            catch (InvalidDataException) { run.Say(FileVerdict.Careful, "damaged", "This archive is damaged, so we couldn't check it. Open it only if you know the sender."); return; }
            if (Archives.Tar(head) is null)
            {
                var inner = FileRules.Ending(name) == "svgz" ? "drawing.svg" : name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? name[..^3] : "file";
                await using var z = new GZipStream(f.Slice(0, f.Size), CompressionMode.Decompress);
                using var kept = new MemoryStream(); var b = new byte[81_920]; var total = 0L;
                try
                {
                    while (run.Left > 0 && await z.ReadAsync(b, ct) is > 0 and var n) { total += n; run.Left -= n; if (kept.Length < Part * 2) kept.Write(b, 0, n); }
                }
                catch (InvalidDataException) { run.Say(FileVerdict.Careful, "damaged", "This archive is damaged, so we couldn't check all of it. Open it only if you know the sender."); }
                if (total > 64L << 20 && total / f.Size > 200) { run.Say(FileVerdict.Blocked, "bomb", "This archive would unpack to far more than it should and could fill up a computer, so it was refused."); return; }
                if (run.Left <= 0) run.Say(FileVerdict.Careful, "unfinished", "This archive unpacks to a very big file, so we couldn't check all of it. Open it only if you know the sender.");
                var all = kept.ToArray();
                JudgeName(inner, run, $" in {Shown(name)}", false);
                if (depth + 1 < _limits.Depth) await LookAsync(new FileReader(new MemoryStream(all, writable: false), all.Length), inner, depth + 1, $" in {Shown(name)}", run, ct);
                return;
            }
        }
        await TarAsync(new GZipStream(f.Slice(0, f.Size), CompressionMode.Decompress), name, run, ct);
    }

    /// <summary>Walks through a tar as a stream: a header, then that many bytes to skip.</summary>
    private static async Task TarAsync(Stream from, string name, Run run, CancellationToken ct)
    {
        await using var s = from;
        var list = new List<Entry>(); var b = new byte[512]; var skip = new byte[81_920]; string? longName = null; var whole = false;
        while (list.Count < Archives.MaxEntries && run.Left > 0)
        {
            int n;
            try { n = await s.ReadAtLeastAsync(b, 512, throwOnEndOfStream: false, ct); } catch (InvalidDataException) { break; }
            if (n == 0) { whole = true; break; }
            if (n < 512) break;
            if (b.AsSpan().IndexOfAnyExcept((byte)0) < 0) { whole = true; break; }
            if (Archives.Tar(b) is not { } t) break;
            var padded = (t.Size + 511) / 512 * 512; var first = true; string? next = null;
            if (t.Type is not ('L' or 'x' or 'g' or 'K')) { list.Add(new(longName ?? t.Name, t.Size, t.Size, false, -1, 0, t.Type == '5')); }
            for (var left = padded; left > 0 && run.Left > 0;)
            {
                int m; var want = (int)Math.Min(left, skip.Length);
                try { m = await s.ReadAtLeastAsync(skip.AsMemory(0, want), want, throwOnEndOfStream: false, ct); } catch (InvalidDataException) { m = 0; }
                if (m == 0) { left = -1; break; }
                run.Left -= m; left -= m;
                if (!first) continue;
                first = false;
                var data = skip.AsMemory(0, (int)Math.Min(m, t.Size));
                if (t.Type == 'L') next = Encoding.UTF8.GetString(data.Span).TrimEnd('\0');
                else if (t.Type == 'x' && Encoding.UTF8.GetString(data.Span) is var pax && pax.IndexOf(" path=", StringComparison.Ordinal) is >= 0 and var i) next = pax[(i + 6)..].Split('\n')[0];
                else if (t.Type is '0' or '\0' && FileRules.Recognise(data.Span) is { } magic && magic.Kind.Runs())
                {
                    var said = FileRules.KindOf(FileRules.Ending(list[^1].Name));
                    if (said.LooksHarmless()) Disguised(run, list[^1].Name, magic.Plain, $" in {Shown(name)}");
                    else if (said == FileKind.Other) Program(run, magic.Kind, $"“{Shown(list[^1].Name)}” in {Shown(name)}", false);
                }
            }
            longName = next;
        }
        if (run.Left <= 0) whole = false;
        Judge(new(list, whole), name, long.MaxValue, run);
    }

    // ---------- Office ----------

    private static async Task<string> OfficeAsync(FileReader f, Listing list, HashSet<string> names, string name, Run run, CancellationToken ct)
    {
        bool In(string folder) => names.Any(n => n.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
        var type = In("word/") ? "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
            : In("xl/") ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
            : In("ppt/") ? "application/vnd.openxmlformats-officedocument.presentationml.presentation" : FileRules.Zip;
        var ending = FileRules.Ending(name);
        if (names.Any(n => n.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)) || In("xl/macrosheets/"))
        {
            if (ending is "docx" or "xlsx" or "pptx" or "dotx" or "xltx" or "potx" or "ppsx") { run.Say(FileVerdict.Blocked, "disguised", $"This document has hidden macros (small programs), but its name says .{ending}, which never has any. It was refused."); return type; }
            Macro(run);
        }
        if (In("word/activeX/") || In("xl/activeX/") || In("ppt/activeX/")) run.Say(FileVerdict.Careful, "macro", "This document has buttons or controls that can run something. Open it only if you know the sender.");

        foreach (var e in list.Entries)
        {
            var n = e.Name.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
            if (n.EndsWith(".rels"))
            {
                var xml = Plain(await UnpackAsync(f, e, Part, run, ct));
                // Each tag is looked at once and is short, so a file made of thousands of unfinished ones can't keep us busy.
                for (int at = 0, next; (at = xml.IndexOf("<Relationship ", at, StringComparison.Ordinal)) >= 0; at = next)
                {
                    ct.ThrowIfCancellationRequested();
                    var room = Math.Min(LongestTag, xml.Length - at); var stop = xml.IndexOf('>', at, room); next = stop < 0 ? at + room : stop;
                    if (stop < 0) run.Say(FileVerdict.Careful, "damaged", "Part of this file is damaged, so we couldn't check all of it. Open it only if you know the sender.");
                    var r = xml[at..next];
                    if (!r.Contains("External", StringComparison.OrdinalIgnoreCase)) continue;
                    if (r.Contains("/oleObject", StringComparison.OrdinalIgnoreCase) || r.Contains("/frame\"", StringComparison.OrdinalIgnoreCase) || r.Contains("ms-msdt:", StringComparison.OrdinalIgnoreCase) || r.Contains("Target=\"mhtml:", StringComparison.OrdinalIgnoreCase)
                        || (r.Contains("/attachedTemplate", StringComparison.OrdinalIgnoreCase) && (r.Contains("http", StringComparison.OrdinalIgnoreCase) && Target(r).StartsWith("http", StringComparison.OrdinalIgnoreCase) || Target(r).StartsWith(@"\\", StringComparison.Ordinal) || Target(r).StartsWith("file://", StringComparison.OrdinalIgnoreCase) && !Target(r).StartsWith("file:///", StringComparison.OrdinalIgnoreCase))))
                    { run.Say(FileVerdict.Blocked, "remote-template", "This document fetches a hidden part from the internet when it is opened, so it was refused."); return type; }
                }
            }
            else if (n.StartsWith("word/") && n.EndsWith(".xml") && !n.Contains("theme") && !n.Contains("styles"))
            {
                if (WordFields(Plain(await UnpackAsync(f, e, Part, run, ct)))) { run.Say(FileVerdict.Blocked, "command-field", "This document has a field that starts a program, so it was refused."); return type; }
            }
            else if (n.StartsWith("xl/externallinks/") && n.EndsWith(".xml"))
            {
                var xml = Plain(await UnpackAsync(f, e, Part, run, ct));
                if (xml.Contains("ddeService=\"cmd", StringComparison.OrdinalIgnoreCase) || xml.Contains("ddeService=\"msexcel", StringComparison.OrdinalIgnoreCase) || xml.Contains("ddeService=\"powershell", StringComparison.OrdinalIgnoreCase))
                { run.Say(FileVerdict.Blocked, "formula-command", "This sheet has a formula that starts a program, so it was refused."); return type; }
                if (xml.Contains("ddeLink", StringComparison.OrdinalIgnoreCase)) run.Say(FileVerdict.Careful, "linked", "This sheet takes data from another program when it is opened. Say no when Excel asks, unless you were expecting it.");
            }
            else if (n.Contains("/embeddings/") && n.EndsWith(".bin"))
            {
                var data = await UnpackAsync(f, e, Part, run, ct);
                if (FileRules.RunnableInside.IsMatch(Encoding.Latin1.GetString(data)) || data.AsSpan().IndexOf("This program cannot be run in DOS mode"u8) >= 0) { run.Say(FileVerdict.Blocked, "program-inside", "This document has a program inside it, so it was refused."); return type; }
                run.Say(FileVerdict.Careful, "embedded", "This document has another file inside it. Don't open the inner file unless you were expecting it.");
            }
        }
        return type;
    }

    private static string Target(string relationship)
    {
        var at = relationship.IndexOf("Target=\"", StringComparison.Ordinal);
        if (at < 0) return "";
        var end = relationship.IndexOf('"', at + 8);
        return end < 0 ? "" : relationship[(at + 8)..end];
    }

    /// <summary>Word cuts a field's text into many pieces; attackers use that to hide the word DDE. So the pieces are put together first.</summary>
    private static bool WordFields(string xml)
    {
        const int Longest = 1000;
        var b = new StringBuilder();
        int Find(char c, int from, int within) => xml.IndexOf(c, from, Math.Min(within, xml.Length - from)); // never far, so unfinished tags can't add up
        for (var at = 0; (at = xml.IndexOf("instr", at, StringComparison.Ordinal)) >= 0; at += 5)
        {
            if (xml.AsSpan(at).StartsWith("instrText")) // <w:instrText ...>text</w:instrText>
            {
                if (at < 1 || xml.LastIndexOf('<', at, Math.Min(at + 1, 8)) is var open && (open < 0 || xml[open + 1] == '/')) continue;
                var from = Find('>', at, 4096);
                if (from < 0) continue;
                var to = Find('<', from, Longest + 1);
                b.Append(xml, from + 1, (to < 0 ? Math.Min(from + 1 + Longest, xml.Length) : to) - from - 1);
            }
            else if (xml.AsSpan(at).StartsWith("instr=\"")) { var to = Find('"', at + 7, Longest + 1); b.Append(' ').Append(xml, at + 7, (to < 0 ? Math.Min(at + 7 + Longest, xml.Length) : to) - at - 7); }
            if (b.Length > 1_000_000) break;
        }
        return b.Length > 0 && FileRules.WordCommand.IsMatch(b.ToString());
    }

    private static async Task<string> OleAsync(FileReader f, string name, string ending, Run run, CancellationToken ct)
    {
        var (names, installer, whole) = await Archives.OleAsync(f, ct);
        if (installer) { if (FileRules.KindOf(ending).Runs()) Program(run, FileKind.Program, "This", false); else Disguised(run, name, "an installer", ""); return "application/x-msi"; }
        if (names.Contains("EncryptedPackage")) run.Say(FileVerdict.Careful, "document-locked", "This document is locked with a password, so we couldn't check it. Open it only if you know the sender.");
        if (names.Contains("VBA") || names.Contains("_VBA_PROJECT") || names.Contains("Macros") || names.Contains("_VBA_PROJECT_CUR")) Macro(run);
        var inner = names.Contains("\u0001Ole10Native") || names.Contains("ObjectPool") || names.Contains("Equation Native");
        await foreach (var (_, b) in f.WindowsAsync(Window, 1024, f.Size, ct))
            if (b.AsSpan().IndexOf("This program cannot be run in DOS mode"u8) >= 0 || (names.Contains("\u0001Ole10Native") && FileRules.RunnableInside.IsMatch(Encoding.Latin1.GetString(b))))
            { run.Say(FileVerdict.Blocked, "program-inside", "This document has a program inside it, so it was refused."); return FileRules.Ole; }
        if (inner) run.Say(FileVerdict.Careful, "embedded", "This document has another file inside it. Don't open the inner file unless you were expecting it.");
        if (!whole) run.Say(FileVerdict.Careful, "damaged", "Part of this file is damaged, so we couldn't check all of it. Open it only if you know the sender.");
        return ending switch { "doc" or "dot" => "application/msword", "xls" or "xlt" => "application/vnd.ms-excel", "ppt" or "pps" or "pot" => "application/vnd.ms-powerpoint", "msg" => "application/vnd.ms-outlook", _ => FileRules.Ole };
    }

    // ---------- PDF ----------

    private static readonly byte[][] PdfNames = ["/JavaScript"u8.ToArray(), "/Launch"u8.ToArray(), "/EmbeddedFile"u8.ToArray(), "/RichMedia"u8.ToArray(), "/Encrypt"u8.ToArray(), "/ObjStm"u8.ToArray()];

    private static async Task PdfAsync(FileReader f, Run run, CancellationToken ct)
    {
        var found = new HashSet<string>(); var program = false; var unread = false; var packs = 0;
        void Names(byte[] b)
        {
            foreach (var n in PdfNames) if (HasName(b, n)) found.Add(Encoding.ASCII.GetString(n));
            Escaped(b, found);
            program |= FileRules.PdfInnerProgram.IsMatch(Plain(b));
        }
        await foreach (var (at, b) in f.WindowsAsync(Window, 4096, f.Size, ct))
        {
            Names(b);
            // Newer PDFs pack their objects. Each pack is opened, up to the limits, and read the same way.
            for (var p = 0; b.AsSpan(p).IndexOf("/ObjStm"u8) is >= 0 and var i;)
            {
                p += i + 7;
                if (p > b.Length - 4096 && b.Length == Window) break; // the next window has it whole
                var near = b.AsMemory(p, Math.Min(2048, b.Length - p)); var s = near.Span.IndexOf("stream"u8);
                var from = Math.Max(0, p - 1024); var around = Encoding.Latin1.GetString(b, from, Math.Min(b.Length, p + Math.Max(0, s)) - from);
                if (s < 0 || !around.Contains("/FlateDecode")) { unread = true; continue; }
                s += 6; while (s < near.Length && near.Span[s] is (byte)'\r' or (byte)'\n') s++;
                if (++packs > 5000 || run.Left <= 0) { unread = true; break; }
                var inner = await PackAsync(f.Slice(at + p + s, f.Size), run, ct);
                if (inner.Length == 0) unread = true; else Names(inner);
            }
        }
        if (found.Contains("/Launch")) run.Say(FileVerdict.Blocked, "pdf-launch", "This PDF tries to start a program when it is opened, so it was refused.");
        if (found.Contains("/EmbeddedFile") && program) run.Say(FileVerdict.Blocked, "program-inside", "This PDF has a program inside it, so it was refused.");
        if (found.Contains("/JavaScript") || found.Contains("/RichMedia")) run.Say(FileVerdict.Careful, "pdf-script", "This PDF has a script in it. Forms often do. Open it only if you know the sender.");
        if (found.Contains("/EmbeddedFile")) run.Say(FileVerdict.Careful, "embedded", "This PDF has another file inside it. Don't open the inner file unless you were expecting it.");
        if (unread) run.Say(FileVerdict.Careful, found.Contains("/Encrypt") ? "document-locked" : "damaged", found.Contains("/Encrypt")
            ? "This PDF is locked with a password, so we couldn't check all of it. Open it only if you know the sender."
            : "Part of this PDF can't be read, so we couldn't check all of it. Open it only if you know the sender.");
    }

    private static async Task<byte[]> PackAsync(Stream from, Run run, CancellationToken ct)
    {
        await using var z = new ZLibStream(from, CompressionMode.Decompress);
        using var to = new MemoryStream(); var b = new byte[32_768];
        try { while (to.Length < Part && run.Left > 0 && await z.ReadAsync(b, ct) is > 0 and var n) { to.Write(b, 0, n); run.Left -= n; } }
        catch (InvalidDataException) { /* what came out before the damage is still read */ }
        return to.ToArray();
    }

    private static bool HasName(ReadOnlySpan<byte> b, ReadOnlySpan<byte> name)
    {
        for (var at = 0; b[at..].IndexOf(name) is >= 0 and var i;)
        {
            at += i + name.Length;
            if (at >= b.Length || !char.IsAsciiLetterOrDigit((char)b[at]) || (name[^1] == 'e' && b[at] == 's')) return true; // "/EmbeddedFiles" too
        }
        return false;
    }

    /// <summary>"/Java#53cript" is the same name to a PDF reader. Honest software never writes letters that way.</summary>
    private static void Escaped(ReadOnlySpan<byte> b, HashSet<string> found)
    {
        for (var at = 0; b[at..].IndexOf((byte)'#') is >= 0 and var i; at++)
        {
            at += i;
            var from = b[Math.Max(0, at - 48)..at].LastIndexOf((byte)'/');
            if (from < 0) continue;
            from += Math.Max(0, at - 48);
            var name = new StringBuilder("/");
            for (var p = from + 1; p < b.Length && name.Length < 20; p++)
            {
                if (b[p] == '#' && p + 2 < b.Length && char.IsAsciiHexDigit((char)b[p + 1]) && char.IsAsciiHexDigit((char)b[p + 2])) { name.Append((char)Convert.ToByte(Encoding.ASCII.GetString(b.Slice(p + 1, 2)), 16)); p += 2; }
                else if (char.IsAsciiLetterOrDigit((char)b[p])) name.Append((char)b[p]);
                else break;
            }
            foreach (var n in PdfNames) if (name.ToString() == Encoding.ASCII.GetString(n)) found.Add(name.ToString());
        }
    }
}
