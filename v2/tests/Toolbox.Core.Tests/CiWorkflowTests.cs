using Toolbox.Core.Flow;

namespace Toolbox.Core.Tests;

public sealed class CiWorkflowTests
{
    private static string NewRepo(string branch, string ciTask = "[tasks.ci]\nrun = \"echo ci\"\n", string sub = "")
    {
        var root = Directory.CreateTempSubdirectory("tbx-ci-").FullName;
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), $"ref: refs/heads/{branch}\n");
        var dir = Path.Combine(root, sub);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "mise.toml"), ciTask);
        return root;
    }

    [Fact]
    public void Mau_giong_mise_generate_github_action()
    {
        // Đầu ra của `mise generate github-action --task=ci` (mise 2026.12.10) trên nhánh feature/x.
        const string expected = """
            name: ci

            on:
              workflow_dispatch:
              pull_request:
              push:
                tags: ["*"]
                branches: ["feature/x"]

            concurrency:
              group: ${{ github.workflow }}-${{ github.ref }}
              cancel-in-progress: true

            jobs:
              ci:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                steps:
                  - uses: actions/checkout@v7
                  - uses: jdx/mise-action@v5
                  - run: mise run ci

            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), CiWorkflow.Render("feature/x"));
    }

    [Fact]
    public void Du_an_o_thu_muc_con_thi_them_working_directory()
    {
        var root = NewRepo("main", sub: Path.Combine("services", "api"));
        try
        {
            var r = CiWorkflow.WriteIfMissing(Path.Combine(root, "services", "api"));
            Assert.True(r.Written, r.Message);
            Assert.Equal(Path.Combine(root, ".github", "workflows", "ci.yml"), r.Path);
            var yml = File.ReadAllText(r.Path!);
            Assert.Contains("      - uses: jdx/mise-action@v5\n        with:\n          working_directory: \"services/api\"\n", yml);
            Assert.Contains("      - run: mise run ci\n        working-directory: \"services/api\"\n", yml);
            Assert.Contains("branches: [\"main\"]", yml);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Khong_ghi_de_va_tu_choi_khi_thieu_task_ci_hoac_git()
    {
        var root = NewRepo("dev");
        try
        {
            Assert.True(CiWorkflow.WriteIfMissing(root).Written);
            var path = CiWorkflow.PathFor(root)!;
            File.WriteAllText(path, "name: cua-toi\n");
            var again = CiWorkflow.WriteIfMissing(root);
            Assert.False(again.Written);
            Assert.Contains("không ghi đè", again.Message);
            Assert.Equal("name: cua-toi\n", File.ReadAllText(path));
            Assert.True(CiWorkflow.Exists(root));

            File.Delete(path);
            File.WriteAllText(Path.Combine(root, "mise.toml"), "[tasks.build]\nrun = \"echo b\"\n");
            var noCi = CiWorkflow.WriteIfMissing(root);
            Assert.False(noCi.Written);
            Assert.Contains("task \"ci\"", noCi.Message);
            Assert.False(File.Exists(path));
        }
        finally { Directory.Delete(root, true); }

        var bare = Directory.CreateTempSubdirectory("tbx-ci-nogit-").FullName;
        try
        {
            if (CiWorkflow.GitRoot(bare) is null) // thư mục tạm có thể nằm trong một repo trên máy dev
                Assert.Contains("git", CiWorkflow.WriteIfMissing(bare).Message);
        }
        finally { Directory.Delete(bare, true); }
    }

    [Fact]
    public void Nhanh_tu_HEAD_worktree_va_HEAD_tach_roi()
    {
        var root = NewRepo("x");
        try
        {
            Assert.Equal("x", CiWorkflow.Branch(root));
            File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "0123456789abcdef0123456789abcdef01234567\n");
            Assert.Equal("main", CiWorkflow.Branch(root));

            var wt = Path.Combine(root, "wt");
            var gitdir = Path.Combine(root, ".git", "worktrees", "wt");
            Directory.CreateDirectory(gitdir);
            File.WriteAllText(Path.Combine(gitdir, "HEAD"), "ref: refs/heads/feature/\"q\"\n");
            Directory.CreateDirectory(wt);
            File.WriteAllText(Path.Combine(wt, ".git"), "gitdir: ../.git/worktrees/wt\n");
            Assert.Equal(wt, CiWorkflow.GitRoot(wt));
            Assert.Equal("feature/\"q\"", CiWorkflow.Branch(wt));
            Assert.Contains("branches: [\"feature/\\\"q\\\"\"]", CiWorkflow.Render(CiWorkflow.Branch(wt)));
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>
    /// Bằng chứng T-406: .github/workflows/v2-ci-mau.yml của repo này là đúng đầu ra của Toolbox cho dự án mẫu
    /// v2/tests/stacks/go (thư mục con nên có working_directory) và chạy xanh trên GitHub Actions.
    /// </summary>
    [Fact]
    public void Workflow_mau_trong_repo_dung_dau_ra_toolbox()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "v2", "Toolbox.slnx"))) dir = dir.Parent;
        Assert.SkipWhen(dir is null, "Không thấy gốc repo.");
        var committed = File.ReadAllText(Path.Combine(dir.FullName, ".github", "workflows", "v2-ci-mau.yml")).ReplaceLineEndings("\n");
        Assert.Equal(CiWorkflow.Render("claude/multi-stack-workflow-layer-37t6hc", "v2/tests/stacks/go", "v2-ci-mau"), committed);
    }

    [Fact]
    public void Mise_that_sinh_dung_mau_nhung()
    {
        var mise = Environment.GetEnvironmentVariable("TOOLBOX_LIVE_MISE");
        Assert.SkipWhen(string.IsNullOrEmpty(mise), "Đặt TOOLBOX_LIVE_MISE=<đường dẫn mise> để kiểm bằng mise thật.");
        var dir = Directory.CreateTempSubdirectory("tbx-ci-live-").FullName;
        try
        {
            Exec("git", dir, "init", "-q", "-b", "feature/live");
            File.WriteAllText(Path.Combine(dir, "mise.toml"), "[tasks.ci]\nrun = \"echo ci\"\n");
            // So với file mise ghi (--write); bản in ra stdout có thêm một dòng trống cuối.
            var (code, output) = Exec(mise!, dir, "generate", "github-action", "--task=ci", "--write");
            Assert.True(code == 0, output);
            var yml = File.ReadAllText(Path.Combine(dir, ".github", "workflows", "ci.yml"));
            Assert.Equal(yml.ReplaceLineEndings("\n"), CiWorkflow.Render(CiWorkflow.Branch(dir)));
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
