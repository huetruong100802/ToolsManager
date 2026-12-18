using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Toolbox.App;

/// <summary>Số đo của spike T-002 (ngưỡng ADR-014 D7).</summary>
public sealed record StartupMeasure(long StartupMs, long IdleWorkingSetMb, long IdlePrivateMb, string Os, string Runtime);

/// <summary>
/// Công cụ đo cho spike T-002, không phải tính năng: chỉ bật khi có biến môi trường <c>TOOLBOX_PROBE_OUT</c>.
/// Đo từ lúc tiến trình bắt đầu tới khi cửa sổ vẽ xong khung đầu, rồi chờ 3 giây rảnh để đo RAM, ghi JSON và thoát.
/// </summary>
internal static class StartupProbe
{
    public static void AttachIfRequested(Window window, IClassicDesktopStyleApplicationLifetime desktop)
    {
        var outPath = Environment.GetEnvironmentVariable("TOOLBOX_PROBE_OUT");
        if (string.IsNullOrEmpty(outPath)) return;

        window.Opened += (_, _) => Dispatcher.UIThread.Post(async () =>
        {
            var proc = Process.GetCurrentProcess();
            var startupMs = (long)(DateTime.Now - proc.StartTime).TotalMilliseconds;
            await Task.Delay(3000);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            proc.Refresh();
            var m = new StartupMeasure(startupMs, proc.WorkingSet64 / (1024 * 1024), proc.PrivateMemorySize64 / (1024 * 1024),
                System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
            await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(m, ProbeJson.Default.StartupMeasure));
            desktop.Shutdown();
        }, DispatcherPriority.Background);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StartupMeasure))]
internal sealed partial class ProbeJson : JsonSerializerContext;
