using System.Collections.Concurrent;
using Mcd.Core.Packages;

namespace Mcd.Core.Game;

/// <summary>Where a resource that mods also contain lives in the game files.</summary>
public sealed record GameResource(string Package, IndexEntry Entry);

/// <summary>A game package that could not be used, and why.</summary>
public sealed record GamePackageFailure(string Package, PackageStatus Status, Localization.LocText Reason, long Size);

public sealed class GameLookupResult
{
    public required IReadOnlyDictionary<ResourceKey, GameResource> Matches { get; init; }
    public int PackagesRead { get; init; }
    public int PackagesEmpty { get; init; }
    public IReadOnlyList<GamePackageFailure> Failures { get; init; } = Array.Empty<GamePackageFailure>();
    public int PackagesFailed => Failures.Count;
}

/// <summary>
/// Reads the indexes of the game's own packages and keeps only the resources that
/// also appear in mods. The game has millions of resources, so keeping only the
/// matches keeps memory use small; only package indexes are read, never the data.
/// </summary>
public static class GameIndex
{
    public static IEnumerable<string> GamePackages(string installDir)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(installDir, "*.package", opts)
            .Where(p => !p.Contains(@"\__Installer\", StringComparison.OrdinalIgnoreCase));
    }

    public static GameLookupResult Lookup(
        string installDir,
        IReadOnlySet<ResourceKey> wanted,
        IProgress<ScanProgress>? progress,
        CancellationToken ct,
        int parallelism)
    {
        var packages = GamePackages(installDir).ToList();
        // Delta (patch) packages replace older copies; read them first so they win.
        packages.Sort((a, b) =>
        {
            bool da = a.Contains(@"\Delta\", StringComparison.OrdinalIgnoreCase);
            bool db = b.Contains(@"\Delta\", StringComparison.OrdinalIgnoreCase);
            return da == db ? string.Compare(a, b, StringComparison.OrdinalIgnoreCase) : (da ? -1 : 1);
        });

        // key -> (rank of package in our order, resource). Lower rank wins.
        var ranked = new ConcurrentDictionary<ResourceKey, (int Rank, GameResource Res)>();
        int done = 0, empty = 0;
        var failures = new ConcurrentBag<GamePackageFailure>();
        var order = packages.Select((p, i) => (p, i)).ToList();

        Parallel.ForEach(order, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct }, item =>
        {
            var index = DbpfReader.ReadIndex(item.p);
            string rel = Path.GetRelativePath(installDir, item.p);
            if (index.Status == PackageStatus.Empty)
            {
                // EA ships some placeholder packages with no resources; that's not a problem.
                Interlocked.Increment(ref empty);
            }
            else if (!index.IsUsable)
            {
                long size = 0;
                try { size = new FileInfo(item.p).Length; } catch (IOException) { }
                failures.Add(new GamePackageFailure(rel, index.Status, index.ErrorText, size));
            }
            else
            {
                foreach (var e in index.Entries)
                {
                    if (!wanted.Contains(e.Key)) continue;
                    // Keep the copy from the earliest package in our order (Delta first).
                    var res = new GameResource(rel, e);
                    int rank = item.i;
                    ranked.AddOrUpdate(e.Key, (rank, res), (_, old) => rank < old.Rank ? (rank, res) : old);
                }
            }
            int d = Interlocked.Increment(ref done);
            if (d % 25 == 0 || d == order.Count)
                progress?.Report(new ScanProgress("stage.reading_game", d, order.Count, Path.GetFileName(item.p)));
        });

        var matches = ranked.ToDictionary(kv => kv.Key, kv => kv.Value.Res);
        return new GameLookupResult
        {
            Matches = matches,
            PackagesRead = done - failures.Count,
            PackagesEmpty = empty,
            Failures = failures.OrderBy(f => f.Package, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }
}
