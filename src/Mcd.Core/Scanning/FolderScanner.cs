using System.Text.RegularExpressions;

namespace Mcd.Core.Scanning;

/// <summary>Facts about the Mods folder and the game's mod settings.</summary>
public sealed class FolderInfo
{
    public required string ModsFolder { get; init; }
    public string? UserFolder { get; init; }
    public bool ResourceCfgFound { get; init; }
    /// <summary>Deepest sub-folder level Resource.cfg lets the game load packages from.</summary>
    public int PackageMaxDepth { get; init; } = DefaultPackageDepth;
    /// <summary>Options.ini values; null when the file was not found or the key is missing.</summary>
    public bool? ModsEnabled { get; init; }
    public bool? ScriptModsEnabled { get; init; }
    public string? GameVersion { get; init; }

    public const int DefaultPackageDepth = 4;  // the default Resource.cfg goes "*\*\*\*\*.package"
    public const int ScriptMaxDepth = 1;       // script mods load from Mods or one folder below it
}

public static partial class FolderScanner
{
    private const int MaxFolderDepth = 32;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;

    public static List<ModFile> ListFiles(string modsFolder, CancellationToken ct = default)
    {
        var root = Path.GetFullPath(modsFolder);
        var files = new List<ModFile>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(root, root, 0, files, visited, ct);
        files.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
        // Ids follow the sorted order so results are stable between runs.
        for (int i = 0; i < files.Count; i++)
            files[i] = Clone(files[i], i);
        return files;
    }

    private static void Walk(string root, string dir, int depth, List<ModFile> files, HashSet<string> visited, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > MaxFolderDepth || !visited.Add(ResolveDir(dir)))
            return;

        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFiles(dir, "*", opts).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

        foreach (var path in entries)
        {
            FileInfo fi;
            try { fi = new FileInfo(path); _ = fi.Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var attrs = fi.Attributes;
            files.Add(new ModFile
            {
                Id = -1,
                FullPath = fi.FullName,
                RelativePath = Path.GetRelativePath(root, fi.FullName),
                Kind = KindOf(fi.Name),
                Size = fi.Length,
                LastWriteUtc = fi.LastWriteTimeUtc,
                Depth = depth,
                OnlineOnly = (attrs & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) != 0,
            });
        }

        IEnumerable<string> subdirs;
        try { subdirs = Directory.EnumerateDirectories(dir, "*", opts).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var sub in subdirs)
            Walk(root, sub, depth + 1, files, visited, ct);
    }

    /// <summary>Follow junctions/symlinks so the same folder is never walked twice.</summary>
    private static string ResolveDir(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            if (di.LinkTarget is not null && di.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                return Path.GetFullPath(target.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Path.GetFullPath(dir);
    }

    private static ModFile Clone(ModFile f, int id) => new()
    {
        Id = id,
        FullPath = f.FullPath,
        RelativePath = f.RelativePath,
        Kind = f.Kind,
        Size = f.Size,
        LastWriteUtc = f.LastWriteUtc,
        Depth = f.Depth,
        OnlineOnly = f.OnlineOnly,
    };

    public static FileKind KindOf(string fileName)
    {
        string n = fileName.ToLowerInvariant();
        if (n.EndsWith(".package")) return FileKind.Package;
        if (n.EndsWith(".ts4script")) return FileKind.Script;
        if (n.EndsWith(".zip") || n.EndsWith(".rar") || n.EndsWith(".7z")) return FileKind.Archive;
        if (n == "resource.cfg") return FileKind.Config;
        if (DisabledName().IsMatch(n)) return FileKind.Disabled;
        return FileKind.Other;
    }

    // "x.package.disabled", "x.ts4script.off", "x.package_" and similar.
    [GeneratedRegex(@"\.(package|ts4script)[._ ][a-z0-9_ ]*$|\.(package|ts4script)_$", RegexOptions.CultureInvariant)]
    private static partial Regex DisabledName();

    public static FolderInfo ReadFolderInfo(string modsFolder)
    {
        var mods = Path.GetFullPath(modsFolder);
        var user = Directory.GetParent(mods)?.FullName;

        var cfgPath = Path.Combine(mods, "Resource.cfg");
        bool cfgFound = File.Exists(cfgPath);
        int depth = FolderInfo.DefaultPackageDepth;
        if (cfgFound)
        {
            try { depth = ParseResourceCfgDepth(File.ReadAllLines(cfgPath)) ?? depth; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        bool? modsOn = null, scriptsOn = null;
        string? version = null;
        if (user is not null)
        {
            var ini = ReadOptionsIni(Path.Combine(user, "Options.ini"));
            if (ini.TryGetValue("modsdisabled", out var md)) modsOn = md.Trim() != "1";
            if (ini.TryGetValue("scriptmodsenabled", out var se)) scriptsOn = se.Trim() == "1";
            version = ReadGameVersion(Path.Combine(user, "GameVersion.txt"));
        }

        return new FolderInfo
        {
            ModsFolder = mods,
            UserFolder = user,
            ResourceCfgFound = cfgFound,
            PackageMaxDepth = depth,
            ModsEnabled = modsOn,
            ScriptModsEnabled = scriptsOn,
            GameVersion = version,
        };
    }

    /// <summary>Deepest "PackedFile *\*\...\*.package" pattern in Resource.cfg.</summary>
    public static int? ParseResourceCfgDepth(IEnumerable<string> lines)
    {
        int? max = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (!line.StartsWith("PackedFile", StringComparison.OrdinalIgnoreCase)) continue;
            var pattern = line["PackedFile".Length..].Trim();
            if (!pattern.EndsWith(".package", StringComparison.OrdinalIgnoreCase)) continue;
            int d = pattern.Count(c => c == '\\' || c == '/');
            max = max is null ? d : Math.Max(max.Value, d);
        }
        return max;
    }

    private static Dictionary<string, string> ReadOptionsIni(string path)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) d[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return d;
    }

    private static string? ReadGameVersion(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var text = System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 256));
            var m = VersionPattern().Match(text);
            return m.Success ? m.Value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"\d+\.\d+\.\d+\.\d+")]
    private static partial Regex VersionPattern();

    /// <summary>Find the Mods folder in Documents\Electronic Arts\&lt;localized "The Sims 4"&gt;.</summary>
    public static string? DetectModsFolder()
    {
        var docs = new List<string>();
        void Add(string? p) { if (!string.IsNullOrWhiteSpace(p) && !docs.Contains(p, StringComparer.OrdinalIgnoreCase)) docs.Add(p); }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)); // follows OneDrive redirection
        foreach (var env in new[] { "OneDriveConsumer", "OneDriveCommercial", "OneDrive" })
        {
            var od = Environment.GetEnvironmentVariable(env);
            if (od is not null) { Add(Path.Combine(od, "Documents")); Add(Path.Combine(od, "Dokumente")); }
        }
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents"));

        string? best = null;
        int bestScore = 0;
        foreach (var d in docs)
        {
            var ea = Path.Combine(d, "Electronic Arts");
            if (!Directory.Exists(ea)) continue;
            foreach (var game in SafeDirs(ea))
            {
                var mods = Path.Combine(game, "Mods");
                if (!Directory.Exists(mods)) continue;
                int score = 1;
                if (File.Exists(Path.Combine(game, "Options.ini"))) score += 2;
                if (File.Exists(Path.Combine(game, "GameVersion.txt"))) score += 2;
                if (Regex.IsMatch(Path.GetFileName(game), @"\b4\b")) score += 2;   // "The Sims 4", "Die Sims 4", ...
                if (Path.GetFileName(game).Equals("The Sims 4", StringComparison.OrdinalIgnoreCase)) score += 1;
                if (score > bestScore) { best = mods; bestScore = score; }
            }
        }
        return best;
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }
}
