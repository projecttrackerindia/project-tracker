using System.Text;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services.Files;

/// <summary>A small stand-in until the real inspector is merged: names, the first bytes and the EICAR test file. Delete this file then.</summary>
public sealed class StandInInspector : IFileInspector
{
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".msi", ".msix", ".scr", ".com", ".pif", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".reg",
        ".jar", ".apk", ".ipa", ".dmg", ".pkg", ".app", ".cpl", ".msc", ".gadget", ".iso", ".img", ".vhd", ".vhdx",
    };
    private static readonly HashSet<string> Code = new(StringComparer.OrdinalIgnoreCase) { ".js", ".mjs", ".sh", ".py", ".rb", ".php", ".pl", ".html", ".htm", ".svg" };

    public async Task<FileCheck> InspectAsync(Stream s, string name, long size, FilePolicy policy, CancellationToken ct)
    {
        var head = new byte[4096];
        var n = await s.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        var text = Encoding.Latin1.GetString(head, 0, n);
        FileCheck Say(FileVerdict v, string code, string message, string type) => new(v, code, message, type, "rules", DateTimeOffset.UtcNow);

        if (text.Contains("EICAR-STANDARD-ANTIVIRUS-TEST-FILE")) return Say(FileVerdict.Blocked, "virus", "This file has a known virus test inside, so it was erased.", "text/plain");
        var ext = Path.GetExtension(name);
        if (Programs.Contains(ext) || text.StartsWith("MZ") || text.StartsWith("\u007fELF"))
            return policy.Programs == ProgramFiles.Warn
                ? Say(FileVerdict.Careful, "program", "This is a program. Open it only if you know the sender and were expecting it.", "application/x-msdownload")
                : Say(FileVerdict.Blocked, "program", "Programs and installers can't be sent here, to keep everyone safe. Share a link to where it can be downloaded instead.", "application/x-msdownload");
        if (Code.Contains(ext)) return Say(FileVerdict.Careful, "code", "This is program code. Reading it is safe. Don't run it unless you know what it does.", "text/plain");
        return Say(FileVerdict.Clean, "ok", "", text.StartsWith("%PDF-") ? "application/pdf" : "application/octet-stream");
    }
}

public sealed class NoVirusScanner : IVirusScanner
{
    public bool Configured => false;
    public Task<FileCheck> ScanAsync(Stream content, long size, CancellationToken ct) =>
        Task.FromResult(new FileCheck(FileVerdict.Unknown, "off", "", "", "none", DateTimeOffset.UtcNow));
}
