using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Mcd.Core.Packages;

namespace Mcd.Tests;

public enum Pack { None, Zlib, RefPack, Deleted }

/// <summary>Writes small, valid DBPF 2.1 packages for tests.</summary>
public sealed class PackageBuilder
{
    private readonly List<(ResourceKey Key, byte[] Data, Pack Pack)> _items = new();
    public uint Major { get; set; } = 2;
    public uint Minor { get; set; } = 1;
    /// <summary>Write the type as a constant in the index header (flags bit 0) when all types match.</summary>
    public bool ConstantType { get; set; }

    public PackageBuilder Add(uint type, ulong instance, byte[] data, Pack pack = Pack.None, uint group = 0)
    {
        _items.Add((new ResourceKey(type, group, instance), data, pack));
        return this;
    }

    public PackageBuilder Add(uint type, ulong instance, string text, Pack pack = Pack.None, uint group = 0) =>
        Add(type, instance, Encoding.UTF8.GetBytes(text), pack, group);

    public byte[] Build()
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[96]);
        var records = new List<(ResourceKey Key, uint Offset, uint Size, uint Mem, ushort Comp)>();
        foreach (var (key, data, pack) in _items)
        {
            byte[] stored = pack switch
            {
                Pack.Zlib => Zlib(data),
                Pack.RefPack => RefPackLiteral(data),
                _ => data,
            };
            ushort comp = pack switch
            {
                Pack.Zlib => DbpfReader.CompressionZlib,
                Pack.RefPack => DbpfReader.CompressionInternal,
                Pack.Deleted => DbpfReader.CompressionDeleted,
                _ => DbpfReader.CompressionNone,
            };
            uint offset = (uint)ms.Position;
            ms.Write(stored);
            records.Add((key, offset, (uint)stored.Length, (uint)data.Length, comp));
        }

        uint indexPos = (uint)ms.Position;
        bool constType = ConstantType && records.Count > 0 && records.All(r => r.Key.Type == records[0].Key.Type);
        var w = new BinaryWriter(ms);
        w.Write(constType ? 1u : 0u);
        if (constType) w.Write(records[0].Key.Type);
        foreach (var r in records)
        {
            if (!constType) w.Write(r.Key.Type);
            w.Write(r.Key.Group);
            w.Write((uint)(r.Key.Instance >> 32));
            w.Write((uint)r.Key.Instance);
            w.Write(r.Offset);
            w.Write(r.Size | 0x80000000u);
            w.Write(r.Mem);
            w.Write(r.Comp);
            w.Write((ushort)1);
        }
        w.Flush();
        uint indexSize = (uint)(ms.Position - indexPos);

        var bytes = ms.ToArray();
        "DBPF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x04), Major);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x08), Minor);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x24), (uint)records.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x2C), indexSize);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0x40), indexPos);
        return bytes;
    }

    public string Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Build());
        return path;
    }

    public static byte[] Zlib(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data);
        return ms.ToArray();
    }

    /// <summary>A valid RefPack stream that uses only literal runs.</summary>
    public static byte[] RefPackLiteral(byte[] data)
    {
        var o = new List<byte> { 0x10, 0xFB, (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length };
        int p = 0;
        while (data.Length - p >= 4)
        {
            int run = Math.Min(112, (data.Length - p) / 4 * 4);
            o.Add((byte)(0xE0 | ((run - 4) >> 2)));
            o.AddRange(data.AsSpan(p, run).ToArray());
            p += run;
        }
        int rest = data.Length - p;
        o.Add((byte)(0xFC | rest));
        o.AddRange(data.AsSpan(p, rest).ToArray());
        return o.ToArray();
    }
}
