using System.IO;
using System.Windows.Input;
using Mcd.App.Infrastructure;
using Mcd.Core;
using Mcd.Core.Game;
using Mcd.Core.Localization;
using Mcd.Core.Scanning;
using Microsoft.Win32;

namespace Mcd.App.ViewModels;

public sealed class ScanViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _modsFolder = "";
    private string _gameFolder = "";
    private bool _includeGame;
    private bool _findDuplicates;
    private bool _isScanning;
    private string _stage = "";
    private double _progress;
    private bool _indeterminate;
    private string _progressText = "";
    private string _currentItem = "";
    private CancellationTokenSource? _cts;

    public ScanViewModel(MainViewModel main)
    {
        _main = main;
        var s = main.Settings;
        _includeGame = s.IncludeGame;
        _findDuplicates = s.FindDuplicates;

        ModsFolder = !string.IsNullOrWhiteSpace(s.ModsFolder) && Directory.Exists(s.ModsFolder)
            ? s.ModsFolder
            : FolderScanner.DetectModsFolder() ?? "";
        GameFolder = !string.IsNullOrWhiteSpace(s.GameFolder) && GameLocator.IsGameFolder(s.GameFolder)
            ? s.GameFolder
            : GameLocator.Detect() ?? "";

        StartCommand = new AsyncCommand(StartAsync, () => !IsScanning && Directory.Exists(ModsFolder));
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsScanning);
        BrowseModsCommand = new RelayCommand(BrowseMods, () => !IsScanning);
        BrowseGameCommand = new RelayCommand(BrowseGame, () => !IsScanning);
        DetectCommand = new RelayCommand(Detect, () => !IsScanning);
        OpenModsCommand = new RelayCommand(() => Shell.OpenFolder(ModsFolder), () => Directory.Exists(ModsFolder));
    }

    public string ModsFolder
    {
        get => _modsFolder;
        set
        {
            Set(ref _modsFolder, value ?? "");
            OnPropertyChanged(nameof(ModsStatus));
            OnPropertyChanged(nameof(HasModsFolder));
        }
    }

    public bool HasModsFolder => Directory.Exists(ModsFolder);

    public string GameFolder
    {
        get => _gameFolder;
        set
        {
            Set(ref _gameFolder, value ?? "");
            OnPropertyChanged(nameof(GameStatus));
        }
    }

    public bool IncludeGame
    {
        get => _includeGame;
        set { if (Set(ref _includeGame, value)) { _main.Settings.IncludeGame = value; _main.SaveSettings(); } }
    }

    public bool FindDuplicates
    {
        get => _findDuplicates;
        set { if (Set(ref _findDuplicates, value)) { _main.Settings.FindDuplicates = value; _main.SaveSettings(); } }
    }

    public string ModsStatus => Loc.T(string.IsNullOrWhiteSpace(_modsFolder) ? "ui.scan.mods_status_missing"
        : Directory.Exists(_modsFolder) ? "ui.scan.ready"
        : "ui.scan.folder_missing");

    public string GameStatus => Loc.T(string.IsNullOrWhiteSpace(_gameFolder) ? "ui.scan.game_status_missing"
        : GameLocator.IsGameFolder(_gameFolder) ? "ui.scan.ready"
        : "ui.scan.game_status_invalid");

    public bool IsScanning { get => _isScanning; private set => Set(ref _isScanning, value); }
    /// <summary>Translation key of the current stage.</summary>
    public string Stage
    {
        get => _stage;
        private set { if (Set(ref _stage, value)) OnPropertyChanged(nameof(StageText)); }
    }

    public string StageText => _stage.Length == 0 ? "" : Loc.T(_stage);
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public bool Indeterminate { get => _indeterminate; private set => Set(ref _indeterminate, value); }
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }
    public string CurrentItem { get => _currentItem; private set => Set(ref _currentItem, value); }

    public ICommand StartCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand BrowseModsCommand { get; }
    public ICommand BrowseGameCommand { get; }
    public ICommand DetectCommand { get; }
    public ICommand OpenModsCommand { get; }

    private async Task StartAsync()
    {
        var game = IncludeGame && GameLocator.IsGameFolder(GameFolder) ? GameFolder : null;
        _main.Settings.ModsFolder = ModsFolder;
        if (game is not null) _main.Settings.GameFolder = game;
        _main.SaveSettings();

        var options = new ScanOptions
        {
            ModsFolder = ModsFolder,
            GameFolder = game,
            IncludeGame = IncludeGame && game is not null,
            FindDuplicates = FindDuplicates,
        };

        _cts = new CancellationTokenSource();
        IsScanning = true;
        Stage = "stage.starting";
        Progress = 0;
        Indeterminate = true;
        ProgressText = "";
        CurrentItem = "";
        var progress = new Progress<ScanProgress>(p =>
        {
            Stage = p.Stage;
            Indeterminate = p.Total <= 0;
            Progress = p.Fraction;
            ProgressText = p.Total > 0 ? Loc.T("ui.scan.progress", ("done", p.Done), ("total", p.Total)) : "";
            CurrentItem = p.Item ?? "";
        });

        try
        {
            var result = await Scanner.RunAsync(options, progress, _cts.Token);
            if (IncludeGame && game is null)
                result.Warnings.Add(LocText.Of("warn.no_game"));
            _main.ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            Stage = "stage.cancelled";
        }
        finally
        {
            IsScanning = false;
            Indeterminate = false;
            ProgressText = "";
            CurrentItem = "";
            _cts.Dispose();
            _cts = null;
        }
    }

    private void BrowseMods()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("ui.scan.pick_mods") };
        if (Directory.Exists(ModsFolder)) dlg.InitialDirectory = ModsFolder;
        if (dlg.ShowDialog() == true) ModsFolder = dlg.FolderName;
    }

    private void BrowseGame()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("ui.scan.pick_game") };
        if (Directory.Exists(GameFolder)) dlg.InitialDirectory = GameFolder;
        if (dlg.ShowDialog() == true) GameFolder = dlg.FolderName;
    }

    private void Detect()
    {
        ModsFolder = FolderScanner.DetectModsFolder() ?? ModsFolder;
        GameFolder = GameLocator.Detect() ?? GameFolder;
    }
}
