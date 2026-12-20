using System.Text;
using Mcd.Core;
using Mcd.Core.Packages;

namespace Mcd.Tests;

[Collection("DataDir")]
public sealed class PackageContentsTests : IDisposable
{
    private readonly string _root;
    private readonly string _mods;

    public PackageContentsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "mcd-pv-" + Guid.NewGuid().ToString("N"));
        _mods = Path.Combine(_root, "Mods");
        Directory.CreateDirectory(_mods);
        Environment.SetEnvironmentVariable("MCD_DATA_DIR", Path.Combine(_root, "data"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private const string Tuning =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<I c=\"Trait\" i=\"trait\" m=\"traits.traits\" n=\"trait_Lazy\" s=\"1\"></I>";

    private static byte[] StringTable(params (uint Key, string Text)[] items)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("STBL"u8.ToArray());
        w.Write((ushort)5);
        w.Write((byte)0);
        w.Write((ulong)items.Length);
        w.Write((ushort)0);
        w.Write((uint)items.Sum(i => Encoding.UTF8.GetByteCount(i.Text) + 1));
        foreach (var (key, text) in items)
        {
            var b = Encoding.UTF8.GetBytes(text);
            w.Write(key);
            w.Write((byte)0);
            w.Write((ushort)b.Length);
            w.Write(b);
        }
        return ms.ToArray();
    }

    private static readonly byte[] Png =
    {
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52,
    };

    [Fact]
    public void Lists_resources_with_names_and_previews()
    {
        var path = new PackageBuilder()
            .Add(0xCB5FDDC7, 1, Tuning, Pack.Zlib)
            .Add(0x220557DA, 2, StringTable((0xABCD1234, "Lazy"), (0x11111111, "Hates exercise")))
            .Add(0x3C1AF1F2, 3, Png)
            .Add(0x12345678, 4, new byte[] { 1, 2, 3, 4, 5 })
            .Save(Path.Combine(_mods, "a.package"));

        var pc = PackageContents.Open(path);
        Assert.Equal(4, pc.Items.Count);

        var tuning = pc.Items[0];
        Assert.Equal("trait_Lazy", tuning.Name);
        Assert.Equal(ResourceClass.Tuning, tuning.Class);
        var p = pc.Preview(tuning);
        Assert.Equal(PreviewKind.Text, p.Kind);
        Assert.Contains("trait_Lazy", p.Text);

        var stbl = pc.Preview(pc.Items[1]);
        Assert.Equal(PreviewKind.Text, stbl.Kind);
        Assert.Contains("0xABCD1234  Lazy", stbl.Text);
        Assert.Contains("Hates exercise", stbl.Text);

        Assert.Equal(PreviewKind.Image, pc.Preview(pc.Items[2]).Kind);

        var hex = pc.Preview(pc.Items[3]);
        Assert.Equal(PreviewKind.Hex, hex.Kind);
        Assert.StartsWith("000000  01 02 03 04 05", hex.Text);
        Assert.EndsWith(".xml", PackageContents.ExportName(tuning, pc.ReadData(tuning)));
    }

    [Fact]
    public void Shows_what_other_mods_share_and_conflict_on()
    {
        var a = new PackageBuilder().Add(0xCB5FDDC7, 1, Tuning.Replace("></I>", "><T>1</T></I>")).Add(1, 2, "only a")
            .Save(Path.Combine(_mods, "a.package"));
        new PackageBuilder().Add(0xCB5FDDC7, 1, Tuning.Replace("></I>", "><T>2</T></I>")).Add(1, 3, "only b")
            .Save(Path.Combine(_mods, "b.package"));

        var scan = Scanner.Run(new ScanOptions { ModsFolder = _mods, IncludeGame = false, UseCache = false });
        var pc = PackageContents.Open(a);
        var shared = pc.SharedWith(scan);
        var key = pc.Items[0].Key;
        Assert.Equal("b.package", Assert.Single(shared[key]).Name);
        Assert.False(shared.ContainsKey(pc.Items[1].Key));
        Assert.Equal(Severity.High, pc.ConflictsIn(scan)[key]);
    }

    [Fact]
    public void Damaged_file_reports_its_problem()
    {
        var path = Path.Combine(_mods, "bad.package");
        File.WriteAllText(path, "not a package at all");
        var pc = PackageContents.Open(path);
        Assert.False(pc.Index.IsUsable);
        Assert.Empty(pc.Items);
    }
}
