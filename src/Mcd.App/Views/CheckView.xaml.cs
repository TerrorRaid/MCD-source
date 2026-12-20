using System.Windows;
using System.Windows.Controls;
using Mcd.App.ViewModels;

namespace Mcd.App.Views;

public partial class CheckView : UserControl
{
    public CheckView()
    {
        InitializeComponent();
        DragLeave += (_, _) => Highlight(false);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        bool ok = e.Data.GetDataPresent(DataFormats.FileDrop) && DataContext is CheckViewModel { Busy: false };
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        Highlight(ok);
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        Highlight(false);
        if (DataContext is not CheckViewModel vm || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        await vm.CheckAsync(paths);
    }

    private void Highlight(bool on) =>
        DropZone.SetResourceReference(Border.BorderBrushProperty, on ? "AccentBrush" : "LineBrush");
}
