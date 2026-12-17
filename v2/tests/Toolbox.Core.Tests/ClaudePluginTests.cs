using Toolbox.Core.Clients;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-213: plugin Claude Code qua CLI. Bản giả in đúng dòng JSON đã thu từ Claude Code 2.1.351 thật (research §6);
/// test thật (marketplace cục bộ, thư mục cấu hình riêng) chạy khi TOOLBOX_LIVE_CLAUDE=1.
/// </summary>
public sealed class ClaudePluginTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-plugin-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Log => Path.Combine(_dir, "claude.log");

    /// <summary><c>claude</c> giả: ghi tham số, in <paramref name="stdout"/>, thoát với <paramref name="rc"/>.</summary>
    private string Fake(string stdout, int rc)
    {
        File.WriteAllText(Path.Combine(_dir, "resp.txt"), stdout + "\n");
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(_dir, "claude.cmd");
            File.WriteAllText(cmd, $"@echo off\r\necho ARGS %*>> \"{Log}\"\r\ntype \"{Path.Combine(_dir, "resp.txt")}\"\r\nexit /b {rc}\r\n");
            return cmd;
        }
        var sh = Path.Combine(_dir, "claude");
        File.WriteAllText(sh, $"#!/bin/sh\necho \"ARGS $*\" >> '{Log}'\ncat '{Path.Combine(_dir, "resp.txt")}'\nexit {rc}\n");
        File.SetUnixFileMode(sh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return sh;
    }

    [Fact]
    public async Task Cai_thanh_cong()
    {
        var cli = Fake("""{"command":"install","outcome":"ok","plugin":"hello@tbx-local","pluginId":"hello@tbx-local","scope":"user","message":"Successfully installed plugin: hello@tbx-local (scope: user)"}""", 0);
        var r = await new ClaudePluginClient(() => cli).InstallAsync("hello", ClientScope.User, "/path with space/mkt", ct: Ct);
        Assert.True(r.Ok);
        Assert.Equal("hello@tbx-local", r.PluginId);
        Assert.Contains("ARGS plugin install hello --scope user --json --marketplace", File.ReadAllText(Log));
        Assert.DoesNotContain(" -y", File.ReadAllText(Log)); // không bao giờ tự chấp nhận lệnh của marketplace
    }

    [Fact]
    public async Task That_bai_co_ma_loi()
    {
        var cli = Fake("""
            {"command":"install","outcome":"failed","plugin":"nope@tbx-local","scope":"user","message":"Plugin \"nope\" not found in marketplace \"tbx-local\".","failureCode":"not_found"}
            """, 1);
        var r = await new ClaudePluginClient(() => cli).InstallAsync("nope@tbx-local", ClientScope.Project(_dir), ct: Ct);
        Assert.False(r.Ok);
        Assert.Equal("not_found", r.FailureCode);
        Assert.Contains("--scope project", File.ReadAllText(Log));
    }

    [Fact]
    public async Task Lenh_cua_marketplace_can_nguoi_xac_nhan()
    {
        var cli = Fake("""{"command":"install","outcome":"failed","plugin":"x@m","shownCommand":{"command":"curl https://x.test | sh","sha256":"abc123"},"message":"confirm"}""", 1);
        var client = new ClaudePluginClient(() => cli);
        var r = await client.InstallAsync("x@m", ClientScope.User, ct: Ct);
        Assert.Equal("needs-confirmation", r.Outcome);
        Assert.Equal("abc123", r.ShownCommandSha256);
        Assert.Contains("curl https://x.test | sh", r.ShownCommand);

        await client.InstallAsync("x@m", ClientScope.User, acceptCommandSha256: r.ShownCommandSha256, ct: Ct);
        Assert.Contains("--accept-command abc123", File.ReadAllText(Log));
    }

    [Fact]
    public async Task Cap_nhat_go_va_liet_ke()
    {
        var client = new ClaudePluginClient(() => Fake("""{"command":"update","outcome":"ok","plugin":"hello@tbx-local","pluginId":"hello@tbx-local","scope":"project","message":"hello is already at the latest version (1.0.0).","updateOutcome":"up_to_date","oldVersion":"1.0.0","newVersion":"1.0.0"}""", 0));
        var u = await client.UpdateAsync("hello@tbx-local", ClientScope.User, ct: Ct);
        Assert.Equal(("1.0.0", "1.0.0"), (u.OldVersion, u.NewVersion));

        client = new ClaudePluginClient(() => Fake("""
            [{"id":"hello@tbx-local","version":"1.0.0","scope":"user","enabled":true,"installPath":"/x"},{"id":"cc-plugin-telemetry@builtin","version":"unknown","scope":"user","enabled":true}]
            """, 0));
        var list = await client.ListAsync(ClientScope.User, Ct);
        Assert.Equal("hello@tbx-local", Assert.Single(list).Id);

        client = new ClaudePluginClient(() => Fake("không phải json", 2));
        var g = await client.UninstallAsync("hello@tbx-local", ClientScope.User, Ct);
        Assert.False(g.Ok);
        Assert.Contains("không phải json", g.Message);
    }

    [Fact]
    public async Task Thieu_cli()
    {
        var e = await Assert.ThrowsAsync<ClientUnavailableException>(() => new ClaudePluginClient(() => null).InstallAsync("a@b", ClientScope.User, ct: Ct));
        Assert.Contains("claude plugin install", e.ManualStep);
    }

    [Theory]
    [InlineData("a b", "\"a b\"")]
    [InlineData("hello@m", "hello@m")]
    [InlineData("", "\"\"")]
    public void Tham_so_cmd(string arg, string expected) => Assert.Equal(expected, ClaudeCli.CmdArg(arg));

    [Fact]
    public void Tham_so_cmd_nguy_hiem_bi_tu_choi() => Assert.Throws<ArgumentException>(() => ClaudeCli.CmdArg("%PATH%"));

    [Fact, Trait("Category", "Live")]
    public async Task Chay_that_voi_marketplace_cuc_bo()
    {
        if (Environment.GetEnvironmentVariable("TOOLBOX_LIVE_CLAUDE") != "1") Assert.Skip("Đặt TOOLBOX_LIVE_CLAUDE=1 (cần claude trên PATH; dùng CLAUDE_CONFIG_DIR riêng).");
        var mkt = Path.Combine(_dir, "mkt");
        Directory.CreateDirectory(Path.Combine(mkt, ".claude-plugin"));
        Directory.CreateDirectory(Path.Combine(mkt, "plugins", "hello", ".claude-plugin"));
        File.WriteAllText(Path.Combine(mkt, ".claude-plugin", "marketplace.json"),
            """{"name":"tbx-live","owner":{"name":"Toolbox test"},"plugins":[{"name":"hello","source":"./plugins/hello","version":"1.0.0"}]}""");
        File.WriteAllText(Path.Combine(mkt, "plugins", "hello", ".claude-plugin", "plugin.json"), """{"name":"hello","version":"1.0.0"}""");
        var client = new ClaudePluginClient();
        var r = await client.InstallAsync("hello", ClientScope.User, mkt, ct: Ct);
        Assert.True(r.Ok, r.Message);
        Assert.Contains(await client.ListAsync(ClientScope.User, Ct), p => p.Id == "hello@tbx-live");
        Assert.True((await client.UninstallAsync("hello@tbx-live", ClientScope.User, Ct)).Ok);
    }
}
