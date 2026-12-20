using System.Security.Cryptography;
using Mcd.Core.Localization;
using Mcd.Core.Scanning;

namespace Mcd.Core.Analysis;

/// <summary>Byte-identical copies of the same file anywhere in the Mods folder.</summary>
public static class Duplicates
{
    public static List<Finding> Find(IReadOnlyList<ModFile> files, IProgress<ScanProgress>? progress, CancellationToken ct, int parallelism,
        Func<ModFile, bool>? focus = null)
    {
        // Only files that share a size can be identical, so only those are hashed.
        var candidates = files
            .Where(f => f.Kind is FileKind.Package or FileKind.Script && f.Size > 0 && !f.OnlineOnly)
            .GroupBy(f => f.Size)
            .Where(g => g.Count() > 1 && (focus is null || g.Any(focus)))
            .SelectMany(g => g)
            .ToList();

        int done = 0;
        Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct }, f =>
        {
            if (f.FullHash is null)
            {
                try
                {
                    using var fs = new FileStream(f.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                    f.FullHash = Convert.ToHexString(SHA256.HashData(fs));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    f.FullHash = null;
                }
            }
            int d = Interlocked.Increment(ref done);
            if (d % 25 == 0 || d == candidates.Count)
                progress?.Report(new ScanProgress("stage.duplicates", d, candidates.Count, f.Name));
        });

        var findings = new List<Finding>();
        foreach (var group in candidates.Where(f => f.FullHash is not null).GroupBy(f => (f.Size, f.FullHash)))
        {
            if (group.Count() < 2) continue;
            // Keep the copy the game is most likely to load: loadable, shallowest, then alphabetical.
            // An installed copy is always the one kept; a file being checked is the extra.
            var ordered = group.OrderBy(f => f.IsIncoming).ThenByDescending(f => f.Loads).ThenBy(f => f.Depth)
                .ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
            var keep = ordered[0];
            foreach (var extra in ordered.Skip(1))
                extra.DuplicateOf = keep;

            var finding = new Finding
            {
                Kind = FindingKind.DuplicateFile,
                Severity = Severity.Medium,
                TitleText = LocText.Plural("f.duplicate.title", ordered.Count, ("file", keep.Name)),
                ExplanationText = LocText.Of("f.duplicate.text"),
                AdviceText = LocText.Plural("f.duplicate.advice", ordered.Count - 1, ("path", keep.RelativePath)),
            };
            finding.Files.AddRange(ordered);
            findings.Add(finding);
        }
        return findings;
    }
}
