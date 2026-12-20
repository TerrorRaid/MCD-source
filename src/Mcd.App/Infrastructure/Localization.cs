using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using Mcd.Core.Localization;

namespace Mcd.App.Infrastructure;

/// <summary>Bindable view of the translations; tells WPF to refresh every string when the language changes.</summary>
public sealed class LocBridge : INotifyPropertyChanged
{
    public static LocBridge Instance { get; } = new();

    private LocBridge()
    {
        Loc.LanguageChanged += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => Loc.T(key);
}

/// <summary>
/// XAML: Text="{l:T ui.scan.title}". Produces a binding, so the text follows language
/// changes without restarting the app.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string key) { Key = key; }

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]") { Source = LocBridge.Instance, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
