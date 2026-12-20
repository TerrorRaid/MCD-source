using System.Text.RegularExpressions;

namespace Mcd.Core.FiftyFifty;

/// <summary>Where a unit's files physically are during a 50/50.</summary>
public enum Bucket
{
    Mods,
    Untested,
    Faulty,     // "Tested - Faulty" (suspects and confirmed broken mods)
    Clear,      // "Tested - Clear"
    KeptAside,  // MCCC / Better Exceptions during Step One
}

/// <summary>
/// Files that are always moved together: one mod (a mod's own folder, or a package
/// with its script), or a category folder that can be opened up later.
/// </summary>
public sealed class TestUnit
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Folder (relative to Mods) this unit stands for, or "" for loose files.</summary>
    public string FolderPath { get; set; } = "";
    /// <summary>Paths relative to the Mods folder (kept identical in every bucket).</summary>
    public List<string> Files { get; set; } = new();
    /// <summary>A category folder of separate mods that may be opened up when it is the suspect.</summary>
    public bool Splittable { get; set; }
    /// <summary>MCCC / Better Exceptions: out in Step One, in for every later test.</summary>
    public bool IsHelper { get; set; }
    /// <summary>Contains a file the last scan flagged (used by "test flagged mods first").</summary>
    public bool Flagged { get; set; }
    public bool HasScript { get; set; }
    public Bucket Location { get; set; } = Bucket.Mods;

    public int FileCount => Files.Count;
    public override string ToString() => Name;
}

/// <summary>Builds and splits units, following the guide's rule: never separate files of the same mod.</summary>
public static partial class UnitBuilder
{
    /// <summary>Units for the top level of the Mods folder.</summary>
    public static List<TestUnit> BuildTopLevel(IEnumerable<string> relativeFiles) => Build(relativeFiles, "");

    /// <summary>Open a category folder: its subfolders and loose files become units of their own.</summary>
    public static List<TestUnit> Split(TestUnit folder) => Build(folder.Files, folder.FolderPath);

    /// <summary>Groups files below <paramref name="folder"/>: one unit per subfolder, loose files by mod name.</summary>
    public static List<TestUnit> Build(IEnumerable<string> relativeFiles, string folder)
    {
        var prefix = folder.Length == 0 ? "" : folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var bySub = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var loose = new List<string>();
        foreach (var f in relativeFiles)
        {
            var rest = f[prefix.Length..];
            int sep = rest.IndexOfAny(new[] { '\\', '/' });
            if (sep < 0) { loose.Add(f); continue; }
            var sub = prefix + rest[..sep];
            if (!bySub.TryGetValue(sub, out var l)) bySub[sub] = l = new List<string>();
            l.Add(f);
        }

        var units = new List<TestUnit>();
        foreach (var (sub, files) in bySub.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            // A folder with a .ts4script directly inside is one script mod (its own folder);
            // anything else is usually a category of separate mods that may be opened later.
            bool directScript = files.Any(f => IsScript(f) &&
                string.Equals(Path.GetDirectoryName(f), sub, StringComparison.OrdinalIgnoreCase));
            units.Add(new TestUnit
            {
                Id = "d:" + sub.ToLowerInvariant(),
                Name = sub,
                FolderPath = sub,
                Files = files,
                HasScript = files.Any(IsScript),
                Splittable = !directScript && files.Count > 1,
            });
        }

        foreach (var family in loose.GroupBy(FamilyOf, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var files = family.ToList();
            units.Add(new TestUnit
            {
                Id = "f:" + (prefix + family.Key).ToLowerInvariant(),
                Name = files.Count == 1 ? files[0] : $"{prefix}{family.Key}*",
                FolderPath = "",
                Files = files,
                HasScript = files.Any(IsScript),
                Splittable = false,
            });
        }

        foreach (var u in units)
            u.IsHelper = IsHelperFiles(u.Files);
        return units;
    }

    public static bool IsScript(string path) => path.EndsWith(".ts4script", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Loose files that belong to one mod: the same name with a different extension
    /// (package + script), and MCCC's "mc_*" modules.
    /// </summary>
    internal static string FamilyOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        if (name.StartsWith("mc_")) return "mc_";
        if (Normalize(name).Contains("betterexceptions")) return "betterexceptions";
        return name;
    }

    public static bool IsHelperFiles(IEnumerable<string> files) => files.Any(f =>
    {
        var n = Normalize(Path.GetFileNameWithoutExtension(f));
        return n == "mccmdcenter" || n.Contains("betterexceptions");
    });

    private static string Normalize(string s) => NonAlnum().Replace(s.ToLowerInvariant(), "");

    [GeneratedRegex("[^a-z0-9]")]
    private static partial Regex NonAlnum();

    /// <summary>Merge units the user linked (mods that depend on each other) into one unit.</summary>
    public static TestUnit Merge(IReadOnlyList<TestUnit> units)
    {
        return new TestUnit
        {
            Id = "m:" + string.Join("+", units.Select(u => u.Id).OrderBy(x => x, StringComparer.Ordinal)),
            Name = string.Join(" + ", units.Select(u => u.Name)),
            FolderPath = "",
            Files = units.SelectMany(u => u.Files).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            HasScript = units.Any(u => u.HasScript),
            Splittable = false,
            IsHelper = units.Any(u => u.IsHelper),
            Flagged = units.Any(u => u.Flagged),
        };
    }
}
