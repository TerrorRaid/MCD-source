namespace Mcd.Core;

public static class AppPaths
{
    /// <summary>
    /// %LOCALAPPDATA%\Sims4MCD. Deliberately not "ModConflictDetector": the old 2.x
    /// app deletes that folder on startup.
    /// </summary>
    public static string DataDir
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("MCD_DATA_DIR");
            var dir = !string.IsNullOrWhiteSpace(overridden)
                ? overridden
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sims4MCD");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string CacheFile => Path.Combine(DataDir, "cache", "packages.bin");
    public static string ActionLog => Path.Combine(DataDir, "actions.json");
    public static string LogFile => Path.Combine(DataDir, "mcd.log");
}
