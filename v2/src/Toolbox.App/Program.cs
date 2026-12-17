using Avalonia;
using Toolbox.Cli;

namespace Toolbox.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Có lệnh thì chạy CLI/MCP, không khởi tạo Avalonia (để `toolbox mcp` khởi động nhanh).
        if (CliEntry.IsCommand(args))
            return CliEntry.RunAsync(args, Console.Out, Console.Error).GetAwaiter().GetResult();

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia designer và test headless cũng dùng hàm này.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
