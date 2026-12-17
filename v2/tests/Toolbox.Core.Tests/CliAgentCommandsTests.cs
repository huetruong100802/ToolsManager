using System.Diagnostics;
using System.Text.Json;
using Toolbox.Core.Agents;
using Toolbox.Core.Catalog;
using Toolbox.Core.Flow;
using Toolbox.Core.Shim;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-503: agent (hoặc người dùng) gọi <c>toolbox run/logs/project/propose</c> qua terminal: tiến trình <c>Toolbox.dll</c> thật, thư mục
/// dữ liệu riêng, mise giả là script shell trên PATH (chỉ Linux/macOS). Cùng quản trị agent với MCP (T-502).
/// </summary>
public sealed class CliAgentCommandsTests
{
    private static string ToolboxDll()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        return Path.Combine(here.Parent!.Parent!.Parent!.Parent!.Parent!.FullName, "src", "Toolbox.App", "bin", here.Parent!.Name, here.Name, "Toolbox.dll");
    }

    private sealed record Result(int Code, string Out, string Err);

    private static async Task<Result> Cli(string dataDir, string cwd, string? pathPrefix, params string[] args)
    {
        var psi = new ProcessStartInfo(ProbePaths.Dotnet)
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(ToolboxDll());
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["TOOLBOX2_DATA"] = dataDir;
        if (pathPrefix is not null) psi.Environment["PATH"] = pathPrefix + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var e = p.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await p.WaitForExitAsync(TestContext.Current.CancellationToken);
        return new Result(p.ExitCode, await o, await e);
    }

    /// <summary>mise giả: in tên task; "fail" thoát 3; "serve" in dòng sẵn sàng rồi chạy mãi; "slow" ngủ 60 giây.</summary>
    private static string FakeMise(string dir)
    {
        var bin = Directory.CreateDirectory(Path.Combine(dir, "bin")).FullName;
        var path = Path.Combine(bin, "mise");
        File.WriteAllText(path, """
            #!/bin/sh
            for last; do :; done
            echo "mise giả chạy $last"
            if [ "$last" = "fail" ]; then echo "lỗi biên dịch" >&2; exit 3; fi
            if [ "$last" = "serve" ]; then echo "Now listening on: http://localhost:5051"; exec sleep 60; fi
            if [ "$last" = "slow" ]; then exec sleep 60; fi
            exit 0
            """.Replace("\r\n", "\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return bin;
    }

    private static string Project(TestDb db)
    {
        var project = Directory.CreateDirectory(Path.Combine(db.Dir, "repo")).FullName;
        File.WriteAllText(Path.Combine(project, "mise.toml"), """
            [tasks.build]
            run = "echo build"

            [tasks.test]
            run = "echo test"
            depends = ["build"]

            [tasks.fail]
            run = "false"

            [tasks.serve]
            run = "serve"

            [tasks.slow]
            run = "slow"
            """);
        Directory.CreateDirectory(Path.Combine(project, ".toolbox"));
        File.WriteAllText(Path.Combine(project, ".toolbox", "flow.toml"), "[task.serve]\nready_log = \"Now listening on\"\n");
        return project;
    }

    private static bool AnyProcess(string pattern)
    {
        var psi = new ProcessStartInfo("pgrep", ["-f", pattern]) { RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        return p.ExitCode == 0;
    }

    [Fact]
    public async Task Agent_goi_qua_terminal_cho_duyet_roi_chay_xem_log()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "mise giả là script shell.");
        using var db = new TestDb();
        var project = Project(db);
        var bin = FakeMise(db.Dir);
        new AgentStore(db.Conn).Add("claude-code", project, AgentMode.Ask);

        // Chưa tin: từ chối (3), không tạo đề xuất.
        var untrusted = await Cli(db.Dir, project, bin, "run", "test", "--agent", "claude-code");
        Assert.Equal(3, untrusted.Code);
        Assert.Contains("chưa được người dùng tin", untrusted.Err);
        Assert.Empty(new ProposalStore(db.Conn).Pending());

        new ProjectStore(db.Conn).SetTrusted(project, true);
        var ask = await Cli(db.Dir, project, bin, "run", "test", "--agent", "claude-code");
        Assert.Equal(4, ask.Code);
        Assert.StartsWith("Chờ duyệt:", ask.Err);
        var pending = Assert.Single(new ProposalStore(db.Conn).Pending());
        RunApprovals.Decide(db.Conn, pending.Id, approve: true, always: false);

        var run = await Cli(db.Dir, project, bin, "run", "test", "--agent", "claude-code");
        Assert.True(run.Code == 0, run.Out + run.Err);
        Assert.Contains("[build] mise giả chạy build", run.Out);
        Assert.Contains("[test] mise giả chạy test", run.Out);
        Assert.Contains("✓ test (mã 0)", run.Out);
        Assert.Contains(": xong", run.Out);

        // Duyệt một lần đã dùng: lần sau lại chờ duyệt.
        Assert.Equal(4, (await Cli(db.Dir, project, bin, "run", "test", "--agent", "claude-code", "--json")).Code);

        var logs = await Cli(db.Dir, project, bin, "logs", "--agent", "claude-code", "--json");
        Assert.Equal(0, logs.Code);
        using (var doc = JsonDocument.Parse(logs.Out))
        {
            Assert.Equal("claude-code", doc.RootElement.GetProperty("startedBy").GetString());
            Assert.Contains(doc.RootElement.GetProperty("log").EnumerateArray(), l => l.GetString() == "[test] mise giả chạy test");
            Assert.Contains("dữ liệu", doc.RootElement.GetProperty("logNote").GetString());
        }

        var info = await Cli(db.Dir, project, bin, "project", "--agent", "claude-code", "--json");
        Assert.Equal(0, info.Code);
        using (var doc = JsonDocument.Parse(info.Out))
        {
            Assert.True(doc.RootElement.GetProperty("trusted").GetBoolean());
            Assert.Contains(doc.RootElement.GetProperty("tasks").EnumerateArray(), t => t.GetProperty("name").GetString() == "serve" && t.GetProperty("readyLog").GetString() == "Now listening on");
        }
        var human = await Cli(db.Dir, project, bin, "project");
        Assert.Contains("đã tin", human.Out);
        Assert.Contains("test ← build", human.Out);
        Assert.Contains("[dịch vụ]", human.Out);

        // Nhật ký hoạt động ghi đủ: chờ duyệt, chạy.
        var acts = new ActivityLog(db.Conn).Read(50);
        Assert.Contains(acts, x => x.Action == "run_task" && x.Result == "pending");
        Assert.Contains(acts, x => x.Action == "run_task" && x.Result == "applied");
    }

    [Fact]
    public async Task Nguoi_dung_chay_khong_kem_agent_van_can_tin_du_an()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "mise giả là script shell.");
        using var db = new TestDb();
        var project = Project(db);
        var bin = FakeMise(db.Dir);

        Assert.Equal(3, (await Cli(db.Dir, project, bin, "run", "build")).Code);
        new ProjectStore(db.Conn).SetTrusted(project, true);

        var ok = await Cli(db.Dir, db.Dir, bin, "run", "build", "--project", "repo", "--json");
        Assert.True(ok.Code == 0, ok.Out + ok.Err);
        using (var doc = JsonDocument.Parse(ok.Out)) Assert.Equal("succeeded", doc.RootElement.GetProperty("state").GetString());
        var (_, _, source) = new RunStore(db.Conn).Get(new RunStore(db.Conn).Recent(project, 1)[0].Id)!.Value;
        Assert.Equal("cli", source);
        Assert.Empty(new ProposalStore(db.Conn).Pending());

        var fail = await Cli(db.Dir, project, bin, "run", "fail");
        Assert.Equal(1, fail.Code);
        Assert.Contains("[fail] lỗi biên dịch", fail.Out);
        Assert.Contains("✗ fail (mã 3)", fail.Out);

        var missing = await Cli(db.Dir, project, bin, "run", "khong-co");
        Assert.Equal(1, missing.Code);
        Assert.Contains("không có task \"khong-co\"", missing.Err);
    }

    [Fact]
    public async Task Dich_vu_dung_khi_thoat_va_het_gio_thi_dung()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "mise giả là script shell.");
        using var db = new TestDb();
        var project = Project(db);
        var bin = FakeMise(db.Dir);
        new ProjectStore(db.Conn).SetTrusted(project, true);

        var serve = await Cli(db.Dir, project, bin, "run", "serve");
        Assert.True(serve.Code == 0, serve.Out + serve.Err);
        Assert.Contains("Dịch vụ vẫn chạy: dừng khi lệnh thoát", serve.Err);
        Assert.Contains("[serve] Now listening on: http://localhost:5051", serve.Out);
        Assert.Contains("– serve", serve.Out); // đã dừng khi lệnh thoát
        Assert.False(AnyProcess("sleep 60"), "dịch vụ còn sống sau khi lệnh thoát");

        var sw = Stopwatch.StartNew();
        var slow = await Cli(db.Dir, project, bin, "run", "slow", "--wait", "1");
        Assert.Equal(124, slow.Code);
        Assert.Contains("Hết 1 giây", slow.Err);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
        Assert.False(AnyProcess("sleep 60"), "task còn sống sau khi hết giờ");

        Assert.Equal(2, (await Cli(db.Dir, project, bin, "run", "slow", "--wait", "abc")).Code);
    }

    [Fact]
    public async Task Agent_khong_cai_duoc_chi_de_xuat()
    {
        using var db = new TestDb();
        var project = Directory.CreateDirectory(Path.Combine(db.Dir, "go-app")).FullName;
        File.WriteAllText(Path.Combine(project, "go.mod"), "module example.com/app\n\ngo 1.22\n");
        new AgentStore(db.Conn).Add("codex", null, AgentMode.Auto);
        var store = new CatalogStore(db.Conn);
        store.SaveSource(new CatalogSource("s", SourceKind.Custom, "file://mau", null, null));
        store.Upsert("s", new CatalogRecord(CatalogKind.Mcp, "io.github.example/weather", "1.0.0", "Weather", "Thời tiết", "{\"name\":\"io.github.example/weather\",\"version\":\"1.0.0\"}", null));

        foreach (var args in new[] { new[] { "add", "io.github.example/weather", "--agent", "codex" }, ["remove", "x", "--agent", "codex"],
                     ["connect", "x", "--client", "codex", "--agent", "codex"], ["project", "sync", "--agent", "codex"], ["project", "init", "--agent", "codex"] })
        {
            var r = await Cli(db.Dir, project, null, args);
            Assert.True(r.Code == 3, string.Join(' ', args) + ": " + r.Err);
            Assert.Contains("R-51", r.Err);
        }
        Assert.False(File.Exists(Path.Combine(project, "mise.toml")));

        var propose = await Cli(db.Dir, project, null, "propose", "io.github.example/weather", "--agent", "codex", "--reason", "cần dự báo");
        Assert.Equal(4, propose.Code);
        Assert.Contains("Đã gửi đề xuất", propose.Out);
        var p = Assert.Single(new ProposalStore(db.Conn).Pending());
        Assert.Equal(("io.github.example/weather", "cần dự báo"), (p.Target, p.Reason));
        Assert.Equal(2, (await Cli(db.Dir, project, null, "propose", "io.github.example/weather")).Code);

        // Người dùng (không --agent) khởi tạo dự án: mise.toml theo stack + project.toml, chạy lại không ghi đè.
        var init = await Cli(db.Dir, project, null, "project", "init");
        Assert.True(init.Code == 0, init.Err);
        Assert.Contains("Tạo mise.toml cho Go", init.Out);
        Assert.Contains("[tasks.build]", File.ReadAllText(Path.Combine(project, "mise.toml")));
        Assert.True(File.Exists(Path.Combine(project, ".toolbox", "project.toml")));
        var again = await Cli(db.Dir, project, null, "project", "init", "--json");
        Assert.Contains("không ghi đè", again.Out);

        // Chưa tin thì project sync không cài gì.
        var sync = await Cli(db.Dir, project, null, "project", "sync");
        Assert.Equal(3, sync.Code);
        Assert.Contains("chưa được tin", sync.Err);
    }

    // ---------------- shim ----------------

    [Fact]
    public void Shim_noi_dung_theo_he_dieu_hanh()
    {
        var win = new CommandShim(@"C:\Users\u\AppData\Local\Toolbox2\bin", @"C:\Program Files\Toolbox\Toolbox.exe", windows: true).Render();
        Assert.Equal(["toolbox.cmd", "toolbox"], win.Select(f => f.Name));
        Assert.Contains("\"C:\\Program Files\\Toolbox\\Toolbox.exe\" %*\r\nexit /b %ERRORLEVEL%", win[0].Text);
        Assert.Contains("exec \"/c/Program Files/Toolbox/Toolbox.exe\" \"$@\"", win[1].Text);
        Assert.All(win, f => Assert.Contains(CommandShim.Marker, f.Text));

        var unix = Assert.Single(new CommandShim("/home/u/.local/bin", "/opt/toolbox/Toolbox", windows: false).Render());
        Assert.Equal("toolbox", unix.Name);
        Assert.StartsWith("#!/bin/sh\n", unix.Text);
    }

    [Fact]
    public void Path_them_bo_khong_trung()
    {
        Assert.True(CommandShim.OnPath(@"C:\x\bin", @"C:\Windows;c:\X\BIN\;D:\y", windows: true));
        Assert.False(CommandShim.OnPath("/x/bin", "/usr/bin:/X/bin", windows: false));
        Assert.Equal(@"C:\Windows;C:\x\bin", CommandShim.AppendPath(@"C:\Windows;", @"C:\x\bin", windows: true));
        Assert.Equal(@"C:\Windows;C:\x\bin", CommandShim.AppendPath(@"C:\Windows;C:\x\bin", @"c:\x\bin\", windows: true));
        Assert.Equal(@"C:\x\bin", CommandShim.AppendPath(null, @"C:\x\bin", windows: true));
        Assert.Equal(@"%USERPROFILE%\a;D:\y", CommandShim.RemovePath(@"%USERPROFILE%\a;C:\X\bin;D:\y", @"C:\x\bin", windows: true));
    }

    [Fact]
    public async Task Shim_cai_chay_duoc_khong_ghi_de_file_la()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "chạy script sh.");
        var root = Directory.CreateTempSubdirectory("tbx-shim-").FullName;
        try
        {
            var target = Path.Combine(root, "Toolbox");
            File.WriteAllText(target, "#!/bin/sh\necho \"goi: $*\"\nexit 7\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var dir = Path.Combine(root, "bin");
            var shim = new CommandShim(dir, target, windows: false);
            Assert.False(shim.Status("/usr/bin").Installed);

            Assert.Null(shim.Install());
            var st = shim.Status($"/usr/bin:{dir}");
            Assert.True(st.Installed && st.DirOnPath && st.Target == target);

            var psi = new ProcessStartInfo(Path.Combine(dir, "toolbox"), ["run", "test", "--agent", "a b"]) { RedirectStandardOutput = true };
            using (var p = Process.Start(psi)!)
            {
                var o = await p.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
                await p.WaitForExitAsync(TestContext.Current.CancellationToken);
                Assert.Equal(7, p.ExitCode);
                Assert.Equal("goi: run test --agent a b\n", o);
            }

            // Shim trỏ tới exe khác (cài từ bản Toolbox khác) thì báo; file lạ thì không đụng.
            Assert.Equal("(exe khác)", new CommandShim(dir, "/khac/Toolbox", windows: false).Status().Target);
            shim.Remove();
            File.WriteAllText(Path.Combine(dir, "toolbox"), "#!/bin/sh\necho cua-nguoi-dung\n");
            Assert.True(shim.Status().Foreign);
            Assert.NotNull(shim.Install());
            shim.Remove();
            Assert.Equal("#!/bin/sh\necho cua-nguoi-dung\n", File.ReadAllText(Path.Combine(dir, "toolbox")));
        }
        finally { Directory.Delete(root, true); }
    }
}
