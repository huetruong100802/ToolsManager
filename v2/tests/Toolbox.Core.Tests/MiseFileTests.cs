using Toolbox.Core.Flow;

namespace Toolbox.Core.Tests;

public sealed class MiseFileTests
{
    private static string Sample => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "mise.sample.toml"));

    [Fact]
    public void Parse_khong_sua_thi_ghi_ra_y_nguyen()
    {
        Assert.Equal(Sample, MiseFile.Parse(Sample).ToString());
    }

    [Fact]
    public void Doc_ten_task_va_lenh_run()
    {
        var m = MiseFile.Parse(Sample);
        Assert.Equal(["build", "restore", "smoke"], m.TaskNames);
        Assert.Equal("dotnet build", m.GetRun("build"));
        Assert.Equal("npx playwright test --grep @smoke", m.GetRun("smoke"));
        Assert.Null(m.GetRun("khong-co"));
    }

    [Fact]
    public void Sua_run_chi_doi_dung_gia_tri_giu_chu_thich()
    {
        var m = MiseFile.Parse(Sample);
        m.SetRun("build", "dotnet build -c Release");
        var expected = Sample.Replace("run = \"dotnet build\"   # giữ", "run = \"dotnet build -c Release\"   # giữ");
        Assert.Equal(expected, m.ToString());
    }

    [Fact]
    public void Them_task_moi_o_cuoi_va_doc_lai_duoc()
    {
        var m = MiseFile.Parse(Sample);
        m.SetRun("test", "dotnet test");
        var text = m.ToString();
        Assert.StartsWith(Sample, text);
        var again = MiseFile.Parse(text);
        Assert.Equal("dotnet test", again.GetRun("test"));
        Assert.Contains("test", again.TaskNames);
    }

    [Fact]
    public void File_loi_cu_phap_thi_bao_loi()
    {
        Assert.Throws<FormatException>(() => MiseFile.Parse("[tasks.build\nrun = 1"));
    }

    // ---------------- T-403 ----------------

    private const string Forms = """
        # các dạng khai task (mise docs/tasks/toml-tasks.md)
        [tasks]
        lint = "cargo clippy"          # dạng ngắn
        all = ["cargo fmt --check", "cargo test"]
        dev = { run = "cargo run", depends = ["build"], description = "Chạy thử" }   # nội tuyến

        [tasks.build]
        run = "cargo build"
        depends = "fetch"
        sources = ["Cargo.toml", "src/**/*.rs"]
        timeout = "5m"   # build lâu

        [tasks.fetch]
        run = [{ task = "lint" }, "cargo fetch"]

        """;

    [Fact]
    public void Doc_ba_dang_khai_task()
    {
        var m = MiseFile.Parse(Forms);
        Assert.Equal(["lint", "all", "dev", "build", "fetch"], m.TaskNames);
        Assert.Equal(TaskForm.Short, m.Get("lint")!.Form);
        Assert.Equal(["cargo fmt --check", "cargo test"], m.Get("all")!.Run);
        var dev = m.Get("dev")!;
        Assert.Equal(TaskForm.Inline, dev.Form);
        Assert.Equal(["build"], dev.Depends);
        Assert.Equal("Chạy thử", dev.Description);
        var build = m.Get("build")!;
        Assert.Equal(["fetch"], build.Depends); // depends dạng chuỗi
        Assert.Equal(["Cargo.toml", "src/**/*.rs"], build.Sources);
        Assert.Equal("5m", build.Timeout);
        var fetch = m.Get("fetch")!;
        Assert.True(fetch.RunHasTaskSteps);
        Assert.Equal(["cargo fetch"], fetch.Run);
        Assert.Null(m.GetRun("fetch"));
    }

    [Fact]
    public void Sua_task_noi_tuyen_thi_doi_sang_bang_giu_phan_khac()
    {
        var m = MiseFile.Parse(Forms);
        m.SetDepends("dev", ["build", "lint"]);
        var text = m.ToString();
        Assert.Contains("lint = \"cargo clippy\"          # dạng ngắn", text);
        Assert.DoesNotContain("dev = {", text);
        Assert.Contains("timeout = \"5m\"   # build lâu", text);
        var back = MiseFile.Parse(text);
        var dev = back.Get("dev")!;
        Assert.Equal(TaskForm.Table, dev.Form);
        Assert.Equal(["build", "lint"], dev.Depends);
        Assert.Equal(["cargo run"], dev.Run);
        Assert.Equal("Chạy thử", dev.Description);
        Assert.Equal(back.TaskNames.Order(), new[] { "all", "build", "dev", "fetch", "lint" });
    }

    [Fact]
    public void Sua_khoa_giu_chu_thich_cuoi_dong_va_bo_khoa()
    {
        var m = MiseFile.Parse(Forms);
        m.SetTimeout("build", "10m");
        m.SetSources("build", ["src/**"]);
        m.SetOutputs("build", ["target/debug/app"]);
        m.SetDescription("build", "Build");
        var text = m.ToString();
        Assert.Contains("timeout = \"10m\"   # build lâu", text);
        var b = MiseFile.Parse(text).Get("build")!;
        Assert.Equal(["src/**"], b.Sources);
        Assert.Equal(["target/debug/app"], b.Outputs);
        Assert.Equal("Build", b.Description);

        m.SetTimeout("build", null);
        m.SetOutputs("build", []);
        b = MiseFile.Parse(m.ToString()).Get("build")!;
        Assert.Null(b.Timeout);
        Assert.Empty(b.Outputs);
        Assert.Throws<ArgumentException>(() => m.SetTimeout("build", "năm phút"));
        Assert.Throws<InvalidOperationException>(() => m.SetDepends("khong-co", ["x"]));
    }

    [Fact]
    public void Them_xoa_task_ten_dac_biet_va_bo_tham_chieu()
    {
        var m = MiseFile.Parse(Forms);
        m.AddTask("build:web", "npx ng build", ["fetch"], "Build web");
        Assert.Throws<InvalidOperationException>(() => m.AddTask("lint", "x"));
        m.SetDepends("dev", ["build", "build:web"]);
        var text = m.ToString();
        Assert.Contains("[tasks.\"build:web\"]", text);
        Assert.True(m.RemoveTask("build:web"));
        Assert.True(m.RemoveTask("lint"));
        Assert.False(m.RemoveTask("lint"));
        var back = MiseFile.Parse(m.ToString());
        Assert.Equal(["build"], back.Get("dev")!.Depends);
        Assert.DoesNotContain("lint", back.TaskNames);
        Assert.Equal(["cargo fetch"], back.Get("fetch")!.Run); // bước { task = "lint" } trong run không bị đụng
    }

    [Fact]
    public void Mise_that_doc_duoc_file_da_sua()
    {
        var mise = Environment.GetEnvironmentVariable("TOOLBOX_LIVE_MISE");
        Assert.SkipWhen(string.IsNullOrEmpty(mise), "Đặt TOOLBOX_LIVE_MISE=<đường dẫn mise> để kiểm bằng mise thật.");
        var dir = Directory.CreateTempSubdirectory("tbx-mise-").FullName;
        try
        {
            var m = MiseFile.Parse(Forms);
            m.SetDepends("dev", ["build", "lint"]);
            m.AddTask("build:web", "echo web", ["fetch"]);
            m.SetTimeout("build", "10m");
            m.Save(Path.Combine(dir, "mise.toml"));
            Exec(mise!, dir, "trust", "--yes", Path.Combine(dir, "mise.toml"));
            var (code, json) = Exec(mise!, dir, "tasks", "ls", "--json");
            Assert.True(code == 0, json);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var tasks = doc.RootElement.EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
            Assert.Equal(["build", "lint"], tasks["dev"].GetProperty("depends").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(["fetch"], tasks["build:web"].GetProperty("depends").EnumerateArray().Select(x => x.GetString()));
            Assert.True(tasks.ContainsKey("all"));
        }
        finally { Directory.Delete(dir, true); }
    }

    private static (int, string) Exec(string exe, string cwd, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, p.ExitCode == 0 ? o : o + e);
    }
}
