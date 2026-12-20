using System.Buffers.Binary;
using System.Text;
using Mcd.Core.Localization;

namespace Mcd.Core.Packages;

/// <summary>One resource inside a package, as the package viewer lists it.</summary>
public sealed class ResourceInfo
{
    public required int Index { get; init; }
    public required IndexEntry Entry { get; init; }
    public required ResourceDescription Description { get; init; }
    /// <summary>Translation key of the problem when the resource couldn't be read.</summary>
    public string? Error { get; init; }
    public string? ErrorDetail { get; init; }

    public ResourceKey Key => Entry.Key;
    public ResourceClass Class => Description.Class;
    public string TypeName => Description.TypeName;
    public string? Name => Description.Name;
    public bool Readable => Error is null;
    public LocText CompressionText => LocText.Of(Entry.Compression switch
    {
        DbpfReader.CompressionNone => "pv.comp.none",
        DbpfReader.CompressionZlib => "pv.comp.zlib",
        DbpfReader.CompressionInternal or DbpfReader.CompressionStreamable => "pv.comp.refpack",
        _ => "pv.comp.unknown",
    });
}

public enum PreviewKind { None, Text, Image, Hex, Error }

/// <summary>What the viewer shows for the selected resource.</summary>
public sealed class ResourcePreview
{
    public required PreviewKind Kind { get; init; }
    public string Text { get; init; } = "";
    /// <summary>PNG or JPEG bytes when <see cref="Kind"/> is Image.</summary>
    public byte[]? Image { get; init; }
    /// <summary>A short note such as "showing the first 64 KB".</summary>
    public LocText? Note { get; init; }
}

/// <summary>
/// Read-only look inside a .package: every resource with its type, name and size,
/// and a preview of the selected one (tuning XML, string tables, pictures, or bytes).
/// </summary>
public sealed class PackageContents
{
    public const int MaxTextChars = 200_000;
    public const int HexBytes = 4096;
    /// <summary>Resources bigger than this aren't opened just to find their name.</summary>
    private const uint NameScanLimit = 4 * 1024 * 1024;
    private const int PreviewBytes = 1024;

    private PackageContents(string path, PackageIndex index, List<ResourceInfo> items)
    {
        Path = path;
        Index = index;
        Items = items;
    }

    public string Path { get; }
    public PackageIndex Index { get; }
    public IReadOnlyList<ResourceInfo> Items { get; }
    public long FileSize => new FileInfo(Path).Length;
    public long TotalMemSize => Items.Sum(i => (long)i.Entry.MemSize);

    /// <summary>Reads the index and the start of every resource (for names). Never changes the file.</summary>
    public static PackageContents Open(string path, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var full = System.IO.Path.GetFullPath(path);
        var index = DbpfReader.ReadIndex(full);
        var items = new List<ResourceInfo>(index.Entries.Length);
        if (!index.IsUsable) return new PackageContents(full, index, items);

        using var fs = DbpfReader.OpenRead(full);
        for (int i = 0; i < index.Entries.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var e = index.Entries[i];
            string? error = null, detail = null;
            ReadOnlySpan<byte> preview = ReadOnlySpan<byte>.Empty;
            if (e.MemSize <= NameScanLimit && e.FileSize <= NameScanLimit)
            {
                try
                {
                    var data = DbpfReader.ReadData(fs, e);
                    preview = data.AsSpan(0, Math.Min(PreviewBytes, data.Length));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    error = "pv.err.unreadable";
                    detail = ex.Message;
                }
            }
            items.Add(new ResourceInfo
            {
                Index = i,
                Entry = e,
                Description = ResourceTypes.Describe(e.Key, preview),
                Error = error,
                ErrorDetail = detail,
            });
            if (i % 200 == 0 || i == index.Entries.Length - 1) progress?.Report((i + 1, index.Entries.Length));
        }
        return new PackageContents(full, index, items);
    }

    /// <summary>The decompressed bytes of one resource (for preview and export).</summary>
    public byte[] ReadData(ResourceInfo r)
    {
        using var fs = DbpfReader.OpenRead(Path);
        return DbpfReader.ReadData(fs, r.Entry);
    }

    public ResourcePreview Preview(ResourceInfo r)
    {
        byte[] data;
        try { data = ReadData(r); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ResourcePreview { Kind = PreviewKind.Error, Text = ex.Message };
        }
        return PreviewOf(r.Key, data);
    }

    public static ResourcePreview PreviewOf(ResourceKey key, byte[] data)
    {
        if (data.Length == 0) return new ResourcePreview { Kind = PreviewKind.None, Note = LocText.Of("pv.empty") };

        if (IsPng(data) || IsJpeg(data))
            return new ResourcePreview { Kind = PreviewKind.Image, Image = data };

        if (ResourceTypes.LooksLikeXml(data.AsSpan(0, Math.Min(64, data.Length))))
        {
            var text = Encoding.UTF8.GetString(data);
            bool cut = text.Length > MaxTextChars;
            return new ResourcePreview
            {
                Kind = PreviewKind.Text,
                Text = cut ? text[..MaxTextChars] : text,
                Note = cut ? LocText.Of("pv.cut_text", ("chars", MaxTextChars)) : null,
            };
        }

        if (key.Type == 0x220557DA && TryReadStringTable(data, out var stbl))
            return new ResourcePreview { Kind = PreviewKind.Text, Text = stbl };

        bool more = data.Length > HexBytes;
        return new ResourcePreview
        {
            Kind = PreviewKind.Hex,
            Text = HexDump(data, HexBytes),
            Note = more ? LocText.Of("pv.cut_hex", ("bytes", HexBytes)) : null,
        };
    }

    private static bool IsPng(byte[] d) => d.Length > 8 && d[0] == 0x89 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G';
    private static bool IsJpeg(byte[] d) => d.Length > 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF;

    /// <summary>
    /// String table (STBL v5): "STBL", u16 version, u8 compressed, u64 count, u16 reserved,
    /// u32 total length, then per string: u32 key, u8 flags, u16 length, UTF-8 text.
    /// </summary>
    internal static bool TryReadStringTable(byte[] d, out string text)
    {
        text = "";
        try
        {
            if (d.Length < 21 || d[0] != 'S' || d[1] != 'T' || d[2] != 'B' || d[3] != 'L') return false;
            ulong count = BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(7));
            int p = 21;
            var sb = new StringBuilder();
            for (ulong i = 0; i < count && p + 7 <= d.Length; i++)
            {
                uint hash = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p));
                ushort len = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 5));
                p += 7;
                if (p + len > d.Length) return false;
                var s = Encoding.UTF8.GetString(d, p, len).Replace("\r", "\\r").Replace("\n", "\\n");
                p += len;
                sb.Append("0x").Append(hash.ToString("X8")).Append("  ").Append(s).Append('\n');
                if (sb.Length > MaxTextChars) { sb.Append("…\n"); break; }
            }
            text = sb.ToString();
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    public static string HexDump(byte[] d, int max)
    {
        int n = Math.Min(d.Length, max);
        var sb = new StringBuilder(n * 4);
        for (int row = 0; row < n; row += 16)
        {
            sb.Append(row.ToString("X6")).Append("  ");
            for (int i = 0; i < 16; i++)
            {
                if (row + i < n) sb.Append(d[row + i].ToString("X2")).Append(' ');
                else sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(' ');
            for (int i = 0; i < 16 && row + i < n; i++)
            {
                byte b = d[row + i];
                sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// For each resource of this package: the other scanned files that contain the same
    /// resource (same type, group and instance). Uses the last scan, so nothing is re-read.
    /// </summary>
    public Dictionary<ResourceKey, List<Scanning.ModFile>> SharedWith(ScanResult scan)
    {
        var mine = Items.Select(i => i.Key).ToHashSet();
        var result = new Dictionary<ResourceKey, List<Scanning.ModFile>>();
        foreach (var f in scan.Files)
        {
            if (f.Package is not { IsUsable: true } p) continue;
            if (string.Equals(f.FullPath, Path, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var e in p.Entries)
            {
                if (!mine.Contains(e.Key)) continue;
                if (!result.TryGetValue(e.Key, out var l)) result[e.Key] = l = new List<Scanning.ModFile>();
                if (l.Count == 0 || l[^1] != f) l.Add(f);
            }
        }
        return result;
    }

    /// <summary>Resources of this file that the last scan reported as conflicting, with how serious each is.</summary>
    public Dictionary<ResourceKey, Severity> ConflictsIn(ScanResult scan)
    {
        var result = new Dictionary<ResourceKey, Severity>();
        foreach (var f in scan.Findings)
        {
            if (f.Kind is not (FindingKind.ResourceConflict or FindingKind.TwoVersions or FindingKind.GameOverride)) continue;
            if (!f.Files.Any(x => string.Equals(x.FullPath, Path, StringComparison.OrdinalIgnoreCase))) continue;
            foreach (var r in f.Resources)
            {
                if (r.Key == default) continue;
                var sev = f.Kind == FindingKind.GameOverride ? Severity.Info : r.Severity;
                if (!result.TryGetValue(r.Key, out var old) || sev > old) result[r.Key] = sev;
            }
        }
        return result;
    }

    /// <summary>A file name for exporting a resource: type_group_instance plus a fitting extension.</summary>
    public static string ExportName(ResourceInfo r, byte[] data)
    {
        string ext = IsPng(data) ? ".png"
            : IsJpeg(data) ? ".jpg"
            : ResourceTypes.LooksLikeXml(data.AsSpan(0, Math.Min(64, data.Length))) ? ".xml"
            : data.Length > 4 && data[0] == 'D' && data[1] == 'D' && data[2] == 'S' ? ".dds"
            : r.Key.Type == 0x220557DA ? ".stbl"
            : ".bin";
        var name = r.Name is { Length: > 0 } n ? "_" + Safe(n) : "";
        return $"{r.Key.Type:X8}_{r.Key.Group:X8}_{r.Key.Instance:X16}{name}{ext}";
    }

    private static string Safe(string s)
    {
        var bad = System.IO.Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray());
        return clean.Length > 60 ? clean[..60] : clean;
    }
}
