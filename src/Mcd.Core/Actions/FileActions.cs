using System.Runtime.InteropServices;
using System.Text.Json;
using Mcd.Core.Localization;

namespace Mcd.Core.Actions;

public enum ActionKind { Disable, Enable, Quarantine, RecycleBin, Restore }

/// <summary>One file operation, recorded so it can be undone (except Recycle Bin, which Windows undoes).</summary>
public sealed record ActionRecord(DateTime When, ActionKind Kind, string From, string To);

/// <summary>
/// Safe file operations. Nothing is ever deleted permanently: files are renamed,
/// moved to a quarantine folder on the same drive, or sent to the Recycle Bin.
/// </summary>
public static class FileActions
{
    public const string DisabledSuffix = ".disabled";

    public static ActionRecord Disable(string path)
    {
        var target = UniquePath(path + DisabledSuffix);
        File.Move(path, target);
        return Log(new ActionRecord(DateTime.Now, ActionKind.Disable, path, target));
    }

    public static ActionRecord Enable(string disabledPath)
    {
        if (!disabledPath.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Loc.T("action.err.not_disabled"));
        var target = UniquePath(disabledPath[..^DisabledSuffix.Length]);
        File.Move(disabledPath, target);
        return Log(new ActionRecord(DateTime.Now, ActionKind.Enable, disabledPath, target));
    }

    /// <summary>
    /// Moves a file into "&lt;Sims 4 folder&gt;\MCD Quarantine\&lt;date&gt;\..." keeping its relative path.
    /// The quarantine sits next to the Mods folder, so the move never crosses drives.
    /// </summary>
    public static ActionRecord Quarantine(string path, string modsFolder)
    {
        var mods = Path.GetFullPath(modsFolder);
        var user = Directory.GetParent(mods)?.FullName ?? mods;
        var rel = Path.GetRelativePath(mods, path);
        if (rel.StartsWith("..")) rel = Path.GetFileName(path);
        var target = UniquePath(Path.Combine(user, "MCD Quarantine", DateTime.Now.ToString("yyyy-MM-dd"), rel));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(path, target);
        return Log(new ActionRecord(DateTime.Now, ActionKind.Quarantine, path, target));
    }

    public static ActionRecord RecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        int rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted)
            throw new IOException(Loc.T("action.err.recycle", ("code", rc)));
        return Log(new ActionRecord(DateTime.Now, ActionKind.RecycleBin, path, "Recycle Bin"));
    }

    /// <summary>Reverses a Disable, Enable or Quarantine.</summary>
    public static ActionRecord Undo(ActionRecord r)
    {
        if (r.Kind == ActionKind.RecycleBin)
            throw new InvalidOperationException(Loc.T("action.err.use_recycle_bin"));
        if (r.Kind == ActionKind.Restore)
            throw new InvalidOperationException(Loc.T("action.err.already_undo"));
        if (!File.Exists(r.To))
            throw new FileNotFoundException(Loc.T("action.err.moved_missing"), r.To);
        if (File.Exists(r.From))
            throw new IOException(Loc.T("action.err.target_exists", ("path", r.From)));
        Directory.CreateDirectory(Path.GetDirectoryName(r.From)!);
        File.Move(r.To, r.From);
        return Log(new ActionRecord(DateTime.Now, ActionKind.Restore, r.To, r.From));
    }

    public static IReadOnlyList<ActionRecord> History()
    {
        try
        {
            if (!File.Exists(AppPaths.ActionLog)) return Array.Empty<ActionRecord>();
            return JsonSerializer.Deserialize<List<ActionRecord>>(File.ReadAllText(AppPaths.ActionLog)) ?? new List<ActionRecord>();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return Array.Empty<ActionRecord>();
        }
    }

    private static readonly object LogLock = new();

    private static ActionRecord Log(ActionRecord r)
    {
        lock (LogLock)
        {
            try
            {
                var list = History().ToList();
                list.Add(r);
                if (list.Count > 5000) list.RemoveRange(0, list.Count - 5000);
                File.WriteAllText(AppPaths.ActionLog, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (IOException) { /* the action itself succeeded; logging is best effort */ }
        }
        return r;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i})");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    // ------------------------------------------------------------ Win32

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
