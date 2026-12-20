using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Mcd.App.Infrastructure;
using Mcd.Core;
using Mcd.Core.FiftyFifty;
using Mcd.Core.Localization;
using Mcd.Core.Scanning;

namespace Mcd.App.ViewModels;

/// <summary>One group in the "review groups" list before a 50/50 starts.</summary>
public sealed class GroupRow : ObservableObject
{
    private bool _selected;

    public GroupRow(TestUnit unit, IReadOnlyList<TestUnit>? mergedFrom = null)
    {
        Unit = unit;
        MergedFrom = mergedFrom;
    }

    public TestUnit Unit { get; }
    /// <summary>Set when the user linked several groups; used to separate them again.</summary>
    public IReadOnlyList<TestUnit>? MergedFrom { get; }

    public string Name => Unit.Name;
    public string FilesText => Loc.Plural("ui.files_count", Unit.FileCount);
    public bool IsFolder => Unit.FolderPath.Length > 0;
    public bool IsLinked => MergedFrom is not null;

    public bool Selected { get => _selected; set => Set(ref _selected, value); }

    public bool IsHelper
    {
        get => Unit.IsHelper;
        set { Unit.IsHelper = value; OnPropertyChanged(); OnPropertyChanged(nameof(Kind)); }
    }

    /// <summary>Category folders can be opened when they hold the problem; "one mod" keeps them whole.</summary>
    public bool OneMod
    {
        get => !Unit.Splittable;
        set { Unit.Splittable = !value && IsFolder && Unit.FileCount > 1; OnPropertyChanged(); OnPropertyChanged(nameof(Kind)); }
    }

    public bool CanToggleOneMod => IsFolder && !IsLinked && Unit.FileCount > 1;

    public string Kind => Loc.T(Unit.IsHelper ? "ui.ff.kind.helper"
        : IsLinked ? "ui.ff.kind.linked"
        : Unit.Splittable ? "ui.ff.kind.category"
        : "ui.ff.kind.mod");
}

public sealed class FiftyFiftyViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _watch;
    private FiftyFiftySession? _session;
    private bool _busy;
    private bool _reviewing;
    private bool _saveCopyConfirmed;
    private bool _flaggedFirst;
    private string _errorFilesText = "";
    private bool _errorFileFound;
    private string _lastAction = "";

    public FiftyFiftyViewModel(MainViewModel main)
    {
        _main = main;
        _session = FiftyFiftySession.LoadExisting();

        StartCommand = new AsyncCommand(StartAsync, () => !Busy && CanStart);
        ReviewCommand = new RelayCommand(OpenReview, () => !Busy && HasModsFolder);
        BackCommand = new RelayCommand(() => Reviewing = false);
        LinkCommand = new RelayCommand(LinkSelected, () => Groups.Count(g => g.Selected) >= 2);
        UnlinkCommand = new RelayCommand(UnlinkSelected, () => Groups.Any(g => g.Selected && g.IsLinked));
        ErrorCommand = new AsyncCommand(() => AnswerAsync(true), () => !Busy && IsActive);
        NoErrorCommand = new AsyncCommand(() => AnswerAsync(false), () => !Busy && IsActive);
        UndoCommand = new AsyncCommand(UndoAsync, () => !Busy && _session is { CanUndo: true } && !IsDoneOrFailed);
        StopCommand = new AsyncCommand(StopAsync, () => !Busy && _session is not null);
        FinishKeepOutCommand = new AsyncCommand(() => FinishAsync(true), () => !Busy && IsDone);
        FinishAllBackCommand = new AsyncCommand(() => FinishAsync(false), () => !Busy && IsDone);
        OpenFoldersCommand = new RelayCommand(() => { if (_session is not null) Shell.OpenFolder(_session.S.WorkFolder); },
            () => _session is not null && Directory.Exists(_session.S.WorkFolder));

        _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _watch.Tick += (_, _) => CheckErrorFiles();
        if (IsActive) _watch.Start();
    }

    // ------------------------------------------------------------------ state for the view

    public bool HasSession => _session is not null;
    public bool IsSetup => _session is null && !Reviewing;
    public bool Reviewing { get => _reviewing; private set { if (Set(ref _reviewing, value)) RaiseState(); } }
    public bool IsActive => _session is { IsFinished: false };
    public bool IsDone => _session?.Step == FiftyStep.Done;
    public bool IsBaselineFailed => _session?.Step == FiftyStep.BaselineFailed;
    public bool IsDoneOrFailed => IsDone || IsBaselineFailed;
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }

    public string ModsFolder => _main.Scan.ModsFolder;
    public bool HasModsFolder => Directory.Exists(ModsFolder);
    public string WorkFolder => _session?.S.WorkFolder ?? (HasModsFolder ? FiftyFiftySession.DefaultWorkFolder(ModsFolder) : "");
    public bool CanFlag => _main.LastResult is not null
        && string.Equals(_main.LastResult.Options.ModsFolder, ModsFolder, StringComparison.OrdinalIgnoreCase);

    public bool SaveCopyConfirmed
    {
        get => _saveCopyConfirmed;
        set { if (Set(ref _saveCopyConfirmed, value)) OnPropertyChanged(nameof(CanStart)); }
    }

    public bool FlaggedFirst { get => _flaggedFirst; set => Set(ref _flaggedFirst, value); }
    public bool CanStart => HasModsFolder && SaveCopyConfirmed && _session is null;

    public ObservableCollection<GroupRow> Groups { get; } = new();
    public string GroupsSummary => Groups.Count == 0
        ? Loc.T("ui.ff.groups_auto")
        : Loc.T("ui.ff.groups_summary", ("groups", Groups.Count), ("files", Groups.Sum(g => g.Unit.FileCount)),
            ("helpers", Groups.Count(g => g.IsHelper)));

    public string StepTitle => _session is null ? "" : Loc.T(StepKey(_session.Step) + ".title");
    public string StepText => _session is null ? "" : Loc.T(StepKey(_session.Step) + ".text");
    public bool IsExtraStep => _session?.Step is FiftyStep.Combo or FiftyStep.ComboCheck;
    public string RoundText => _session is null ? "" : Loc.T("ui.ff.round", ("round", _session.Round), ("left", _session.EstimatedRoundsLeft));

    public int TestingCount => _session?.Testing.Count ?? 0;
    public int TestingFiles => _session?.CountFiles(_session.S.Testing) ?? 0;
    public int UntestedCount => _session?.UntestedCount ?? 0;
    public int FaultyCount => _session?.FaultyCount ?? 0;
    public int ClearCount => _session?.ClearCount ?? 0;
    public int BrokenCount => (_session?.Broken.Count ?? 0) + (_session?.Combos.Count ?? 0);
    public IReadOnlyList<string> TestingNames => _session?.Testing.Select(u => u.Name).OrderBy(n => n).ToList() ?? new List<string>();
    public IReadOnlyList<string> HelperNames => _session?.Helpers.Select(u => u.Name).ToList() ?? new List<string>();
    public string HelperNamesText => string.Join(", ", HelperNames);
    public bool HelpersIn => _session is not null && _session.Step != FiftyStep.Step1 && HelperNames.Count > 0;

    public string TestingSummary => _session is null ? ""
        : _session.Step == FiftyStep.Step1 ? Loc.T("ui.ff.testing_none")
        : Loc.T("ui.ff.testing_summary", ("units", TestingCount), ("files", TestingFiles));

    public string LastAction { get => _lastAction; private set => Set(ref _lastAction, value); }
    public string ErrorFilesText { get => _errorFilesText; private set => Set(ref _errorFilesText, value); }
    public bool ErrorFileFound { get => _errorFileFound; private set => Set(ref _errorFileFound, value); }

    public IReadOnlyList<string> BrokenNames => _session?.Broken.Select(u => u.Name).ToList() ?? new List<string>();
    public IReadOnlyList<string> BrokenFiles => _session?.Broken.SelectMany(u => u.Files).ToList() ?? new List<string>();
    public IReadOnlyList<string> ComboLines => _session?.Combos
        .Select(c => string.Join("  +  ", c.Select(u => u.Name))).ToList() ?? new List<string>();
    public bool HasCombos => ComboLines.Count > 0;
    public bool HasBroken => BrokenNames.Count > 0;
    public bool EndedWithError => _session?.S.EndedWithError == true;
    public string DoneTitle => !IsDone ? "" : BrokenCount == 0
        ? Loc.T("ui.ff.done.none_title")
        : Loc.Plural("ui.ff.done.found", BrokenCount);
    public string DoneText => !IsDone ? "" : BrokenCount == 0 ? Loc.T("ui.ff.done.none_text") : Loc.T("ui.ff.done.text");

    public ICommand StartCommand { get; }
    public ICommand ReviewCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand LinkCommand { get; }
    public ICommand UnlinkCommand { get; }
    public ICommand ErrorCommand { get; }
    public ICommand NoErrorCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand FinishKeepOutCommand { get; }
    public ICommand FinishAllBackCommand { get; }
    public ICommand OpenFoldersCommand { get; }

    private static string StepKey(FiftyStep s) => s switch
    {
        FiftyStep.Step1 => "ui.ff.step1",
        FiftyStep.Step2 => "ui.ff.step2",
        FiftyStep.Step3 => "ui.ff.step3",
        FiftyStep.Step4 => "ui.ff.step4",
        FiftyStep.Step5 => "ui.ff.step5",
        FiftyStep.Finale => "ui.ff.step6",
        FiftyStep.Combo or FiftyStep.ComboCheck => "ui.ff.combo",
        FiftyStep.Done => "ui.ff.done",
        _ => "ui.ff.baseline",
    };

    private void RaiseState()
    {
        RaiseAllChanged();
        CommandManager.InvalidateRequerySuggested();
        if (IsActive) _watch.Start(); else _watch.Stop();
    }

    /// <summary>Called when the user opens the page (folder or scan may have changed).</summary>
    public void Refresh()
    {
        if (_session is null && !Reviewing) Groups.Clear();
        foreach (var g in Groups) g.RaiseAllChanged();
        RaiseState();
        CheckErrorFiles();
    }

    // ------------------------------------------------------------------ groups

    private List<TestUnit> BuildUnits()
    {
        var files = FolderScanner.ListFiles(ModsFolder)
            .Where(f => f.Kind is FileKind.Package or FileKind.Script)
            .Select(f => f.RelativePath).ToList();
        var units = UnitBuilder.BuildTopLevel(files);
        if (CanFlag)
        {
            var flagged = _main.LastResult!.Findings
                .Where(f => f.Severity >= Severity.Medium)
                .SelectMany(f => f.Files).Select(f => f.RelativePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var u in units) u.Flagged = u.Files.Any(flagged.Contains);
        }
        return units;
    }

    private void OpenReview()
    {
        if (Groups.Count == 0)
            foreach (var u in BuildUnits()) Groups.Add(new GroupRow(u));
        Reviewing = true;
    }

    private void LinkSelected()
    {
        var sel = Groups.Where(g => g.Selected).ToList();
        var parts = sel.SelectMany(g => g.MergedFrom ?? new[] { g.Unit }).ToList();
        var merged = UnitBuilder.Merge(parts);
        int at = Groups.IndexOf(sel[0]);
        foreach (var g in sel) Groups.Remove(g);
        Groups.Insert(Math.Min(at, Groups.Count), new GroupRow(merged, parts));
        OnPropertyChanged(nameof(GroupsSummary));
    }

    private void UnlinkSelected()
    {
        foreach (var g in Groups.Where(g => g.Selected && g.IsLinked).ToList())
        {
            int at = Groups.IndexOf(g);
            Groups.Remove(g);
            foreach (var u in g.MergedFrom!.Reverse()) Groups.Insert(at, new GroupRow(u));
        }
        OnPropertyChanged(nameof(GroupsSummary));
    }

    // ------------------------------------------------------------------ actions

    private async Task StartAsync()
    {
        if (!Shell.Confirm(Loc.T("ui.ff.confirm_start", ("folder", WorkFolder)), Loc.T("ui.ff.title"))) return;
        var units = Groups.Count > 0 ? Groups.Select(g => g.Unit).ToList() : BuildUnits();
        await RunAsync(() =>
            _session = FiftyFiftySession.Start(new StartOptions
            {
                ModsFolder = ModsFolder,
                Units = units,
                FlaggedFirst = FlaggedFirst && CanFlag,
            }), "ui.ff.did.start");
        if (_session is null) return;      // e.g. the game was running: keep the user's groups
        Reviewing = false;
        Groups.Clear();
    }

    private Task AnswerAsync(bool error) => RunAsync(() => _session!.Answer(error), "ui.ff.did.moved");

    private Task UndoAsync() => RunAsync(() => _session!.Undo(), "ui.ff.did.undo");

    private async Task StopAsync()
    {
        if (!Shell.Confirm(Loc.T("ui.ff.confirm_stop"), Loc.T("ui.ff.title"))) return;
        await RunAsync(() => { _session!.StopAndRestore(); _session = null; }, "ui.ff.did.stopped");
        _main.MarkResultsStale();
    }

    private async Task FinishAsync(bool keepOut)
    {
        await RunAsync(() => { _session!.Finish(keepOut); _session = null; },
            keepOut ? "ui.ff.did.finished_out" : "ui.ff.did.finished_back");
        _main.MarkResultsStale();
    }

    /// <summary>Moves files off the UI thread; explains a running game instead of failing.</summary>
    private async Task RunAsync(Action work, string doneKey)
    {
        Busy = true;
        try
        {
            await Task.Run(work);
            LastAction = Loc.T(doneKey, ("files", TestingFiles));
        }
        catch (GameRunningException ex)
        {
            System.Windows.MessageBox.Show(ex.Message, Loc.T("ui.ff.title"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorReporter.Show(ex);
        }
        finally
        {
            Busy = false;
            ErrorFilesText = "";
            ErrorFileFound = false;
            RaiseState();
            CheckErrorFiles();
        }
    }

    private void CheckErrorFiles()
    {
        if (_session is null || !IsActive) return;
        try
        {
            var files = _session.NewErrorFiles();
            ErrorFileFound = files.Count > 0;
            ErrorFilesText = files.Count == 0
                ? Loc.T("ui.ff.watch.none")
                : Loc.T("ui.ff.watch.found", ("file", files[0].Name), ("time", files[0].LastWriteTime.ToString("t", Loc.Culture)));
        }
        catch (IOException) { }
    }
}
