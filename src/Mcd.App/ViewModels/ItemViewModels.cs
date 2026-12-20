using System.IO;
using System.Windows.Input;
using Mcd.App.Infrastructure;
using Mcd.Core;
using Mcd.Core.Localization;
using Mcd.Core.Scanning;

namespace Mcd.App.ViewModels;

/// <summary>One scanned file. Shared between the Results and Files pages so actions show up in both.</summary>
public sealed class FileViewModel : ObservableObject
{
    private readonly FileOperations _ops;
    private string _state = "";
    private string _currentPath;

    public FileViewModel(ModFile file, FileOperations ops)
    {
        File = file;
        _ops = ops;
        _currentPath = file.FullPath;
        ShowCommand = new RelayCommand(() => Shell.ShowInExplorer(CurrentPath));
        DisableCommand = new RelayCommand(() => _ops.Disable(this), () => CanAct);
        QuarantineCommand = new RelayCommand(() => _ops.Quarantine(this), () => CanAct);
        RecycleCommand = new RelayCommand(() => _ops.Recycle(this), () => CanAct);
        CheckCommand = new RelayCommand(() => _ops.Check(this), () => _ops.CanCheck(this));
        ViewCommand = new RelayCommand(() => _ops.View(this), () => _ops.CanView(this));
    }

    public System.Windows.Input.ICommand CheckCommand { get; }
    public System.Windows.Input.ICommand ViewCommand { get; }

    public ModFile File { get; }
    public string Name => File.Name;
    public string RelativePath => File.RelativePath;
    public string Folder => File.Folder;

    public string KindText => Loc.T(File.Kind switch
    {
        FileKind.Package => "ui.kind.package",
        FileKind.Script => "ui.kind.script",
        FileKind.Archive => "ui.kind.archive",
        FileKind.Disabled => "ui.kind.disabled",
        FileKind.Config => "ui.kind.config",
        _ => "ui.kind.other",
    });

    public string SizeText => FormatSize(File.Size);
    public string ResourcesText => File.Kind switch
    {
        FileKind.Package when File.Package is { IsUsable: true } => File.ResourceCount.ToString("N0", Loc.Culture),
        FileKind.Script when File.Script is { Valid: true } s => Loc.Plural("ui.file.modules", s.Modules.Count),
        _ => "",
    };

    public string Modified => File.LastWriteUtc.ToLocalTime().ToString("d", Loc.Culture);

    /// <summary>Short notes shown as badges, e.g. "extra copy" or "won't load".</summary>
    public string Notes
    {
        get
        {
            var notes = new List<string>();
            if (File.DuplicateOf is not null) notes.Add(Loc.T("ui.note.extra_copy"));
            if (File.Kind is FileKind.Package or FileKind.Script && !File.Loads) notes.Add(Loc.T("ui.note.wont_load"));
            if (File.OnlineOnly) notes.Add(Loc.T("ui.note.online_only"));
            if (File.Package is { IsUsable: false, Status: not Core.Packages.PackageStatus.Empty and not Core.Packages.PackageStatus.Skipped }
                || File.Script is { Valid: false })
                notes.Add(Loc.T("ui.note.damaged"));
            return string.Join(" · ", notes);
        }
    }

    private Severity? _worst;
    private int _issueCount;
    public Severity? Worst { get => _worst; set => Set(ref _worst, value); }
    public int IssueCount { get => _issueCount; set => Set(ref _issueCount, value); }

    /// <summary>"" while the file is in place; otherwise a translation key for what happened to it.</summary>
    public string StateKey
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
            {
                OnPropertyChanged(nameof(State));
                OnPropertyChanged(nameof(CanAct));
                OnPropertyChanged(nameof(HasState));
            }
        }
    }

    public string State => _state.Length == 0 ? "" : Loc.T(_state);
    public bool HasState => _state.Length > 0;
    public bool CanAct => _state.Length == 0 && System.IO.File.Exists(CurrentPath);

    public string CurrentPath
    {
        get => _currentPath;
        set => Set(ref _currentPath, value);
    }

    public ICommand ShowCommand { get; }
    public ICommand DisableCommand { get; }
    public ICommand QuarantineCommand { get; }
    public ICommand RecycleCommand { get; }

    public static string FormatSize(long bytes)
    {
        var c = Loc.Culture;
        return bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => (bytes / 1024.0).ToString("N0", c) + " KB",
            < 1024L * 1024 * 1024 => (bytes / (1024.0 * 1024)).ToString("N1", c) + " MB",
            _ => (bytes / (1024.0 * 1024 * 1024)).ToString("N2", c) + " GB",
        };
    }
}

public sealed record ResourceRow(string Type, string Name, string Id, string Game, Severity Severity);

public sealed class FindingViewModel : ObservableObject
{
    private IReadOnlyList<ResourceRow> _resources = Array.Empty<ResourceRow>();
    private string _searchText = "";

    public FindingViewModel(Finding f, IReadOnlyList<FileViewModel> files)
    {
        Finding = f;
        Files = files;
        BuildTexts();
    }

    /// <summary>Re-translate after a language change.</summary>
    public void RefreshTexts()
    {
        BuildTexts();
        RaiseAllChanged();
    }

    private void BuildTexts()
    {
        var f = Finding;
        _resources = f.Resources.Select(r => new ResourceRow(
            r.TypeName,
            r.Name ?? "",
            r.Key == default ? "" : r.Key.ToString(),
            r.AlsoInGame ? r.GamePackage ?? Loc.T("ui.yes") : "",
            r.Severity)).ToList();
        _searchText = string.Join("\n", new[] { f.Title, f.Explanation }
            .Concat(f.Files.Select(x => x.RelativePath))
            .Concat(f.Resources.Select(r => r.Name ?? ""))).ToLowerInvariant();
    }

    public Finding Finding { get; }
    public Severity Severity => Finding.Severity;
    public string SeverityText => Mcd.Core.Reporting.TextReport.SeverityName(Severity);
    public string Title => Finding.Title;
    public string Explanation => Finding.Explanation;
    public string? Advice => Finding.Advice;
    public IReadOnlyList<FileViewModel> Files { get; }
    public IReadOnlyList<ResourceRow> Resources => _resources;
    public bool HasResources => _resources.Count > 0;
    public string SearchText => _searchText;

    public string KindText => Loc.T(Finding.Kind switch
    {
        FindingKind.DuplicateFile => "ui.kind.duplicate_file",
        FindingKind.ContainedCopy => "ui.kind.contained",
        FindingKind.TwoVersions => "ui.kind.two_versions",
        FindingKind.ResourceConflict => "ui.kind.conflict",
        FindingKind.IdenticalResources => "ui.kind.identical",
        FindingKind.GameOverride => "ui.kind.override",
        FindingKind.ScriptConflict => "ui.kind.script_conflict",
        FindingKind.ScriptSharedCode => "ui.kind.script_shared",
        FindingKind.WontLoad => "ui.kind.wont_load",
        FindingKind.Damaged => "ui.kind.damaged",
        FindingKind.WrongGame => "ui.kind.wrong_game",
        FindingKind.NeedsExtracting => "ui.kind.needs_extracting",
        FindingKind.Setting => "ui.kind.setting",
        _ => "ui.kind.note",
    });

    /// <summary>Filter category id (not shown to users).</summary>
    public string Category => Finding.Kind switch
    {
        FindingKind.ResourceConflict or FindingKind.ScriptConflict => "Conflicts",
        FindingKind.DuplicateFile or FindingKind.ContainedCopy or FindingKind.TwoVersions or FindingKind.ScriptSharedCode => "Duplicates",
        FindingKind.WontLoad or FindingKind.Damaged or FindingKind.WrongGame or FindingKind.NeedsExtracting or FindingKind.Setting => "Broken",
        FindingKind.GameOverride => "Overrides",
        _ => "Other",
    };

    public string Subtitle
    {
        get
        {
            var parts = new List<string> { KindText };
            if (Files.Count > 0) parts.Add(Files.Count == 1 ? Files[0].Folder : Loc.Plural("ui.files_count", Files.Count));
            if (_resources.Count > 0) parts.Add(Loc.Plural("ui.resources_count", _resources.Count));
            return string.Join("  ·  ", parts);
        }
    }
}
