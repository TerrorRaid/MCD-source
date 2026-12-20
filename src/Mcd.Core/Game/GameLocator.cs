using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Mcd.Core.Game;

/// <summary>Finds The Sims 4 install folder (EA app / Origin / Steam / common defaults).</summary>
public static partial class GameLocator
{
    public static string? Detect()
    {
        foreach (var candidate in Candidates())
            if (IsGameFolder(candidate))
                return Path.GetFullPath(candidate);
        return null;
    }

    /// <summary>A Sims 4 install has Data\Client and the game executable.</summary>
    public static bool IsGameFolder(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        bool hasData = Directory.Exists(Path.Combine(dir, "Data", "Client"));
        bool hasExe = File.Exists(Path.Combine(dir, "Game", "Bin", "TS4_x64.exe"))
                      || Directory.Exists(Path.Combine(dir, "Game", "Bin"));
        return hasData && hasExe;
    }

    private static IEnumerable<string> Candidates()
    {
        foreach (var key in new[] { @"SOFTWARE\WOW6432Node\Maxis\The Sims 4", @"SOFTWARE\Maxis\The Sims 4" })
        {
            var v = ReadRegistry(RegistryHive.LocalMachine, key, "Install Dir");
            if (v is not null) yield return v;
        }

        var steam = ReadRegistry(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                    ?? ReadRegistry(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        if (steam is not null)
        {
            foreach (var lib in SteamLibraries(steam))
                yield return Path.Combine(lib, "steamapps", "common", "The Sims 4");
        }

        foreach (var pf in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                 })
        {
            if (string.IsNullOrEmpty(pf)) continue;
            yield return Path.Combine(pf, "EA Games", "The Sims 4");
            yield return Path.Combine(pf, "Origin Games", "The Sims 4");
            yield return Path.Combine(pf, "Steam", "steamapps", "common", "The Sims 4");
        }
    }

    private static IEnumerable<string> SteamLibraries(string steamPath)
    {
        var libs = new List<string> { steamPath.Replace('/', '\\') };
        try
        {
            var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                foreach (Match m in SteamPathLine().Matches(File.ReadAllText(vdf)))
                    libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return libs.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamPathLine();

    private static string? ReadRegistry(RegistryHive hive, string subKey, string name)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(subKey);
            return key?.GetValue(name) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
