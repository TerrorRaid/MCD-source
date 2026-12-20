using System.Text.RegularExpressions;
using Mcd.Core.Localization;

namespace Mcd.Tests;

/// <summary>
/// Guards the translation files. These tests never change the global language,
/// so they can run in parallel with the scan tests.
/// </summary>
public class LocalizationTests
{
    private static readonly string[] PluralForms = { "one", "few", "many", "other" };

    private static IReadOnlyDictionary<string, string> En => Loc.Table("en");

    private static HashSet<string> PluralBases() =>
        En.Keys.Where(k => k.EndsWith(".one")).Select(k => k[..^4]).ToHashSet();

    private static string Base(string key, HashSet<string> plurals)
    {
        int dot = key.LastIndexOf('.');
        return dot > 0 && PluralForms.Contains(key[(dot + 1)..]) && plurals.Contains(key[..dot]) ? key[..dot] : key;
    }

    private static SortedSet<string> Placeholders(string s) =>
        new(Regex.Matches(s, @"\{(\w+)(?::[^}]*)?\}").Select(m => m.Groups[1].Value).Where(n => n != "count"));

    public static IEnumerable<object[]> OtherLanguages() =>
        Loc.Languages.Where(l => l.Code != "en").Select(l => new object[] { l.Code });

    [Fact]
    public void English_table_loads()
    {
        Assert.True(En.Count > 300);
        Assert.Equal("Mod Conflict Detector", En["ui.app_name"]);
    }

    [Theory]
    [MemberData(nameof(OtherLanguages))]
    public void Every_language_has_every_key_with_the_same_placeholders(string code)
    {
        var table = Loc.Table(code);
        var plurals = PluralBases();
        var problems = new List<string>();

        foreach (var (key, english) in En)
        {
            var b = Base(key, plurals);
            if (plurals.Contains(b))
            {
                // Each plural form the language uses must exist.
                string form = key[(b.Length + 1)..];
                var needed = code.StartsWith("zh") ? new[] { "other" }
                           : code == "ru" ? new[] { "one", "few", "many" }
                           : new[] { "one", "other" };
                foreach (var f in needed)
                    if (!table.ContainsKey($"{b}.{f}")) problems.Add($"missing {b}.{f}");
                if (table.TryGetValue(key, out var t) && !Placeholders(t).IsSubsetOf(Placeholders(english)))
                    problems.Add($"placeholders differ: {key}");
                _ = form;
            }
            else if (!table.TryGetValue(key, out var t))
                problems.Add($"missing {key}");
            else if (!Placeholders(t).SetEquals(Placeholders(english)))
                problems.Add($"placeholders differ: {key}");
        }

        foreach (var key in table.Keys)
            if (!En.ContainsKey(key) && !plurals.Contains(Base(key, plurals)))
                problems.Add($"unknown key {key}");

        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()));
    }

    [Theory]
    [InlineData(1, "one")]
    [InlineData(2, "few")]
    [InlineData(4, "few")]
    [InlineData(5, "many")]
    [InlineData(11, "many")]
    [InlineData(12, "many")]
    [InlineData(21, "one")]
    [InlineData(22, "few")]
    [InlineData(111, "many")]
    public void Russian_plural_rules(long n, string form) => Assert.Equal(form, Loc.PluralForm("ru", n));

    [Fact]
    public void Plurals_and_placeholders_render()
    {
        Assert.Equal("3 файла", Loc.PluralIn("ru", "ui.files_count", 3));
        Assert.Equal("1 file", Loc.PluralIn("en", "ui.files_count", 1));
        Assert.Equal("7 个文件", Loc.PluralIn("zh-CN", "ui.files_count", 7));
        Assert.Equal("'x.package' está vacío", LocText.Of("f.empty.title", ("file", "x.package")).Render("es"));
    }

    [Fact]
    public void Unknown_keys_fall_back_to_the_key()
    {
        Assert.Equal("no.such.key", Loc.TIn("fr", "no.such.key"));
    }

    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("es-MX", "es")]
    [InlineData("fr-CA", "fr")]
    [InlineData("ru-RU", "ru")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh-SG", "zh-CN")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("de-DE", "en")]
    public void Windows_language_maps_to_a_supported_one(string culture, string expected) =>
        Assert.Equal(expected, Loc.BestMatch(System.Globalization.CultureInfo.GetCultureInfo(culture)));
}
