using System.Diagnostics;
using System.Text;
using Toolbox.Core.Clients;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-212: chép skill và hash tương thích <c>skills-lock.json</c> v2. Giá trị mong đợi lấy từ chạy thật
/// <c>npx -y skills@1.11.0 add &lt;src&gt; --skill '*' -a codex -y --copy</c> trên đúng mẫu này (2026-12-17, research §6).
/// Mẫu dựng bằng byte trong test để git (autocrlf) không đổi nội dung.
/// </summary>
public sealed class SkillInstallerTests : IDisposable
{
    private const string NpxSkillsHash = "02fe8547f497243a3ed257d2f5f1f22b36595a145dde6df4798e875089fa617e";
    private const string NpxSkillsLock = """
        {
          "skills": {
            "demo-skill": {
              "computedHash": "02fe8547f497243a3ed257d2f5f1f22b36595a145dde6df4798e875089fa617e",
              "installMode": "copy",
              "source": "../src",
              "sourceType": "local"
            }
          },
          "version": 2
        }

        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-skill-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Mẫu giống hệt lệnh printf đã chạy với npx skills.</summary>
    private string Sample()
    {
        var s = Path.Combine(_dir, "src", "demo-skill");
        void W(string rel, byte[] bytes) { var p = Path.Combine(s, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, bytes); }
        W("SKILL.md", Encoding.UTF8.GetBytes("---\nname: demo-skill\ndescription: Kỹ năng thử để so hash.\n---\n\n# Demo\r\nDòng CRLF\r\n"));
        W("scripts/run.py", "print(\"hi\")\n"u8.ToArray());
        W("metadata.json", "{\"x\":1}"u8.ToArray());
        W(".git/HEAD", "junk"u8.ToArray());
        W("__pycache__/a.pyc", "c"u8.ToArray());
        W("scripts/data.bin", "bin\0\r\nx"u8.ToArray());
        W("scripts/tệp.txt", Encoding.UTF8.GetBytes("ă"));
        W("Zeta.md", "Z"u8.ToArray());
        W("alpha.md", "a"u8.ToArray());
        return s;
    }

    [Fact]
    public void Hash_va_lock_khop_npx_skills()
    {
        var src = Sample();
        Assert.Equal(NpxSkillsHash, SkillInstaller.ComputeHash(src));

        var project = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(project);
        var r = SkillInstaller.Install(src, "demo-skill", ["codex"], ClientScope.Project(project), Path.Combine(_dir, "src"), "local");

        Assert.Equal(NpxSkillsHash, r.Hash);
        Assert.Equal([Path.Combine(project, ".agents", "skills", "demo-skill")], r.Dirs);
        Assert.Equal(NpxSkillsLock.Replace("\r\n", "\n"), File.ReadAllText(Path.Combine(project, "skills-lock.json")));
        Assert.False(File.Exists(Path.Combine(r.Dirs[0], "metadata.json")));
        Assert.False(Directory.Exists(Path.Combine(r.Dirs[0], ".git")));
        Assert.True(File.Exists(Path.Combine(r.Dirs[0], "scripts", "tệp.txt")));
    }

    [Fact]
    public void Nhieu_client_trang_thai_va_go()
    {
        var src = Sample();
        var project = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(project);
        var scope = ClientScope.Project(project);
        var r = SkillInstaller.Install(src, "Demo Skill!", ["claude-code", "cursor", "codex"], scope, "acme/skills", "github");

        Assert.Equal("demo-skill", r.DirName);
        Assert.Equal(2, r.Dirs.Count); // .agents/skills dùng chung cho Codex, Cursor; thêm .claude/skills
        Assert.Contains(Path.Combine(project, ".claude", "skills", "demo-skill"), r.Dirs);
        var locked = SkillInstaller.ReadLock(project)["demo-skill"];
        Assert.All(r.Dirs, d => Assert.Equal(SkillState.Tracked, SkillInstaller.State(d, locked)));

        File.AppendAllText(Path.Combine(r.Dirs[1], "alpha.md"), "sửa tay");
        Assert.Equal(SkillState.Modified, SkillInstaller.State(r.Dirs[1], locked));

        SkillInstaller.Remove("Demo Skill!", ["claude-code", "cursor", "codex"], scope);
        Assert.All(r.Dirs, d => Assert.False(Directory.Exists(d)));
        Assert.Equal(SkillState.Missing, SkillInstaller.State(r.Dirs[0], locked));
        Assert.Empty(SkillInstaller.ReadLock(project));
    }

    [Fact]
    public void Lock_khac_phien_ban_thi_khong_ghi()
    {
        var project = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "skills-lock.json"), "{\"version\":1,\"skills\":{}}");
        Assert.Throws<InvalidDataException>(() =>
            SkillInstaller.Install(Sample(), "demo-skill", ["codex"], ClientScope.Project(project), "x/y", "github"));
    }

    [Theory]
    [InlineData("My Skill", "my-skill")]
    [InlineData("..evil/../x", "evil-..-x")]
    [InlineData("代码审查", "代码审查")]
    [InlineData("---", "unnamed-skill")]
    [InlineData("pdf_tools.v2", "pdf_tools.v2")]
    public void Ten_thu_muc_nhu_sanitizeName(string name, string expected) => Assert.Equal(expected, SkillInstaller.SanitizeName(name));

    [Fact]
    public void Nguon_cuc_bo_dang_portable()
    {
        var lockDir = Path.Combine(_dir, "proj");
        Assert.Equal("../src", SkillInstaller.PortableLocalSource(Path.Combine(_dir, "src"), lockDir));
        Assert.Equal("./skills/a", SkillInstaller.PortableLocalSource(Path.Combine(lockDir, "skills", "a"), lockDir));
        Assert.Equal(".", SkillInstaller.PortableLocalSource(lockDir, lockDir));
    }

    /// <summary>So trực tiếp với npx skills (cần Node + mạng tới registry npm): TOOLBOX_LIVE_SKILLS=1.</summary>
    [Fact, Trait("Category", "Live")]
    public void So_truc_tiep_voi_npx_skills()
    {
        if (Environment.GetEnvironmentVariable("TOOLBOX_LIVE_SKILLS") != "1") Assert.Skip("Đặt TOOLBOX_LIVE_SKILLS=1 để chạy.");
        Sample();
        var project = Path.Combine(_dir, "npx-proj");
        Directory.CreateDirectory(project);
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", ["/d", "/c", "npx", "-y", "skills@1.11.0", "add", Path.Combine(_dir, "src"), "--skill", "*", "-a", "codex", "-y", "--copy"])
            : new ProcessStartInfo("npx", ["-y", "skills@1.11.0", "add", Path.Combine(_dir, "src"), "--skill", "*", "-a", "codex", "-y", "--copy"]);
        psi.WorkingDirectory = project;
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit(180_000);
        Assert.Equal(0, p.ExitCode);
        Assert.Equal(NpxSkillsHash, SkillInstaller.ReadLock(project)["demo-skill"]);
        Assert.Equal(NpxSkillsHash, SkillInstaller.ComputeHash(Path.Combine(project, ".agents", "skills", "demo-skill")));
    }
}
