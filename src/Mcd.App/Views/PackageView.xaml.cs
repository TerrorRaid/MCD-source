using System.IO;
using System.Windows;
using System.Windows.Controls;
using Mcd.App.ViewModels;

namespace Mcd.App.Views;

public partial class PackageView : UserControl
{
    public PackageView() => InitializeComponent();

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } p
                    && p[0].EndsWith(".package", StringComparison.OrdinalIgnoreCase)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not PackageViewModel vm || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
        e.Handled = true;
        if (File.Exists(paths[0])) await vm.OpenAsync(paths[0]);
    }
}
