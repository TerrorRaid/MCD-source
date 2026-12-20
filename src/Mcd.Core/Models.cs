using Mcd.Core.Localization;
using Mcd.Core.Packages;
using Mcd.Core.Scanning;

namespace Mcd.Core;

public enum Severity
{
    Info = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

public enum FindingKind
{
    /// <summary>Two or more byte-identical files.</summary>
    DuplicateFile,
    /// <summary>Everything in one package is already inside another (merged package + original).</summary>
    ContainedCopy,
    /// <summary>Two packages share most of their resources but some differ: two versions of one mod.</summary>
    TwoVersions,
    /// <summary>Different mods change the same resource in different ways.</summary>
    ResourceConflict,
    /// <summary>Packages that share resources with identical contents (harmless).</summary>
    IdenticalResources,
    /// <summary>A mod replaces resources from the base game or packs (usually intended).</summary>
    GameOverride,
    /// <summary>Two script mods contain the same Python module with different code.</summary>
    ScriptConflict,
    /// <summary>Two script mods bundle identical copies of the same Python module.</summary>
    ScriptSharedCode,
    /// <summary>The game will not load this file where it is.</summary>
    WontLoad,
    /// <summary>The file is damaged or unreadable.</summary>
    Damaged,
    /// <summary>The file is for another Sims game or is not a mod at all.</summary>
    WrongGame,
    /// <summary>An archive that has to be extracted before the game can use it.</summary>
    NeedsExtracting,
    /// <summary>A game setting or folder issue.</summary>
    Setting,
    /// <summary>Something worth knowing that is not a problem by itself.</summary>
    Notice,
}

/// <summary>One resource involved in a conflict.</summary>
public sealed record ConflictResource(
    ResourceKey Key,
    LocText TypeText,
    string? Name,
    Severity Severity,
    bool AlsoInGame,
    string? GamePackage)
{
    public string TypeName => TypeText.ToString();
}

public sealed class Finding
{
    public required FindingKind Kind { get; init; }
    public required Severity Severity { get; init; }
    public required LocText TitleText { get; init; }
    public required LocText ExplanationText { get; init; }
    public LocText? AdviceText { get; init; }

    /// <summary>Text in the current language (re-translated on every read).</summary>
    public string Title => TitleText.ToString();
    public string Explanation => ExplanationText.ToString();
    public string? Advice => AdviceText?.ToString();
    public List<ModFile> Files { get; } = new();
    public List<ConflictResource> Resources { get; } = new();

    public override string ToString() => $"[{Severity}] {Title}";
}

/// <summary>Stage is a translation key (stage.*); use <see cref="StageText"/> to display it.</summary>
public sealed record ScanProgress(string Stage, int Done, int Total, string? Item = null)
{
    public string StageText => Loc.T(Stage);
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);
}

public sealed class ScanOptions
{
    public required string ModsFolder { get; init; }
    /// <summary>Game install folder. When null and <see cref="IncludeGame"/> is set, it is detected.</summary>
    public string? GameFolder { get; init; }
    public bool IncludeGame { get; init; } = true;
    public bool FindDuplicates { get; init; } = true;
    public bool UseCache { get; init; } = true;
    public int MaxParallelism { get; init; } = Math.Max(1, Environment.ProcessorCount);
    /// <summary>Files from outside the Mods folder to scan as if they were installed (single-file check).</summary>
    public IReadOnlyList<IncomingFile> Incoming { get; init; } = Array.Empty<IncomingFile>();
    /// <summary>When set, only problems involving these files are looked for (much faster).</summary>
    public Func<ModFile, bool>? Focus { get; init; }
}

public sealed class ScanSummary
{
    public int TotalFiles { get; set; }
    public int Packages { get; set; }
    public int Scripts { get; set; }
    public int Disabled { get; set; }
    public int OtherFiles { get; set; }
    public long TotalResources { get; set; }
    public int GamePackages { get; set; }
    public long GameResourcesMatched { get; set; }
    public int CachedPackages { get; set; }
}

public sealed class ScanResult
{
    public required ScanOptions Options { get; init; }
    public required IReadOnlyList<ModFile> Files { get; init; }
    public required IReadOnlyList<Finding> Findings { get; init; }
    public required ScanSummary Summary { get; init; }
    public string? GameFolder { get; init; }
    public string? GameVersion { get; init; }
    /// <summary>Game packages that couldn't be read (shown in the full report).</summary>
    public IReadOnlyList<Game.GamePackageFailure> GameFailures { get; init; } = Array.Empty<Game.GamePackageFailure>();
    public TimeSpan Elapsed { get; init; }
    public List<LocText> Warnings { get; } = new();

    public int Count(Severity s) => Findings.Count(f => f.Severity == s);
}
