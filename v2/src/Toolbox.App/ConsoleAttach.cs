using System.Runtime.InteropServices;

namespace Toolbox.App;

/// <summary>
/// <c>Toolbox.exe</c> là ứng dụng GUI (WinExe): gõ lệnh trong cmd/PowerShell thì tiến trình không có console và stdout không dùng
/// được. Khi đó gắn vào console của tiến trình cha (<c>AttachConsole(ATTACH_PARENT_PROCESS)</c>) trước khi .NET mở Console.Out.
/// stdout đã bị chuyển hướng (agent, script, client MCP) thì không làm gì. Chốt §11 P0 mục 4 ở T-503.
/// </summary>
internal static class ConsoleAttach
{
    private const uint AttachParentProcess = unchecked((uint)-1);
    private const int StdOutputHandle = -11;

    public static void AttachIfNeeded()
    {
        if (!OperatingSystem.IsWindows()) return;
        var h = GetStdHandle(StdOutputHandle);
        if (h != 0 && h != -1) return;
        AttachConsole(AttachParentProcess);
    }

    // Kiểu blittable nên DllImport chạy được dưới NativeAOT mà không cần AllowUnsafeBlocks.
#pragma warning disable SYSLIB1054
    [DllImport("kernel32.dll")]
    private static extern int AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int handle);
#pragma warning restore SYSLIB1054
}
