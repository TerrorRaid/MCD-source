using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Mcd.App.Infrastructure;
using Mcd.Core;
using Mcd.Core.Localization;
using Mcd.Core.Reporting;
using Microsoft.Win32;

namespace Mcd.App.ViewModels;

public sealed class ResultsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _severityFilter = "All";
    private string _categoryFilter = "All";
    private string _search = "";
    private bool _showHarmless;
    private FindingViewModel? _selected;
    private int _visibleCount;

    public ResultsViewModel(MainViewModel main)
    {
        _main = main;
        _showHarmless = main.Settings.ShowHarmless;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = Filter;
        ExportCommand = new RelayCommand(Export, () => _main.LastResult is not null);
        CopyCommand = new RelayCommand(Copy, () => _main.LastResult is not null);
        RescanCommand = new RelayCommand(() =>
        {
            _main.Page = "Scan";
            _main.Scan.StartCommand.Execute(null);
        }, () => _main.Scan.StartCommand.CanExecute(null));
        NewScanCommand = new RelayCommand(() => _main.Page = "Scan");
    }

    public ObservableCollection<FindingViewModel> Items { get; } = new();
    public ICollectionView View { get; }

    public ICommand ExportCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand NewScanCommand { get; }

    public MainViewModel Main => _main;

    public int HighCount { get; private set; }
    public int MediumCount { get; private set; }
    public int LowCount { get; private set; }
    public int InfoCount { get; private set; }
    public int ConflictCount { get; private set; }
    public int DuplicateCount { get; private set; }
    public int BrokenCount { get; private set; }
    public int OverrideCount { get; private set; }
    public IReadOnlyList<string> Warnings { get; private set; } = Array.Empty<string>();

    public string Header
    {
        get
        {
            int problems = HighCount + MediumCount + LowCount;
            return _main.LastResult is null ? "" : problems == 0 ? Loc.T("ui.results.none") : Loc.Plural("ui.results.header", problems);
        }
    }

    public string Details
    {
        get
        {
            var r = _main.LastResult;
            if (r is null) return "";
            var s = r.Summary;
            var game = r.GameFolder is not null
                ? Loc.Plural("ui.results.details_game", s.GamePackages)
                : Loc.T("ui.results.details_no_game");
            return Loc.T("ui.results.details", ("files", s.TotalFiles), ("packages", s.Packages), ("scripts", s.Scripts),
                ("resources", s.TotalResources), ("game", game), ("seconds", r.Elapsed.TotalSeconds));
        }
    }

    /// <summary>Re-translate everything after a language change.</summary>
    public void RefreshTexts()
    {
        foreach (var i in Items) i.RefreshTexts();
        if (_main.LastResult is { } r) Warnings = r.Warnings.Select(w => w.ToString()).ToList();
        RaiseAllChanged();
    }

    public bool HasResult => _main.LastResult is not null;
    public bool AllClear => HasResult && HighCount + MediumCount + LowCount == 0;

    public int VisibleCount { get => _visibleCount; private set => Set(ref _visibleCount, value); }

    public string SeverityFilter
    {
        get => _severityFilter;
        set { if (Set(ref _severityFilter, value)) Refresh(); }
    }

    public string CategoryFilter
    {
        get => _categoryFilter;
        set { if (Set(ref _categoryFilter, value)) Refresh(); }
    }

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) Refresh(); }
    }

    public bool ShowHarmless
    {
        get => _showHarmless;
        set
        {
            if (!Set(ref _showHarmless, value)) return;
            _main.Settings.ShowHarmless = value;
            _main.SaveSettings();
            Refresh();
        }
    }

    public FindingViewModel? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public void Load(ScanResult result, IReadOnlyList<FileViewModel> files)
    {
        // Count findings per file so the Files page can show the worst problem for each.
        foreach (var f in files) { f.IssueCount = 0; f.Worst = null; }
        Items.Clear();
        foreach (var finding in result.Findings)
        {
            var fvms = finding.Files.Select(x => files[x.Id]).ToList();
            foreach (var fv in fvms.Where(_ => finding.Severity > Severity.Info))
            {
                fv.IssueCount++;
                if (fv.Worst is null || finding.Severity > fv.Worst) fv.Worst = finding.Severity;
            }
            Items.Add(new FindingViewModel(finding, fvms));
        }

        HighCount = result.Count(Severity.High);
        MediumCount = result.Count(Severity.Medium);
        LowCount = result.Count(Severity.Low);
        InfoCount = result.Count(Severity.Info);
        ConflictCount = Items.Count(i => i.Category == "Conflicts");
        DuplicateCount = Items.Count(i => i.Category == "Duplicates");
        BrokenCount = Items.Count(i => i.Category == "Broken");
        OverrideCount = Items.Count(i => i.Category == "Overrides");
        Warnings = result.Warnings.Select(w => w.ToString()).ToList();

        foreach (var name in new[]
                 {
                     nameof(HighCount), nameof(MediumCount), nameof(LowCount), nameof(InfoCount), nameof(ConflictCount),
                     nameof(DuplicateCount), nameof(BrokenCount), nameof(OverrideCount), nameof(Warnings), nameof(HasResult),
                     nameof(AllClear), nameof(Header), nameof(Details),
                 })
            OnPropertyChanged(name);

        _severityFilter = "All";
        _categoryFilter = "All";
        _search = "";
        OnPropertyChanged(nameof(SeverityFilter));
        OnPropertyChanged(nameof(CategoryFilter));
        OnPropertyChanged(nameof(Search));
        Refresh();
        Selected = View.Cast<FindingViewModel>().FirstOrDefault();
    }

    private bool Filter(object o)
    {
        if (o is not FindingViewModel f) return false;
        if (_severityFilter != "All")
        {
            if (f.Severity.ToString() != _severityFilter) return false;
        }
        else if (!_showHarmless && f.Severity == Severity.Info)
        {
            return false;
        }
        if (_categoryFilter != "All" && f.Category != _categoryFilter) return false;
        if (_search.Length > 0 && !f.SearchText.Contains(_search.Trim().ToLowerInvariant())) return false;
        return true;
    }

    private void Refresh()
    {
        View.Refresh();
        VisibleCount = View.Cast<object>().Count();
        if (Selected is not null && !Filter(Selected))
            Selected = View.Cast<FindingViewModel>().FirstOrDefault();
    }

    private void Export()
    {
        if (_main.LastResult is null) return;
        var dlg = new SaveFileDialog
        {
            Title = Loc.T("ui.results.save_title"),
            FileName = Loc.T("ui.results.save_name", ("date", DateTime.Now.ToString("yyyy-MM-dd HHmm"))) + ".txt",
            Filter = Loc.T("ui.results.save_filter") + " (*.txt)|*.txt",
        };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, TextReport.Build(_main.LastResult, Severity.Info, int.MaxValue));
        Shell.ShowInExplorer(dlg.FileName);
    }

    private void Copy()
    {
        if (_main.LastResult is null) return;
        Clipboard.SetText(TextReport.Build(_main.LastResult, Severity.Low));
    }
}
