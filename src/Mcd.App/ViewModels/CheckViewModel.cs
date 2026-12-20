using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Mcd.App.Infrastructure;
using Mcd.Core;
using Mcd.Core.Check;
using Mcd.Core.Game;
using Mcd.Core.Localization;
using Mcd.Core.Scanning;
using Microsoft.Win32;

namespace Mcd.App.ViewModels;

/// <summary>A file shown under a check finding.</summary>
public sealed class CheckFileRow
{
    public CheckFileRow(ModFile file, bool isChecked, Action<string> view)
    {
        File = file;
        IsChecked = isChecked;
        ShowCommand = new RelayCommand(() => Shell.ShowInExplorer(file.IsIncoming ? file.OriginPath ?? file.FullPath : file.FullPath));
        ViewCommand = new RelayCommand(() => view(file.FullPath),
            () => file.Kind == FileKind.Package && System.IO.File.Exists(file.FullPath));
    }

    public ICommand ViewCommand { get; }

    public ModFile File { get; }
    public bool IsChecked { get; }
    public string Path => File.RelativePath;
    public string Tag => Loc.T(IsChecked ? "ui.check.tag_checked" : "ui.check.tag_installed");
    public ICommand ShowCommand { get; }
}

public sealed class CheckFindingRow
{
    public CheckFindingRow(Finding f, IReadOnlySet<int> checkedIds, Action<string> view)
    {
        Finding = f;
        Files = f.Files.Select(x => new CheckFileRow(x, checkedIds.Contains(x.Id), view)).ToList();
    }

    public Finding Finding { get; }
    public Severity Severity => Finding.Severity;
    public string SeverityText => Mcd.Core.Reporting.TextReport.SeverityName(Severity);
    public string Title => Finding.Title;
    public string Explanation => Finding.Explanation;
    public string? Advice => Finding.Advice;
    public bool HasAdvice => !string.IsNullOrEmpty(Advice);
    public IReadOnlyList<CheckFileRow> Files { get; }
    public IReadOnlyList<string> Resources => Finding.Resources.Take(8)
        .Select(r => r.Name is { Length: > 0 } n ? $"{r.TypeName}: {n}" : r.TypeName).ToList();
    public bool HasResources => Finding.Resources.Count > 0;
    public string MoreResources => Finding.Resources.Count > 8
        ? Loc.T("ui.check.more_resources", ("count", Finding.Resources.Count - 8)) : "";
}

/// <summary>"Check a file": drop a download (or pick an installed mod) and see what it clashes with.</summary>
public sealed class CheckViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private CheckResult? _result;
    private bool _busy;
    private string _stage = "";
    private string _progressText = "";
    private IReadOnlyList<string> _lastPaths = Array.Empty<string>();
    private CancellationTokenSource? _cts;

    public CheckViewModel(MainViewModel main)
    {
        _main = main;
        PickFilesCommand = new RelayCommand(PickFiles, () => !Busy && HasModsFolder);
        PickFolderCommand = new RelayCommand(PickFolder, () => !Busy && HasModsFolder);
        AgainCommand = new RelayCommand(() => _ = CheckAsync(_lastPaths), () => !Busy && _lastPaths.Count > 0 && HasModsFolder);
        ClearCommand = new RelayCommand(() => { _result = null; Findings.Clear(); RaiseAllChanged(); }, () => !Busy);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => Busy);
    }

    public ICommand PickFilesCommand { get; }
    public ICommand PickFolderCommand { get; }
    public ICommand AgainCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand CancelCommand { get; }

    public string ModsFolder => _main.Scan.ModsFolder;
    public bool HasModsFolder => Directory.Exists(ModsFolder);

    public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) { OnPropertyChanged(nameof(ShowPicker)); CommandManager.InvalidateRequerySuggested(); } } }
    public string StageText => _stage.Length == 0 ? "" : Loc.T(_stage);
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    public bool HasResult => _result is not null;
    public bool ShowPicker => !Busy;
    public ObservableCollection<CheckFindingRow> Findings { get; } = new();
    public bool HasFindings => Findings.Count > 0;

    public string VerdictTitle => _result?.TitleText.ToString() ?? "";
    public string VerdictText => _result?.Text.ToString() ?? "";
    /// <summary>"bad", "warn", "note" or "ok": picks the colours of the verdict card.</summary>
    public string VerdictTone => _result?.Verdict switch
    {
        CheckVerdict.Problem or CheckVerdict.Conflicts => "bad",
        CheckVerdict.AlreadyInstalled or CheckVerdict.OtherVersion => "warn",
        CheckVerdict.Notes or CheckVerdict.NothingToCheck => "note",
        _ => "ok",
    };
    public string VerdictIcon => VerdictTone switch
    {
        "bad" => "",   // warning
        "warn" => "",  // info
        "note" => "",
        _ => "",       // check mark
    };

    public IReadOnlyList<string> Notes => _result?.Notes.Select(n => n.ToString()).ToList() ?? new List<string>();
    public bool HasNotes => Notes.Count > 0;
    public IReadOnlyList<CheckFileRow> CheckedFiles =>
        _result?.Checked.Select(f => new CheckFileRow(f, true, ViewPackage)).ToList() ?? new List<CheckFileRow>();
    public string CheckedText => _result is null ? "" : Loc.Plural("ui.check.checked", _result.Checked.Count);
    public string FindingsHeader => Loc.Plural("ui.check.findings", Findings.Count);
    public string NothingInstalledNote => _result is { AllInstalled: false, Checked.Count: > 0 } ? Loc.T("ui.check.nothing_installed") : "";

    /// <summary>Re-translate after a language change.</summary>
    public void RefreshTexts()
    {
        if (_result is not null) Fill(_result);
        RaiseAllChanged();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(ModsFolder));
        OnPropertyChanged(nameof(HasModsFolder));
    }

    // ------------------------------------------------------------------ input

    private void PickFiles()
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.T("ui.check.pick_files"),
            Multiselect = true,
            Filter = Loc.T("ui.check.filter") + "|*.package;*.ts4script;*.zip;*.rar;*.7z|" + Loc.T("ui.check.filter_all") + "|*.*",
        };
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads)) dlg.InitialDirectory = downloads;
        if (dlg.ShowDialog() == true) _ = CheckAsync(dlg.FileNames);
    }

    private void PickFolder()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("ui.check.pick_folder") };
        if (dlg.ShowDialog() == true) _ = CheckAsync(new[] { dlg.FolderName });
    }

    /// <summary>Files dropped on the page, or "Check this file" from elsewhere in the app.</summary>
    public async Task CheckAsync(IReadOnlyList<string> paths)
    {
        if (Busy || paths.Count == 0) return;
        if (!HasModsFolder)
        {
            System.Windows.MessageBox.Show(Loc.T("ui.check.no_mods_folder"), Loc.T("ui.check.title"));
            return;
        }
        _lastPaths = paths.ToList();
        _cts = new CancellationTokenSource();
        Busy = true;
        _stage = "stage.finding_files";
        OnPropertyChanged(nameof(StageText));
        ProgressText = "";

        var s = _main.Scan;
        var game = s.IncludeGame && GameLocator.IsGameFolder(s.GameFolder) ? s.GameFolder : null;
        var progress = new Progress<ScanProgress>(p =>
        {
            _stage = p.Stage;
            OnPropertyChanged(nameof(StageText));
            ProgressText = p.Total > 0 ? $"{p.Done:N0} / {p.Total:N0}" : "";
        });
        try
        {
            var r = await FileCheck.RunAsync(new CheckOptions
            {
                ModsFolder = ModsFolder,
                Paths = _lastPaths,
                GameFolder = game,
                IncludeGame = game is not null,
            }, progress, _cts.Token);
            Fill(r);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorReporter.Show(ex);
        }
        finally
        {
            Busy = false;
            _cts.Dispose();
            _cts = null;
            RaiseAllChanged();
        }
    }

    private void Fill(CheckResult r)
    {
        _result = r;
        var ids = r.Checked.Select(f => f.Id).ToHashSet();
        Findings.Clear();
        foreach (var f in r.Findings) Findings.Add(new CheckFindingRow(f, ids, ViewPackage));
    }

    private void ViewPackage(string path)
    {
        _main.Page = "Package";
        _ = _main.Package.OpenAsync(path);
    }
}
