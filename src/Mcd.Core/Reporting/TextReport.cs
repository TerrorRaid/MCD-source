using System.Text;
using Mcd.Core.Localization;

namespace Mcd.Core.Reporting;

/// <summary>Plain-text report in the current language, for forum posts or support tickets.</summary>
public static class TextReport
{
    public static string Build(ScanResult r, Severity minimum = Severity.Low, int maxResourcesPerFinding = 15)
    {
        var sb = new StringBuilder();
        var s = r.Summary;
        string T(string key, params (string, object?)[] a) => Loc.T(key, a);
        string P(string key, long n, params (string, object?)[] a) => Loc.Plural(key, n, a);
        void Line(string label, string value) => sb.AppendLine($"{label,-16}{value}");

        sb.AppendLine(T("report.title"));
        Line(T("report.scanned"), r.Options.ModsFolder);
        Line(T("report.date"), DateTime.Now.ToString("g", Loc.Culture));
        if (r.GameVersion is not null) Line(T("report.game_version"), r.GameVersion);
        Line(T("report.game_files"), r.GameFolder is not null
            ? T("report.game_files_value", ("folder", r.GameFolder), ("count", s.GamePackages))
            : T("report.game_files_none"));
        Line(T("report.files"), T("report.files_value", ("total", s.TotalFiles), ("packages", s.Packages),
            ("scripts", s.Scripts), ("disabled", s.Disabled), ("other", s.OtherFiles)));
        Line(T("report.resources"), s.TotalResources.ToString("N0", Loc.Culture));
        Line(T("report.time"), T("report.time_value", ("seconds", r.Elapsed.TotalSeconds), ("cached", s.CachedPackages)));
        sb.AppendLine();
        sb.AppendLine(string.Join("   ", new[] { Severity.High, Severity.Medium, Severity.Low, Severity.Info }
            .Select(v => $"{SeverityName(v)}: {r.Count(v)}")));
        foreach (var w in r.Warnings) sb.AppendLine($"{T("report.note")} {w}");
        sb.AppendLine();

        var rule = new string('=', 72);
        foreach (var group in r.Findings.Where(f => f.Severity >= minimum).GroupBy(f => f.Severity))
        {
            sb.AppendLine(rule);
            sb.AppendLine($"{SeverityName(group.Key).ToUpper(Loc.Culture)} ({group.Count()})");
            sb.AppendLine(rule);
            foreach (var f in group)
            {
                sb.AppendLine();
                sb.AppendLine($"* {f.Title}");
                sb.AppendLine($"  {f.Explanation}");
                if (f.Advice is not null) sb.AppendLine($"  {T("report.what_to_do")} {f.Advice}");
                foreach (var file in f.Files.Take(20))
                    sb.AppendLine($"    - {file.RelativePath}");
                if (f.Files.Count > 20) sb.AppendLine($"    {P("report.more_files", f.Files.Count - 20)}");
                foreach (var res in f.Resources.Take(maxResourcesPerFinding))
                {
                    var id = res.Key == default ? "" : $" [{res.Key}]";
                    var name = res.Name is null ? "" : $" {res.Name}";
                    var game = res.AlsoInGame ? " " + T("report.also_in_game", ("package", res.GamePackage)) : "";
                    sb.AppendLine($"      {res.TypeName}:{name}{id}{game}");
                }
                if (f.Resources.Count > maxResourcesPerFinding)
                    sb.AppendLine($"      {P("report.more_resources", f.Resources.Count - maxResourcesPerFinding)}");
            }
            sb.AppendLine();
        }

        if (r.GameFailures.Count > 0)
        {
            sb.AppendLine(rule);
            sb.AppendLine($"{T("report.game_not_read")} ({r.GameFailures.Count})");
            sb.AppendLine(rule);
            foreach (var g in r.GameFailures.GroupBy(g => g.Reason.ToString()).OrderByDescending(g => g.Count()))
            {
                sb.AppendLine();
                sb.AppendLine($"* {g.Key} ({g.Count()})");
                foreach (var f in g.Take(maxResourcesPerFinding))
                    sb.AppendLine($"    - {f.Package} ({f.Size.ToString("N0", Loc.Culture)} B)");
                if (g.Count() > maxResourcesPerFinding)
                    sb.AppendLine($"    {P("report.more_files", g.Count() - maxResourcesPerFinding)}");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string SeverityName(Severity s) => Loc.T(s switch
    {
        Severity.High => "severity.high",
        Severity.Medium => "severity.medium",
        Severity.Low => "severity.low",
        _ => "severity.info",
    });
}
