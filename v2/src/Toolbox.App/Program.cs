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
        {
            ConsoleAttach.AttachIfNeeded();
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                // Lần Ctrl+C đầu: dừng êm (lệnh run dừng tiến trình nó bật); lần sau: thoát ngay.
                if (cts.IsCancellationRequested) return;
                e.Cancel = true;
                cts.Cancel();
            };
            return CliEntry.RunAsync(args, Console.Out, Console.Error, cts.Token).GetAwaiter().GetResult();
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia designer và test headless cũng dùng hàm này.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
