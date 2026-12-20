using Mcd.Core;
using Mcd.Core.Game;
using Mcd.Core.Localization;
using Mcd.Core.Packages;
using Mcd.Core.Reporting;
using Mcd.Core.Scanning;

// mcd-cli - command-line front end for the scanning engine, used to test the engine
// on real Mods folders before the desktop app exists.

static int Usage()
{
    Console.WriteLine("""
        Sims 4 Mod Conflict Detector - command line

          mcd-cli scan [--mods <folder>] [--game <folder>] [--no-game] [--no-cache]
                       [--no-duplicates] [--all] [--report <file.txt>]
          mcd-cli check <file|folder|zip>... [--mods <folder>] [--game <folder>] [--no-game]
                                              check files against your Mods folder
          mcd-cli inspect <file.package>      list the resources in one package
          mcd-cli where                       show the detected Mods and game folders
          mcd-cli check-game [<game folder>]  read every game package and list any that fail

        Without --mods, the Mods folder is detected automatically.
        --lang en|es|fr|ru|zh-CN|zh-TW sets the report language.
        --all includes Info items (harmless identical resources, game overrides).
        """);
    return 2;
}

// --lang <code> (anywhere) picks the report language; default: the Windows display language.
{
    var list = args.ToList();
    int li = list.FindIndex(a => a.Equals("--lang", StringComparison.OrdinalIgnoreCase));
    string lang = Loc.BestMatch(System.Globalization.CultureInfo.CurrentUICulture);
    if (li >= 0 && li + 1 < list.Count) { lang = list[li + 1]; list.RemoveRange(li, 2); }
    Loc.SetLanguage(lang);
    args = list.ToArray();
}

if (args.Length == 0) return Usage();

try
{
    switch (args[0].ToLowerInvariant())
    {
        case "scan": return Scan(args[1..]);
        case "check" when args.Length >= 2: return Check(args[1..]);
        case "inspect" when args.Length >= 2: return Inspect(args[1]);
        case "where": return Where();
        case "check-game": return CheckGame(args.Length > 1 ? args[1] : null);
        default: return Usage();
    }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    Console.Error.WriteLine(ex);
    return 1;
}

static int Where()
{
    Console.WriteLine($"Mods folder: {FolderScanner.DetectModsFolder() ?? "(not found)"}");
    Console.WriteLine($"Game folder: {GameLocator.Detect() ?? "(not found)"}");
    Console.WriteLine($"Data folder: {AppPaths.DataDir}");
    return 0;
}

static int Scan(string[] a)
{
    string? mods = null, game = null, report = null;
    bool noGame = false, noCache = false, noDup = false, all = false;
    for (int i = 0; i < a.Length; i++)
    {
        switch (a[i])
        {
            case "--mods" when i + 1 < a.Length: mods = a[++i]; break;
            case "--game" when i + 1 < a.Length: game = a[++i]; break;
            case "--report" when i + 1 < a.Length: report = a[++i]; break;
            case "--no-game": noGame = true; break;
            case "--no-cache": noCache = true; break;
            case "--no-duplicates": noDup = true; break;
            case "--all": all = true; break;
            default: Console.Error.WriteLine($"Unknown option: {a[i]}"); return Usage();
        }
    }

    mods ??= FolderScanner.DetectModsFolder();
    if (mods is null)
    {
        Console.Error.WriteLine("Couldn't find your Mods folder. Pass it with --mods \"C:\\...\\The Sims 4\\Mods\".");
        return 1;
    }

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

    string lastStage = "";
    var progress = new SyncProgress<ScanProgress>(p =>
    {
        if (p.Stage != lastStage) { Console.Error.WriteLine(); lastStage = p.Stage; }
        var counter = p.Total > 0 ? $" {p.Done:N0}/{p.Total:N0}" : "";
        var line = $"\r{p.StageText}{counter}";
        Console.Error.Write(line.PadRight(79));
    });

    var options = new ScanOptions
    {
        ModsFolder = mods,
        GameFolder = game,
        IncludeGame = !noGame,
        UseCache = !noCache,
        FindDuplicates = !noDup,
    };
    var result = Scanner.Run(options, progress, cts.Token);
    Console.Error.WriteLine();
    Console.Error.WriteLine();

    var text = TextReport.Build(result, all ? Severity.Info : Severity.Low);
    Console.WriteLine(text);
    if (report is not null)
    {
        File.WriteAllText(report, TextReport.Build(result, Severity.Info, int.MaxValue));
        Console.Error.WriteLine($"Full report written to {Path.GetFullPath(report)}");
    }
    return 0;
}

static int Check(string[] a)
{
    string? mods = null, game = null;
    bool noGame = false;
    var paths = new List<string>();
    for (int i = 0; i < a.Length; i++)
    {
        switch (a[i])
        {
            case "--mods" when i + 1 < a.Length: mods = a[++i]; break;
            case "--game" when i + 1 < a.Length: game = a[++i]; break;
            case "--no-game": noGame = true; break;
            default:
                if (a[i].StartsWith("--")) { Console.Error.WriteLine($"Unknown option: {a[i]}"); return Usage(); }
                paths.Add(a[i]);
                break;
        }
    }
    mods ??= FolderScanner.DetectModsFolder();
    if (mods is null)
    {
        Console.Error.WriteLine("Couldn't find your Mods folder. Pass it with --mods \"C:\\...\\The Sims 4\\Mods\".");
        return 1;
    }

    var r = Mcd.Core.Check.FileCheck.Run(new Mcd.Core.Check.CheckOptions
    {
        ModsFolder = mods, Paths = paths, GameFolder = game, IncludeGame = !noGame,
    });
    Console.WriteLine(r.TitleText);
    Console.WriteLine(r.Text);
    foreach (var n in r.Notes) Console.WriteLine($"  ! {n}");
    Console.WriteLine();
    foreach (var f in r.Checked) Console.WriteLine($"  checked: {f.RelativePath}{(f.IsIncoming ? "" : "  (installed)")}");
    foreach (var f in r.Findings)
    {
        Console.WriteLine();
        Console.WriteLine($"[{TextReport.SeverityName(f.Severity)}] {f.Title}");
        Console.WriteLine($"    {f.Explanation}");
        if (f.Advice is { } adv) Console.WriteLine($"    > {adv}");
        foreach (var x in f.Files) Console.WriteLine($"      {(x.IsIncoming ? "*" : "-")} {x.RelativePath}");
    }
    return r.Verdict is Mcd.Core.Check.CheckVerdict.Clean or Mcd.Core.Check.CheckVerdict.Notes ? 0 : 3;
}

static int CheckGame(string? folder)
{
    folder ??= GameLocator.Detect();
    if (folder is null || !GameLocator.IsGameFolder(folder))
    {
        Console.Error.WriteLine("Game folder not found. Pass it: mcd-cli check-game \"F:\\The Sims 4\"");
        return 1;
    }
    var packages = GameIndex.GamePackages(folder).ToList();
    Console.WriteLine($"{folder}: {packages.Count} packages");
    var counts = new Dictionary<PackageStatus, int>();
    foreach (var p in packages)
    {
        var ix = DbpfReader.ReadIndex(p);
        counts[ix.Status] = counts.GetValueOrDefault(ix.Status) + 1;
        if (ix.Status is PackageStatus.Ok or PackageStatus.Empty) continue;
        string head = "";
        try
        {
            using var fs = File.OpenRead(p);
            var b = new byte[16];
            int n = fs.Read(b, 0, b.Length);
            head = Convert.ToHexString(b, 0, n);
        }
        catch (IOException ex) { head = ex.Message; }
        Console.WriteLine($"  {ix.Status,-12} {Path.GetRelativePath(folder, p)}  ({new FileInfo(p).Length:N0} bytes, starts {head})");
        Console.WriteLine($"               {ix.ErrorText}");
    }
    Console.WriteLine();
    foreach (var (status, n) in counts.OrderByDescending(c => c.Value))
        Console.WriteLine($"{status,-12} {n}");
    return 0;
}

static int Inspect(string path)
{
    var ix = DbpfReader.ReadIndex(path);
    Console.WriteLine($"{path}: {ix.Status}, format {ix.Major}.{ix.Minor}, {ix.Entries.Length:N0} resources" +
                      (ix.DeletedEntries > 0 ? $", {ix.DeletedEntries} deleted records" : "") +
                      (ix.BadEntries > 0 ? $", {ix.BadEntries} bad records" : ""));
    if (ix.Error is not null) Console.WriteLine($"  {ix.ErrorText}");
    if (!ix.IsUsable) return 1;

    using var fs = DbpfReader.OpenRead(path);
    foreach (var e in ix.Entries)
    {
        string desc;
        try
        {
            var data = DbpfReader.ReadData(fs, e);
            var d = ResourceTypes.Describe(e.Key, data.AsSpan(0, Math.Min(1024, data.Length)));
            desc = d.Name is null ? d.TypeName : $"{d.TypeName}: {d.Name}";
        }
        catch (Exception ex)
        {
            desc = $"{ResourceTypes.Describe(e.Key, ReadOnlySpan<byte>.Empty).TypeName} (unreadable: {ex.Message})";
        }
        Console.WriteLine($"  {e.Key}  {e.MemSize,10:N0} B  comp {e.Compression:X4}  {desc}");
    }
    return 0;
}

/// <summary>Progress that reports on the calling thread (no SynchronizationContext in a console app).</summary>
sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    private readonly object _lock = new();
    public void Report(T value) { lock (_lock) handler(value); }
}
