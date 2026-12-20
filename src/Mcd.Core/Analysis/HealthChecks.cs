using Mcd.Core.Localization;
using Mcd.Core.Packages;
using Mcd.Core.Scanning;
using static Mcd.Core.Localization.LocText;

namespace Mcd.Core.Analysis;

/// <summary>Problems with single files and with the game's mod settings.</summary>
public static class HealthChecks
{
    /// <summary>Marks files the game will not load because of their folder depth.</summary>
    public static void ApplyLoadRules(IEnumerable<ModFile> files, FolderInfo folder)
    {
        foreach (var f in files)
        {
            f.Loads = f.Kind switch
            {
                FileKind.Package => f.Depth <= folder.PackageMaxDepth,
                FileKind.Script => f.Depth <= FolderInfo.ScriptMaxDepth,
                _ => false,
            };
        }
    }

    public static List<Finding> FileFindings(IEnumerable<ModFile> files, FolderInfo folder)
    {
        var list = new List<Finding>();
        foreach (var f in files)
        {
            var file = ("file", (object?)f.Name);
            Finding? x = f.Kind switch
            {
                FileKind.Package => PackageFinding(f),
                FileKind.Script => ScriptFinding(f),
                FileKind.Archive => Make(f, FindingKind.NeedsExtracting, Severity.Medium,
                    Of("f.archive.title", file), Of("f.archive.text"), Of("f.archive.advice")),
                _ => null,
            };
            if (x is not null) list.Add(x);

            if (f.Kind is FileKind.Package or FileKind.Script && !f.Loads)
            {
                list.Add(f.Kind == FileKind.Script
                    ? Make(f, FindingKind.WontLoad, Severity.High,
                        Of("f.too_deep.title", file),
                        Of("f.too_deep.script_text", ("depth", f.Depth)),
                        Of("f.too_deep.script_advice"))
                    : Make(f, FindingKind.WontLoad, Severity.High,
                        Of("f.too_deep.title", file),
                        Of("f.too_deep.package_text", ("max", folder.PackageMaxDepth), ("depth", f.Depth)),
                        Of("f.too_deep.package_advice")));
            }

            if (f.OnlineOnly)
                list.Add(Make(f, FindingKind.Notice, Severity.Low,
                    Of("f.online_only.title", file), Of("f.online_only.text"), Of("f.online_only.advice")));
        }
        return list;
    }

    private static Finding? PackageFinding(ModFile f)
    {
        var p = f.Package;
        if (p is null || f.OnlineOnly) return null;
        var file = ("file", (object?)f.Name);
        return p.Status switch
        {
            PackageStatus.NotAPackage => Make(f, FindingKind.Damaged, Severity.Medium,
                Of("f.not_package.title", file), p.ErrorText, Of("f.not_package.advice")),
            PackageStatus.WrongGame => Make(f, FindingKind.WrongGame, Severity.Medium,
                Of("f.wrong_game.title", file), p.ErrorText, Of("f.wrong_game.advice")),
            PackageStatus.Corrupt => Make(f, FindingKind.Damaged, Severity.High,
                Of("f.damaged.title", file), p.ErrorText, Of("f.damaged.advice")),
            PackageStatus.Unreadable => Make(f, FindingKind.Damaged, Severity.Medium,
                Of("f.unreadable.title", file), p.ErrorText, Of("f.unreadable.advice")),
            PackageStatus.Empty => Make(f, FindingKind.Notice, Severity.Low,
                Of("f.empty.title", file), Of("f.empty.text"), Of("f.empty.advice")),
            PackageStatus.Ok when p.BadEntries > 0 => Make(f, FindingKind.Damaged, Severity.High,
                Of("f.partly_damaged.title", file),
                Plural("f.partly_damaged.text", p.BadEntries),
                Of("f.redownload.advice")),
            _ => null,
        };
    }

    private static Finding? ScriptFinding(ModFile f)
    {
        var s = f.Script;
        if (s is null || f.OnlineOnly) return null;
        var file = ("file", (object?)f.Name);
        if (!s.Valid)
            return Make(f, FindingKind.Damaged, Severity.High, Of("f.bad_script.title", file), s.ErrorText, Of("f.redownload.advice"));
        if (s.Modules.Count == 0)
            return Make(f, FindingKind.Notice, Severity.Low, Of("f.no_code.title", file), s.ErrorText, Of("f.no_code.advice"));
        return null;
    }

    public static List<Finding> SettingFindings(FolderInfo folder, IReadOnlyList<ModFile> files)
    {
        var list = new List<Finding>();
        if (folder.ModsEnabled == false)
            list.Add(Setting(Severity.High, "f.mods_off"));
        if (folder.ScriptModsEnabled == false && files.Any(f => f.Kind == FileKind.Script))
            list.Add(Setting(Severity.High, "f.scripts_off"));
        if (!folder.ResourceCfgFound)
            list.Add(Setting(Severity.Info, "f.no_cfg", hasAdvice: false));
        return list;
    }

    private static Finding Setting(Severity s, string key, bool hasAdvice = true) => new()
    {
        Kind = FindingKind.Setting,
        Severity = s,
        TitleText = Of(key + ".title"),
        ExplanationText = Of(key + ".text"),
        AdviceText = hasAdvice ? Of(key + ".advice") : null,
    };

    internal static Finding Make(ModFile f, FindingKind kind, Severity s, LocText title, LocText text, LocText? advice)
    {
        var x = new Finding { Kind = kind, Severity = s, TitleText = title, ExplanationText = text, AdviceText = advice };
        x.Files.Add(f);
        return x;
    }
}
