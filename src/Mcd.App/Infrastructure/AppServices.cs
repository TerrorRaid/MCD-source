using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Mcd.Core;

namespace Mcd.App.Infrastructure;

public enum AppTheme { Soft, Dark }

/// <summary>User preferences, stored as JSON next to the scan cache.</summary>
public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    public string? ModsFolder { get; set; }
    public string? GameFolder { get; set; }
    public bool IncludeGame { get; set; } = true;
    public bool FindDuplicates { get; set; } = true;
    public bool ShowHarmless { get; set; }
    public bool ConfirmActions { get; set; } = true;
    /// <summary>Language code (en, es, fr, ru, zh-CN, zh-TW); null = follow Windows.</summary>
    public string? Language { get; set; }
    /// <summary>Bumped when a default changes; older files are updated once on load.</summary>
    public int SettingsVersion { get; set; }

    private const int CurrentSettingsVersion = 2;   // 2: Dark became the default theme

    private static string FilePath => Path.Combine(AppPaths.DataDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
                if (s.SettingsVersion < 2) s.Theme = AppTheme.Dark;   // files from before Dark was the default
                s.SettingsVersion = CurrentSettingsVersion;
                return s;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new AppSettings { SettingsVersion = CurrentSettingsVersion };
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public static class ThemeManager
{
    public static AppTheme Current { get; private set; } = AppTheme.Dark;

    /// <summary>Swaps the color dictionary (always the first merged dictionary in App.xaml).</summary>
    public static void Apply(AppTheme theme)
    {
        Current = theme;
        var uri = new Uri($"pack://application:,,,/Themes/{theme}.xaml", UriKind.Absolute);
        var dicts = Application.Current.Resources.MergedDictionaries;
        dicts[0] = new ResourceDictionary { Source = uri };
        foreach (Window w in Application.Current.Windows)
            ApplyTitleBar(w);
    }

    /// <summary>Dark or light window title bar to match the theme (Windows 10 20H1+ / 11).</summary>
    public static void ApplyTitleBar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = Current == AppTheme.Dark ? 1 : 0;
        try { DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); }
        catch (Exception) { /* older Windows: ignore */ }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

public static class ErrorReporter
{
    public static void Log(Exception ex)
    {
        try { File.AppendAllText(AppPaths.LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n"); }
        catch (IOException) { }
    }

    public static void Show(Exception ex)
    {
        Log(ex);
        MessageBox.Show(Application.Current?.MainWindow!,
            Mcd.Core.Localization.Loc.T("ui.error.text", ("message", ex.Message), ("log", AppPaths.LogFile)),
            Mcd.Core.Localization.Loc.T("ui.app_name"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public static class Shell
{
    public static void ShowInExplorer(string path)
    {
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Directory.Exists(path))
            OpenFolder(path);
        else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir))
            OpenFolder(dir);
    }

    public static void OpenFolder(string dir) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });

    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    public static bool Confirm(string text, string? title = null) =>
        MessageBox.Show(Application.Current.MainWindow!, text, title ?? Mcd.Core.Localization.Loc.T("ui.app_name"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
}
