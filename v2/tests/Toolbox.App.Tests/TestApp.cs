using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Toolbox.App.Tests.TestApp))]

namespace Toolbox.App.Tests;

/// <summary>Headless có vẽ thật bằng Skia (để chụp ảnh §5.8), font Inter nhúng sẵn nên ảnh giống nhau trên mọi máy.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
