using System.Collections.Concurrent;
using System.Diagnostics;
using Mcd.Core.Analysis;
using Mcd.Core.Game;
using Mcd.Core.Localization;
using Mcd.Core.Packages;
using Mcd.Core.Scanning;

namespace Mcd.Core;

/// <summary>Runs a complete scan: files, packages, scripts, duplicates, game files, conflicts.</summary>
public static class Scanner
{
    public static Task<ScanResult> RunAsync(ScanOptions options, IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => Run(options, progress, ct), ct);

    public static ScanResult Run(ScanOptions options, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        if (!Directory.Exists(options.ModsFolder))
            throw new DirectoryNotFoundException(Loc.T("err.mods_missing", ("path", options.ModsFolder)));
        int par = Math.Max(1, options.MaxParallelism);

        // 1. Files and settings.
        progress?.Report(new ScanProgress("stage.finding_files", 0, 0));
        var files = FolderScanner.ListFiles(options.ModsFolder, ct);
        foreach (var inc in options.Incoming)
        {
            var fi = new FileInfo(inc.FullPath);
            if (!fi.Exists) continue;
            files.Add(new ModFile
            {
                Id = files.Count,
                FullPath = fi.FullName,
                RelativePath = inc.DisplayPath,
                Kind = FolderScanner.KindOf(fi.Name),
                Size = fi.Length,
                LastWriteUtc = fi.LastWriteTimeUtc,
                Depth = 0,                       // checked as if placed directly in Mods
                IsIncoming = true,
                OriginPath = inc.OriginPath,
            });
        }
        var focus = options.Focus;
        var folder = FolderScanner.ReadFolderInfo(options.ModsFolder);
        HealthChecks.ApplyLoadRules(files, folder);
        Debug.Assert(files.Select((f, i) => f.Id == i).All(x => x));

        // 2. Package indexes (from the cache when unchanged).
        var cache = options.UseCache ? IndexCache.Load(AppPaths.CacheFile) : new IndexCache(null);
        var packages = files.Where(f => f.Kind == FileKind.Package).ToList();
        int done = 0, cached = 0;
        Parallel.ForEach(packages, new ParallelOptions { MaxDegreeOfParallelism = par, CancellationToken = ct }, f =>
        {
            if (f.OnlineOnly)
            {
                f.Package = PackageIndex.Fail(PackageStatus.Skipped, "pkg.err.online_only");
            }
            else if (cache.TryGet(f, out var ix, out var hash))
            {
                f.Package = ix;
                f.FullHash = hash;
                f.FromCache = true;
                Interlocked.Increment(ref cached);
            }
            else
            {
                f.Package = DbpfReader.ReadIndex(f.FullPath);
            }
            int d = Interlocked.Increment(ref done);
            if (d % 100 == 0 || d == packages.Count)
                progress?.Report(new ScanProgress("stage.reading_packages", d, packages.Count, f.Name));
        });

        // 3. Script mods.
        var scripts = files.Where(f => f.Kind == FileKind.Script && !f.OnlineOnly).ToList();
        done = 0;
        Parallel.ForEach(scripts, new ParallelOptions { MaxDegreeOfParallelism = par, CancellationToken = ct }, f =>
        {
            f.Script = ScriptInspector.Inspect(f.FullPath);
            int d = Interlocked.Increment(ref done);
            if (d % 20 == 0 || d == scripts.Count)
                progress?.Report(new ScanProgress("stage.reading_scripts", d, scripts.Count, f.Name));
        });

        var findings = new List<Finding>();
        findings.AddRange(HealthChecks.SettingFindings(folder, files));
        findings.AddRange(HealthChecks.FileFindings(files, folder));

        // 4. Byte-identical duplicates (extra copies are left out of the conflict check).
        if (options.FindDuplicates)
            findings.AddRange(Duplicates.Find(files, progress, ct, par, focus));

        // 5. Game files: only resources that mods also contain are kept.
        IReadOnlyDictionary<ResourceKey, GameResource>? game = null;
        string? gameFolder = null;
        IReadOnlyList<GamePackageFailure> gameFailures = Array.Empty<GamePackageFailure>();
        var summary = new ScanSummary();
        var warnings = new List<LocText>();
        if (options.IncludeGame)
        {
            gameFolder = options.GameFolder ?? GameLocator.Detect();
            if (gameFolder is null || !GameLocator.IsGameFolder(gameFolder))
            {
                warnings.Add(LocText.Of("warn.no_game"));
                gameFolder = null;
            }
            else
            {
                var wanted = new HashSet<ResourceKey>();
                foreach (var f in files.Where(m => ConflictAnalyzer.IsPackageParticipant(m) && (focus is null || focus(m))))
                    foreach (var e in f.Package!.Entries)
                        wanted.Add(e.Key);
                progress?.Report(new ScanProgress("stage.reading_game", 0, 0));
                var lookup = GameIndex.Lookup(gameFolder, wanted, progress, ct, par);
                game = lookup.Matches;
                summary.GamePackages = lookup.PackagesRead;
                summary.GameResourcesMatched = lookup.Matches.Count;
                gameFailures = lookup.Failures;
                if (lookup.PackagesFailed > 0)
                    warnings.Add(LocText.Plural("warn.game_unread", lookup.PackagesFailed,
                        ("total", lookup.PackagesRead + lookup.PackagesFailed)));
            }
        }

        // 6. Conflicts between packages and between scripts.
        findings.AddRange(ConflictAnalyzer.AnalyzePackages(files, game, progress, ct, par, focus));
        findings.AddRange(ConflictAnalyzer.AnalyzeScripts(files, focus));

        // 7. Remember package indexes for next time.
        if (options.UseCache)
        {
            foreach (var f in packages.Where(m => !m.IsIncoming)) cache.Put(f);
            cache.Prune(files, Path.GetFullPath(options.ModsFolder));
            try { cache.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add(LocText.Of("warn.cache_save", ("detail", ex.Message)));
            }
        }

        summary.TotalFiles = files.Count;
        summary.Packages = packages.Count;
        summary.Scripts = files.Count(f => f.Kind == FileKind.Script);
        summary.Disabled = files.Count(f => f.Kind == FileKind.Disabled);
        summary.OtherFiles = files.Count(f => f.Kind is FileKind.Other or FileKind.Config);
        summary.TotalResources = packages.Sum(f => (long)f.ResourceCount);
        summary.CachedPackages = cached;

        var ordered = findings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.Kind)
            .ThenBy(f => f.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        progress?.Report(new ScanProgress("stage.done", 1, 1));
        var result = new ScanResult
        {
            Options = options,
            Files = files,
            Findings = ordered,
            Summary = summary,
            GameFolder = gameFolder,
            GameVersion = folder.GameVersion,
            GameFailures = gameFailures,
            Elapsed = sw.Elapsed,
        };
        result.Warnings.AddRange(warnings);
        return result;
    }
}
