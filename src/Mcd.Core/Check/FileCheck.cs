using System.IO.Compression;
using Mcd.Core.Localization;
using Mcd.Core.Scanning;

namespace Mcd.Core.Check;

/// <summary>The headline answer of a single-file check, worst first.</summary>
public enum CheckVerdict
{
    NothingToCheck,
    Problem,           // the file itself is damaged, for another game, won't load...
    AlreadyInstalled,  // an identical copy is in Mods
    OtherVersion,      // another version of the same mod is in Mods
    Conflicts,         // changes the same things as other mods, in different ways
    Notes,             // nothing that breaks the game, but worth a look
    Clean,
}

public sealed class CheckOptions
{
    public required string ModsFolder { get; init; }
    /// <summary>Files, folders or .zip archives, inside or outside the Mods folder.</summary>
    public required IReadOnlyList<string> Paths { get; init; }
    public string? GameFolder { get; init; }
    public bool IncludeGame { get; init; } = true;
    public bool UseCache { get; init; } = true;
    public int MaxParallelism { get; init; } = Math.Max(1, Environment.ProcessorCount);
}

public sealed class CheckResult
{
    public required CheckVerdict Verdict { get; init; }
    /// <summary>The files that were checked (incoming ones and/or installed ones).</summary>
    public required IReadOnlyList<ModFile> Checked { get; init; }
    /// <summary>Only the findings that involve a checked file, worst first.</summary>
    public required IReadOnlyList<Finding> Findings { get; init; }
    /// <summary>Null when there was nothing to check.</summary>
    public ScanResult? Scan { get; init; }
    /// <summary>Things that were skipped (not a mod file, unreadable archive...).</summary>
    public List<LocText> Notes { get; } = new();
    /// <summary>Installed files that conflict with a checked file.</summary>
    public int ConflictingFiles { get; init; }

    public bool AllInstalled => Checked.Count > 0 && Checked.All(f => !f.IsIncoming);
    public LocText TitleText => Verdict == CheckVerdict.Conflicts
        ? LocText.Plural("check.v.conflicts.title", ConflictingFiles)
        : LocText.Of($"check.v.{VerdictKey}.title");
    public LocText Text => LocText.Of($"check.v.{VerdictKey}.text");

    private string VerdictKey => Verdict switch
    {
        CheckVerdict.NothingToCheck => "nothing",
        CheckVerdict.Problem => "problem",
        CheckVerdict.AlreadyInstalled => "installed",
        CheckVerdict.OtherVersion => "version",
        CheckVerdict.Conflicts => "conflicts",
        CheckVerdict.Notes => "notes",
        _ => "clean",
    };
}

/// <summary>
/// "Check a file": is a new download safe to add, or what is a single installed file
/// clashing with? The checked files are scanned together with the Mods folder, but only
/// problems that involve them are looked for, so it is much quicker than a full scan.
/// </summary>
public static class FileCheck
{
    /// <summary>Where .zip downloads are unpacked for checking; emptied at the start of every check.</summary>
    public static string TempRoot => Path.Combine(AppPaths.DataDir, "check");

    private const long MaxZipEntryBytes = 2L << 30;  // 2 GB: nothing in a mod archive is bigger

    public static Task<CheckResult> RunAsync(CheckOptions o, IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => Run(o, progress, ct), ct);

    public static CheckResult Run(CheckOptions o, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var mods = Path.TrimEndingDirectorySeparator(Path.GetFullPath(o.ModsFolder));
        if (!Directory.Exists(mods))
            throw new DirectoryNotFoundException(Loc.T("err.mods_missing", ("path", o.ModsFolder)));
        ClearTemp();

        var incoming = new List<IncomingFile>();
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var notes = new List<LocText>();

        foreach (var raw in o.Paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                notes.Add(LocText.Of("check.note.missing", ("path", raw)));
                continue;
            }

            if (Directory.Exists(full))
            {
                bool inside = IsUnder(full, mods);
                var parent = Path.GetDirectoryName(full) ?? full;
                foreach (var file in SafeEnumerate(full))
                {
                    if (inside) { if (IsModFile(file)) installed.Add(file); }
                    else AddOutside(file, parent, incoming, notes, picked: false);
                }
            }
            else if (File.Exists(full))
            {
                if (IsUnder(full, mods))
                {
                    if (IsModFile(full)) installed.Add(full);
                    else notes.Add(LocText.Of("check.note.not_mod", ("file", Path.GetFileName(full))));
                }
                else AddOutside(full, Path.GetDirectoryName(full) ?? full, incoming, notes, picked: true);
            }
            else notes.Add(LocText.Of("check.note.missing", ("path", raw)));
        }

        if (incoming.Count == 0 && installed.Count == 0)
        {
            var empty = new CheckResult
            {
                Verdict = CheckVerdict.NothingToCheck,
                Checked = Array.Empty<ModFile>(),
                Findings = Array.Empty<Finding>(),
            };
            empty.Notes.AddRange(notes);
            return empty;
        }

        bool IsChecked(ModFile f) => f.IsIncoming || installed.Contains(f.FullPath);
        var scan = Scanner.Run(new ScanOptions
        {
            ModsFolder = mods,
            GameFolder = o.GameFolder,
            IncludeGame = o.IncludeGame,
            UseCache = o.UseCache,
            MaxParallelism = o.MaxParallelism,
            Incoming = incoming,
            Focus = IsChecked,
        }, progress, ct);

        var checkedFiles = scan.Files.Where(IsChecked).ToList();
        var ids = checkedFiles.Select(f => f.Id).ToHashSet();
        var findings = scan.Findings
            .Where(x => x.Kind != FindingKind.Setting && x.Files.Any(f => ids.Contains(f.Id)))
            .ToList();
        findings.AddRange(SameNameFindings(scan.Files, checkedFiles, findings));
        findings = findings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.Kind)
            .ThenBy(f => f.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var conflicting = findings
            .Where(f => f.Kind is FindingKind.ResourceConflict or FindingKind.ScriptConflict && f.Severity >= Severity.Medium)
            .SelectMany(f => f.Files).Where(f => !ids.Contains(f.Id))
            .Select(f => f.Id).Distinct().Count();

        var result = new CheckResult
        {
            Verdict = VerdictFor(findings),
            Checked = checkedFiles,
            Findings = findings,
            Scan = scan,
            ConflictingFiles = conflicting,
        };
        result.Notes.AddRange(notes);
        result.Notes.AddRange(scan.Warnings);
        return result;
    }

    internal static CheckVerdict VerdictFor(IReadOnlyList<Finding> findings)
    {
        bool Any(Func<Finding, bool> p) => findings.Any(p);
        if (Any(f => f.Severity >= Severity.Medium && f.Kind is FindingKind.Damaged or FindingKind.WrongGame
                 or FindingKind.WontLoad or FindingKind.NeedsExtracting))
            return CheckVerdict.Problem;
        // A checked file has a byte-identical copy in Mods.
        if (Any(f => f.Kind == FindingKind.DuplicateFile))
            return CheckVerdict.AlreadyInstalled;
        if (Any(f => f.Kind is FindingKind.TwoVersions or FindingKind.ContainedCopy))
            return CheckVerdict.OtherVersion;
        if (Any(f => f.Kind is FindingKind.ResourceConflict or FindingKind.ScriptConflict && f.Severity >= Severity.Medium))
            return CheckVerdict.Conflicts;
        if (Any(f => f.Severity >= Severity.Low))
            return CheckVerdict.Notes;
        return CheckVerdict.Clean;
    }

    /// <summary>A new file named like an installed one would replace it when copied in.</summary>
    private static IEnumerable<Finding> SameNameFindings(IReadOnlyList<ModFile> all, IReadOnlyList<ModFile> checkedFiles, List<Finding> existing)
    {
        foreach (var f in checkedFiles.Where(f => f.IsIncoming && f.Kind is FileKind.Package or FileKind.Script && f.DuplicateOf is null))
        {
            var same = all.FirstOrDefault(x => !x.IsIncoming && string.Equals(x.Name, f.Name, StringComparison.OrdinalIgnoreCase));
            if (same is null) continue;
            // Already explained as "two versions of one mod".
            if (existing.Any(x => x.Kind is FindingKind.TwoVersions or FindingKind.ContainedCopy
                                  && x.Files.Contains(f) && x.Files.Contains(same)))
                continue;
            var finding = new Finding
            {
                Kind = FindingKind.Notice,
                Severity = Severity.Low,
                TitleText = LocText.Of("f.same_name.title", ("file", f.Name)),
                ExplanationText = LocText.Of("f.same_name.text", ("path", same.RelativePath)),
                AdviceText = LocText.Of("f.same_name.advice"),
            };
            finding.Files.Add(f);
            finding.Files.Add(same);
            yield return finding;
        }
    }

    // ------------------------------------------------------------------ incoming files

    private static void AddOutside(string file, string root, List<IncomingFile> incoming, List<LocText> notes, bool picked)
    {
        var name = Path.GetFileName(file);
        var display = Path.GetRelativePath(root, file);
        switch (FolderScanner.KindOf(name))
        {
            case FileKind.Package:
            case FileKind.Script:
                incoming.Add(new IncomingFile(file, display, file));
                break;
            case FileKind.Archive when name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase):
                ExtractZip(file, display, incoming, notes);
                break;
            case FileKind.Archive:
                // .rar / .7z can't be opened without extra tools: report it like the scan does.
                incoming.Add(new IncomingFile(file, display, file));
                break;
            default:
                if (picked) notes.Add(LocText.Of("check.note.not_mod", ("file", name)));
                break;
        }
    }

    private static void ExtractZip(string zip, string display, List<IncomingFile> incoming, List<LocText> notes)
    {
        var name = Path.GetFileName(zip);
        try
        {
            var dir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N")[..8]);
            var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            int found = 0;
            using var archive = ZipFile.OpenRead(zip);
            foreach (var e in archive.Entries)
            {
                if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) continue;
                var kind = FolderScanner.KindOf(e.Name);
                if (kind is not (FileKind.Package or FileKind.Script)) continue;
                if (e.Length > MaxZipEntryBytes) continue;
                var dest = Path.GetFullPath(Path.Combine(dir, e.FullName));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;  // "..\" tricks
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, overwrite: true);
                var inner = e.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                incoming.Add(new IncomingFile(dest, Path.Combine(display, inner), zip));
                found++;
            }
            if (found == 0) notes.Add(LocText.Of("check.note.zip_empty", ("file", name)));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            notes.Add(LocText.Of("check.note.zip_bad", ("file", name), ("detail", ex.Message)));
        }
    }

    private static bool IsModFile(string path) => FolderScanner.KindOf(Path.GetFileName(path)) is FileKind.Package or FileKind.Script;

    private static bool IsUnder(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> SafeEnumerate(string dir)
    {
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 };
        try { return Directory.EnumerateFiles(dir, "*", opts).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static void ClearTemp()
    {
        try
        {
            if (Directory.Exists(TempRoot)) Directory.Delete(TempRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
