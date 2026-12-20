using System.IO.Compression;
using System.Text;
using Mcd.Core;
using Mcd.Core.Scanning;

namespace Mcd.Tests;

[Collection("DataDir")]
public sealed class ScanTests : IDisposable
{
    private readonly string _root;
    private readonly string _mods;

    public ScanTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "mcd-tests-" + Guid.NewGuid().ToString("N"));
        _mods = Path.Combine(_root, "The Sims 4", "Mods");
        Directory.CreateDirectory(_mods);
        Environment.SetEnvironmentVariable("MCD_DATA_DIR", Path.Combine(_root, "data"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string M(string rel) => Path.Combine(_mods, rel);

    private ScanResult Scan(bool cache = false) =>
        Scanner.Run(new ScanOptions { ModsFolder = _mods, IncludeGame = false, UseCache = cache });

    private static string Tuning(string name, string body) =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<I c=\"Trait\" i=\"trait\" m=\"traits.traits\" n=\"{name}\" s=\"1\">{body}</I>";

    [Fact]
    public void Identical_shared_resource_is_not_a_conflict()
    {
        new PackageBuilder().Add(0x220557DA, 1, "same text").Add(1, 10, "a-only").Save(M("a.package"));
        new PackageBuilder().Add(0x220557DA, 1, "same text", Pack.Zlib).Add(1, 20, "b-only").Add(1, 21, "b2").Save(M("b.package"));

        var r = Scan();
        Assert.DoesNotContain(r.Findings, f => f.Kind == FindingKind.ResourceConflict);
        Assert.Contains(r.Findings, f => f.Kind == FindingKind.IdenticalResources && f.Severity == Severity.Info);
    }

    [Fact]
    public void Different_tuning_is_a_high_conflict_with_its_name()
    {
        new PackageBuilder().Add(0xCB5FDDC7, 5, Tuning("trait_Ambitious", "<T n=\"a\">1</T>")).Add(1, 1, "x").Save(M("modA.package"));
        new PackageBuilder().Add(0xCB5FDDC7, 5, Tuning("trait_Ambitious", "<T n=\"a\">2</T>"), Pack.Zlib).Add(1, 2, "y").Save(M("modB.package"));

        var r = Scan();
        var c = Assert.Single(r.Findings, f => f.Kind == FindingKind.ResourceConflict);
        Assert.Equal(Severity.High, c.Severity);
        Assert.Equal("trait_Ambitious", Assert.Single(c.Resources).Name);
        Assert.Equal(2, c.Files.Count);
    }

    [Fact]
    public void Merged_package_containing_an_original_is_reported_as_contained()
    {
        var small = new PackageBuilder().Add(1, 1, "one").Add(1, 2, "two").Add(1, 3, "three");
        small.Save(M("original.package"));
        new PackageBuilder().Add(1, 1, "one").Add(1, 2, "two").Add(1, 3, "three").Add(1, 4, "other mod")
            .Add(1, 5, "other mod 2").Save(M("merged.package"));

        var r = Scan();
        var f = Assert.Single(r.Findings, x => x.Kind == FindingKind.ContainedCopy);
        Assert.Contains("original.package", f.Title);
        Assert.DoesNotContain(r.Findings, x => x.Kind == FindingKind.ResourceConflict);
    }

    [Fact]
    public void Two_versions_of_a_mod_are_recognised()
    {
        new PackageBuilder().Add(1, 1, "v1").Add(1, 2, "same").Add(1, 3, "same3").Add(1, 4, "same4").Save(M("Mod v1.package"));
        new PackageBuilder().Add(1, 1, "v2").Add(1, 2, "same").Add(1, 3, "same3").Add(1, 4, "same4").Save(M("Mod v2.package"));

        var r = Scan();
        var f = Assert.Single(r.Findings, x => x.Kind == FindingKind.TwoVersions);
        Assert.Equal(Severity.High, f.Severity);
    }

    [Fact]
    public void Byte_identical_files_are_duplicates_and_not_conflicts()
    {
        var b = new PackageBuilder().Add(1, 1, "data").Add(1, 2, "more");
        b.Save(M("cc.package"));
        b.Save(M(Path.Combine("Old", "cc.package")));

        var r = Scan();
        var d = Assert.Single(r.Findings, x => x.Kind == FindingKind.DuplicateFile);
        Assert.Equal(2, d.Files.Count);
        Assert.Equal("cc.package", d.Files[0].RelativePath); // shallowest copy is kept
        Assert.DoesNotContain(r.Findings, x => x.Kind is FindingKind.ContainedCopy or FindingKind.IdenticalResources);
    }

    [Fact]
    public void Scripts_with_different_code_for_one_module_conflict()
    {
        WriteScript(M("lib_old.ts4script"), ("sharedlib/core.pyc", "old"), ("modx/main.pyc", "x"));
        WriteScript(M("lib_new.ts4script"), ("sharedlib/core.pyc", "new"), ("mody/main.pyc", "y"));

        var r = Scan();
        var f = Assert.Single(r.Findings, x => x.Kind == FindingKind.ScriptConflict);
        Assert.Contains(f.Resources, res => res.Name == "sharedlib/core");
    }

    [Fact]
    public void Deep_scripts_and_archives_and_damaged_files_are_flagged()
    {
        WriteScript(M(Path.Combine("a", "b", "deep.ts4script")), ("deep/x.pyc", "1"));
        File.WriteAllText(M("download.zip"), "PK not really");
        File.WriteAllText(M("broken.package"), "DBPF");

        var r = Scan();
        Assert.Contains(r.Findings, f => f.Kind == FindingKind.WontLoad && f.Files[0].Name == "deep.ts4script");
        Assert.Contains(r.Findings, f => f.Kind == FindingKind.NeedsExtracting);
        Assert.Contains(r.Findings, f => f.Kind == FindingKind.Damaged && f.Files[0].Name == "broken.package");
    }

    [Fact]
    public void Options_ini_with_mods_off_is_reported()
    {
        File.WriteAllText(Path.Combine(_root, "The Sims 4", "Options.ini"), "[options]\nmodsdisabled = 1\nscriptmodsenabled = 0\n");
        WriteScript(M("s.ts4script"), ("s/x.pyc", "1"));
        var r = Scan();
        Assert.Equal(2, r.Findings.Count(f => f.Kind == FindingKind.Setting && f.Severity == Severity.High));
    }

    [Fact]
    public void Second_scan_uses_the_cache()
    {
        new PackageBuilder().Add(1, 1, "a").Save(M("a.package"));
        new PackageBuilder().Add(1, 2, "b").Save(M("b.package"));
        Assert.Equal(0, Scan(cache: true).Summary.CachedPackages);
        var second = Scan(cache: true);
        Assert.Equal(2, second.Summary.CachedPackages);
        Assert.All(second.Files.Where(f => f.Kind == FileKind.Package), f => Assert.True(f.Package!.IsUsable));
    }

    private static void WriteScript(string path, params (string Name, string Content)[] modules)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in modules)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(Encoding.UTF8.GetBytes(content));
        }
    }
}
