using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Mcd.App.Infrastructure;
using Mcd.Core;
using Mcd.Core.Localization;
using Mcd.Core.Packages;
using Mcd.Core.Scanning;
using Microsoft.Win32;

namespace Mcd.App.ViewModels;

/// <summary>One row of the package viewer's resource list.</summary>
public sealed class ResourceRowViewModel : ObservableObject
{
    public ResourceRowViewModel(ResourceInfo info, IReadOnlyList<ModFile>? sharedWith, Severity? conflict)
    {
        Info = info;
        SharedWith = sharedWith ?? Array.Empty<ModFile>();
        Conflict = conflict;
    }

    public ResourceInfo Info { get; }
    public IReadOnlyList<ModFile> SharedWith { get; }
    /// <summary>Set when the last scan reported this resource as a conflict (Info = replaces a game resource).</summary>
    public Severity? Conflict { get; }

    public string TypeName => Info.TypeName;
    public string Name => Info.Name ?? "";
    public string KeyText => Info.Key.ToString();
    public string Instance => Info.Key.Instance.ToString("X16");
    public string SizeText => FileViewModel.FormatSize(Info.Entry.MemSize);
    public uint Size => Info.Entry.MemSize;
    public int SharedCount => SharedWith.Count;
    public string SharedText => SharedWith.Count switch
    {
        0 => "",
        1 => SharedWith[0].Name,
        _ => Loc.Plural("ui.pv.shared_many", SharedWith.Count),
    };
    public bool IsConflict => Conflict is > Severity.Info;
    public Severity Severity => Conflict ?? Severity.Info;
    public string Category => Info.Class switch
    {
        ResourceClass.Tuning or ResourceClass.SimData => "Tuning",
        ResourceClass.CasPart => "Cas",
        ResourceClass.ObjectDefinition or ResourceClass.CatalogEntry => "Objects",
        ResourceClass.Image => "Images",
        ResourceClass.StringTable => "Strings",
        _ => "Other",
    };

    public void Refresh() => RaiseAllChanged();
}

/// <summary>Look inside one .package: what it contains, what it shares with other mods, and a preview.</summary>
public sealed class PackageViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private PackageContents? _contents;
    private ResourceRowViewModel? _selected;
    private ResourcePreview? _preview;
    private BitmapImage? _image;
    private string _filter = "All";
    private string _search = "";
    private bool _busy;
    private string _error = "";
    private int _loadId;

    public PackageViewModel(MainViewModel main)
    {
        _main = main;
        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = o => o is ResourceRowViewModel r && Matches(r);
        OpenCommand = new RelayCommand(Pick, () => !Busy);
        ExportCommand = new RelayCommand(Export, () => Selected is { Info.Readable: true } && _contents is not null);
        CopyKeyCommand = new RelayCommand(() => { if (Selected is not null) Clipboard.SetText(Selected.KeyText); }, () => Selected is not null);
        ShowFileCommand = new RelayCommand(() => { if (_contents is not null) Shell.ShowInExplorer(_contents.Path); }, () => _contents is not null);
        CheckFileCommand = new RelayCommand(() =>
        {
            if (_contents is null) return;
            _main.Page = "Check";
            _ = _main.Check.CheckAsync(new[] { _contents.Path });
        }, () => _contents is not null && !Busy);
        OpenSharedCommand = new RelayCommand(p => { if (p is ModFile f) _ = OpenAsync(f.FullPath); });
    }

    public ObservableCollection<ResourceRowViewModel> Rows { get; } = new();
    public ICollectionView View { get; }

    public ICommand OpenCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand CopyKeyCommand { get; }
    public ICommand ShowFileCommand { get; }
    public ICommand CheckFileCommand { get; }
    public ICommand OpenSharedCommand { get; }

    public bool HasPackage => _contents is not null;
    public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string Error { get => _error; private set => Set(ref _error, value); }

    public string FileName => _contents is null ? "" : Path.GetFileName(_contents.Path);
    public string FilePath => _contents?.Path ?? "";
    public string Summary
    {
        get
        {
            if (_contents is null) return "";
            var ix = _contents.Index;
            if (!ix.IsUsable) return ix.ErrorText.ToString();
            return Loc.T("ui.pv.summary",
                ("resources", Rows.Count),
                ("size", FileViewModel.FormatSize(_contents.FileSize)),
                ("unpacked", FileViewModel.FormatSize(_contents.TotalMemSize)),
                ("version", $"{ix.Major}.{ix.Minor}"));
        }
    }
    public string SharedSummary
    {
        get
        {
            if (_contents is null) return "";
            if (_main.LastResult is null) return Loc.T("ui.pv.shared_no_scan");
            int shared = Rows.Count(r => r.SharedCount > 0);
            int conflicts = Rows.Count(r => r.IsConflict);
            return shared == 0 ? Loc.T("ui.pv.shared_none")
                : Loc.T("ui.pv.shared_summary", ("shared", shared), ("conflicts", conflicts));
        }
    }
    public string ShownText => Loc.T("ui.pv.shown", ("shown", View.Cast<object>().Count()), ("total", Rows.Count));

    public string Filter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) Requery(); }
    }

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value)) Requery(); }
    }

    public ResourceRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            LoadPreview();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectedShared));
            OnPropertyChanged(nameof(SelectedDetails));
            OnPropertyChanged(nameof(SelectedConflictText));
        }
    }

    public bool HasSelection => Selected is not null;
    public IReadOnlyList<ModFile> SelectedShared => Selected?.SharedWith ?? Array.Empty<ModFile>();
    public string SelectedDetails => Selected is null ? "" : Loc.T("ui.pv.details",
        ("size", FileViewModel.FormatSize(Selected.Info.Entry.MemSize)),
        ("stored", FileViewModel.FormatSize(Selected.Info.Entry.FileSize)),
        ("compression", Selected.Info.CompressionText));
    public string SelectedConflictText => Selected?.Conflict switch
    {
        null => "",
        Severity.Info => Loc.T("ui.pv.replaces_game"),
        _ => Loc.T("ui.pv.in_conflict"),
    };

    public bool ShowText => _preview?.Kind is PreviewKind.Text or PreviewKind.Hex or PreviewKind.Error;
    public bool ShowImage => _image is not null;
    public string PreviewText => _preview?.Text ?? "";
    public string PreviewNote => _preview?.Note?.ToString() ?? "";
    public BitmapImage? PreviewImage => _image;
    public bool PreviewIsHex => _preview?.Kind == PreviewKind.Hex;

    public void RefreshTexts()
    {
        foreach (var r in Rows) r.Refresh();
        RaiseAllChanged();
    }

    // ------------------------------------------------------------------ opening

    private void Pick()
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.T("ui.pv.pick"),
            Filter = Loc.T("ui.pv.filter_packages") + "|*.package|" + Loc.T("ui.check.filter_all") + "|*.*",
        };
        if (Directory.Exists(_main.Scan.ModsFolder)) dlg.InitialDirectory = _main.Scan.ModsFolder;
        if (dlg.ShowDialog() == true) _ = OpenAsync(dlg.FileName);
    }

    /// <summary>Opens a package (from the picker, a drop, or "View contents" elsewhere in the app).</summary>
    public async Task OpenAsync(string path)
    {
        int id = ++_loadId;
        Busy = true;
        Error = "";
        try
        {
            var contents = await Task.Run(() => PackageContents.Open(path));
            var scan = _main.LastResult;
            var shared = scan is null ? null : await Task.Run(() => contents.SharedWith(scan));
            var conflicts = scan is null ? null : contents.ConflictsIn(scan);
            if (id != _loadId) return;   // another file was opened meanwhile

            _contents = contents;
            Selected = null;
            Rows.Clear();
            foreach (var i in contents.Items)
                Rows.Add(new ResourceRowViewModel(i,
                    shared is not null && shared.TryGetValue(i.Key, out var s) ? s : null,
                    conflicts is not null && conflicts.TryGetValue(i.Key, out var c) ? c : null));
            if (!contents.Index.IsUsable) Error = contents.Index.ErrorText.ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
        }
        finally
        {
            if (id == _loadId) Busy = false;
            RaiseAllChanged();
            View.Refresh();
        }
    }

    // ------------------------------------------------------------------ list

    private bool Matches(ResourceRowViewModel r)
    {
        bool kind = _filter switch
        {
            "All" => true,
            "Shared" => r.SharedCount > 0 || r.Conflict is not null,
            _ => r.Category == _filter,
        };
        if (!kind) return false;
        if (_search.Length == 0) return true;
        return r.Name.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || r.TypeName.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || r.KeyText.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }

    private void Requery()
    {
        View.Refresh();
        OnPropertyChanged(nameof(ShownText));
    }

    // ------------------------------------------------------------------ preview

    private void LoadPreview()
    {
        _preview = null;
        _image = null;
        if (_contents is not null && Selected is { } r)
        {
            _preview = _contents.Preview(r.Info);
            if (_preview.Kind == PreviewKind.Image && _preview.Image is { } bytes)
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = new MemoryStream(bytes);
                    bmp.EndInit();
                    bmp.Freeze();
                    _image = bmp;
                }
                catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or InvalidOperationException)
                {
                    // Some game thumbnails are JPEGs with extra data WPF can't decode: show the bytes instead.
                    _preview = new ResourcePreview
                    {
                        Kind = PreviewKind.Hex,
                        Text = PackageContents.HexDump(bytes, PackageContents.HexBytes),
                        Note = LocText.Of("ui.pv.image_failed"),
                    };
                }
            }
        }
        OnPropertyChanged(nameof(ShowText));
        OnPropertyChanged(nameof(ShowImage));
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(PreviewNote));
        OnPropertyChanged(nameof(PreviewImage));
        OnPropertyChanged(nameof(PreviewIsHex));
    }

    private void Export()
    {
        if (_contents is null || Selected is null) return;
        byte[] data;
        try { data = _contents.ReadData(Selected.Info); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MessageBox.Show(ex.Message, Loc.T("ui.pv.title"));
            return;
        }
        var dlg = new SaveFileDialog
        {
            Title = Loc.T("ui.pv.export"),
            FileName = PackageContents.ExportName(Selected.Info, data),
            Filter = Loc.T("ui.check.filter_all") + "|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        try { File.WriteAllBytes(dlg.FileName, data); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, Loc.T("ui.pv.title"));
        }
    }
}
