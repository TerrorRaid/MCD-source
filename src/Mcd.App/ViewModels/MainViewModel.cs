using Mcd.App.Infrastructure;
using Mcd.Core;
using Mcd.Core.Localization;

namespace Mcd.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private string _page = "Scan";
    private object _current;
    private ScanResult? _lastResult;
    private bool _resultsStale;

    public MainViewModel(AppSettings settings)
    {
        Settings = settings;
        Ops = new FileOperations(this);
        Scan = new ScanViewModel(this);
        Check = new CheckViewModel(this);
        Package = new PackageViewModel(this);
        Results = new ResultsViewModel(this);
        Files = new FilesViewModel();
        History = new HistoryViewModel(this);
        SettingsPage = new SettingsViewModel(this);
        FiftyFifty = new FiftyFiftyViewModel(this);
        _current = Scan;
        NavigateCommand = new RelayCommand(p => Page = p as string ?? "Scan");
        Loc.LanguageChanged += OnLanguageChanged;
        if (FiftyFifty.HasSession) { _page = "FiftyFifty"; _current = FiftyFifty; }   // resume an unfinished 50/50
    }

    /// <summary>Strings built in code don't update by themselves; nudge every view model.</summary>
    private void OnLanguageChanged()
    {
        RaiseAllChanged();
        Scan.RaiseAllChanged();
        Results.RefreshTexts();
        Check.RefreshTexts();
        Package.RefreshTexts();
        foreach (var f in Files.Items) f.RaiseAllChanged();
        foreach (var h in History.Items) h.RaiseAllChanged();
        SettingsPage.RaiseAllChanged();
        FiftyFifty.Refresh();
    }

    public AppSettings Settings { get; }
    public FileOperations Ops { get; }
    public ScanViewModel Scan { get; }
    public ResultsViewModel Results { get; }
    public CheckViewModel Check { get; }
    public PackageViewModel Package { get; }
    public FilesViewModel Files { get; }
    public HistoryViewModel History { get; }
    public SettingsViewModel SettingsPage { get; }
    public FiftyFiftyViewModel FiftyFifty { get; }
    public RelayCommand NavigateCommand { get; }

    public string Version => $"v{typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";

    /// <summary>Name of the visible page; the sidebar binds its radio buttons to it.</summary>
    public string Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            Current = value switch
            {
                "Results" => Results,
                "Check" => Check,
                "Package" => Package,
                "Files" => Files,
                "History" => History,
                "Settings" => SettingsPage,
                "FiftyFifty" => FiftyFifty,
                _ => Scan,
            };
            if (value == "FiftyFifty") FiftyFifty.Refresh();
            if (value == "Check") Check.Refresh();
        }
    }

    public object Current
    {
        get => _current;
        private set => Set(ref _current, value);
    }

    public ScanResult? LastResult
    {
        get => _lastResult;
        private set { if (Set(ref _lastResult, value)) OnPropertyChanged(nameof(HasResult)); }
    }

    public bool HasResult => LastResult is not null;

    /// <summary>True after files were changed since the last scan.</summary>
    public bool ResultsStale
    {
        get => _resultsStale;
        private set => Set(ref _resultsStale, value);
    }

    public int ProblemCount => LastResult is null ? 0 : LastResult.Count(Severity.High) + LastResult.Count(Severity.Medium);

    public void ShowResult(ScanResult result)
    {
        var fileVms = result.Files.Select(f => new FileViewModel(f, Ops)).ToList();
        LastResult = result;
        ResultsStale = false;
        Results.Load(result, fileVms);
        Files.Load(fileVms, result);
        OnPropertyChanged(nameof(ProblemCount));
        Page = "Results";
    }

    public void MarkResultsStale() => ResultsStale = true;

    public void SaveSettings() => Settings.Save();
}
