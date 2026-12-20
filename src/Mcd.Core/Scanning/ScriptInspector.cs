using System.IO.Compression;
using System.Security.Cryptography;

namespace Mcd.Core.Scanning;

/// <summary>.ts4script files are zip archives of Python modules (.pyc / .py).</summary>
public static class ScriptInspector
{
    private const long MaxModuleBytes = 64 * 1024 * 1024;

    public static ScriptInfo Inspect(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
            var modules = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
                if (!(name.EndsWith(".pyc") || name.EndsWith(".py"))) continue;
                if (entry.Length > MaxModuleBytes) continue;
                using var es = entry.Open();
                modules[name] = Convert.ToHexString(SHA256.HashData(es));
            }
            if (modules.Count == 0)
                return new ScriptInfo { Valid = true, Error = "script.err.no_code", Modules = modules };
            return new ScriptInfo { Valid = true, Modules = modules };
        }
        catch (InvalidDataException)
        {
            return new ScriptInfo { Valid = false, Error = "script.err.not_zip" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ScriptInfo { Valid = false, Error = "pkg.err.cant_open", ErrorDetail = ex.Message };
        }
    }

    /// <summary>
    /// The module a file belongs to, used to compare scripts: "folder/module.pyc" with
    /// the extension dropped, so a .py and a .pyc of the same module are treated alike.
    /// Top-level files such as "__init__.pyc" carry no identity and return null.
    /// </summary>
    public static string? ModuleKey(string modulePath)
    {
        int slash = modulePath.LastIndexOf('/');
        if (slash < 0) return null;
        int dot = modulePath.LastIndexOf('.');
        return dot > slash ? modulePath[..dot] : modulePath;
    }
}
