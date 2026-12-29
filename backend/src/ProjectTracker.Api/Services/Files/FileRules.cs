using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services.Files;

/// <summary>What a name's ending, or a file's first bytes, say the file is.</summary>
public enum FileKind
{
    Other, Text, Image, Media, Document, Archive,
    /// <summary>Source code. Safe to read; may run on a double-click (see <see cref="FileRules.RunsOnDoubleClick"/>).</summary>
    Code,
    /// <summary>A web page or drawing that can hold scripts.</summary>
    Page,
    /// <summary>An Office file whose ending says it has macros.</summary>
    MacroDocument,
    /// <summary>Runs, installs or changes the computer when opened.</summary>
    Program,
    /// <summary>A script the computer runs when opened. Common inside shared projects (gradlew.bat).</summary>
    Script,
    /// <summary>A small file that points at a program or address and starts it.</summary>
    Shortcut,
}

/// <summary>The tables behind the inspector. app/src/files/inspect.ts has the same lists of endings; a test compares them.</summary>
public static partial class FileRules
{
    private static readonly (FileKind Kind, string Endings)[] Table =
    [
        (FileKind.Program, "exe dll msi msp msix msixbundle appx appxbundle appinstaller application scr com pif cpl msc gadget jar jnlp apk xapk aab ipa dmg pkg mpkg app deb rpm appimage run sys drv ocx xll wll ppam xlam chm hlp diagcab cab iso img vhd vhdx vmdk wim xpi crx reg inf ade adp mde accde"),
        (FileKind.Script, "bat cmd ps1 ps1xml psm1 psd1 psc1 vbs vbe vb jse ws wsf wsh wsc sct hta command workflow action scpt applescript csh ksh"),
        (FileKind.Shortcut, "lnk url scf desktop webloc library-ms search-ms searchconnector-ms settingcontent-ms appref-ms theme themepack iqy oqy dqy rqy slk rdp"),
        (FileKind.MacroDocument, "docm dotm xlsm xltm xlsb pptm potm ppsm"),
        (FileKind.Page, "html htm xhtml xht shtml mht mhtml svg svgz"),
        (FileKind.Code, "js mjs cjs jsx ts tsx py pyw rb pl php sh bash zsh lua tcl java kt swift c h cpp hpp cs go rs sql css scss less vue svelte json yaml yml toml xml ini cfg conf tf gradle dart r m ipynb"),
        (FileKind.Archive, "zip 7z rar tar gz tgz bz2 tbz2 xz txz zst lz4 lzh arj ace"),
        (FileKind.Image, "jpg jpeg png gif webp bmp ico tif tiff heic heif avif psd ai eps"),
        (FileKind.Media, "mp3 mp4 m4a m4v mov avi mkv webm wav ogg flac aac wmv wma 3gp"),
        (FileKind.Document, "pdf doc docx dot dotx xls xlsx xlt xltx ppt pptx pot potx pps ppsx odt ods odp odg rtf csv tsv pages numbers key epub vsdx vsd one msg eml ics vcf"),
        (FileKind.Text, "txt md log srt vtt"),
    ];

    public static readonly IReadOnlyDictionary<string, FileKind> Endings =
        Table.SelectMany(r => r.Endings.Split(' ').Select(e => (e, r.Kind))).ToDictionary(x => x.e, x => x.Kind, StringComparer.OrdinalIgnoreCase);

    /// <summary>Source code that Windows or a Mac may run on a double-click. Saved with .txt added.</summary>
    public static readonly IReadOnlySet<string> RunsOnDoubleClick = new HashSet<string>("js mjs cjs py pyw rb pl php sh bash zsh tcl lua".Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Program parts that belong in shared source code (a project's own build tools), so they only count against an archive that holds little else.</summary>
    public static readonly IReadOnlySet<string> FineInProjects = new HashSet<string>("bat cmd ps1 psm1 psd1 jar dll vb csh ksh inf reg desktop command url".Split(' '), StringComparer.OrdinalIgnoreCase);

    public static FileKind KindOf(string ending) => Endings.GetValueOrDefault(ending, FileKind.Other);
    public static bool Runs(this FileKind k) => k is FileKind.Program or FileKind.Script or FileKind.Shortcut;
    /// <summary>People open these without a second thought, so a program hiding behind one is always refused.</summary>
    public static bool LooksHarmless(this FileKind k) => k is FileKind.Image or FileKind.Media or FileKind.Document or FileKind.Text;

    /// <summary>The name to save a file under: code that would run on a double-click gets .txt at the end.</summary>
    public static string SaveAs(string name) => RunsOnDoubleClick.Contains(Ending(name)) ? name + ".txt" : name;

    // ---------- Names ----------

    /// <summary>Why a program was refused, and who can change that. The browser says the same (inspect.ts).</summary>
    public static string WhyNot(ProgramFiles p) => p == ProgramFiles.NotAllowed
        ? "Your workspace doesn't allow these, not even in a zip or with a password. An admin can change this in Settings, General, Files."
        : "Your workspace allows these only in a zip with a password. An admin can change this in Settings, General, Files.";

    /// <summary>The ending Windows would act on: no path, no trailing dots or spaces, no "::$DATA".</summary>
    public static string Ending(string name)
    {
        var s = name.Replace('\\', '/');
        s = s[(s.LastIndexOf('/') + 1)..];
        if (s.IndexOf(':') is > 0 and var colon) s = s[..colon];
        s = s.TrimEnd('.', ' ', '\u00a0', '\0');
        var dot = s.LastIndexOf('.');
        return dot < 0 || dot == s.Length - 1 ? "" : s[(dot + 1)..].Trim().ToLowerInvariant();
    }

    // Letters that look like Latin ones, dots that look like dots, and characters nobody can see.
    private const string From = "аесорхуіјѕԁһӏкмтвнԛԝɡοανικρτυχε․．﹒｡。", To = "aecopxyijsdhlkmtbhqwgoavikptuxe.....";
    public static string PlainLetters(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormKC).ToLowerInvariant())
            if (c is not ('\u200b' or '\u200c' or '\u200d' or '\u2060' or '\ufeff' or '\u00ad'))
                b.Append(From.IndexOf(c) is >= 0 and var i ? To[i] : c);
        return b.ToString();
    }

    /// <summary>Names made to mislead. Null when the name is honest. Works on the name exactly as it was sent.</summary>
    public static string? NameTrick(string name)
    {
        // Marks that turn text around: a file shown as "invoiceexe.pdf" can really end in .exe. (Plain left-to-right marks are normal in some languages.)
        if (name.Any(c => c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')) return "The name of this file has hidden marks that turn letters around, so it can look like another kind of file. Rename it and try again.";
        string plain;
        try { plain = PlainLetters(name); } catch (ArgumentException) { return "The name of this file has broken characters in it. Rename it and try again."; }
        var ending = Ending(name); var real = Ending(plain);
        if (real != ending && KindOf(real) is not (FileKind.Other or FileKind.Text or FileKind.Document or FileKind.Image or FileKind.Media)) return $"The ending of this file's name uses look-alike letters to pass for .{real}. Rename it and try again.";
        if (!KindOf(ending).Runs()) return null;
        var stem = plain[..Math.Max(0, plain.LastIndexOf('.'))];
        var before = Ending(stem.TrimEnd());
        if (before.Length > 0 && KindOf(before) is var k && (k.LooksHarmless() || k == FileKind.Archive)) return $"This file's name pretends to be .{before}, but it is really .{ending}, which can run on a computer.";
        if (stem.Contains("     ")) return $"This file's name hides its real ending, .{ending}, behind a long gap.";
        return null;
    }

    // ---------- First bytes ----------

    /// <param name="Plain">What to call it in a sentence: "a program".</param>
    public sealed record Magic(int At, byte[] Bytes, string Type, FileKind Kind, string Plain);

    private static Magic M(int at, string hexOrText, string type, FileKind kind, string plain) =>
        new(at, hexOrText.StartsWith('#') ? Convert.FromHexString(hexOrText[1..]) : Encoding.Latin1.GetBytes(hexOrText), type, kind, plain);

    public const string Exe = "application/x-msdownload", Zip = "application/zip", Ole = "application/x-ole-storage", Pdf = "application/pdf", Rtf = "application/rtf", OneNote = "application/onenote";

    public static readonly Magic[] Magics =
    [
        M(0, "#7F454C46", "application/x-executable", FileKind.Program, "a Linux program"),
        M(0, "#FEEDFACE", "application/x-mach-binary", FileKind.Program, "a Mac program"),
        M(0, "#FEEDFACF", "application/x-mach-binary", FileKind.Program, "a Mac program"),
        M(0, "#CEFAEDFE", "application/x-mach-binary", FileKind.Program, "a Mac program"),
        M(0, "#CFFAEDFE", "application/x-mach-binary", FileKind.Program, "a Mac program"),
        M(0, "#4C0000000114020000000000C000000000000046", "application/x-ms-shortcut", FileKind.Shortcut, "a shortcut that can start a program"),
        M(0, "dex\n0", "application/vnd.android.dex", FileKind.Program, "an Android program"),
        M(0, "ITSF", "application/vnd.ms-htmlhelp", FileKind.Program, "a help file that can run programs"),
        M(0, "MSCF", "application/vnd.ms-cab-compressed", FileKind.Program, "an installer package"),
        M(0, "!<arch>\ndebian", "application/vnd.debian.binary-package", FileKind.Program, "a Linux installer"),
        M(0, "#EDABEEDB", "application/x-rpm", FileKind.Program, "a Linux installer"),
        M(0, "xar!", "application/x-xar", FileKind.Program, "a Mac installer"),
        M(0, "Cr24", "application/x-chrome-extension", FileKind.Program, "a browser add-on"),
        M(0, "vhdxfile", "application/x-vhdx", FileKind.Program, "a disk image"),
        M(0, "conectix", "application/x-vhd", FileKind.Program, "a disk image"),
        M(0, "KDMV", "application/x-vmdk", FileKind.Program, "a disk image"),
        M(0, "MSWIM\0\0\0", "application/x-ms-wim", FileKind.Program, "a disk image"),
        M(0x8001, "CD001", "application/x-iso9660-image", FileKind.Program, "a disk image"),
        M(0, "regf", "application/x-registry", FileKind.Program, "Windows settings"),
        M(0, "REGEDIT4", "application/x-registry", FileKind.Program, "Windows settings"),
        M(0, "Windows Registry Editor", "application/x-registry", FileKind.Program, "Windows settings"),
        M(0, "#23407E5E", "application/x-encoded-script", FileKind.Script, "a hidden (encoded) script"),
        M(0, "[InternetShortcut]", "application/x-url", FileKind.Shortcut, "a shortcut"),
        M(0, "[Desktop Entry]", "application/x-desktop", FileKind.Shortcut, "a shortcut that can start a program"),
        M(0, "#D0CF11E0A1B11AE1", Ole, FileKind.Document, "an Office file"),
        M(0, "#E4525C7B8CD8A74DAEB15378D02996D3", OneNote, FileKind.Document, "a OneNote file"),
        M(0, "{\\rt", Rtf, FileKind.Document, "a document"),
        M(0, "%PDF-", Pdf, FileKind.Document, "a PDF"),
        M(0, "PK\u0003\u0004", Zip, FileKind.Archive, "an archive"),
        M(0, "PK\u0005\u0006", Zip, FileKind.Archive, "an archive"),
        M(0, "Rar!\u001a\u0007", "application/vnd.rar", FileKind.Archive, "an archive"),
        M(0, "#377ABCAF271C", "application/x-7z-compressed", FileKind.Archive, "an archive"),
        M(0, "#1F8B", "application/gzip", FileKind.Archive, "an archive"),
        M(0, "BZh", "application/x-bzip2", FileKind.Archive, "an archive"),
        M(0, "#FD377A585A00", "application/x-xz", FileKind.Archive, "an archive"),
        M(0, "#28B52FFD", "application/zstd", FileKind.Archive, "an archive"),
        M(257, "ustar", "application/x-tar", FileKind.Archive, "an archive"),
        M(0, "#89504E470D0A1A0A", "image/png", FileKind.Image, "a picture"),
        M(0, "#FFD8FF", "image/jpeg", FileKind.Image, "a picture"),
        M(0, "GIF87a", "image/gif", FileKind.Image, "a picture"),
        M(0, "GIF89a", "image/gif", FileKind.Image, "a picture"),
        M(8, "WEBP", "image/webp", FileKind.Image, "a picture"),
        M(8, "WAVE", "audio/wav", FileKind.Media, "a sound"),
        M(4, "ftyphei", "image/heic", FileKind.Image, "a picture"),
        M(4, "ftypavif", "image/avif", FileKind.Image, "a picture"),
        M(4, "ftypqt", "video/quicktime", FileKind.Media, "a video"),
        M(4, "ftypM4A", "audio/mp4", FileKind.Media, "a sound"),
        M(4, "ftyp", "video/mp4", FileKind.Media, "a video"),
        M(0, "#1A45DFA3", "video/webm", FileKind.Media, "a video"),
        M(0, "ID3", "audio/mpeg", FileKind.Media, "a sound"),
        M(0, "OggS", "audio/ogg", FileKind.Media, "a sound"),
        M(0, "fLaC", "audio/flac", FileKind.Media, "a sound"),
        M(0, "#49492A00", "image/tiff", FileKind.Image, "a picture"),
        M(0, "#4D4D002A", "image/tiff", FileKind.Image, "a picture"),
        M(0, "8BPS", "image/vnd.adobe.photoshop", FileKind.Image, "a picture"),
    ];
    /// <summary>How much of the start of a file the table needs: disk images say what they are at 32 KB.</summary>
    public const int HeadBytes = 0x8001 + 5;

    public static Magic? Recognise(ReadOnlySpan<byte> b)
    {
        // "MZ" is only two letters, so more has to fit: a pointer to a real program header, or the binary bytes no text has.
        if (b.Length >= 2 && ((b[0] == 'M' && b[1] == 'Z') || (b[0] == 'Z' && b[1] == 'M')))
        {
            var at = b.Length >= 64 ? BinaryPrimitives.ReadInt32LittleEndian(b[60..]) : -1;
            if ((at > 0 && at < b.Length - 4 && b.Slice(at, 4).SequenceEqual("PE\0\0"u8)) || b[..Math.Min(b.Length, 64)].Contains((byte)0)) return new(0, [], Exe, FileKind.Program, "a program");
        }
        // Java classes and Mac programs start with the same four bytes. The next number tells: a class has version 45 or more, a program holds a few parts.
        if (b.Length >= 8 && BinaryPrimitives.ReadUInt32BigEndian(b) == 0xCAFEBABE)
            return BinaryPrimitives.ReadUInt32BigEndian(b[4..]) < 40 ? new(0, [], "application/x-mach-binary", FileKind.Program, "a Mac program") : new(0, [], "application/java-vm", FileKind.Other, "compiled Java code");
        foreach (var m in Magics)
            if (b.Length >= m.At + m.Bytes.Length && b.Slice(m.At, m.Bytes.Length).SequenceEqual(m.Bytes)) return m;
        // Readers accept a PDF that starts a little later, which is also how two kinds of file are glued into one.
        if (b[..Math.Min(b.Length, 1024)].IndexOf("%PDF-"u8) > 0) return Magics.First(m => m.Type == Pdf);
        return null;
    }

    /// <summary>The standard harmless antivirus test text. Put together here so that no scanner stops at this file.</summary>
    public static readonly byte[] Eicar = Encoding.ASCII.GetBytes(@"X5O!P%@AP[4\PZX54(P^)7CC)7}$" + "EICAR-STANDARD-" + "ANTIVIRUS-TEST-FILE" + "!$H+H*");

    // ---------- Text patterns. NonBacktracking: time grows with the length of the text only, whatever a file holds. ----------
    private const RegexOptions Safe = RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static Regex R(string pattern) => new(pattern, Safe);

    public sealed record TextRule(string Code, FileVerdict Verdict, Regex Pattern, string Message);

    public static readonly TextRule[] Drawing =
    [
        new("active-drawing", FileVerdict.Blocked, R(@"<script|javascript:|\son(load|error|click|mouse\w{1,10}|focus|begin|end|activate)\s{0,9}="), "This drawing has a script hidden in it. Pictures don't need one, so it was refused."),
    ];
    public static readonly TextRule[] WebPage =
    [
        new("smuggling", FileVerdict.Blocked, R(@"mssaveoropenblob|msSaveBlob|TVqQAAMAAAA|<hta:application|wscript\.shell|new\s{1,9}activexobject|ms-msdt:|search-ms:"), "This web page tries to put a program on your computer, so it was refused."),
        new("page-script", FileVerdict.Careful, R(@"<script|javascript:|<iframe|<object|<embed|\son(load|error|click|submit)\s{0,9}=|http-equiv\s{0,9}=\s{0,9}.?refresh"), "This is a web page with scripts in it. Open it only if you know the sender, and never type a password into it."),
        new("page-form", FileVerdict.Careful, R(@"<form|type\s{0,9}=\s{0,9}.?password"), "This is a web page that asks you to type something. Never type a password into a page somebody sent you."),
    ];
    public static readonly TextRule[] RichText =
    [
        new("remote-template", FileVerdict.Blocked, R(@"\\\*\\template[^}]{0,40}(https?:|\\\\|file:)"), "This document fetches a hidden part from the internet when it is opened, so it was refused."),
        new("office-attack", FileVerdict.Blocked, R(@"\\objupdate|\\objautlink|0002ce02|equation\.3|\\ddeauto|4d5a90000300000004000000ffff"), "This document tries to run something as soon as it is opened, so it was refused."),
        new("embedded", FileVerdict.Careful, R(@"\\objdata|\\objocx|\\objemb"), "This document has another file inside it. Don't open the inner file unless you were expecting it."),
    ];
    public static readonly TextRule[] Sheet =
    [
        new("formula-command", FileVerdict.Blocked, R(@"(^|[\r\n,;\t""])\s{0,9}[=+\-@][^\r\n]{0,200}(cmd|powershell|mshta|rundll32|regsvr32|wscript|cscript|msexcel|certutil)(\.exe)?\s{0,9}\|"), "This sheet has a formula that starts a program, so it was refused."),
    ];
    /// <summary>Word fields that start programs.</summary>
    public static readonly Regex WordCommand = R(@"^\s*dde(auto)?\b|\bdde(auto)?\s{1,9}[""\w\\]");
    public static readonly Regex PdfInnerProgram = R(@"/u?f\s{0,3}\([^()]{0,200}\.(exe|scr|com|pif|bat|cmd|ps1|vbs|vbe|js|jse|wsf|hta|lnk|jar|msi|dll|docm|xlsm|iso)\)");
    public static readonly Regex RunnableInside = R(@"\.(exe|scr|pif|bat|cmd|ps1|vbs|vbe|js|jse|wsf|hta|lnk|jar|msi|dll|docm|xlsm|iso)\x00");
}
