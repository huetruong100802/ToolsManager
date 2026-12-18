using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toolbox.Core.Shim;

/// <summary>Trạng thái lệnh <c>toolbox</c> trên PATH.</summary>
public sealed record ShimStatus(string Dir, IReadOnlyList<string> Files, bool Installed, bool Foreign, bool DirOnPath, string? Target);

/// <summary>
/// Shim lệnh <c>toolbox</c> (T-503, R-50): file chữ gọi <c>Toolbox.exe</c>. Windows: <c>%LOCALAPPDATA%\Toolbox2\bin</c> chứa
/// <c>toolbox.cmd</c> (cmd/PowerShell) và <c>toolbox</c> (sh, cho Git Bash), thư mục được thêm vào PATH của người dùng
/// (<c>HKCU\Environment</c>, cách của <c>uv tool update-shell</c> và thư mục <c>Links</c> của WinGet — research §8).
/// Nơi khác: <c>~/.local/bin/toolbox</c> (sh); không sửa file cấu hình shell. Không ghi đè/xoá file không có dòng đánh dấu.
/// </summary>
public sealed class CommandShim(string dir, string target, bool windows)
{
    public const string Marker = "toolbox2-shim";

    // Chỉ chuẩn hoá đường dẫn khi đúng hệ điều hành đang chạy (test dựng shim Windows trên Linux).
    public string Dir { get; } = windows == OperatingSystem.IsWindows() ? Path.GetFullPath(dir) : dir;
    public string Target { get; } = windows == OperatingSystem.IsWindows() ? Path.GetFullPath(target) : target;

    /// <summary>Thư mục shim mặc định; biến <c>TOOLBOX2_BIN</c> đổi được (test).</summary>
    public static string DefaultDir(Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        if (env("TOOLBOX2_BIN") is { Length: > 0 } custom) return custom;
        return OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toolbox2", "bin")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
    }

    /// <summary>Shim cho exe đang chạy, ở thư mục mặc định.</summary>
    public static CommandShim ForCurrentProcess() =>
        new(DefaultDir(), Environment.ProcessPath ?? throw new InvalidOperationException("Không biết đường dẫn exe."), OperatingSystem.IsWindows());

    /// <summary>Tên file và nội dung từng shim.</summary>
    public IReadOnlyList<(string Name, string Text)> Render()
    {
        var sh = $"#!/bin/sh\n# {Marker}: do Toolbox tạo, gỡ ở Toolbox (Cài đặt)\nexec \"{ShPath(Target)}\" \"$@\"\n";
        if (!windows) return [("toolbox", sh)];
        // File batch: cmd chờ exe chạy xong (kể cả exe GUI) rồi trả mã thoát của nó.
        var cmd = $"@echo off\r\nrem {Marker}: do Toolbox tạo, gỡ ở Toolbox (Cài đặt)\r\n\"{Target}\" %*\r\nexit /b %ERRORLEVEL%\r\n";
        return [("toolbox.cmd", cmd), ("toolbox", sh)];
    }

    /// <summary>Đường dẫn trong script sh: Windows <c>C:\a\b</c> thành <c>/c/a/b</c> (Git Bash); nơi khác giữ nguyên.</summary>
    private string ShPath(string p) =>
        windows && p.Length > 2 && p[1] == ':' ? "/" + char.ToLowerInvariant(p[0]) + p[2..].Replace('\\', '/') : p;

    public ShimStatus Status(string? pathVariable = null)
    {
        var files = Render().Select(f => Path.Combine(Dir, f.Name)).ToList();
        var existing = files.Where(File.Exists).ToList();
        var foreign = existing.Any(f => !IsOurs(f));
        var installed = existing.Count == files.Count && !foreign;
        string? target = null;
        if (installed)
        {
            var text = File.ReadAllText(files[0]);
            target = Render()[0].Text == text ? Target : "(exe khác)";
        }
        return new ShimStatus(Dir, files, installed, foreign, OnPath(Dir, pathVariable ?? Environment.GetEnvironmentVariable("PATH"), windows), target);
    }

    private static bool IsOurs(string file)
    {
        try { return File.ReadLines(file).Take(3).Any(l => l.Contains(Marker, StringComparison.Ordinal)); }
        catch (IOException) { return false; }
    }

    /// <summary>Ghi shim. Từ chối (trả lỗi) nếu đã có file cùng tên không do Toolbox tạo.</summary>
    public string? Install()
    {
        Directory.CreateDirectory(Dir);
        var files = Render();
        foreach (var (name, _) in files)
        {
            var p = Path.Combine(Dir, name);
            if (File.Exists(p) && !IsOurs(p)) return $"Đã có {p} không do Toolbox tạo; không ghi đè.";
        }
        foreach (var (name, text) in files)
        {
            var p = Path.Combine(Dir, name);
            File.WriteAllText(p, text);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        return null;
    }

    /// <summary>Xoá shim do Toolbox tạo (file khác giữ nguyên).</summary>
    public void Remove()
    {
        foreach (var (name, _) in Render())
        {
            var p = Path.Combine(Dir, name);
            if (File.Exists(p) && IsOurs(p)) File.Delete(p);
        }
    }

    // ---------------- PATH ----------------

    /// <summary>Thư mục có trong chuỗi PATH không (Windows không phân biệt hoa thường, bỏ dấu \ cuối).</summary>
    public static bool OnPath(string dir, string? path, bool windows)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var cmp = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var want = Trim(dir);
        return path.Split(windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries).Any(p => string.Equals(Trim(p), want, cmp));
    }

    private static string Trim(string p) => p.Trim().Trim('"').TrimEnd('\\', '/');

    /// <summary>Chuỗi PATH sau khi thêm thư mục vào cuối (không thêm trùng).</summary>
    public static string AppendPath(string? path, string dir, bool windows)
    {
        if (OnPath(dir, path, windows)) return path!;
        var sep = windows ? ';' : ':';
        return string.IsNullOrEmpty(path) ? dir : path.TrimEnd(sep) + sep + dir;
    }

    /// <summary>Chuỗi PATH sau khi bỏ thư mục.</summary>
    public static string RemovePath(string? path, string dir, bool windows)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var cmp = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var sep = windows ? ';' : ':';
        return string.Join(sep, path.Split(sep).Where(p => !string.Equals(Trim(p), Trim(dir), cmp)));
    }

    /// <summary>
    /// Thêm/bỏ thư mục khỏi PATH của người dùng (<c>HKCU\Environment\Path</c>, giữ kiểu REG_EXPAND_SZ), rồi báo
    /// <c>WM_SETTINGCHANGE</c> "Environment" để cửa sổ mở sau thấy PATH mới. Terminal đang mở phải mở lại.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void SetUserPath(string dir, bool add)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Environment", writable: true);
        var current = key.GetValue("Path", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var kind = current is null ? Microsoft.Win32.RegistryValueKind.ExpandString : key.GetValueKind("Path");
        var next = add ? AppendPath(current, dir, true) : RemovePath(current, dir, true);
        if (next == (current ?? "")) return;
        key.SetValue("Path", next, kind is Microsoft.Win32.RegistryValueKind.String ? kind : Microsoft.Win32.RegistryValueKind.ExpandString);
        Broadcast();
    }

    [SupportedOSPlatform("windows")]
    public static string? UserPath()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Environment");
        return key?.GetValue("Path", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    [SupportedOSPlatform("windows")]
    private static void Broadcast()
    {
        var text = Marshal.StringToHGlobalUni("Environment");
        try { SendMessageTimeoutW(0xFFFF, 0x001A, 0, text, 0x0002, 5000, out _); }
        finally { Marshal.FreeHGlobal(text); }
    }

#pragma warning disable SYSLIB1054 // blittable, chạy được dưới NativeAOT
    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(nint hWnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
#pragma warning restore SYSLIB1054
}
