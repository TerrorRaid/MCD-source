using Mcd.Core.FiftyFifty;

namespace Mcd.Tests;

/// <summary>Shares the MCD_DATA_DIR environment variable with ScanTests, so they must not run in parallel.</summary>
[CollectionDefinition("DataDir", DisableParallelization = true)]
public sealed class DataDirCollection { }

/// <summary>
/// Runs complete 50/50 sessions on a fake Mods folder. The "game" looks at which
/// files are really in Mods at each test, so file moves are tested too.
/// </summary>
[Collection("DataDir")]
public sealed class FiftyFiftyTests : IDisposable
{
    private readonly string _root;
    private readonly string _mods;

    public FiftyFiftyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "mcd-ff-" + Guid.NewGuid().ToString("N"));
        _mods = Path.Combine(_root, "Documents", "Electronic Arts", "The Sims 4", "Mods");
        Directory.CreateDirectory(_mods);
        Environment.SetEnvironmentVariable("MCD_DATA_DIR", Path.Combine(_root, "data"));
        if (File.Exists(FiftyFiftySession.StateFile)) File.Delete(FiftyFiftySession.StateFile);

        // A realistic layout: category folders of CC, script mods in their own folders, loose files, MCCC.
        for (int i = 0; i < 40; i++) Touch($@"CC\Hair\hair{i}.package");
        for (int i = 0; i < 25; i++) Touch($@"CC\Clothes\Tops\top{i}.package");
        for (int i = 0; i < 10; i++) Touch($@"CC\Clothes\Shoes\shoe{i}.package");
        Touch(@"Gameplay\BetterBills\BetterBills.package");
        Touch(@"Gameplay\BetterBills\BetterBills.ts4script");
        Touch(@"Gameplay\MoreTraits\MoreTraits.package");
        Touch(@"Gameplay\MoreTraits\MoreTraits.ts4script");
        for (int i = 0; i < 12; i++) Touch($@"Build\sofa{i}.package");
        Touch("LooseMod.package");
        Touch("LooseMod.ts4script");
        Touch("OtherLoose.package");
        Touch(@"MCCC\mc_cmd_center.ts4script");
        Touch(@"MCCC\mc_cmd_center.package");
        Touch(@"MCCC\mc_woohoo.ts4script");
        File.WriteAllText(Path.Combine(_mods, "Resource.cfg"), "Priority 500");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private void Touch(string rel)
    {
        var p = Path.Combine(_mods, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, rel);
    }

    private List<string> ModFiles() => Directory.EnumerateFiles(_mods, "*", SearchOption.AllDirectories)
        .Where(f => f.EndsWith(".package") || f.EndsWith(".ts4script"))
        .Select(f => Path.GetRelativePath(_mods, f)).ToList();

    private bool InMods(string rel) => File.Exists(Path.Combine(_mods, rel));

    private FiftyFiftySession Run(Func<bool> errorNow, int limit = 300)
    {
        var units = UnitBuilder.BuildTopLevel(ModFiles());
        var s = FiftyFiftySession.Start(new StartOptions { ModsFolder = _mods, Units = units });
        Assert.Equal(FiftyStep.Step1, s.Step);
        Assert.Empty(ModFiles());                       // Step One: no mods at all, MCCC included
        int n = 0;
        while (!s.IsFinished)
        {
            Assert.True(++n < limit, "50/50 did not finish");
            if (s.Step != FiftyStep.Step1)
                Assert.True(InMods(@"MCCC\mc_cmd_center.ts4script"), "MCCC must stay in after Step One");
            s.Answer(errorNow());
        }
        return s;
    }

    [Fact]
    public void Groups_follow_the_guide()
    {
        var units = UnitBuilder.BuildTopLevel(ModFiles());
        var cc = Assert.Single(units, u => u.Name == "CC");
        Assert.True(cc.Splittable);
        var mccc = Assert.Single(units, u => u.Name == "MCCC");
        Assert.True(mccc.IsHelper);
        Assert.False(mccc.Splittable);
        var loose = Assert.Single(units, u => u.Files.Contains("LooseMod.package"));
        Assert.Contains("LooseMod.ts4script", loose.Files);   // package + script stay together

        // A category folder holding script mods in their own folders can be opened up;
        // each script mod's folder stays whole.
        var gameplay = Assert.Single(units, u => u.Name == "Gameplay");
        Assert.True(gameplay.Splittable);
        var bills = Assert.Single(UnitBuilder.Split(gameplay), u => u.Name == @"Gameplay\BetterBills");
        Assert.False(bills.Splittable);
        Assert.Equal(2, bills.FileCount);
        Assert.DoesNotContain(units, u => u.Files.Contains("Resource.cfg"));
    }

    [Fact]
    public void Finds_one_broken_file_deep_in_a_category_folder()
    {
        const string bad = @"CC\Clothes\Tops\top17.package";
        var s = Run(() => InMods(bad));
        Assert.Equal(FiftyStep.Done, s.Step);
        var broken = Assert.Single(s.Broken);
        Assert.Equal(new[] { bad }, broken.Files);
        // Step Six: everything else is back, the broken file waits in "Tested - Faulty".
        Assert.False(InMods(bad));
        Assert.Equal(ModFilesExpected() - 1, ModFiles().Count);
        Assert.True(File.Exists(Path.Combine(s.BucketPath(Bucket.Faulty), bad)));
    }

    [Fact]
    public void Keeps_script_mod_files_together()
    {
        var s = Run(() => InMods(@"Gameplay\BetterBills\BetterBills.ts4script"));
        var broken = Assert.Single(s.Broken);
        Assert.Contains(@"Gameplay\BetterBills\BetterBills.package", broken.Files);
        Assert.Contains(@"Gameplay\BetterBills\BetterBills.ts4script", broken.Files);
    }

    [Fact]
    public void Finds_two_broken_mods()
    {
        var s = Run(() => InMods(@"CC\Hair\hair3.package") || InMods("OtherLoose.package"));
        Assert.Equal(2, s.Broken.Count);
        Assert.Contains(s.Broken, u => u.Files.Contains(@"CC\Hair\hair3.package"));
        Assert.Contains(s.Broken, u => u.Files.Contains("OtherLoose.package"));
    }

    [Fact]
    public void Finds_mods_that_only_break_together()
    {
        var s = Run(() => InMods(@"CC\Hair\hair30.package") && InMods(@"Build\sofa2.package"));
        Assert.Empty(s.Broken);
        var combo = Assert.Single(s.Combos);
        Assert.Equal(2, combo.Count);
        Assert.Contains(combo, u => u.Files.SequenceEqual(new[] { @"CC\Hair\hair30.package" }));
        Assert.Contains(combo, u => u.Files.SequenceEqual(new[] { @"Build\sofa2.package" }));
    }

    [Fact]
    public void Stops_when_the_error_happens_without_mods()
    {
        var s = Run(() => true);
        Assert.Equal(FiftyStep.BaselineFailed, s.Step);
        s.StopAndRestore();
        Assert.Equal(ModFilesExpected(), ModFiles().Count);
        Assert.False(File.Exists(FiftyFiftySession.StateFile));
    }

    [Fact]
    public void Stop_puts_every_file_back_and_resume_works()
    {
        var units = UnitBuilder.BuildTopLevel(ModFiles());
        var before = ModFiles().OrderBy(x => x).ToList();
        var s = FiftyFiftySession.Start(new StartOptions { ModsFolder = _mods, Units = units });
        s.Answer(false);   // Step One: no error
        s.Answer(true);    // Step Two: error in the first half

        var resumed = FiftyFiftySession.LoadExisting();
        Assert.NotNull(resumed);
        Assert.Equal(s.Step, resumed!.Step);

        resumed.StopAndRestore();
        Assert.Equal(before, ModFiles().OrderBy(x => x).ToList());
        Assert.True(File.Exists(Path.Combine(_mods, "Resource.cfg")));
        Assert.False(Directory.Exists(FiftyFiftySession.DefaultWorkFolder(_mods)));
    }

    [Fact]
    public void Undo_moves_files_back()
    {
        var units = UnitBuilder.BuildTopLevel(ModFiles());
        var s = FiftyFiftySession.Start(new StartOptions { ModsFolder = _mods, Units = units });
        s.Answer(false);
        var inModsBefore = ModFiles().OrderBy(x => x).ToList();
        var step = s.Step;
        s.Answer(false);
        Assert.NotEqual(inModsBefore, ModFiles().OrderBy(x => x).ToList());
        s.Undo();
        Assert.Equal(step, s.Step);
        Assert.Equal(inModsBefore, ModFiles().OrderBy(x => x).ToList());
        s.StopAndRestore();
    }

    [Fact]
    public void Deletes_localthumbcache_before_each_test()
    {
        var cache = Path.Combine(Directory.GetParent(_mods)!.FullName, "localthumbcache.package");
        File.WriteAllText(cache, "x");
        var units = UnitBuilder.BuildTopLevel(ModFiles());
        var s = FiftyFiftySession.Start(new StartOptions { ModsFolder = _mods, Units = units });
        Assert.False(File.Exists(cache));
        File.WriteAllText(cache, "x");       // the game recreates it while testing
        s.Answer(false);
        Assert.False(File.Exists(cache));
        s.StopAndRestore();
    }

    [Fact]
    public void Notices_new_error_files()
    {
        var user = Directory.GetParent(_mods)!.FullName;
        var units = UnitBuilder.BuildTopLevel(ModFiles());
        var s = FiftyFiftySession.Start(new StartOptions { ModsFolder = _mods, Units = units });
        Assert.Empty(s.NewErrorFiles());
        File.WriteAllText(Path.Combine(user, "lastException_123.txt"), "boom");
        Assert.Single(s.NewErrorFiles());
        s.StopAndRestore();
    }

    private int ModFilesExpected() => 40 + 25 + 10 + 4 + 12 + 3 + 3;
}
