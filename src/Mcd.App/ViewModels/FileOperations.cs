using System.IO;
using Mcd.App.Infrastructure;
using Mcd.Core.Actions;
using Mcd.Core.Localization;

namespace Mcd.App.ViewModels;

/// <summary>Runs file actions from any page, asks first when wanted, and records them in History.</summary>
public sealed class FileOperations
{
    private readonly MainViewModel _main;

    public FileOperations(MainViewModel main) { _main = main; }

    private string ModsFolder => _main.LastResult?.Options.ModsFolder ?? _main.Scan.ModsFolder;

    /// <summary>Opens "Check a file" for this file: what does it clash with?</summary>
    public void Check(FileViewModel f)
    {
        _main.Page = "Check";
        _ = _main.Check.CheckAsync(new[] { f.CurrentPath });
    }

    public bool CanCheck(FileViewModel f) =>
        f.File.Kind is Mcd.Core.Scanning.FileKind.Package or Mcd.Core.Scanning.FileKind.Script && File.Exists(f.CurrentPath);

    /// <summary>Opens the package viewer on this file.</summary>
    public void View(FileViewModel f)
    {
        _main.Page = "Package";
        _ = _main.Package.OpenAsync(f.CurrentPath);
    }

    public bool CanView(FileViewModel f) =>
        f.File.Kind == Mcd.Core.Scanning.FileKind.Package && File.Exists(f.CurrentPath);

    public void Disable(FileViewModel f) =>
        Run(f, "ui.action.disable", "ui.confirm.disable",
            () => FileActions.Disable(f.CurrentPath), "ui.state.disabled");

    public void Quarantine(FileViewModel f) =>
        Run(f, "ui.action.quarantine", "ui.confirm.quarantine",
            () => FileActions.Quarantine(f.CurrentPath, ModsFolder), "ui.state.quarantined");

    public void Recycle(FileViewModel f) =>
        Run(f, "ui.action.recycle", "ui.confirm.recycle",
            () => FileActions.RecycleBin(f.CurrentPath), "ui.state.recycled");

    private void Run(FileViewModel f, string titleKey, string questionKey, Func<ActionRecord> action, string stateKey)
    {
        if (_main.Settings.ConfirmActions && !Shell.Confirm(Loc.T(questionKey, ("file", f.Name)), Loc.T(titleKey)))
            return;
        try
        {
            var record = action();
            f.CurrentPath = record.To;
            f.StateKey = stateKey;
            _main.History.Add(record);
            _main.MarkResultsStale();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorReporter.Show(ex);
        }
    }
}
