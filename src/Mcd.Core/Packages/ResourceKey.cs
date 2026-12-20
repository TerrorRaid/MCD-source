namespace Mcd.Core.Packages;

/// <summary>Type / Group / Instance: the identity of one resource inside a .package file.</summary>
public readonly record struct ResourceKey(uint Type, uint Group, ulong Instance)
{
    public override string ToString() => $"{Type:X8}:{Group:X8}:{Instance:X16}";
}

/// <summary>One record of a package index.</summary>
public readonly record struct IndexEntry(ResourceKey Key, uint Offset, uint FileSize, uint MemSize, ushort Compression);

public enum PackageStatus
{
    Ok,
    Empty,
    NotAPackage,
    WrongGame,
    Corrupt,
    Unreadable,
    Skipped,
}

public sealed class PackageIndex
{
    public PackageStatus Status { get; init; }
    public uint Major { get; init; }
    public uint Minor { get; init; }
    public IndexEntry[] Entries { get; init; } = Array.Empty<IndexEntry>();
    /// <summary>Index records that point outside the file. Those records are dropped.</summary>
    public int BadEntries { get; init; }
    /// <summary>Records marked deleted (compression 0xFFE0). The game ignores them, so do we.</summary>
    public int DeletedEntries { get; init; }
    /// <summary>Translation key describing the problem (see pkg.err.* in the language files).</summary>
    public string? Error { get; init; }
    /// <summary>Value for the {detail} placeholder of <see cref="Error"/>, if any.</summary>
    public string? ErrorDetail { get; init; }

    public bool IsUsable => Status == PackageStatus.Ok;

    public Localization.LocText ErrorText =>
        Localization.LocText.Of(Error ?? "pkg.err.unknown", ("detail", ErrorDetail));

    internal static PackageIndex Fail(PackageStatus status, string errorKey, string? detail = null, uint major = 0, uint minor = 0) =>
        new() { Status = status, Error = errorKey, ErrorDetail = detail, Major = major, Minor = minor };
}
