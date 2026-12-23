using System.Buffers.Binary;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services.Files;
using Xunit.Abstractions;

namespace ProjectTracker.Tests;

/// <summary>Harmless stand-ins: the right first bytes, empty macros, archives that only claim to be huge. Nothing here can run.</summary>
internal static class Samples
{
    public static byte[] T(string s) => Encoding.UTF8.GetBytes(s);
    public static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    public static byte[] Exe() { var b = new byte[256]; b[0] = (byte)'M'; b[1] = (byte)'Z'; b[60] = 128; b[128] = (byte)'P'; b[129] = (byte)'E'; return b; }
    public static byte[] Png() => Join(Convert.FromHexString("89504E470D0A1A0A0000000D49484452"), new byte[64]);

    public static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (n, d) in files) { using var s = z.CreateEntry(n).Open(); s.Write(d); }
        return m.ToArray();
    }

    /// <summary>Changes one field of every entry in the zip's list.</summary>
    public static byte[] Edit(byte[] zip, Action<byte[], int> list, Action<byte[], int>? local = null)
    {
        zip = [.. zip];
        for (var i = 0; i + 30 < zip.Length; i++)
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i)) == 0x02014b50) list(zip, i);
            else if (local is not null && BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i)) == 0x04034b50) local(zip, i);
        return zip;
    }
    public static byte[] LockedZip(params string[] names) => Edit(Zip(names.Select(n => (n, T("secret"))).ToArray()), (b, i) => b[i + 8] |= 1, (b, i) => b[i + 6] |= 1);

    public static byte[] Office(string folder, params (string, byte[])[] more) =>
        Zip([("[Content_Types].xml", T("<Types/>")), ($"{folder}/{(folder == "word" ? "document" : "workbook")}.xml", T("<w:document><w:t>Hello</w:t></w:document>")), .. more]);
    public static byte[] Rels(string type, string target) => T($"<Relationships><Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{type}\" Target=\"{target}\" TargetMode=\"External\"/></Relationships>");

    /// <summary>An old Office file with these names inside and nothing in them.</summary>
    public static byte[] Ole(string rootId, params string[] names)
    {
        var b = new byte[512 * 4];
        Convert.FromHexString("D0CF11E0A1B11AE1").CopyTo(b, 0); b[30] = 9; BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(48), 1); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(68), 0xFFFFFFFE);
        b.AsSpan(76, 436).Fill(0xFF); BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(76), 0);
        b.AsSpan(512, 512).Fill(0xFF); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(512), 0xFFFFFFFD); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(516), 0xFFFFFFFE);
        var i = 0;
        foreach (var n in new[] { "Root Entry" }.Concat(names))
        {
            var at = 1024 + 128 * i; Encoding.Unicode.GetBytes(n).CopyTo(b, at);
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(at + 64), (short)(n.Length * 2 + 2)); b[at + 66] = (byte)(i == 0 ? 5 : 2);
            if (i++ == 0 && rootId.Length > 0) Convert.FromHexString(rootId).CopyTo(b, at + 80);
        }
        return b;
    }

    public static byte[] Rar5(string name, bool locked = false)
    {
        var n = T(name); byte[] extra = locked ? [2, 1, 0] : [];
        byte[] body = [2, (byte)(locked ? 3 : 2), .. locked ? new byte[] { 3 } : [], 0, 0, 5, 0, 0, 0, (byte)n.Length, .. n, .. extra];
        return Join(Convert.FromHexString("526172211A070100"), [0, 0, 0, 0, 3, 1, 0, 0], [0, 0, 0, 0, (byte)body.Length], body, [0, 0, 0, 0, 3, 5, 0, 0]);
    }

    public static byte[] Tar(params (string Name, byte[] Data)[] files)
    {
        using var m = new MemoryStream();
        using (var t = new TarWriter(m, TarEntryFormat.Ustar, leaveOpen: true))
            foreach (var (n, d) in files) t.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, n) { DataStream = new MemoryStream(d) });
        return m.ToArray();
    }
    public static byte[] Gz(byte[] data) { using var m = new MemoryStream(); using (var g = new GZipStream(m, CompressionLevel.Optimal)) g.Write(data); return m.ToArray(); }
    public static byte[] Pdf(string inside, byte[]? pack = null)
    {
        var head = T($"%PDF-1.7\n1 0 obj\n<</Type/Catalog {inside}>>\nendobj\n");
        if (pack is null) return Join(head, T("trailer<</Root 1 0 R>>\n%%EOF"));
        using var m = new MemoryStream(); using (var z = new ZLibStream(m, CompressionLevel.Optimal, leaveOpen: true)) z.Write(pack);
        return Join(head, T($"2 0 obj\n<</Type/ObjStm/N 1/First 4/Filter/FlateDecode/Length {m.Length}>>\nstream\r\n"), m.ToArray(), T("\r\nendstream\nendobj\n%%EOF"));
    }
}

public class FileInspectorTests(ITestOutputHelper output)
{
    private static Task<FileCheck> Look(string name, byte[] data, ProgramFiles programs = ProgramFiles.NotAllowed, FileInspector? with = null) =>
        (with ?? new FileInspector()).InspectAsync(new MemoryStream(data, writable: false), name, data.Length, new FilePolicy(programs), CancellationToken.None);

    private static readonly byte[][] Project = Enumerable.Range(0, 6).Select(_ => Samples.T("x")).ToArray();

    /// <summary>name, content, verdict, code, real type (or "" when it doesn't matter)</summary>
    private static IEnumerable<(string Name, byte[] Data, FileVerdict Verdict, string Code, string Type)> Table()
    {
        const FileVerdict Clean = FileVerdict.Clean, Careful = FileVerdict.Careful, Blocked = FileVerdict.Blocked;
        byte[] T(string s) => Samples.T(s);
        var exe = Samples.Exe(); var png = Samples.Png();

        // Everyday files
        yield return ("notes.txt", T("Hello"), Clean, "ok", "text/plain");
        yield return ("empty", [], Clean, "ok", "text/plain");
        yield return ("photo.png", png, Clean, "ok", "image/png");
        yield return ("photo.jpg", png, Clean, "ok", "image/png");
        yield return ("రిపోర్ట్ నవంబర్.pdf", Samples.Pdf(""), Clean, "ok", "application/pdf");
        yield return ("Отчёт за ноябрь.docx", Samples.Office("word"), Clean, "ok", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        yield return ("Notes… md", T("x"), Clean, "ok", "text/plain");
        yield return ("MZ report.txt", T("MZ is a short name we use for the Mumbai zone in this report, and it is only text, nothing more."), Clean, "ok", "text/plain");
        yield return ("data.xyz", [1, 2, 0, 3], Clean, "ok", "application/octet-stream");
        yield return ("query.sql", T("select 1"), Clean, "ok", "text/plain");
        yield return ("app.ts", T("export const a = 1"), Clean, "ok", "text/plain");
        yield return ("sheet.xlsx", Samples.Office("xl"), Clean, "ok", "");
        yield return ("photos.zip", Samples.Zip(("a.png", png), ("b.txt", T("hi"))), Clean, "ok", "application/zip");
        yield return ("photos.tar.gz", Samples.Gz(Samples.Tar(("a.png", png))), Clean, "ok", "application/gzip");
        yield return ("photos.rar", Samples.Rar5("a.png"), Clean, "ok", "application/vnd.rar");
        yield return ("logo.svg", T("<svg xmlns='http://www.w3.org/2000/svg'><path d='M0 0'/></svg>"), Clean, "ok", "image/svg+xml");
        yield return ("page.html", T("<html><body>Hi</body></html>"), Clean, "ok", "text/html");
        yield return ("list.csv", T("name,amount\nAsha,-200\n=SUM(A1:A2),1"), Clean, "ok", "text/plain");
        yield return ("old.doc", Samples.Ole("", "WordDocument"), Clean, "ok", "application/msword");
        yield return ("letter.docx", Samples.Office("word", ("word/_rels/document.xml.rels", Samples.Rels("hyperlink", "https://example.com"))), Clean, "ok", "");

        // Code
        yield return ("app.js", T("let a = 1"), Careful, "code", "text/plain");
        yield return ("tool.py", T("print(1)"), Careful, "code", "");
        yield return ("project.zip", Samples.Zip(("src/a.ts", Project[0]), ("src/b.js", Project[1]), ("package.json", Project[2]), ("README.md", Project[3]), ("gradlew.bat", Project[4])), Careful, "scripts-inside", "");

        // Programs, by name or by content
        foreach (var n in new[] { "setup.exe", "a.scr", "a.bat", "a.ps1", "a.vbs", "a.hta", "a.lnk", "a.reg", "a.jar", "a.apk", "a.iso", "a.msi", "a.com", "a.url", "a.jse", "a.wsf", "a.dll", "a.EXE", "a.exe.", "a.exe ", "a.exe::$DATA", "C:\\x\\a.exe" })
            yield return (n, T("x"), Blocked, "program", "");
        yield return ("setup", exe, Blocked, "program", FileRules.Exe);
        yield return ("tool", Samples.Join([0x7f, (byte)'E', (byte)'L', (byte)'F'], new byte[60]), Blocked, "program", "");
        yield return ("disk.bin", Samples.Join(new byte[0x8001], T("CD001")), Blocked, "program", "");
        yield return ("disk.data", Samples.Join(new byte[1000], T("koly"), new byte[508]), Blocked, "program", "");
        yield return ("tools.zip", Samples.Zip(("setup.exe", exe)), Blocked, "program", "");
        yield return ("tools.zip", Samples.Zip(("bin/tool", exe)), Blocked, "program", "");
        yield return ("tools.rar", Samples.Rar5("invoice.scr"), Blocked, "program", "");
        yield return ("tools.tar", Samples.Tar(("run.vbs", T("x"))), Blocked, "program", "");
        yield return ("tools.tgz", Samples.Gz(Samples.Tar(("tool", exe))), Blocked, "program", "");
        yield return ("setup.exe.gz", Samples.Gz(exe), Blocked, "program", "");
        yield return ("invoice.zip", Samples.Zip(("invoice.js", T("x"))), Blocked, "scripts-inside", "");
        yield return ("app.bin", Samples.Zip(("AndroidManifest.xml", T("x")), ("classes.dex", T("x"))), Blocked, "program", "");
        yield return ("outer.zip", Samples.Zip(("inner.zip", Samples.Zip(("setup.exe", exe)))), Blocked, "program", "");

        // Disguises
        yield return ("invoice.pdf", exe, Blocked, "disguised", FileRules.Exe);
        yield return ("invoice.pdf.exe", exe, Blocked, "disguised", "");
        yield return ("invoice.pdf          .exe", exe, Blocked, "disguised", "");
        yield return ("invoice\u202efdp.exe", exe, Blocked, "disguised", "");
        yield return ("invoice.\u0435x\u0435", exe, Blocked, "disguised", "");
        yield return ("invoice.pdf\uff0eexe", exe, Blocked, "disguised", "");
        yield return ("invoice.e\u200bxe", exe, Blocked, "disguised", "");
        yield return ("photo.jpg", Samples.Zip(("META-INF/MANIFEST.MF", T("x")), ("A.class", T("x"))), Blocked, "disguised", "");
        yield return ("photo.png", T("<html><script>1</script></html>"), Blocked, "disguised", "text/html");
        yield return ("letter.doc", Samples.Ole("84100C0000000000C000000000000046"), Blocked, "disguised", "application/x-msi");
        yield return ("photos.zip", Samples.Zip(("photo.jpg", exe)), Blocked, "disguised", "");
        yield return ("photos.zip", Samples.Edit(Samples.Zip(("photo.jpg", png)), (_, _) => { }, (b, i) => T("photo.exe").CopyTo(b, i + 30)), Blocked, "disguised", "");
        yield return ("photo.png", Samples.Join(png, Samples.Zip(("x.txt", T("x")))), Blocked, "two-in-one", "image/png");
        yield return ("photo.gif", Samples.Join(T("GIF89a"), new byte[20], T("%PDF-1.4")), Blocked, "two-in-one", "image/gif");

        // Virus test file
        yield return ("test.txt", FileRules.Eicar, Blocked, "virus", "");
        yield return ("test.zip", Samples.Zip(("x.txt", FileRules.Eicar)), Blocked, "virus", "");

        // Archives we can't or shouldn't trust
        yield return ("bomb.zip", Samples.Edit(Samples.Zip(("a.txt", T("x"))), (b, i) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i + 24), 0xF0000000)), Blocked, "bomb", "");
        yield return ("overlap.zip", Samples.Edit(Samples.Zip(("a.txt", T("aaaa")), ("b.txt", T("bbbb"))), (b, i) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i + 42), 0)), Blocked, "bomb", "");
        yield return ("deep.zip", Samples.Zip(("b.zip", Samples.Zip(("c.zip", Samples.Zip(("d.zip", Samples.Zip(("e.txt", T("x")))))))))  , Blocked, "too-deep", "");
        yield return ("locked.zip", Samples.LockedZip("salary.xlsx"), Careful, "archive-locked", "");
        yield return ("locked.zip", Samples.LockedZip("setup.exe"), Blocked, "program", "");
        yield return ("locked.rar", Samples.Rar5("a.png", locked: true), Careful, "archive-locked", "");
        yield return ("x.7z", Samples.Join(Convert.FromHexString("377ABCAF271C"), new byte[40]), Careful, "archive-unread", "");
        yield return ("half.zip", Samples.Zip(("a.txt", T("hello")))[..30], Careful, "damaged", "");

        // Office
        yield return ("budget.xlsm", Samples.Office("xl", ("xl/vbaProject.bin", [0])), Careful, "macro", "");
        yield return ("budget.xlsx", Samples.Office("xl", ("xl/vbaProject.bin", [0])), Blocked, "disguised", "");
        yield return ("letter.docx", Samples.Office("word", ("word/_rels/settings.xml.rels", Samples.Rels("attachedTemplate", "https://example.com/a.dotm"))), Blocked, "remote-template", "");
        yield return ("letter.docx", Samples.Office("word", ("word/_rels/document.xml.rels", Samples.Rels("oleObject", "https://example.com/a.html!"))), Blocked, "remote-template", "");
        yield return ("letter.docx", Samples.Office("word", ("word/footer1.xml", T("<w:p><w:instrText>DD</w:instrText><w:instrText xml:space=\"preserve\">EAUTO x y</w:instrText></w:p>"))), Blocked, "command-field", "");
        yield return ("letter.docx", Samples.Office("word", ("word/embeddings/oleObject1.bin", T("x"))), Careful, "embedded", "");
        yield return ("letter.docx", Samples.Office("word", ("word/embeddings/oleObject1.bin", T("C:\\a\\b.exe\0x"))), Blocked, "program-inside", "");
        yield return ("old.xls", Samples.Ole("", "Workbook", "_VBA_PROJECT_CUR"), Careful, "macro", "application/vnd.ms-excel");
        yield return ("old.docx", Samples.Ole("", "EncryptedPackage"), Careful, "document-locked", "");
        yield return ("a.rtf", T("{\\rtf1 {\\*\\template http://example.com/a}}"), Blocked, "remote-template", "application/rtf");
        yield return ("a.rtf", T("{\\rtf1 {\\object\\objemb{\\*\\objdata 00}}}"), Careful, "embedded", "application/rtf");
        yield return ("list.csv", T("a,b\n=cmd|'/c x'!A0,2"), Blocked, "formula-command", "");

        // PDF
        yield return ("a.pdf", Samples.Pdf("/OpenAction<</S/JavaScript/JS(1)>>"), Careful, "pdf-script", "application/pdf");
        yield return ("a.pdf", Samples.Pdf("/OpenAction<</S/Java#53cript/JS(1)>>"), Careful, "pdf-script", "");
        yield return ("a.pdf", Samples.Pdf("/OpenAction<</S/Launch/F(x)>>"), Blocked, "pdf-launch", "");
        yield return ("a.pdf", Samples.Pdf("", T("1 0 <</S/Launch/F(x)>>")), Blocked, "pdf-launch", "");
        yield return ("a.pdf", Samples.Pdf("", T("1 0 <</Type/Page>>")), Clean, "ok", "");
        yield return ("a.pdf", Samples.Pdf("/Names<</EmbeddedFiles 2 0 R>>/F(data.xml)"), Careful, "embedded", "");
        yield return ("a.pdf", Samples.Pdf("/Names<</EmbeddedFiles 2 0 R>>/F(a.exe)"), Blocked, "program-inside", "");

        // Pages and drawings
        yield return ("logo.svg", T("<svg onload='x()'/>"), Blocked, "active-drawing", "");
        yield return ("logo.svg", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<svg><script>1</script></svg>")).ToArray(), Blocked, "active-drawing", "");
        yield return ("logo.svgz", Samples.Gz(T("<svg><script>1</script></svg>")), Blocked, "active-drawing", "");
        yield return ("page.html", T("<html><script>1</script></html>"), Careful, "page-script", "text/html");
        yield return ("page.html", T("<html><script>navigator.msSaveOrOpenBlob(x)</script></html>"), Blocked, "smuggling", "text/html");
        yield return ("login.html", T("<html><form><input type=password></form></html>"), Careful, "page-form", "text/html");
    }

    [Fact]
    public async Task Every_rule_in_the_table()
    {
        var wrong = new List<string>();
        foreach (var (name, data, verdict, code, type) in Table())
        {
            var c = await Look(name, data);
            if (c.Verdict != verdict || c.Code != code || (type.Length > 0 && c.RealType != type)) wrong.Add($"{name}: wanted {verdict} {code} {type}, got {c.Verdict} {c.Code} {c.RealType} “{c.Message}”");
            if (c.Verdict != FileVerdict.Clean && (c.Message.Length < 20 || !c.Message.EndsWith('.') || c.Message.Any(ch => ch is >= '\u202a' and <= '\u202e'))) wrong.Add($"{name}: message “{c.Message}”");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public async Task It_says_what_a_disguised_program_is() =>
        Assert.Equal("This file is really a program, but its name says invoice.pdf. It was refused.", (await Look("invoice.pdf", Samples.Exe())).Message);

    [Theory]
    [InlineData(ProgramFiles.Warn, "setup.exe", FileVerdict.Careful)]
    [InlineData(ProgramFiles.Warn, "invoice.pdf.exe", FileVerdict.Blocked)]
    [InlineData(ProgramFiles.LockedZipOnly, "setup.exe", FileVerdict.Blocked)]
    public async Task The_workspace_choice_counts_but_a_disguise_never_passes(ProgramFiles choice, string name, FileVerdict verdict) =>
        Assert.Equal(verdict, (await Look(name, Samples.Exe(), choice)).Verdict);

    [Fact]
    public async Task A_program_in_a_locked_zip_passes_only_when_the_workspace_allows_that()
    {
        var zip = Samples.LockedZip("setup.exe");
        Assert.Equal(FileVerdict.Careful, (await Look("a.zip", zip, ProgramFiles.LockedZipOnly)).Verdict);
        Assert.Equal(FileVerdict.Blocked, (await Look("a.zip", zip)).Verdict);
        Assert.Equal(FileVerdict.Blocked, (await Look("a.zip", Samples.Zip(("setup.exe", [1])), ProgramFiles.LockedZipOnly)).Verdict);
    }

    [Fact]
    public void Locked_in_the_browser_means_unknown_and_only_the_name_counts()
    {
        Assert.Equal((FileVerdict.Unknown, "locked"), (FileInspector.Locked("a.pdf", new()).Verdict, FileInspector.Locked("a.pdf", new()).Code));
        Assert.Equal(FileVerdict.Blocked, FileInspector.Locked("a.exe", new()).Verdict);
        Assert.Equal("app.js.txt", FileRules.SaveAs("app.js")); Assert.Equal("a.pdf", FileRules.SaveAs("a.pdf"));
    }

    [Fact]
    public async Task Endless_unfinished_tags_are_done_with_in_a_moment()
    {
        string Many(string s) => string.Concat(Enumerable.Repeat(s, 7_000_000 / s.Length));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(FileVerdict.Careful, (await Look("a.docx", Samples.Office("word", ("word/_rels/document.xml.rels", Samples.T(Many("<Relationship ")))))).Verdict);
        foreach (var s in new[] { "<w:instrText ", "<w:instrText>a", " instr=\"" }) await Look("a.docx", Samples.Office("word", ("word/footer1.xml", Samples.T(Many(s)))));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"{clock.Elapsed}");
        // A real one after a long unfinished one is still found.
        var after = Samples.T("<Relationship " + new string('x', 40_000) + Encoding.Latin1.GetString(Samples.Rels("attachedTemplate", "http://evil.test/a.dotm")));
        Assert.Equal("remote-template", (await Look("a.docx", Samples.Office("word", ("word/_rels/settings.xml.rels", after)))).Code);
    }

    [Fact]
    public async Task Bytes_before_a_zip_or_a_rare_way_of_packing_hide_nothing()
    {
        byte[] Shifted(byte[] zip)
        {
            var z = Samples.Edit(zip, (b, i) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(i + 42), BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(i + 42)) + 1));
            BinaryPrimitives.WriteInt32LittleEndian(z.AsSpan(z.Length - 6), BinaryPrimitives.ReadInt32LittleEndian(z.AsSpan(z.Length - 6)) + 1); // where the list starts
            return [(byte)'x', .. z];
        }
        Assert.Equal(FileVerdict.Blocked, (await Look("a.zip", Shifted(Samples.Zip(("setup.exe", Samples.Exe()))))).Verdict);
        Assert.Equal(FileVerdict.Blocked, (await Look("notes.txt", Shifted(Samples.Zip(("setup.exe", Samples.Exe()))))).Verdict);
        var rare = Samples.Edit(Samples.Zip(("inner.zip", Samples.Zip(("setup.exe", Samples.Exe())))), (b, i) => b[i + 10] = 9, (b, i) => b[i + 8] = 9);
        Assert.Equal(FileVerdict.Careful, (await Look("a.zip", rare)).Verdict);
        Assert.Equal(FileVerdict.Careful, (await Look("a.zip", Samples.Zip(("big.docm", new byte[17 << 20])))).Verdict);
    }

    [Fact]
    public async Task A_marker_across_two_windows_is_found()
    {
        foreach (var at in new[] { (1 << 20) - 5, (1 << 20) - 4096, 3 * (1 << 20) - 4096 * 2 - 3 })
        {
            var b = new byte[4 << 20]; Samples.T("%PDF-1.7").CopyTo(b, 0); Samples.T("/Launch ").CopyTo(b, at);
            Assert.Equal("pdf-launch", (await Look("a.pdf", b)).Code);
        }
    }

    [Fact]
    public async Task Damaged_files_of_every_kind_get_an_answer_quickly()
    {
        var corpus = Table().Where(t => t.Data.Length > 0).ToArray(); var r = new Random(20261223); var quick = new FileInspector(new(TimeSpan.FromSeconds(3), 32 << 20));
        var slowest = TimeSpan.Zero; var runs = 0; var total = Stopwatch.StartNew();
        while (runs < 12_000 && total.Elapsed < TimeSpan.FromSeconds(60))
        {
            var (name, data, _, _, _) = corpus[r.Next(corpus.Length)]; var b = (byte[])data.Clone();
            switch (r.Next(4))
            {
                case 0: b = b[..r.Next(b.Length + 1)]; break;
                case 1: for (var i = r.Next(1, 20); i > 0; i--) b[r.Next(b.Length)] = (byte)r.Next(256); break;
                case 2: var at = r.Next(b.Length); b.AsSpan(at, Math.Min(r.Next(1, 9), b.Length - at)).Fill(r.Next(2) == 0 ? (byte)0xff : (byte)0); break; // sizes and positions at their limits
                case 3: var cut = r.Next(b.Length); b = [.. b[..cut], .. corpus[r.Next(corpus.Length)].Data, .. b[cut..]]; break;
            }
            var one = Stopwatch.StartNew();
            var c = await Look(name, b, ProgramFiles.Warn, quick);
            if (one.Elapsed > slowest) slowest = one.Elapsed;
            Assert.NotEqual(FileVerdict.Unknown, c.Verdict); runs++;
        }
        output.WriteLine($"{runs} runs, slowest {slowest.TotalMilliseconds:0} ms");
        Assert.True(runs >= 3000, $"only {runs} runs"); Assert.True(slowest < TimeSpan.FromSeconds(4), $"slowest {slowest}");
    }

    /// <summary>A 99 MB file that is never in memory: made up as it is read.</summary>
    private sealed class Made(long length, Action<long, Span<byte>> fill) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => false;
        public override long Length => length; public override long Position { get; set; }
        public override int Read(byte[] b, int o, int n) { n = (int)Math.Min(n, length - Position); if (n <= 0) return 0; fill(Position, b.AsSpan(o, n)); Position += n; return n; }
        public override long Seek(long o, SeekOrigin w) => Position = o; public override void Flush() { } public override void SetLength(long v) { } public override void Write(byte[] b, int o, int n) { }
    }

    [Theory]
    [InlineData("big.pdf", "%PDF-1.7\n")]
    [InlineData("big.doc", "{\\rtf1 ")]
    [InlineData("big.csv", "a,b\n")]
    [InlineData("big.html", "<html>")]
    [InlineData("big.pdf", "%PDF-1.7 /ObjStm#")]
    public async Task A_99_MB_file_is_checked_in_pieces(string name, string start)
    {
        var pattern = new byte[1 << 20]; new Random(1).NextBytes(pattern);
        var s = new Made(99L << 20, (at, to) => { for (var i = 0; i < to.Length; i++) to[i] = at + i < start.Length ? (byte)start[(int)(at + i)] : pattern[(int)((at + i) % pattern.Length)]; });
        var before = GC.GetAllocatedBytesForCurrentThread(); var w = Stopwatch.StartNew();
        var c = await new FileInspector().InspectAsync(s, name, s.Length, new(), CancellationToken.None);
        output.WriteLine($"{name}: {c.Verdict} {c.Code} in {w.Elapsed.TotalSeconds:0.0} s, memory {GC.GetTotalMemory(false) >> 20} MB");
        Assert.True(w.Elapsed < TimeSpan.FromSeconds(25)); Assert.NotEqual(FileVerdict.Blocked, c.Verdict);
    }

    [Fact]
    public async Task Too_slow_or_endless_is_careful_and_never_clean()
    {
        var tiny = new FileInspector(new(TimeSpan.FromMilliseconds(1), 1 << 20));
        var s = new Made(99L << 20, (_, to) => { Thread.Sleep(2); to.Fill((byte)'a'); "{\\rt"u8.CopyTo(to.Length > 4 ? to : new byte[4]); });
        Assert.Equal((FileVerdict.Careful, "unfinished"), (await tiny.InspectAsync(s, "a.rtf", s.Length, new(), CancellationToken.None)) is var c ? (c.Verdict, c.Code) : default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tiny.InspectAsync(new MemoryStream(Samples.Png()), "a.png", 80, new(), new CancellationToken(true)));
        // Zeros packed tightly: only the claim is read, and unpacking stops at the limit.
        var bomb = Samples.Gz(new byte[80 << 20]);
        Assert.Equal("bomb", (await Look("a.gz", bomb)).Code);
    }

    [Fact]
    public void The_browser_has_the_same_lists()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "app/src/files/inspect.ts"))) dir = dir.Parent;
        if (dir is null) return; // the backend is also built on its own
        var ts = File.ReadAllText(Path.Combine(dir.FullName, "app/src/files/inspect.ts"));
        foreach (var kind in new[] { FileKind.Program, FileKind.Script, FileKind.Shortcut, FileKind.MacroDocument, FileKind.Page, FileKind.Code, FileKind.Archive, FileKind.Image, FileKind.Media, FileKind.Document, FileKind.Text })
        {
            var line = Regex.Match(ts, $@"^\s*{kind}: '([^']*)'", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value.Split(' ').Order();
            Assert.Equal(FileRules.Endings.Where(e => e.Value == kind).Select(e => e.Key).Order(), line);
        }
        Assert.Equal(FileRules.RunsOnDoubleClick.Order(), Regex.Match(ts, "RUNS_ON_DOUBLE_CLICK = '([^']*)'").Groups[1].Value.Split(' ').Order());
        Assert.Equal(FileRules.FineInProjects.Order(), Regex.Match(ts, "FINE_IN_PROJECTS = '([^']*)'").Groups[1].Value.Split(' ').Order());
    }
}
