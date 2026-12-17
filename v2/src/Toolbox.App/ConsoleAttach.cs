using System.Runtime.InteropServices;

namespace Toolbox.App;

/// <summary>
/// <c>Toolbox.exe</c> là ứng dụng GUI (WinExe): gõ lệnh trong cmd/PowerShell thì tiến trình không có console và stdout không dùng
/// được. Khi đó gắn vào console của tiến trình cha (<c>AttachConsole(ATTACH_PARENT_PROCESS)</c>) trước khi .NET mở Console.Out.
/// stdout đã bị chuyển hướng (agent, script, client MCP) thì ghi UTF-8. Chốt §11 P0 mục 4 ở T-503.
/// </summary>
internal static class ConsoleAttach
{
    private const uint AttachParentProcess = unchecked((uint)-1);
    private const int StdOutputHandle = -11;

    public static void AttachIfNeeded()
    {
        if (!OperatingSystem.IsWindows()) return;
        var h = GetStdHandle(StdOutputHandle);
        if (h == 0 || h == -1) AttachConsole(AttachParentProcess);
        // Bị chuyển hướng (agent đọc qua pipe, script): .NET trên Windows ghi theo code page của console nên chữ tiếng Việt
        // thành '?'. Ghi UTF-8 không BOM. Không đổi Console.OutputEncoding để khỏi đổi code page của cửa sổ console cha.
        if (Console.IsOutputRedirected)
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
        if (Console.IsErrorRedirected)
            Console.SetError(new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
    }

    // Kiểu blittable nên DllImport chạy được dưới NativeAOT mà không cần AllowUnsafeBlocks.
#pragma warning disable SYSLIB1054
    [DllImport("kernel32.dll")]
    private static extern int AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int handle);
#pragma warning restore SYSLIB1054
}
