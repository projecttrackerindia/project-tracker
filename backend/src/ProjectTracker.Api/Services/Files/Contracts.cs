using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services.Files;

public enum FileVerdict { Clean, Careful, Blocked, Unknown }

/// <param name="Code">Short and stable, for logs and tests: "program", "macro", "virus"…</param>
/// <param name="Message">One plain sentence for the person who sent it, or who is about to open it.</param>
/// <param name="RealType">What the file really is, whatever its name says.</param>
/// <param name="Engine">Who judged it: "rules", or the antivirus engine with its version.</param>
public record FileCheck(FileVerdict Verdict, string Code, string Message, string RealType, string Engine, DateTimeOffset CheckedAt);

/// <summary>What the workspace allows (Settings, General, Files).</summary>
public record FilePolicy(ProgramFiles Programs = ProgramFiles.NotAllowed);

/// <summary>Our own rules: looks inside the file. The stream can seek and is never a whole file in memory.</summary>
public interface IFileInspector
{
    Task<FileCheck> InspectAsync(Stream seekableOrBuffered, string name, long size, FilePolicy policy, CancellationToken ct);
}

/// <summary>An antivirus engine. Unknown means it couldn't answer, and is asked again later.</summary>
public interface IVirusScanner
{
    bool Configured { get; }
    Task<FileCheck> ScanAsync(Stream content, long size, CancellationToken ct);
}
