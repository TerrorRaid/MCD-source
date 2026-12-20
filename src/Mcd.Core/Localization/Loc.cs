using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mcd.Core.Localization;

public sealed record LanguageInfo(string Code, string NativeName, string EnglishName);

/// <summary>
/// Translations. Text lives in Localization/Languages/&lt;code&gt;.json (embedded in the DLL).
/// Placeholders look like {name} or {count:N0}. Plural forms use keys ending in
/// .one / .few / .many / .other. Missing keys fall back to English, then to the key itself.
/// </summary>
public static partial class Loc
{
    public const string DefaultCode = "en";

    public static IReadOnlyList<LanguageInfo> Languages { get; } = new[]
    {
        new LanguageInfo("en", "English", "English"),
        new LanguageInfo("es", "Español", "Spanish"),
        new LanguageInfo("fr", "Français", "French"),
        new LanguageInfo("ru", "Русский", "Russian"),
        new LanguageInfo("zh-CN", "简体中文", "Chinese (Simplified)"),
        new LanguageInfo("zh-TW", "繁體中文", "Chinese (Traditional)"),
    };

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Tables = new(StringComparer.OrdinalIgnoreCase);
    private static volatile string _current = DefaultCode;

    /// <summary>Raised after <see cref="SetLanguage"/> changes the language.</summary>
    public static event Action? LanguageChanged;

    public static string Current => _current;
    public static CultureInfo Culture => CultureFor(_current);

    public static void SetLanguage(string code)
    {
        code = Normalize(code);
        if (string.Equals(code, _current, StringComparison.OrdinalIgnoreCase)) return;
        _current = code;
        LanguageChanged?.Invoke();
    }

    /// <summary>The supported language closest to a Windows UI culture (zh-HK/zh-MO map to Traditional).</summary>
    public static string BestMatch(CultureInfo culture)
    {
        var name = culture.Name;
        foreach (var l in Languages)
            if (string.Equals(l.Code, name, StringComparison.OrdinalIgnoreCase)) return l.Code;
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return name.Contains("Hant", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
                   || name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase)
                ? "zh-TW" : "zh-CN";
        var two = culture.TwoLetterISOLanguageName;
        return Languages.FirstOrDefault(l => l.Code.Equals(two, StringComparison.OrdinalIgnoreCase))?.Code ?? DefaultCode;
    }

    public static string Normalize(string? code) =>
        Languages.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.Code ?? DefaultCode;

    public static CultureInfo CultureFor(string code)
    {
        try { return CultureInfo.GetCultureInfo(code); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    // ------------------------------------------------------------ lookup

    /// <summary>Translate in the current language.</summary>
    public static string T(string key, params (string Name, object? Value)[] args) => TIn(_current, key, args);

    /// <summary>Translate with a plural form chosen by <paramref name="count"/>; {count} is filled in automatically.</summary>
    public static string Plural(string key, long count, params (string Name, object? Value)[] args) =>
        PluralIn(_current, key, count, args);

    public static string TIn(string code, string key, params (string Name, object? Value)[] args) =>
        Format(Lookup(code, key) ?? key, code, args);

    public static string PluralIn(string code, string key, long count, params (string Name, object? Value)[] args)
    {
        string form = PluralForm(code, count);
        string? template = Lookup(code, $"{key}.{form}") ?? Lookup(code, $"{key}.other") ?? Lookup(code, key);
        var all = new (string, object?)[args.Length + 1];
        all[0] = ("count", count);
        Array.Copy(args, 0, all, 1, args.Length);
        return Format(template ?? key, code, all);
    }

    /// <summary>CLDR plural categories for the shipped languages.</summary>
    public static string PluralForm(string code, long n)
    {
        n = Math.Abs(n);
        if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "other";
        if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
        {
            long m10 = n % 10, m100 = n % 100;
            if (m10 == 1 && m100 != 11) return "one";
            if (m10 is >= 2 and <= 4 && m100 is < 12 or > 14) return "few";
            return "many";
        }
        if (code.StartsWith("fr", StringComparison.OrdinalIgnoreCase)) return n <= 1 ? "one" : "other";
        return n == 1 ? "one" : "other";
    }

    private static string? Lookup(string code, string key)
    {
        if (Table(code).TryGetValue(key, out var v)) return v;
        if (!code.Equals(DefaultCode, StringComparison.OrdinalIgnoreCase) && Table(DefaultCode).TryGetValue(key, out v)) return v;
        return null;
    }

    public static IReadOnlyDictionary<string, string> Table(string code) => Tables.GetOrAdd(Normalize(code), Load);

    private static IReadOnlyDictionary<string, string> Load(string code)
    {
        var asm = typeof(Loc).Assembly;
        using var stream = asm.GetManifestResourceStream($"lang.{code}.json");
        if (stream is null) return new Dictionary<string, string>();
        var opts = new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream, opts) ?? new Dictionary<string, string>();
    }

    [GeneratedRegex(@"\{(\w+)(?::([^}]*))?\}")]
    private static partial Regex Placeholder();

    private static string Format(string template, string code, (string Name, object? Value)[] args)
    {
        if (args.Length == 0 || template.IndexOf('{') < 0) return template;
        var culture = CultureFor(code);
        return Placeholder().Replace(template, m =>
        {
            string name = m.Groups[1].Value;
            foreach (var (n, v) in args)
            {
                if (!n.Equals(name, StringComparison.Ordinal)) continue;
                return v switch
                {
                    null => "",
                    LocText lt => lt.Render(code),
                    IFormattable f => f.ToString(m.Groups[2].Success ? m.Groups[2].Value : null, culture),
                    _ => v.ToString() ?? "",
                };
            }
            return m.Value; // unknown placeholder: leave visible so it gets noticed
        });
    }
}

/// <summary>
/// Text that is translated when it is displayed, so results already on screen follow
/// a language change. Arguments can themselves be <see cref="LocText"/>.
/// </summary>
public sealed class LocText
{
    public string Key { get; }
    public long? Count { get; }
    public (string Name, object? Value)[] Args { get; }

    private LocText(string key, long? count, (string Name, object? Value)[] args)
    {
        Key = key;
        Count = count;
        Args = args;
    }

    public static LocText Of(string key, params (string Name, object? Value)[] args) => new(key, null, args);

    /// <summary>Plural text; {count} is filled in from <paramref name="count"/>.</summary>
    public static LocText Plural(string key, long count, params (string Name, object? Value)[] args) => new(key, count, args);

    /// <summary>Untranslated text, e.g. a message coming from Windows.</summary>
    public static LocText Raw(string text) => new("\u0000raw", null, new (string, object?)[] { ("text", text) });

    public string Render(string code)
    {
        if (Key == "\u0000raw") return Args[0].Value as string ?? "";
        return Count is long n ? Loc.PluralIn(code, Key, n, Args) : Loc.TIn(code, Key, Args);
    }

    public override string ToString() => Render(Loc.Current);
}
