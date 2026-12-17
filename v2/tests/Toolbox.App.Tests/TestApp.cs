using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Toolbox.App.Tests.TestApp))]

namespace Toolbox.App.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
