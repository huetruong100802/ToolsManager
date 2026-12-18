using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Toolbox.Core.Agents;
using Toolbox.Core.Catalog;
using Toolbox.Core.Health;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-502: client SDK MCP nói chuyện với <c>Toolbox.dll mcp --agent …</c> thật (tiến trình riêng, thư mục dữ liệu riêng). mise giả
/// là script shell trên PATH nên chỉ chạy trên Linux/macOS; mise thật ở <see cref="Mcp_that_run_task_bang_mise_that"/>.
/// </summary>
public sealed class McpAgentToolsTests
{
    public static readonly string[] ToolNames = ["logs", "project", "propose_install", "run_task", "search", "show", "status", "stop"];

    private static string ToolboxDll()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        return Path.Combine(here.Parent!.Parent!.Parent!.Parent!.Parent!.FullName, "src", "Toolbox.App", "bin", here.Parent!.Name, here.Name, "Toolbox.dll");
    }

    private static async Task<McpClient> Connect(string dataDir, string? agent, string? pathPrefix = null)
    {
        var env = new Dictionary<string, string?> { ["TOOLBOX2_DATA"] = dataDir };
        if (pathPrefix is not null) env["PATH"] = pathPrefix + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        List<string> args = [ToolboxDll(), "mcp"];
        if (agent is not null) args.AddRange(["--agent", agent]);
        return await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "toolbox", Command = ProbePaths.Dotnet, Arguments = args, EnvironmentVariables = env,
        }), new McpClientOptions { ClientInfo = new Implementation { Name = "test-client", Version = "9.9" } },
            cancellationToken: TestContext.Current.CancellationToken);
    }

    private static async Task<(bool Error, string Text)> Call(McpClient c, string tool, Dictionary<string, object?>? args = null)
    {
        var r = await c.CallToolAsync(tool, args, cancellationToken: TestContext.Current.CancellationToken);
        return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text)));
    }

    /// <summary>Script <c>mise</c> giả: in tên task, task "fail" thoát mã 3, task "serve" in dòng sẵn sàng rồi chạy mãi.</summary>
    private static string FakeMise(string dir)
    {
        var bin = Directory.CreateDirectory(Path.Combine(dir, "bin")).FullName;
        var path = Path.Combine(bin, "mise");
        File.WriteAllText(path, """
            #!/bin/sh
            for last; do :; done
            echo "mise giả chạy $last trong $(pwd)"
            if [ "$last" = "fail" ]; then echo "lỗi biên dịch" >&2; exit 3; fi
            if [ "$last" = "serve" ]; then echo "Now listening on: http://localhost:5050"; exec sleep 60; fi
            exit 0
            """.Replace("\r\n", "\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return bin;
    }

    private const string MiseToml = """
        [tasks.build]
        run = "echo build"

        [tasks.test]
        run = "echo test"
        depends = ["build"]

        [tasks.fail]
        run = "false"

        [tasks.serve]
        run = "serve"
        """;

    [Fact]
    public async Task Tam_cong_cu_khong_co_cong_cu_cai_truc_tiep()
    {
        var r = await HealthChecker.CheckAsync(new StdioServerSpec("toolbox", ProbePaths.Dotnet, [ToolboxDll(), "mcp"]), ct: TestContext.Current.CancellationToken);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(ToolNames, r.ToolNames.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Agent_hoi_truoc_duoc_duyet_moi_chay_va_doc_log()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "mise giả là script shell.");
        using var db = new TestDb();
        var project = Directory.CreateDirectory(Path.Combine(db.Dir, "repo")).FullName;
        File.WriteAllText(Path.Combine(project, "mise.toml"), MiseToml);
        Directory.CreateDirectory(Path.Combine(project, ".toolbox"));
        File.WriteAllText(Path.Combine(project, ".toolbox", "flow.toml"), "[task.serve]\nready_log = \"Now listening on\"\n");
        var agent = new AgentStore(db.Conn).Add("claude-code", project, AgentMode.Ask);
        var bin = FakeMise(db.Dir);

        await using var c = await Connect(db.Dir, "claude-code", bin);
        var args = new Dictionary<string, object?> { ["task"] = "test", ["project"] = project };

        // Dự án chưa tin: không chạy, không tạo đề xuất.
        var untrusted = await Call(c, "run_task", args);
        Assert.True(untrusted.Error);
        Assert.Contains("chưa được người dùng tin", untrusted.Text);
        Assert.Empty(new ProposalStore(db.Conn).Pending());

        new ProjectStore(db.Conn).SetTrusted(project, true); // người dùng bấm "Tin dự án này" ở giao diện
        var ask = await Call(c, "run_task", args);
        Assert.True(ask.Error);
        Assert.Contains("cần người dùng duyệt", ask.Text);
        var pending = Assert.Single(new ProposalStore(db.Conn).Pending());
        Assert.Equal(ProposalKind.Run, pending.Kind);

        RunApprovals.Decide(db.Conn, pending.Id, approve: true, always: true); // người dùng "Luôn cho lệnh này"
        var run = await Call(c, "run_task", args);
        Assert.False(run.Error, run.Text);
        using (var doc = JsonDocument.Parse(run.Text))
        {
            var root = doc.RootElement;
            Assert.Equal("succeeded", root.GetProperty("state").GetString());
            Assert.Equal(["build", "test"], root.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("task").GetString()));
            Assert.Contains(root.GetProperty("log").EnumerateArray(), l => l.GetString() == "[test] mise giả chạy test trong " + project);
            var id = root.GetProperty("id").GetInt64();

            var logs = await Call(c, "logs", new() { ["run_id"] = id });
            Assert.False(logs.Error, logs.Text);
            Assert.Contains("[build] mise giả chạy build", logs.Text);
            Assert.Contains("\"startedBy\":\"claude-code\"", logs.Text);
        }

        // "Luôn cho" chỉ áp cho đúng lệnh đó: lệnh khác vẫn phải xin.
        var other = await Call(c, "run_task", new() { ["task"] = "fail", ["project"] = project });
        Assert.True(other.Error);
        Assert.Contains("cần người dùng duyệt", other.Text);
    }

    [Fact]
    public async Task Tu_dong_chay_dich_vu_roi_dung_va_task_loi()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "mise giả là script shell.");
        using var db = new TestDb();
        var project = Directory.CreateDirectory(Path.Combine(db.Dir, "repo")).FullName;
        File.WriteAllText(Path.Combine(project, "mise.toml"), MiseToml);
        Directory.CreateDirectory(Path.Combine(project, ".toolbox"));
        File.WriteAllText(Path.Combine(project, ".toolbox", "flow.toml"), "[task.serve]\nready_log = \"Now listening on\"\n");
        new AgentStore(db.Conn).Add("codex", project, AgentMode.Auto);
        new ProjectStore(db.Conn).SetTrusted(project, true);
        var bin = FakeMise(db.Dir);

        await using var c = await Connect(db.Dir, "codex", bin);
        var fail = await Call(c, "run_task", new() { ["task"] = "fail", ["project"] = project });
        Assert.False(fail.Error, fail.Text);
        Assert.Contains("\"state\":\"failed\"", fail.Text);
        Assert.Contains("\"exitCode\":3", fail.Text);
        Assert.Contains("lỗi biên dịch", fail.Text);

        var serve = await Call(c, "run_task", new() { ["task"] = "serve", ["project"] = project, ["wait_seconds"] = 20 });
        Assert.False(serve.Error, serve.Text);
        using var doc = JsonDocument.Parse(serve.Text);
        Assert.True(doc.RootElement.GetProperty("servicesStillRunning").GetBoolean(), serve.Text);
        Assert.Equal([5050], doc.RootElement.GetProperty("steps")[0].GetProperty("ports").EnumerateArray().Select(p => p.GetInt32()));
        var id = doc.RootElement.GetProperty("id").GetInt64();

        var notMine = await Call(c, "stop", new() { ["run_id"] = id + 1000 });
        Assert.True(notMine.Error);
        var stop = await Call(c, "stop", new() { ["run_id"] = id });
        Assert.False(stop.Error, stop.Text);
        Assert.Contains("\"servicesStillRunning\":false", stop.Text);
        Assert.Contains(new ActivityLog(db.Conn).Read(), e => e.Action == "stop" && e.AgentName == "codex");
        Assert.Equal("test-client", new AgentStore(db.Conn).Find("codex")!.ClientName);
    }

    [Fact]
    public async Task Cam_chay_ngoai_pham_vi_va_chua_dang_ky()
    {
        using var db = new TestDb();
        var project = Directory.CreateDirectory(Path.Combine(db.Dir, "repo")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(db.Dir, "khac")).FullName;
        File.WriteAllText(Path.Combine(project, "mise.toml"), MiseToml);
        new AgentStore(db.Conn).Add("cam", null, AgentMode.Deny);
        new AgentStore(db.Conn).Add("hep", project, AgentMode.Auto);
        new ProjectStore(db.Conn).SetTrusted(project, true);

        await using (var c = await Connect(db.Dir, "cam"))
        {
            var r = await Call(c, "run_task", new() { ["task"] = "build", ["project"] = project });
            Assert.True(r.Error);
            Assert.Equal(RunApprovals.DeniedMessage, r.Text);
        }
        await using (var c = await Connect(db.Dir, "hep"))
        {
            var r = await Call(c, "run_task", new() { ["task"] = "build", ["project"] = other });
            Assert.True(r.Error);
            Assert.Equal(RunApprovals.ScopeMessage, r.Text);
            var p = await Call(c, "project", new() { ["project"] = other });
            Assert.True(p.Error);
        }
        await using (var c = await Connect(db.Dir, "la"))
        {
            var r = await Call(c, "run_task", new() { ["task"] = "build", ["project"] = project });
            Assert.True(r.Error);
            Assert.Contains("chưa đăng ký", r.Text);
        }
        await using (var c = await Connect(db.Dir, null))
        {
            var r = await Call(c, "propose_install", new() { ["name"] = "x" });
            Assert.True(r.Error);
            Assert.Contains("--agent", r.Text);
        }
        Assert.Contains(new ActivityLog(db.Conn).Read(), e => e.AgentName == "cam" && e.Result == "denied");
        Assert.Contains(new ActivityLog(db.Conn).Read(), e => e.AgentName == "hep" && e.Result == "denied");
    }

    [Fact]
    public async Task Propose_install_tao_de_xuat_khong_cai_va_tim_xem_trang_thai()
    {
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        store.SaveSource(new CatalogSource("s", SourceKind.Custom, "file://mau", null, null));
        store.Upsert("s", new CatalogRecord(CatalogKind.Mcp, "io.github.microsoft/playwright-mcp", "1.0", "Playwright", "Điều khiển trình duyệt", "{\"name\":\"io.github.microsoft/playwright-mcp\",\"version\":\"1.0\"}", null));
        var project = Directory.CreateDirectory(Path.Combine(db.Dir, "repo")).FullName;
        new AgentStore(db.Conn).Add("claude-code", null, AgentMode.Ask);

        await using var c = await Connect(db.Dir, "claude-code");
        var search = await Call(c, "search", new() { ["query"] = "playwright" });
        Assert.False(search.Error, search.Text);
        Assert.Contains("io.github.microsoft/playwright-mcp", search.Text);
        var show = await Call(c, "show", new() { ["name"] = "khong-co" });
        Assert.True(show.Error);

        var args = new Dictionary<string, object?> { ["name"] = "io.github.microsoft/playwright-mcp", ["reason"] = "Cần chạy kiểm thử giao diện.", ["project"] = project };
        var p1 = await Call(c, "propose_install", args);
        var p2 = await Call(c, "propose_install", args);
        Assert.False(p1.Error, p1.Text);
        Assert.Contains("không cài thay", p1.Text);
        var proposal = Assert.Single(new ProposalStore(db.Conn).Pending());
        Assert.Equal(ProposalKind.Install, proposal.Kind);
        Assert.Equal("Cần chạy kiểm thử giao diện.", proposal.Reason);
        Assert.Equal(project, proposal.ProjectPath);
        Assert.Empty(new Toolbox.Core.Install.InstalledStore(db.Conn).List());
        Assert.True((await Call(c, "propose_install", new() { ["name"] = "khong-co" })).Error);

        // ADR-016 D6: xin một bản cụ thể; bản phải là bản chính xác. Dự án đã có đúng bản đó thì báo, máy này thì chưa.
        Assert.True((await Call(c, "propose_install", new() { ["name"] = "io.github.microsoft/playwright-mcp", ["version"] = "^1.0", ["project"] = project })).Error);
        var pinned = await Call(c, "propose_install", new() { ["name"] = "io.github.microsoft/playwright-mcp", ["version"] = "0.9", ["project"] = project });
        Assert.False(pinned.Error, pinned.Text);
        Assert.Contains(new ProposalStore(db.Conn).Pending(), p => p.PayloadJson.Contains("\"version\":\"0.9\"") && p.PayloadJson.Contains("\"pinned\":true"));
        var installed = new Toolbox.Core.Install.InstalledStore(db.Conn);
        var id = installed.Add("mcp", "io.github.microsoft/playwright-mcp", "0.9", null, null, null);
        new Toolbox.Core.Clients.Connections(db.Conn).Record(id, "cursor", Toolbox.Core.Clients.ClientScope.Project(project), new Toolbox.Core.Install.ServerRunSpec("playwright", Toolbox.Core.Install.SpecType.Http, null, [], new Dictionary<string, string>(), "https://p.test/mcp", new Dictionary<string, string>()));
        var again = await Call(c, "propose_install", new() { ["name"] = "io.github.microsoft/playwright-mcp", ["version"] = "0.9", ["project"] = project });
        Assert.True(again.Error);
        Assert.Contains("đã cài cho dự án repo (bản 0.9)", again.Text);
        installed.Delete(id);

        var status = await Call(c, "status");
        Assert.False(status.Error, status.Text);
        Assert.Contains("\"installed\":[]", status.Text);
        var info = await Call(c, "project", new() { ["project"] = project });
        Assert.False(info.Error, info.Text);
        Assert.Contains("\"trusted\":false", info.Text);
    }

    /// <summary>Thư mục có lệnh tên <c>mise</c> trỏ tới mise thật (biến có thể là tên trên PATH hoặc đường dẫn file khác tên).</summary>
    private static string MiseWrapper(string dir, string mise)
    {
        var full = Path.IsPathRooted(mise) ? mise
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(p => Path.Combine(p, mise)).FirstOrDefault(File.Exists) ?? mise;
        var bin = Directory.CreateDirectory(Path.Combine(dir, "mise-bin")).FullName;
        if (OperatingSystem.IsWindows())
            File.WriteAllText(Path.Combine(bin, "mise.cmd"), $"@\"{full}\" %*\r\n");
        else
        {
            var path = Path.Combine(bin, "mise");
            File.WriteAllText(path, $"#!/bin/sh\nexec \"{full}\" \"$@\"\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return bin;
    }

    [Fact]
    public async Task Mcp_that_run_task_bang_mise_that()
    {
        var mise = Environment.GetEnvironmentVariable("TOOLBOX_LIVE_MISE");
        Assert.SkipWhen(string.IsNullOrEmpty(mise), "Đặt TOOLBOX_LIVE_MISE=<đường dẫn mise> để kiểm bằng mise thật.");
        using var db = new TestDb();
        var project = Directory.CreateDirectory(Path.Combine(db.Dir, "repo")).FullName;
        File.WriteAllText(Path.Combine(project, "mise.toml"), "[tasks.build]\nrun = \"echo build-that\"\n\n[tasks.test]\nrun = \"echo test-that\"\ndepends = [\"build\"]\n");
        new AgentStore(db.Conn).Add("claude-code", project, AgentMode.Auto);
        new ProjectStore(db.Conn).SetTrusted(project, true);
        await using var c = await Connect(db.Dir, "claude-code", MiseWrapper(db.Dir, mise!));
        var r = await Call(c, "run_task", new() { ["task"] = "test", ["project"] = project });
        Assert.False(r.Error, r.Text);
        Assert.Contains("\"state\":\"succeeded\"", r.Text);
        Assert.Contains("[test] test-that", r.Text);
    }
}
