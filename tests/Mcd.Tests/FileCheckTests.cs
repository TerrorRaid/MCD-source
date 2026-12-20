using System.IO.Compression;
using Mcd.Core;
using Mcd.Core.Check;

namespace Mcd.Tests;

[Collection("DataDir")]
public sealed class FileCheckTests : IDisposable
{
    private readonly string _root;
    private readonly string _mods;
    private readonly string _downloads;

    public FileCheckTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "mcd-check-" + Guid.NewGuid().ToString("N"));
        _mods = Path.Combine(_root, "The Sims 4", "Mods");
        _downloads = Path.Combine(_root, "Downloads");
        Directory.CreateDirectory(_mods);
        Directory.CreateDirectory(_downloads);
        Environment.SetEnvironmentVariable("MCD_DATA_DIR", Path.Combine(_root, "data"));

        // An installed Mods folder: two unrelated mods that conflict with each other.
        new PackageBuilder().Add(1, 1, "hair").Add(1, 2, "hair2").Add(1, 3, "hair3").Add(1, 4, "hair4").Save(M("Hair.package"));
        new PackageBuilder().Add(Trait, 5, T("1")).Add(1, 6, "x").Save(M(@"Gameplay\TraitA.package"));
        new PackageBuilder().Add(Trait, 5, T("2")).Add(1, 7, "y").Save(M(@"Gameplay\TraitB.package"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string M(string rel) => Path.Combine(_mods, rel.Replace('\\', Path.DirectorySeparatorChar));
    private string D(string rel) => Path.Combine(_downloads, rel);

    private const uint Trait = 0xCB5FDDC7;   // tuning: a high-severity conflict when it differs

    private static string T(string value) =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<I c=\"Trait\" i=\"trait\" m=\"traits.traits\" n=\"trait_Ambitious\" s=\"1\"><T n=\"a\">{value}</T></I>";

    private CheckResult Check(params string[] paths) =>
        FileCheck.Run(new CheckOptions { ModsFolder = _mods, Paths = paths, IncludeGame = false, UseCache = false });

    [Fact]
    public void New_file_without_conflicts_is_clean()
    {
        new PackageBuilder().Add(9, 1, "new").Add(9, 2, "new2").Save(D("NewMod.package"));
        var r = Check(D("NewMod.package"));
        Assert.Equal(CheckVerdict.Clean, r.Verdict);
        var f = Assert.Single(r.Checked);
        Assert.True(f.IsIncoming);
        // The conflict between the two installed mods has nothing to do with the new file.
        Assert.Empty(r.Findings);
        Assert.False(File.Exists(Path.Combine(_mods, "NewMod.package")));   // nothing is installed
    }

    [Fact]
    public void New_file_that_conflicts_names_the_installed_mod()
    {
        new PackageBuilder().Add(Trait, 5, T("3")).Add(9, 9, "z").Save(D("TraitC.package"));
        var r = Check(D("TraitC.package"));
        Assert.Equal(CheckVerdict.Conflicts, r.Verdict);
        Assert.Equal(2, r.ConflictingFiles);
        Assert.All(r.Findings.Where(f => f.Kind == FindingKind.ResourceConflict),
            f => Assert.Contains(f.Files, x => x.IsIncoming));
    }

    [Fact]
    public void Identical_copy_is_already_installed()
    {
        File.Copy(M("Hair.package"), D("Hair (1).package"));
        var r = Check(D("Hair (1).package"));
        Assert.Equal(CheckVerdict.AlreadyInstalled, r.Verdict);
        var dup = Assert.Single(r.Findings, f => f.Kind == FindingKind.DuplicateFile);
        Assert.False(dup.Files[0].IsIncoming);            // the installed copy is the one to keep
    }

    [Fact]
    public void Newer_version_is_recognised()
    {
        // Same mod, one resource changed (the engine needs at least 3 shared resources to call it a version).
        new PackageBuilder().Add(1, 1, "hair v2").Add(1, 2, "hair2").Add(1, 3, "hair3").Add(1, 4, "hair4").Save(D("Hair.package"));
        var r = Check(D("Hair.package"));
        Assert.Equal(CheckVerdict.OtherVersion, r.Verdict);
        Assert.DoesNotContain(r.Findings, f => f.TitleText.Key == "f.same_name.title");   // already explained
    }

    [Fact]
    public void Zip_downloads_are_opened()
    {
        var src = D("pack");
        Directory.CreateDirectory(Path.Combine(src, "MyMod"));
        new PackageBuilder().Add(Trait, 5, T("4")).Add(9, 10, "d2").Save(Path.Combine(src, "MyMod", "TraitD.package"));
        File.WriteAllText(Path.Combine(src, "MyMod", "readme.txt"), "hi");
        ZipFile.CreateFromDirectory(src, D("MyMod.zip"));

        var r = Check(D("MyMod.zip"));
        var f = Assert.Single(r.Checked);
        Assert.Equal(D("MyMod.zip"), f.OriginPath);
        Assert.Contains("TraitD.package", f.RelativePath);
        Assert.Equal(CheckVerdict.Conflicts, r.Verdict);
    }

    [Fact]
    public void Installed_file_is_checked_against_the_rest()
    {
        var r = Check(M(@"Gameplay\TraitA.package"));
        Assert.True(r.AllInstalled);
        Assert.Equal(CheckVerdict.Conflicts, r.Verdict);
        Assert.Equal(1, r.ConflictingFiles);
    }

    [Fact]
    public void Non_mod_files_are_noted_not_checked()
    {
        File.WriteAllText(D("notes.txt"), "x");
        var r = Check(D("notes.txt"), D("missing.package"));
        Assert.Equal(CheckVerdict.NothingToCheck, r.Verdict);
        Assert.Equal(2, r.Notes.Count);
    }
}
