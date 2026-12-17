using System.Runtime.InteropServices;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

public sealed class RuntimeProbeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-path-").FullName;
    private static bool Win => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>Tạo file chạy giả in ra <paramref name="version"/> khi gọi với --version.</summary>
    private string Fake(string sub, string name, string version)
    {
        var d = Path.Combine(_dir, sub);
        Directory.CreateDirectory(d);
        if (Win)
        {
            File.WriteAllText(Path.Combine(d, name + ".cmd"), $"@echo {version}\r\n");
        }
        else if (!OperatingSystem.IsWindows())
        {
            var f = Path.Combine(d, name);
            File.WriteAllText(f, $"#!/bin/sh\necho '{version}'\n");
            File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return d;
    }

    [Fact]
    public void Tim_thay_runtime_va_doc_phien_ban()
    {
        var a = Fake("a", "npx", "10.9.0");
        Fake("a", "node", "v22.12.0");
        var b = Fake("b", "uvx", "uvx 0.9.0");
        Fake("b", "uv", "uv 0.9.0");
        var path = string.Join(Path.PathSeparator, a, b);

        var node = RuntimeProbe.Probe(Runtime.Node, path);
        Assert.True(node.Found);
        Assert.Equal("v22.12.0", node.Version); // phiên bản của node, không phải npx
        Assert.Null(node.InstallHint);
        Assert.Equal("uv 0.9.0", RuntimeProbe.Probe(Runtime.Uv, path).Version);
    }

    [Fact]
    public void Thieu_runtime_thi_de_xuat_lenh_cai()
    {
        var empty = Path.Combine(_dir, "empty");
        Directory.CreateDirectory(empty);
        var all = RuntimeProbe.ProbeAll(empty);
        Assert.All(all, r => Assert.False(r.Found));
        Assert.Equal("mise use -g node@lts", all.Single(r => r.Runtime == Runtime.Node).InstallHint);
        Assert.Equal("mise use -g dotnet@10", all.Single(r => r.Runtime == Runtime.Dotnet).InstallHint);
        Assert.Equal("mise use -g claude", all.Single(r => r.Runtime == Runtime.Claude).InstallHint);
        Assert.Equal("winget install --id Docker.DockerDesktop --exact", RuntimeProbe.InstallHint(Runtime.Docker, isWindows: true));
        Assert.Null(RuntimeProbe.InstallHint(Runtime.Docker, isWindows: false));
    }

    [Fact]
    public void Windows_dung_PATHEXT_noi_khac_can_quyen_chay()
    {
        var d = Path.Combine(_dir, "ext");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "npx.cmd"), "");
        File.WriteAllText(Path.Combine(d, "uvx"), ""); // không có quyền chạy
        Assert.Equal(Path.Combine(d, "npx.cmd"), RuntimeProbe.FindExecutable("npx", d, ".EXE;.CMD", isWindows: true));
        Assert.Null(RuntimeProbe.FindExecutable("npx", d, ".EXE", isWindows: true));
        Assert.Equal(Path.Combine(d, "npx.cmd"), RuntimeProbe.FindExecutable("npx.cmd", d, ".EXE;.CMD", isWindows: true));
        if (!Win) Assert.Null(RuntimeProbe.FindExecutable("uvx", d, null, isWindows: false));
    }
}
