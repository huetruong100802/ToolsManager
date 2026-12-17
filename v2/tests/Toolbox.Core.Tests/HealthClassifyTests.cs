using System.Net;
using System.Net.Sockets;
using System.Text;
using Toolbox.Core.Health;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>T-211: mỗi mã lỗi R-26 kiểm bằng server giả thật sự chạy (<c>Toolbox.FakeMcp</c>) hoặc server HTTP giả.</summary>
public sealed class HealthClassifyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string FakeDll
    {
        get
        {
            var here = new DirectoryInfo(AppContext.BaseDirectory);
            var testsDir = here.Parent!.Parent!.Parent!.Parent!.FullName;
            return Path.Combine(testsDir, "Toolbox.FakeMcp", "bin", here.Parent!.Name, here.Name, "Toolbox.FakeMcp.dll");
        }
    }

    private static Task<HealthResult> Fake(string mode, TimeSpan? timeout = null) =>
        HealthChecker.CheckAsync(new StdioServerSpec("fake", ProbePaths.Dotnet, [FakeDll, mode]), timeout ?? TimeSpan.FromSeconds(30), Ct);

    [Fact]
    public async Task Server_gia_chay_duoc()
    {
        var r = await Fake("ok");
        Assert.True(r.Ok, r.Error);
        Assert.Equal(HealthCode.Ok, r.Code);
        Assert.Equal(["echo"], r.ToolNames);
    }

    [Fact]
    public async Task Rac_tren_stdout()
    {
        var r = await Fake("garbage");
        Assert.Equal(HealthCode.StdoutGarbage, r.Code);
        Assert.NotNull(r.Fix);
    }

    [Theory]
    [InlineData("port-busy", HealthCode.PortBusy)]
    [InlineData("missing-env", HealthCode.MissingEnv)]
    [InlineData("unauthorized", HealthCode.Unauthorized)]
    [InlineData("exit", HealthCode.Exited)]
    public async Task Loi_tu_stderr(string mode, string code)
    {
        var r = await Fake(mode);
        Assert.False(r.Ok);
        Assert.True(code == r.Code, r.Code + ": " + r.Error);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task Qua_han()
    {
        var r = await Fake("hang", TimeSpan.FromSeconds(3));
        Assert.Equal(HealthCode.Timeout, r.Code);
    }

    [Fact]
    public async Task Lenh_khong_ton_tai_va_thieu_runtime()
    {
        var r = await HealthChecker.CheckAsync(new StdioServerSpec("x", "khong-co-lenh-nay-tbx", []), ct: Ct);
        Assert.Equal(HealthCode.CommandNotFound, r.Code);

        var npx = HealthChecker.NotFound("npx");
        Assert.Equal(HealthCode.MissingRuntime, npx.Code);
        Assert.Equal(RuntimeProbe.InstallHint(Runtime.Node, OperatingSystem.IsWindows()), npx.Fix);
        Assert.Equal(HealthCode.MissingRuntime, HealthChecker.NotFound(@"C:\x\uvx.exe").Code);
    }

    [Fact]
    public async Task Thieu_bien_bat_buoc_kiem_truoc_khi_chay_va_khong_lo_gia_tri()
    {
        var spec = ServerRunSpec.Stdio("b", "khong-chay-toi-day", [], new Dictionary<string, string> { ["A"] = "bí-mật", ["B"] = "" });
        var r = await HealthChecker.CheckAsync(spec, ["A", "B", "C"], ct: Ct);
        Assert.Equal(HealthCode.MissingEnv, r.Code);
        Assert.Contains("B, C", r.Error);
        Assert.DoesNotContain("bí-mật", r.Error + r.Fix);
    }

    [Fact]
    public async Task Server_tu_xa_tra_401()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = Task.Run(async () =>
        {
            while (!Ct.IsCancellationRequested)
            {
                using var c = await listener.AcceptTcpClientAsync(Ct);
                var s = c.GetStream();
                var buf = new byte[8192];
                _ = await s.ReadAsync(buf, Ct);
                var body = "{\"error\":\"unauthorized\"}";
                var resp = $"HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
                await s.WriteAsync(Encoding.ASCII.GetBytes(resp), Ct);
            }
        }, Ct);

        var spec = new ServerRunSpec("r", SpecType.Http, null, [], new Dictionary<string, string>(), $"http://127.0.0.1:{port}/mcp",
            new Dictionary<string, string> { ["Authorization"] = "Bearer sai" });
        var r = await HealthChecker.CheckAsync(spec, timeout: TimeSpan.FromSeconds(15), ct: Ct);
        Assert.False(r.Ok);
        Assert.Equal(HealthCode.Unauthorized, r.Code);
        Assert.DoesNotContain("Bearer sai", r.Error);
        listener.Stop();
    }

    [Theory]
    [InlineData("Error: listen EADDRINUSE: address already in use 127.0.0.1:8080", HealthCode.PortBusy)]
    [InlineData("OSError: [Errno 98] Address already in use", HealthCode.PortBusy)]
    [InlineData("Only one usage of each socket address (protocol/network address/port) is normally permitted.", HealthCode.PortBusy)]
    [InlineData("GITHUB_PERSONAL_ACCESS_TOKEN not set", HealthCode.MissingEnv)]
    [InlineData("Missing required environment variable: NOTION_TOKEN", HealthCode.MissingEnv)]
    [InlineData("Error: Invalid API key provided", HealthCode.Unauthorized)]
    [InlineData("HTTP 403 Forbidden", HealthCode.Unauthorized)]
    public void Phan_loai_thong_bao_thuong_gap(string stderr, string code) =>
        Assert.Equal(code, HealthChecker.Classify(1, [stderr], 0, new IOException("MCP server process exited unexpectedly (exit code: 1)"), TimeSpan.FromSeconds(1)).Code);
}
