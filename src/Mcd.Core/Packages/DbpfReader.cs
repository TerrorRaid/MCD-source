using System.Buffers.Binary;
using System.IO.Compression;

namespace Mcd.Core.Packages;

/// <summary>
/// Reads Sims 4 .package files (DBPF 2.1).
///
/// Header (96 bytes, little endian):
///   0x00 "DBPF"   0x04 major (2)   0x08 minor (1)
///   0x24 index entry count   0x28 index position (legacy 32-bit)
///   0x2C index size          0x40 index position (64-bit; used when non-zero)
///
/// Index: a flags word, then the constant fields the flags announce, then one
/// record per resource: [type] [group] [instance high] instance low, offset,
/// file size (top bit = "extended record"), memory size, and for extended
/// records compression (u16) + committed (u16).
/// </summary>
public static class DbpfReader
{
    public const int HeaderSize = 96;
    public const ushort CompressionNone = 0x0000;
    public const ushort CompressionZlib = 0x5A42;
    public const ushort CompressionDeleted = 0xFFE0;
    public const ushort CompressionStreamable = 0xFFFE;
    public const ushort CompressionInternal = 0xFFFF;   // RefPack

    /// <summary>Largest resource we will load into memory for comparison.</summary>
    public const int MaxResourceBytes = 256 * 1024 * 1024;

    private const int MaxIndexBytes = 512 * 1024 * 1024;
    private static ReadOnlySpan<byte> Magic => "DBPF"u8;

    public static PackageIndex ReadIndex(string path)
    {
        try
        {
            using var fs = OpenRead(path);
            return ReadIndex(fs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PackageIndex.Fail(PackageStatus.Unreadable, "pkg.err.cant_open", ex.Message);
        }
    }

    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);

    public static PackageIndex ReadIndex(Stream s)
    {
        long length = s.Length;
        if (length == 0)
            return PackageIndex.Fail(PackageStatus.Corrupt, "pkg.err.zero_bytes");

        Span<byte> header = stackalloc byte[HeaderSize];
        int got = ReadAtMost(s, 0, header);
        if (got < 4 || !header[..4].SequenceEqual(Magic))
            return PackageIndex.Fail(PackageStatus.NotAPackage, "pkg.err.not_package");
        if (got < HeaderSize)
            return PackageIndex.Fail(PackageStatus.Corrupt, "pkg.err.header_cut");

        uint major = U32(header, 0x04);
        uint minor = U32(header, 0x08);
        if (major != 2 || minor != 1)
            return PackageIndex.Fail(PackageStatus.WrongGame, "pkg.err.wrong_format", $"{major}.{minor}", major, minor);

        uint count = U32(header, 0x24);
        uint indexSize = U32(header, 0x2C);
        ulong indexPos = BinaryPrimitives.ReadUInt64LittleEndian(header[0x40..]);
        if (indexPos == 0)
            indexPos = U32(header, 0x28);

        if (count == 0)
            return new PackageIndex { Status = PackageStatus.Empty, Major = major, Minor = minor };

        if (indexSize < 4 || indexSize > MaxIndexBytes || indexPos + indexSize > (ulong)length)
            return PackageIndex.Fail(PackageStatus.Corrupt, "pkg.err.index_outside", null, major, minor);
        // Smallest possible record is 16 bytes (only instance-low, offset, sizes are per-record).
        if ((ulong)count * 16 + 4 > indexSize)
            return PackageIndex.Fail(PackageStatus.Corrupt, "pkg.err.index_small", count.ToString("N0"), major, minor);

        var index = new byte[indexSize];
        if (ReadAtMost(s, (long)indexPos, index) != index.Length)
            return PackageIndex.Fail(PackageStatus.Corrupt, "pkg.err.index_read", null, major, minor);

        return ParseIndex(index, count, length, major, minor);
    }

    internal static PackageIndex ParseIndex(byte[] idx, uint count, long fileLength, uint major, uint minor)
    {
        var r = new SpanCursor(idx);
        var entries = new IndexEntry[count];
        int n = 0, bad = 0, deleted = 0;
        try
        {
            uint flags = r.U32();
            uint cType = (flags & 1) != 0 ? r.U32() : 0;
            uint cGroup = (flags & 2) != 0 ? r.U32() : 0;
            uint cHigh = (flags & 4) != 0 ? r.U32() : 0;

            for (uint i = 0; i < count; i++)
            {
                uint type = (flags & 1) != 0 ? cType : r.U32();
                uint group = (flags & 2) != 0 ? cGroup : r.U32();
                uint high = (flags & 4) != 0 ? cHigh : r.U32();
                uint low = r.U32();
                uint offset = r.U32();
                uint rawSize = r.U32();
                uint memSize = r.U32();
                ushort compression = CompressionNone;
                if ((rawSize & 0x80000000) != 0)
                {
                    compression = r.U16();
                    r.U16(); // "committed" - unused
                }
                uint size = rawSize & 0x7FFFFFFF;

                if (compression == CompressionDeleted)
                {
                    deleted++;
                    continue;
                }
                if ((long)offset + size > fileLength)
                {
                    bad++;
                    continue;
                }
                var key = new ResourceKey(type, group, ((ulong)high << 32) | low);
                entries[n++] = new IndexEntry(key, offset, size, memSize, compression);
            }
        }
        catch (EndOfStreamException)
        {
            return PackageIndex.Fail(PackageStatus.Corrupt, "pkg.err.index_cut", null, major, minor);
        }

        if (n != entries.Length)
            Array.Resize(ref entries, n);
        return new PackageIndex
        {
            Status = n == 0 && bad == 0 ? PackageStatus.Empty : PackageStatus.Ok,
            Major = major,
            Minor = minor,
            Entries = entries,
            BadEntries = bad,
            DeletedEntries = deleted,
        };
    }

    /// <summary>Read the stored (possibly compressed) bytes of a resource.</summary>
    public static byte[] ReadRaw(Stream s, in IndexEntry e)
    {
        if (e.FileSize > MaxResourceBytes)
            throw new InvalidDataException($"Resource is too large to compare ({e.FileSize:N0} bytes).");
        var buf = new byte[e.FileSize];
        if (ReadAtMost(s, e.Offset, buf) != buf.Length)
            throw new InvalidDataException("Resource data is cut short.");
        return buf;
    }

    /// <summary>Read and decompress a resource.</summary>
    public static byte[] ReadData(Stream s, in IndexEntry e) => Decompress(ReadRaw(s, e), e);

    public static byte[] Decompress(byte[] raw, in IndexEntry e)
    {
        switch (e.Compression)
        {
            case CompressionNone:
                return raw;
            case CompressionZlib:
            {
                if (e.MemSize > MaxResourceBytes)
                    throw new InvalidDataException("Resource is too large to decompress.");
                using var z = new ZLibStream(new MemoryStream(raw, writable: false), CompressionMode.Decompress);
                using var ms = new MemoryStream((int)Math.Max(e.MemSize, 16));
                z.CopyTo(ms);
                return ms.ToArray();
            }
            case CompressionInternal:
            case CompressionStreamable:
                return RefPack.Decompress(raw);
            default:
                throw new NotSupportedException($"Unknown compression type 0x{e.Compression:X4}.");
        }
    }

    private static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);

    private static int ReadAtMost(Stream s, long position, Span<byte> buffer)
    {
        s.Position = position;
        int total = 0;
        while (total < buffer.Length)
        {
            int r = s.Read(buffer[total..]);
            if (r == 0) break;
            total += r;
        }
        return total;
    }

    private ref struct SpanCursor
    {
        private readonly ReadOnlySpan<byte> _b;
        private int _p;
        public SpanCursor(ReadOnlySpan<byte> b) { _b = b; _p = 0; }

        public uint U32()
        {
            if (_p + 4 > _b.Length) throw new EndOfStreamException();
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(_b[_p..]);
            _p += 4;
            return v;
        }

        public ushort U16()
        {
            if (_p + 2 > _b.Length) throw new EndOfStreamException();
            ushort v = BinaryPrimitives.ReadUInt16LittleEndian(_b[_p..]);
            _p += 2;
            return v;
        }
    }
}
