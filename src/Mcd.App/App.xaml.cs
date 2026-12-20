using System.Windows;
using System.Windows.Threading;
using Mcd.App.Infrastructure;
using Mcd.App.ViewModels;
using Mcd.Core.Localization;

namespace Mcd.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ErrorReporter.Log(ex);
        };

        var settings = AppSettings.Load();
        Loc.SetLanguage(settings.Language ?? Loc.BestMatch(System.Globalization.CultureInfo.CurrentUICulture));

        var vm = new MainViewModel(settings);
        if (vm.Settings.Theme != AppTheme.Dark)
            ThemeManager.Apply(vm.Settings.Theme);

        var window = new MainWindow { DataContext = vm };
        MainWindow = window;
        window.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorReporter.Show(e.Exception);
        e.Handled = true;
    }
}
