using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Toolbox.App.ViewModels;
using Toolbox.App.Views;

namespace Toolbox.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm };
            window.FitToScreen();
            desktop.MainWindow = window;
            window.Opened += async (_, _) => await vm.InitializeAsync();
            desktop.ShutdownRequested += (_, _) => vm.StopAllRuns();
            window.Closing += (_, _) => vm.StopAllRuns();
            StartupProbe.AttachIfRequested(window, desktop);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
