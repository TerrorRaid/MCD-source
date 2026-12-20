using System.Collections.Concurrent;
using System.Security.Cryptography;
using Mcd.Core.Game;
using Mcd.Core.Localization;
using Mcd.Core.Packages;
using Mcd.Core.Scanning;

namespace Mcd.Core.Analysis;

internal readonly record struct Occurrence(int FileId, int EntryIndex);

internal sealed record ContentInfo(string Hash, byte[]? Preview);

/// <summary>
/// Compares resources between packages. Two files sharing a Type/Group/Instance is
/// only a problem when the contents differ, so every shared resource is read and
/// hashed (after decompression) before anything is reported.
/// </summary>
public static class ConflictAnalyzer
{
    /// <summary>Containment threshold: share of the smaller package's resources that must be shared.</summary>
    internal const double SameModThreshold = 0.9;
    /// <summary>Resources shared by more files than this are reported once instead of pair by pair.</summary>
    internal const int MaxPairwiseFiles = 64;
    private const int PreviewBytes = 1024;

    public static List<Finding> AnalyzePackages(
        IReadOnlyList<ModFile> files,
        IReadOnlyDictionary<ResourceKey, GameResource>? game,
        IProgress<ScanProgress>? progress,
        CancellationToken ct,
        int parallelism,
        Func<ModFile, bool>? focus = null)
    {
        var findings = new List<Finding>();
        var participants = files.Where(IsPackageParticipant).ToList();

        // 1. Map every resource key to the files containing it.
        var first = new Dictionary<ResourceKey, Occurrence>();
        var multi = new Dictionary<ResourceKey, List<Occurrence>>();
        foreach (var f in participants)
        {
            var entries = f.Package!.Entries;
            for (int i = 0; i < entries.Length; i++)
            {
                var key = entries[i].Key;
                var occ = new Occurrence(f.Id, i);
                if (first.TryAdd(key, occ)) continue;
                var f0 = first[key];
                if (multi.TryGetValue(key, out var list))
                {
                    if (list[^1].FileId != f.Id) list.Add(occ);
                }
                else if (f0.FileId != f.Id)
                {
                    multi[key] = new List<Occurrence> { f0, occ };
                }
            }
        }

        // Single-file check: only resources the checked files take part in matter.
        if (focus is not null)
            foreach (var key in multi.Where(kv => !kv.Value.Any(o => focus(files[o.FileId]))).Select(kv => kv.Key).ToList())
                multi.Remove(key);

        // 2. Read + hash the contents of every shared resource.
        var content = HashSharedResources(files, multi, progress, ct, parallelism);

        // 3. Pair up files that share resources.
        var pairs = new Dictionary<(int A, int B), PairStats>();
        foreach (var (key, occs) in multi)
        {
            ct.ThrowIfCancellationRequested();
            if (occs.Count > MaxPairwiseFiles)
            {
                findings.Add(WidelyShared(files, key, occs, content, game));
                continue;
            }
            for (int i = 0; i < occs.Count; i++)
            for (int j = i + 1; j < occs.Count; j++)
            {
                var (a, b) = occs[i].FileId < occs[j].FileId ? (occs[i], occs[j]) : (occs[j], occs[i]);
                if (!pairs.TryGetValue((a.FileId, b.FileId), out var st))
                    pairs[(a.FileId, b.FileId)] = st = new PairStats();
                if (content[a].Hash == content[b].Hash) st.Identical++;
                else st.Different.Add((key, a, b));
            }
        }

        foreach (var ((ia, ib), st) in pairs)
            findings.Add(PairFinding(files[ia], files[ib], st, content, game));

        // 4. Game overrides, one finding per mod file.
        if (game is not null)
        {
            var perFile = new Dictionary<int, List<ResourceKey>>();
            foreach (var key in game.Keys)
            {
                IEnumerable<Occurrence> occs = multi.TryGetValue(key, out var l) ? l
                    : first.TryGetValue(key, out var o) ? new[] { o } : Array.Empty<Occurrence>();
                foreach (var occ in occs)
                {
                    if (focus is not null && !focus(files[occ.FileId])) continue;
                    if (!perFile.TryGetValue(occ.FileId, out var keys)) perFile[occ.FileId] = keys = new List<ResourceKey>();
                    keys.Add(key);
                }
            }
            foreach (var (fileId, keys) in perFile)
                findings.Add(GameOverride(files[fileId], keys, content, game));
        }

        return findings;
    }

    internal static bool IsPackageParticipant(ModFile f) =>
        f.Kind == FileKind.Package && f.Package is { IsUsable: true } && f.Loads && f.DuplicateOf is null && !f.OnlineOnly;

    private sealed class PairStats
    {
        public int Identical;
        public readonly List<(ResourceKey Key, Occurrence A, Occurrence B)> Different = new();
    }

    private static ConcurrentDictionary<Occurrence, ContentInfo> HashSharedResources(
        IReadOnlyList<ModFile> files,
        Dictionary<ResourceKey, List<Occurrence>> multi,
        IProgress<ScanProgress>? progress,
        CancellationToken ct,
        int parallelism)
    {
        var byFile = new Dictionary<int, List<int>>();
        foreach (var occs in multi.Values)
            foreach (var o in occs)
            {
                if (!byFile.TryGetValue(o.FileId, out var l)) byFile[o.FileId] = l = new List<int>();
                l.Add(o.EntryIndex);
            }

        var result = new ConcurrentDictionary<Occurrence, ContentInfo>();
        int done = 0, total = byFile.Count;
        progress?.Report(new ScanProgress("stage.comparing", 0, total));

        Parallel.ForEach(byFile, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct }, kv =>
        {
            var file = files[kv.Key];
            var entries = file.Package!.Entries;
            var indexes = kv.Value;
            indexes.Sort((x, y) => entries[x].Offset.CompareTo(entries[y].Offset));
            FileStream? fs = null;
            try
            {
                fs = DbpfReader.OpenRead(file.FullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // File vanished or locked since indexing: give each resource a unique hash so it
                // shows up as "different" rather than silently "identical".
                foreach (var i in indexes)
                    result[new Occurrence(kv.Key, i)] = new ContentInfo($"UNREADABLE:{kv.Key}:{i}", null);
            }

            if (fs is not null)
            {
                using (fs)
                {
                    foreach (var i in indexes)
                        result[new Occurrence(kv.Key, i)] = HashOne(fs, entries[i]);
                }
            }

            int d = Interlocked.Increment(ref done);
            if (d % 50 == 0 || d == total)
                progress?.Report(new ScanProgress("stage.comparing", d, total, file.Name));
        });
        return result;
    }

    internal static ContentInfo HashOne(Stream fs, in IndexEntry e)
    {
        byte[] raw;
        try
        {
            raw = DbpfReader.ReadRaw(fs, e);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return new ContentInfo($"UNREADABLE:{e.Key}:{e.Offset}", null);
        }

        bool wantPreview = NeedsPreview(e.Key.Type);
        try
        {
            var data = DbpfReader.Decompress(raw, e);
            byte[]? preview = wantPreview ? data.AsSpan(0, Math.Min(PreviewBytes, data.Length)).ToArray() : null;
            return new ContentInfo(Convert.ToHexString(SHA256.HashData(data)), preview);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
        {
            // Can't decompress: fall back to comparing the stored bytes. Byte-identical
            // stored data is still recognised as identical.
            return new ContentInfo($"RAW{e.Compression:X4}:{Convert.ToHexString(SHA256.HashData(raw))}", null);
        }
    }

    private static bool NeedsPreview(uint type)
    {
        var cls = ResourceTypes.ClassOf(type);
        return cls is ResourceClass.Unknown or ResourceClass.Tuning or ResourceClass.CasPart;
    }

    private static ConflictResource Describe(
        ResourceKey key, byte[]? preview, IReadOnlyDictionary<ResourceKey, GameResource>? game)
    {
        var d = ResourceTypes.Describe(key, preview ?? Array.Empty<byte>());
        GameResource? g = null;
        bool inGame = game is not null && game.TryGetValue(key, out g);
        return new ConflictResource(key, d.TypeText, d.Name, ResourceTypes.SeverityOf(d.Class), inGame, g?.Package);
    }

    private static Finding PairFinding(
        ModFile a, ModFile b, PairStats st,
        ConcurrentDictionary<Occurrence, ContentInfo> content,
        IReadOnlyDictionary<ResourceKey, GameResource>? game)
    {
        int shared = st.Identical + st.Different.Count;
        var (smaller, larger) = a.ResourceCount <= b.ResourceCount ? (a, b) : (b, a);
        int small = Math.Max(1, smaller.ResourceCount);
        double coverage = (double)shared / small;
        var resources = st.Different
            .Select(x => Describe(x.Key, content[x.A].Preview ?? content[x.B].Preview, game))
            .OrderByDescending(r => r.Severity).ThenBy(r => r.TypeText.Key).ThenBy(r => r.Name)
            .ToList();

        var A = ("a", (object?)a.Name);
        var B = ("b", (object?)b.Name);
        Finding f;
        if (st.Different.Count == 0 && coverage >= SameModThreshold)
        {
            bool same = smaller.ResourceCount == larger.ResourceCount;
            var S = ("small", (object?)smaller.Name);
            var L = ("large", (object?)larger.Name);
            f = new Finding
            {
                Kind = FindingKind.ContainedCopy,
                Severity = Severity.Medium,
                TitleText = same ? LocText.Of("f.same_content.title", A, B) : LocText.Of("f.contained.title", S, L),
                ExplanationText = same ? LocText.Of("f.same_content.text") : LocText.Plural("f.contained.text", shared, S, L),
                AdviceText = same ? LocText.Of("f.same_content.advice") : LocText.Of("f.contained.advice", S, L),
            };
        }
        else if (st.Different.Count > 0 && smaller.ResourceCount >= 3 && coverage >= SameModThreshold)
        {
            f = new Finding
            {
                Kind = FindingKind.TwoVersions,
                Severity = Severity.High,
                TitleText = LocText.Of("f.two_versions.title", A, B),
                ExplanationText = LocText.Plural("f.two_versions.text", shared, ("coverage", coverage), ("different", st.Different.Count)),
                AdviceText = LocText.Of("f.two_versions.advice"),
            };
        }
        else if (st.Different.Count > 0)
        {
            var sev = resources.Max(r => r.Severity);
            bool anyGame = resources.Any(r => r.AlsoInGame);
            var extra = st.Identical > 0 ? LocText.Plural("f.conflict.identical_extra", st.Identical) : null;
            f = new Finding
            {
                Kind = FindingKind.ResourceConflict,
                Severity = sev,
                TitleText = st.Different.Count == 1
                    ? LocText.Of("f.conflict.title_one", A, B, ("type", resources[0].TypeText))
                    : LocText.Plural("f.conflict.title_many", st.Different.Count, A, B),
                ExplanationText = LocText.Of(anyGame ? "f.conflict.text_game" : "f.conflict.text", ("extra", extra)),
                AdviceText = LocText.Of(sev == Severity.High ? "f.conflict.advice_high" : "f.conflict.advice_minor"),
            };
        }
        else
        {
            f = new Finding
            {
                Kind = FindingKind.IdenticalResources,
                Severity = Severity.Info,
                TitleText = LocText.Plural("f.identical.title", st.Identical, A, B),
                ExplanationText = LocText.Of("f.identical.text"),
            };
        }

        f.Files.Add(a);
        f.Files.Add(b);
        f.Resources.AddRange(resources);
        return f;
    }

    private static Finding WidelyShared(
        IReadOnlyList<ModFile> files, ResourceKey key, List<Occurrence> occs,
        ConcurrentDictionary<Occurrence, ContentInfo> content,
        IReadOnlyDictionary<ResourceKey, GameResource>? game)
    {
        int variants = occs.Select(o => content[o].Hash).Distinct().Count();
        var preview = occs.Select(o => content[o].Preview).FirstOrDefault(p => p is not null);
        var res = Describe(key, preview, game);
        var f = new Finding
        {
            Kind = variants > 1 ? FindingKind.ResourceConflict : FindingKind.IdenticalResources,
            Severity = variants > 1 ? res.Severity : Severity.Info,
            TitleText = res.Name is null
                ? LocText.Plural("f.widely_shared.title", occs.Count, ("type", res.TypeText))
                : LocText.Plural("f.widely_shared.title_named", occs.Count, ("type", res.TypeText), ("name", res.Name)),
            ExplanationText = variants > 1
                ? LocText.Plural("f.widely_shared.text_variants", variants)
                : LocText.Of("f.widely_shared.text_identical"),
        };
        f.Files.AddRange(occs.Select(o => files[o.FileId]));
        f.Resources.Add(res);
        return f;
    }

    private static Finding GameOverride(
        ModFile file, List<ResourceKey> keys,
        ConcurrentDictionary<Occurrence, ContentInfo> content,
        IReadOnlyDictionary<ResourceKey, GameResource> game)
    {
        var entries = file.Package!.Entries;
        var previewByKey = new Dictionary<ResourceKey, byte[]?>();
        for (int i = 0; i < entries.Length; i++)
            if (content.TryGetValue(new Occurrence(file.Id, i), out var ci))
                previewByKey[entries[i].Key] = ci.Preview;

        var resources = keys
            .Select(k => Describe(k, previewByKey.GetValueOrDefault(k), game))
            .OrderByDescending(r => r.Severity).ThenBy(r => r.TypeText.Key)
            .ToList();
        bool tuning = resources.Any(r => r.Severity == Severity.High);
        var f = new Finding
        {
            Kind = FindingKind.GameOverride,
            Severity = Severity.Info,
            TitleText = LocText.Plural("f.override.title", keys.Count, ("file", file.Name)),
            ExplanationText = LocText.Of("f.override.text", ("extra", tuning ? LocText.Of("f.override.tuning_extra") : null)),
        };
        f.Files.Add(file);
        f.Resources.AddRange(resources);
        return f;
    }

    // ---------------------------------------------------------------- scripts

    public static List<Finding> AnalyzeScripts(IReadOnlyList<ModFile> files, Func<ModFile, bool>? focus = null)
    {
        var findings = new List<Finding>();
        var scripts = files.Where(f => f.Kind == FileKind.Script && f.Script is { Valid: true } && f.Loads
                                       && f.DuplicateOf is null && !f.OnlineOnly).ToList();

        var byModule = new Dictionary<string, List<(ModFile File, string Hash)>>(StringComparer.Ordinal);
        var moduleCount = new Dictionary<int, int>();
        foreach (var s in scripts)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (path, hash) in s.Script!.Modules)
            {
                var key = ScriptInspector.ModuleKey(path);
                if (key is null || !seen.Add(key)) continue;
                if (!byModule.TryGetValue(key, out var l)) byModule[key] = l = new();
                l.Add((s, hash));
            }
            moduleCount[s.Id] = seen.Count;
        }

        var pairs = new Dictionary<(int, int), (List<string> Same, List<string> Diff, ModFile A, ModFile B)>();
        foreach (var (module, list) in byModule)
        {
            if (list.Count < 2) continue;
            for (int i = 0; i < list.Count; i++)
            for (int j = i + 1; j < list.Count; j++)
            {
                var (x, y) = list[i].File.Id < list[j].File.Id ? (list[i], list[j]) : (list[j], list[i]);
                var k = (x.File.Id, y.File.Id);
                if (!pairs.TryGetValue(k, out var p))
                    pairs[k] = p = (new List<string>(), new List<string>(), x.File, y.File);
                (x.Hash == y.Hash ? p.Same : p.Diff).Add(module);
            }
        }

        foreach (var (_, p) in pairs)
        {
            if (focus is not null && !focus(p.A) && !focus(p.B)) continue;
            int shared = p.Same.Count + p.Diff.Count;
            int small = Math.Max(1, Math.Min(moduleCount[p.A.Id], moduleCount[p.B.Id]));
            double coverage = (double)shared / small;
            var A = ("a", (object?)p.A.Name);
            var B = ("b", (object?)p.B.Name);
            Finding f;
            if (p.Diff.Count > 0 && coverage >= SameModThreshold)
            {
                f = new Finding
                {
                    Kind = FindingKind.TwoVersions,
                    Severity = Severity.High,
                    TitleText = LocText.Of("f.script_versions.title", A, B),
                    ExplanationText = LocText.Plural("f.script_versions.text", shared, ("different", p.Diff.Count)),
                    AdviceText = LocText.Of("f.two_versions.advice"),
                };
            }
            else if (p.Diff.Count > 0)
            {
                f = new Finding
                {
                    Kind = FindingKind.ScriptConflict,
                    Severity = Severity.High,
                    TitleText = LocText.Of("f.script_conflict.title", A, B),
                    ExplanationText = LocText.Of("f.script_conflict.text"),
                    AdviceText = LocText.Of("f.script_conflict.advice"),
                };
            }
            else
            {
                f = new Finding
                {
                    Kind = FindingKind.ScriptSharedCode,
                    Severity = Severity.Low,
                    TitleText = LocText.Of("f.script_shared.title", A, B),
                    ExplanationText = LocText.Of("f.script_shared.text"),
                };
            }
            f.Files.Add(p.A);
            f.Files.Add(p.B);
            foreach (var m in p.Diff.OrderBy(x => x))
                f.Resources.Add(new ConflictResource(default, LocText.Of("rt.python_different"), m, Severity.High, false, null));
            foreach (var m in p.Same.OrderBy(x => x))
                f.Resources.Add(new ConflictResource(default, LocText.Of("rt.python_identical"), m, Severity.Info, false, null));
            findings.Add(f);
        }
        return findings;
    }

}
