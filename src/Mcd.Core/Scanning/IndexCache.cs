using Mcd.Core.Packages;

namespace Mcd.Core.Scanning;

/// <summary>
/// Remembers each package's index (and whole-file hash) between scans, keyed by
/// path + size + last-write time, so a second scan only reads files that changed.
/// </summary>
public sealed class IndexCache
{
    private const uint FileMagic = 0x3243434D; // "MCC2"
    private const int FormatVersion = 2; // 2: errors stored as translation keys

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private bool _dirty;

    public string? FilePath { get; }

    private sealed record Entry(long Size, long WriteTicks, PackageIndex Index, string? FullHash);

    public IndexCache(string? filePath) { FilePath = filePath; }

    public static IndexCache Load(string filePath)
    {
        var cache = new IndexCache(filePath);
        try
        {
            if (!File.Exists(filePath)) return cache;
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            using var r = new BinaryReader(fs);
            if (r.ReadUInt32() != FileMagic || r.ReadInt32() != FormatVersion) return cache;
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string path = r.ReadString();
                long size = r.ReadInt64();
                long ticks = r.ReadInt64();
                string? hash = r.ReadBoolean() ? r.ReadString() : null;
                var status = (PackageStatus)r.ReadByte();
                uint major = r.ReadUInt32(), minor = r.ReadUInt32();
                int bad = r.ReadInt32(), deleted = r.ReadInt32();
                string? error = r.ReadBoolean() ? r.ReadString() : null;
                string? detail = r.ReadBoolean() ? r.ReadString() : null;
                int n = r.ReadInt32();
                var entries = new IndexEntry[n];
                for (int k = 0; k < n; k++)
                {
                    var key = new ResourceKey(r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt64());
                    entries[k] = new IndexEntry(key, r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt16());
                }
                var index = new PackageIndex
                {
                    Status = status, Major = major, Minor = minor, Entries = entries,
                    BadEntries = bad, DeletedEntries = deleted, Error = error, ErrorDetail = detail,
                };
                cache._entries[path] = new Entry(size, ticks, index, hash);
            }
        }
        catch (Exception)
        {
            // A damaged cache is never fatal: start fresh.
            cache._entries.Clear();
        }
        return cache;
    }

    public bool TryGet(ModFile f, out PackageIndex index, out string? fullHash)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(f.FullPath, out var e) && e.Size == f.Size && e.WriteTicks == f.LastWriteUtc.Ticks)
            {
                index = e.Index;
                fullHash = e.FullHash;
                return true;
            }
        }
        index = null!;
        fullHash = null;
        return false;
    }

    public void Put(ModFile f)
    {
        if (f.Package is null || f.Package.Status is PackageStatus.Unreadable or PackageStatus.Skipped) return;
        lock (_lock)
        {
            _entries[f.FullPath] = new Entry(f.Size, f.LastWriteUtc.Ticks, f.Package, f.FullHash);
            _dirty = true;
        }
    }

    /// <summary>Drop entries for files that no longer exist under any scanned folder.</summary>
    public void Prune(IEnumerable<ModFile> present, string scannedRoot)
    {
        var keep = new HashSet<string>(present.Select(p => p.FullPath), StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            foreach (var path in _entries.Keys.ToList())
                if (path.StartsWith(scannedRoot, StringComparison.OrdinalIgnoreCase) && !keep.Contains(path))
                {
                    _entries.Remove(path);
                    _dirty = true;
                }
        }
    }

    public void Save()
    {
        if (FilePath is null || !_dirty) return;
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var w = new BinaryWriter(fs))
            {
                w.Write(FileMagic);
                w.Write(FormatVersion);
                w.Write(_entries.Count);
                foreach (var (path, e) in _entries)
                {
                    w.Write(path);
                    w.Write(e.Size);
                    w.Write(e.WriteTicks);
                    w.Write(e.FullHash is not null);
                    if (e.FullHash is not null) w.Write(e.FullHash);
                    var ix = e.Index;
                    w.Write((byte)ix.Status);
                    w.Write(ix.Major);
                    w.Write(ix.Minor);
                    w.Write(ix.BadEntries);
                    w.Write(ix.DeletedEntries);
                    w.Write(ix.Error is not null);
                    if (ix.Error is not null) w.Write(ix.Error);
                    w.Write(ix.ErrorDetail is not null);
                    if (ix.ErrorDetail is not null) w.Write(ix.ErrorDetail);
                    w.Write(ix.Entries.Length);
                    foreach (var en in ix.Entries)
                    {
                        w.Write(en.Key.Type);
                        w.Write(en.Key.Group);
                        w.Write(en.Key.Instance);
                        w.Write(en.Offset);
                        w.Write(en.FileSize);
                        w.Write(en.MemSize);
                        w.Write(en.Compression);
                    }
                }
            }
            File.Move(tmp, FilePath, overwrite: true);
            _dirty = false;
        }
    }
}
