using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Toolbox.Core.Install;

public enum Runtime { Node, Uv, Dotnet, Docker, Mise, Claude, Codex }

/// <summary>Kết quả dò một runtime. <see cref="Path"/> là file chạy tìm được; <see cref="InstallHint"/> là lệnh cài đề xuất khi thiếu.</summary>
public sealed record RuntimeInfo(Runtime Runtime, string Command, bool Found, string? Path, string? Version, string? InstallHint);

/// <summary>
/// Dò runtime cần để chạy server MCP và client (R-12). Lệnh chạy từng loại gói theo VS Code
/// (<c>npx</c>, <c>uvx</c>, <c>dnx</c>, <c>docker</c>, xem <see cref="RunSpecBuilder"/>), nên dò đúng các file đó.
/// Lệnh đề xuất khi thiếu: tên tool lấy từ registry của mise (<c>registry/*.toml</c>), cú pháp <c>mise use -g</c>
/// từ <c>docs/cli/use.md</c>; Docker Desktop và mise trên Windows qua winget (id trong <c>microsoft/winget-pkgs</c>).
/// </summary>
public static class RuntimeProbe
{
    private sealed record Def(string Command, string VersionCommand, string? MiseTool);

    private static readonly Dictionary<Runtime, Def> Defs = new()
    {
        [Runtime.Node] = new("npx", "node", "node@lts"),
        [Runtime.Uv] = new("uvx", "uv", "uv"),
        [Runtime.Dotnet] = new("dnx", "dotnet", "dotnet@10"), // dnx có từ .NET 10 SDK
        [Runtime.Docker] = new("docker", "docker", null),
        [Runtime.Mise] = new("mise", "mise", null),
        [Runtime.Claude] = new("claude", "claude", "claude"),
        [Runtime.Codex] = new("codex", "codex", "codex"),
    };

    /// <summary>Lệnh chạy của runtime (file cần có trên PATH).</summary>
    public static string CommandOf(Runtime r) => Defs[r].Command;

    /// <summary>Lệnh cài đề xuất khi thiếu, hoặc <c>null</c> nếu không có nguồn cài đã kiểm cho hệ điều hành này.</summary>
    public static string? InstallHint(Runtime r, bool isWindows)
    {
        if (Defs[r].MiseTool is { } tool) return $"mise use -g {tool}";
        if (!isWindows) return null;
        return r switch
        {
            Runtime.Docker => "winget install --id Docker.DockerDesktop --exact",
            Runtime.Mise => "winget install --id jdx.mise --exact",
            _ => null,
        };
    }

    /// <summary>Dò một runtime. <paramref name="pathEnv"/>, <paramref name="pathExt"/> mặc định lấy từ môi trường (để test truyền PATH giả).</summary>
    public static RuntimeInfo Probe(Runtime r, string? pathEnv = null, string? pathExt = null, bool readVersion = true)
    {
        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        pathEnv ??= Environment.GetEnvironmentVariable("PATH") ?? "";
        pathExt ??= Environment.GetEnvironmentVariable("PATHEXT");
        var def = Defs[r];
        var path = FindExecutable(def.Command, pathEnv, pathExt, isWindows);
        string? version = null;
        if (path is not null && readVersion)
        {
            var vexe = def.VersionCommand == def.Command ? path : FindExecutable(def.VersionCommand, pathEnv, pathExt, isWindows);
            if (vexe is not null) version = ReadVersion(vexe, pathEnv);
        }
        var hint = path is null ? InstallHint(r, isWindows) : null;
        return new RuntimeInfo(r, def.Command, path is not null, path, version, hint);
    }

    /// <summary>Dò mọi runtime cùng lúc (mỗi lần dò chạy <c>--version</c>, có cái chậm vài giây khi máy lạnh), giữ thứ tự.</summary>
    public static IReadOnlyList<RuntimeInfo> ProbeAll(string? pathEnv = null, string? pathExt = null) =>
        Enum.GetValues<Runtime>().AsParallel().AsOrdered().Select(r => Probe(r, pathEnv, pathExt)).ToList();

    /// <summary>Tìm file chạy theo PATH như shell: trên Windows thử từng đuôi trong PATHEXT, nơi khác cần quyền chạy.</summary>
    public static string? FindExecutable(string name, string pathEnv, string? pathExt, bool isWindows)
    {
        var exts = isWindows
            ? (string.IsNullOrEmpty(pathExt) ? ".COM;.EXE;.BAT;.CMD" : pathExt).Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [""];
        // Như cmd: tên đã có đuôi (cmd.exe, npx.cmd) thì thử đúng tên trước, không ghép thêm đuôi PATHEXT.
        if (isWindows && System.IO.Path.HasExtension(name)) exts = ["", .. exts];
        foreach (var dir in pathEnv.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var d = dir.Trim().Trim('"');
            if (d.Length == 0) continue;
            foreach (var ext in exts)
            {
                var candidate = System.IO.Path.Combine(d, name + ext.ToLowerInvariant());
                if (!File.Exists(candidate))
                {
                    candidate = System.IO.Path.Combine(d, name + ext);
                    if (!File.Exists(candidate)) continue;
                }
                if (isWindows || IsExecutable(candidate)) return candidate;
            }
        }
        return null;
    }

    private static bool IsExecutable(string file)
    {
        if (OperatingSystem.IsWindows()) return true;
        try { return (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0; }
        catch (IOException) { return false; }
    }

    /// <summary>Chạy <c>&lt;exe&gt; --version</c> tối đa 10 s, lấy dòng đầu không rỗng.</summary>
    private static string? ReadVersion(string exe, string pathEnv)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, "--version")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            psi.Environment["PATH"] = pathEnv;
            using var p = Process.Start(psi);
            if (p is null) return null;
            var stdout = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(10_000)) { try { p.Kill(true); } catch (InvalidOperationException) { } return null; }
            return stdout.Result.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { return null; }
    }
}
