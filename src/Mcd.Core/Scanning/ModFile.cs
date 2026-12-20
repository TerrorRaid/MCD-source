using Mcd.Core.Packages;

namespace Mcd.Core.Scanning;

public enum FileKind
{
    Package,
    Script,
    Archive,     // .zip / .rar / .7z left in the Mods folder
    Disabled,    // *.disabled (ours) or other renamed mod files
    Config,      // Resource.cfg
    Other,       // readme, images, ...
}

public sealed class ModFile
{
    public required int Id { get; init; }
    public required string FullPath { get; init; }
    /// <summary>Path relative to the scanned Mods folder.</summary>
    public required string RelativePath { get; init; }
    public required FileKind Kind { get; init; }
    public required long Size { get; init; }
    public required DateTime LastWriteUtc { get; init; }
    /// <summary>Number of sub-folders between the Mods folder and this file (0 = directly in Mods).</summary>
    public required int Depth { get; init; }
    /// <summary>OneDrive "online-only" placeholder. Not read, because reading forces a download.</summary>
    public bool OnlineOnly { get; init; }
    /// <summary>A file being checked from outside the Mods folder (not installed).</summary>
    public bool IsIncoming { get; init; }
    /// <summary>For incoming files: what the user picked (the file itself, or the .zip it came from).</summary>
    public string? OriginPath { get; init; }

    public string Name => Path.GetFileName(FullPath);
    public string Folder => Path.GetDirectoryName(RelativePath) is { Length: > 0 } d ? d : ".";

    public PackageIndex? Package { get; set; }
    public ScriptInfo? Script { get; set; }
    /// <summary>SHA-256 of the whole file; only computed for files that share a size with another file.</summary>
    public string? FullHash { get; set; }
    /// <summary>Set when this file is a byte-identical copy of another file.</summary>
    public ModFile? DuplicateOf { get; set; }
    /// <summary>False when the game will not load the file from where it is.</summary>
    public bool Loads { get; set; } = true;
    public bool FromCache { get; set; }

    public int ResourceCount => Package?.Entries.Length ?? 0;

    public override string ToString() => RelativePath;
}

/// <summary>A file to check that is not in the Mods folder. <paramref name="FullPath"/> is where it can be read.</summary>
public sealed record IncomingFile(string FullPath, string DisplayPath, string OriginPath);

public sealed class ScriptInfo
{
    public bool Valid { get; init; }
    /// <summary>Translation key for the problem, if any.</summary>
    public string? Error { get; init; }
    public string? ErrorDetail { get; init; }
    public Localization.LocText ErrorText => Localization.LocText.Of(Error ?? "pkg.err.unknown", ("detail", ErrorDetail));
    /// <summary>Python module path (lower case, '/' separated) -> SHA-256 of its bytes.</summary>
    public Dictionary<string, string> Modules { get; init; } = new(StringComparer.Ordinal);
}
