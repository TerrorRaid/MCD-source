using System.Text;
using Mcd.Core.Packages;
using Mcd.Core.Scanning;

namespace Mcd.Tests;

public class PackageTests
{
    private static PackageIndex Read(byte[] bytes) => DbpfReader.ReadIndex(new MemoryStream(bytes));

    [Fact]
    public void Reads_index_records()
    {
        var bytes = new PackageBuilder()
            .Add(0x220557DA, 0x1122334455667788, "hello", group: 0x80000000)
            .Add(0x034AEECB, 42, "world", Pack.Zlib)
            .Build();
        var ix = Read(bytes);
        Assert.Equal(PackageStatus.Ok, ix.Status);
        Assert.Equal(2, ix.Entries.Length);
        Assert.Equal(new ResourceKey(0x220557DA, 0x80000000, 0x1122334455667788), ix.Entries[0].Key);
        Assert.Equal(DbpfReader.CompressionZlib, ix.Entries[1].Compression);
        Assert.Equal(5u, ix.Entries[1].MemSize);
    }

    [Fact]
    public void Reads_index_with_constant_type()
    {
        var b = new PackageBuilder { ConstantType = true }
            .Add(0x545AC67A, 1, "a").Add(0x545AC67A, 2, "b");
        var ix = Read(b.Build());
        Assert.Equal(2, ix.Entries.Length);
        Assert.All(ix.Entries, e => Assert.Equal(0x545AC67Au, e.Key.Type));
        Assert.Equal(2ul, ix.Entries[1].Key.Instance);
    }

    [Fact]
    public void Skips_deleted_records()
    {
        var ix = Read(new PackageBuilder().Add(1, 1, "keep").Add(1, 2, "gone", Pack.Deleted).Build());
        Assert.Single(ix.Entries);
        Assert.Equal(1, ix.DeletedEntries);
    }

    [Theory]
    [InlineData(Pack.None)]
    [InlineData(Pack.Zlib)]
    [InlineData(Pack.RefPack)]
    public void Decompresses_all_formats(Pack pack)
    {
        var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("The quick brown fox. ", 50)) + "xyz");
        var bytes = new PackageBuilder().Add(7, 7, data, pack).Build();
        using var ms = new MemoryStream(bytes);
        var ix = DbpfReader.ReadIndex(ms);
        Assert.Equal(data, DbpfReader.ReadData(ms, ix.Entries[0]));
    }

    [Fact]
    public void RefPack_back_reference()
    {
        // header, literal "ABCD", copy 3 bytes from 4 back, end.
        var src = new byte[] { 0x10, 0xFB, 0, 0, 7, 0xE0, (byte)'A', (byte)'B', (byte)'C', (byte)'D', 0x00, 0x03, 0xFC };
        Assert.Equal("ABCDABC", Encoding.ASCII.GetString(RefPack.Decompress(src)));
    }

    [Fact]
    public void Detects_bad_files()
    {
        Assert.Equal(PackageStatus.Corrupt, Read(Array.Empty<byte>()).Status);
        Assert.Equal(PackageStatus.NotAPackage, Read(Encoding.ASCII.GetBytes("PK\x03\x04 this is a zip")).Status);
        Assert.Equal(PackageStatus.WrongGame, Read(new PackageBuilder { Minor = 0 }.Add(1, 1, "x").Build()).Status);
        Assert.Equal(PackageStatus.Empty, Read(new PackageBuilder().Build()).Status);

        var good = new PackageBuilder().Add(1, 1, "x").Build();
        Assert.Equal(PackageStatus.Corrupt, Read(good[..(good.Length - 10)]).Status); // index cut off
    }

    [Fact]
    public void Drops_records_pointing_outside_the_file()
    {
        var bytes = new PackageBuilder().Add(1, 1, "abcdef").Build();
        // Patch the record's offset (after flags + type + group + hi + lo) to point far away.
        int indexPos = (int)BitConverter.ToUInt64(bytes, 0x40);
        BitConverter.GetBytes(0x7FFFFFF0u).CopyTo(bytes, indexPos + 4 + 16);
        var ix = Read(bytes);
        Assert.Equal(1, ix.BadEntries);
        Assert.Empty(ix.Entries);
    }

    [Fact]
    public void Reads_tuning_names()
    {
        var xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<I c=\"Trait\" i=\"trait\" m=\"traits.traits\" n=\"trait_Ambitious\" s=\"12345\">";
        var d = ResourceTypes.Describe(new ResourceKey(0xCB5FDDC7, 0, 12345), Encoding.UTF8.GetBytes(xml));
        Assert.Equal(ResourceClass.Tuning, d.Class);
        Assert.Equal("trait_Ambitious", d.Name);
        Assert.Equal("Tuning: trait", d.TypeName);
    }

    [Fact]
    public void Parses_resource_cfg_depth()
    {
        var lines = new[] { "Priority 500", "PackedFile *.package", "PackedFile *\\*.package", "PackedFile *\\*\\*\\*.package" };
        Assert.Equal(3, FolderScanner.ParseResourceCfgDepth(lines));
        Assert.Null(FolderScanner.ParseResourceCfgDepth(new[] { "Priority 500" }));
    }

    [Theory]
    [InlineData("a.package", FileKind.Package)]
    [InlineData("A.PACKAGE", FileKind.Package)]
    [InlineData("mod.ts4script", FileKind.Script)]
    [InlineData("mod.zip", FileKind.Archive)]
    [InlineData("a.package.disabled", FileKind.Disabled)]
    [InlineData("Resource.cfg", FileKind.Config)]
    [InlineData("readme.txt", FileKind.Other)]
    public void Classifies_files(string name, FileKind kind) => Assert.Equal(kind, FolderScanner.KindOf(name));
}
