using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Input;
using Mcd.App.Infrastructure;
using Mcd.Core;
using Mcd.Core.Actions;
using Mcd.Core.Localization;
using Mcd.Core.Scanning;

namespace Mcd.App.ViewModels;

public sealed class FilesViewModel : ObservableObject
{
    private string _kindFilter = "All";
    private string _search = "";
    private FileViewModel? _selected;
    private int _visibleCount;

    public FilesViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = Filter;
    }

    public ObservableCollection<FileViewModel> Items { get; } = new();
    public ICollectionView View { get; }

    public string KindFilter { get => _kindFilter; set { if (Set(ref _kindFilter, value)) Refresh(); } }
    public string Search { get => _search; set { if (Set(ref _search, value ?? "")) Refresh(); } }
    public FileViewModel? Selected { get => _selected; set => Set(ref _selected, value); }
    public int VisibleCount
    {
        get => _visibleCount;
        private set { if (Set(ref _visibleCount, value)) OnPropertyChanged(nameof(ShownText)); }
    }

    public string ShownText => Loc.Plural("ui.files.shown", VisibleCount, ("folder", ScannedFolder));
    public string ScannedFolder { get; private set; } = "";
    public bool HasFiles => Items.Count > 0;

    public void Load(IReadOnlyList<FileViewModel> files, ScanResult result)
    {
        Items.Clear();
        foreach (var f in files) Items.Add(f);
        ScannedFolder = result.Options.ModsFolder;
        OnPropertyChanged(nameof(ScannedFolder));
        OnPropertyChanged(nameof(ShownText));
        OnPropertyChanged(nameof(HasFiles));
        Refresh();
    }

    private bool Filter(object o)
    {
        if (o is not FileViewModel f) return false;
        bool kindOk = _kindFilter switch
        {
            "Packages" => f.File.Kind == FileKind.Package,
            "Scripts" => f.File.Kind == FileKind.Script,
            "Problems" => f.IssueCount > 0,
            "Other" => f.File.Kind is not FileKind.Package and not FileKind.Script,
            _ => true,
        };
        if (!kindOk) return false;
        var q = _search.Trim();
        return q.Length == 0 || f.RelativePath.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void Refresh()
    {
        View.Refresh();
        VisibleCount = View.Cast<object>().Count();
    }
}

public sealed class HistoryRow : ObservableObject
{
    private bool _undone;

    public HistoryRow(ActionRecord record, Action<HistoryRow> undo)
    {
        Record = record;
        UndoCommand = new RelayCommand(() => undo(this), () => CanUndo);
    }

    public ActionRecord Record { get; }
    public string When => Record.When.ToString("g", Loc.Culture);
    public string What => Loc.T(Record.Kind switch
    {
        ActionKind.Disable => "ui.history.disabled",
        ActionKind.Enable => "ui.history.enabled",
        ActionKind.Quarantine => "ui.history.quarantined",
        ActionKind.RecycleBin => "ui.history.recycled",
        _ => "ui.history.restored",
    });
    public string FileName => Path.GetFileName(Record.From);
    public string From => Record.From;
    public string To => Record.To;

    public bool Undone { get => _undone; set { if (Set(ref _undone, value)) OnPropertyChanged(nameof(CanUndo)); } }
    public bool CanUndo => !Undone && Record.Kind is ActionKind.Disable or ActionKind.Quarantine && File.Exists(Record.To);
    public ICommand UndoCommand { get; }
}

public sealed class HistoryViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public HistoryViewModel(MainViewModel main)
    {
        _main = main;
        foreach (var r in FileActions.History().Reverse().Take(500))
            Items.Add(new HistoryRow(r, Undo));
        OpenQuarantineCommand = new RelayCommand(OpenQuarantine);
    }

    public ObservableCollection<HistoryRow> Items { get; } = new();
    public ICommand OpenQuarantineCommand { get; }
    public bool HasItems => Items.Count > 0;

    public void Add(ActionRecord r)
    {
        Items.Insert(0, new HistoryRow(r, Undo));
        OnPropertyChanged(nameof(HasItems));
    }

    private void Undo(HistoryRow row)
    {
        try
        {
            FileActions.Undo(row.Record);
            row.Undone = true;
            // Put the file back into "active" state wherever it is shown.
            var vm = _main.Files.Items.FirstOrDefault(f => string.Equals(f.CurrentPath, row.Record.To, StringComparison.OrdinalIgnoreCase));
            if (vm is not null)
            {
                vm.CurrentPath = row.Record.From;
                vm.StateKey = "";
            }
            _main.MarkResultsStale();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            ErrorReporter.Show(ex);
        }
    }

    private void OpenQuarantine()
    {
        var mods = _main.LastResult?.Options.ModsFolder ?? _main.Scan.ModsFolder;
        var parent = string.IsNullOrEmpty(mods) ? null : Directory.GetParent(mods)?.FullName;
        var dir = parent is null ? null : Path.Combine(parent, "MCD Quarantine");
        if (dir is not null && Directory.Exists(dir)) Shell.OpenFolder(dir);
        else System.Windows.MessageBox.Show(Loc.T("ui.history.no_quarantine"), Loc.T("ui.app_name"));
    }
}

public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private long _cacheSize = -1;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        ClearCacheCommand = new RelayCommand(ClearCache);
        OpenDataCommand = new RelayCommand(() => Shell.OpenFolder(AppPaths.DataDir));
        OpenOriginalCommand = new RelayCommand(() => Shell.OpenUrl(OriginalUrl));
        UpdateCacheText();
    }

    public AppTheme Theme
    {
        get => _main.Settings.Theme;
        set
        {
            if (_main.Settings.Theme == value) return;
            _main.Settings.Theme = value;
            _main.SaveSettings();
            ThemeManager.Apply(value);
            OnPropertyChanged();
        }
    }

    public bool ConfirmActions
    {
        get => _main.Settings.ConfirmActions;
        set { _main.Settings.ConfirmActions = value; _main.SaveSettings(); OnPropertyChanged(); }
    }

    public string CacheText => _cacheSize < 0
        ? Loc.T("ui.settings.cache_empty")
        : Loc.T("ui.settings.cache_size", ("size", FileViewModel.FormatSize(_cacheSize)));

    /// <summary>Language code; changes apply immediately.</summary>
    public string Language
    {
        get => Loc.Current;
        set
        {
            var code = Loc.Normalize(value);
            _main.Settings.Language = code;
            _main.SaveSettings();
            Loc.SetLanguage(code);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<LanguageInfo> Languages => Loc.Languages;
    public string DataFolder => AppPaths.DataDir;
    public string Version => _main.Version;

    public ICommand ClearCacheCommand { get; }
    public ICommand OpenDataCommand { get; }
    public ICommand OpenOriginalCommand { get; }

    /// <summary>Dmitry Malfatto's Mod Conflict Detector 2.x on Mod The Sims.</summary>
    public const string OriginalUrl = "https://modthesims.info/d/561550/mod-conflict-detector-update-03-03-2018.html";
    public string OriginalUrlText => OriginalUrl;

    private void ClearCache()
    {
        try
        {
            if (File.Exists(AppPaths.CacheFile)) File.Delete(AppPaths.CacheFile);
        }
        catch (IOException ex) { ErrorReporter.Show(ex); }
        UpdateCacheText();
    }

    private void UpdateCacheText()
    {
        var fi = new FileInfo(AppPaths.CacheFile);
        _cacheSize = fi.Exists ? fi.Length : -1;
        OnPropertyChanged(nameof(CacheText));
    }
}
