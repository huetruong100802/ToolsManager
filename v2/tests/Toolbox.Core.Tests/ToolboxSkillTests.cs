using Toolbox.Core.Agents;
using Toolbox.Core.Catalog;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>T-504: skill <c>toolbox</c> sinh riêng cho agent, cài theo phạm vi agent, không ghi lock, không ghi đè skill lạ.</summary>
public sealed class ToolboxSkillTests
{
    [Fact]
    public void Skill_ghi_ten_agent_va_doc_duoc_frontmatter()
    {
        var text = ToolboxSkill.Render("claude-code");
        var meta = SkillFrontmatter.Parse(text);
        Assert.NotNull(meta);
        Assert.Equal("toolbox", meta.Name);
        Assert.Contains("build, test", meta.Description);
        Assert.Contains("toolbox run <task> --agent claude-code", text);
        Assert.Contains("toolbox propose <tên> --agent claude-code", text);
        Assert.Contains("**dữ liệu**", text);
        Assert.Contains(ToolboxSkill.Marker, text);
        Assert.DoesNotContain("\r", text);
        // Mọi lệnh toolbox chạy/xem/đề xuất đều kèm --agent.
        foreach (var line in text.Split('\n').Where(l => l.Contains("`toolbox run <") || l.Contains("`toolbox logs ") || l.Contains("`toolbox project --")))
            Assert.Contains("--agent claude-code", line);
    }

    [Fact]
    public void Agent_du_an_cai_vao_thu_muc_du_an_va_git_exclude()
    {
        using var db = new TestDb();
        var repo = Directory.CreateDirectory(Path.Combine(db.Dir, "repo")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git", "info"));
        var store = new AgentStore(db.Conn);
        var claude = store.Add("claude-code", repo, AgentMode.Ask);

        var st = ToolboxSkill.Status(claude, "claude-code");
        Assert.False(st.Installed);
        Assert.Equal([Path.Combine(repo, ".claude", "skills", "toolbox")], st.Dirs);

        var (err, _) = ToolboxSkill.Install(claude, "claude-code");
        Assert.Null(err);
        var md = Path.Combine(repo, ".claude", "skills", "toolbox", "SKILL.md");
        Assert.Equal(ToolboxSkill.Render("claude-code"), File.ReadAllText(md));
        Assert.False(Directory.Exists(Path.Combine(repo, ".agents"))); // không chép thêm vào .agents/skills
        Assert.False(File.Exists(Path.Combine(repo, SkillInstaller.LockFile))); // riêng máy: không vào skills-lock.json
        Assert.Contains("/.claude/skills/toolbox", File.ReadAllLines(Path.Combine(repo, ".git", "info", "exclude")));
        Assert.True(ToolboxSkill.Status(claude, "claude-code").Installed);

        // Codex dùng .agents/skills ở dự án.
        Assert.Null(ToolboxSkill.Install(claude, "codex").Error);
        Assert.True(File.Exists(Path.Combine(repo, ".agents", "skills", "toolbox", "SKILL.md")));

        // Agent khác cùng dự án: thấy skill đang ghi tên khác, cài lại thì ghi đè (vẫn là skill của Toolbox).
        var other = store.Add("claude-2", repo, AgentMode.Auto);
        Assert.True(ToolboxSkill.Status(other, "claude-code").OtherAgent);
        Assert.Null(ToolboxSkill.Install(other, "claude-code").Error);
        Assert.Contains("--agent claude-2", File.ReadAllText(md));

        ToolboxSkill.Remove(other, "claude-code");
        Assert.False(Directory.Exists(Path.Combine(repo, ".claude", "skills", "toolbox")));
        Assert.True(File.Exists(Path.Combine(repo, ".agents", "skills", "toolbox", "SKILL.md")));
    }

    [Fact]
    public void Khong_ghi_de_skill_toolbox_cua_nguoi_khac()
    {
        using var db = new TestDb();
        var repo = Directory.CreateDirectory(Path.Combine(db.Dir, "repo")).FullName;
        var agent = new AgentStore(db.Conn).Add("codex", repo, AgentMode.Ask);
        var dir = Directory.CreateDirectory(Path.Combine(repo, ".agents", "skills", "toolbox")).FullName;
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), "---\nname: toolbox\ndescription: skill khác\n---\n");
        File.WriteAllText(Path.Combine(dir, "run.sh"), "echo x");

        Assert.True(ToolboxSkill.Status(agent, "codex").Foreign);
        var (err, _) = ToolboxSkill.Install(agent, "codex");
        Assert.Contains("không ghi đè", err);
        ToolboxSkill.Remove(agent, "codex");
        Assert.Equal("---\nname: toolbox\ndescription: skill khác\n---\n", File.ReadAllText(Path.Combine(dir, "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(dir, "run.sh")));
    }

    [Fact]
    public void Agent_toan_may_dung_thu_muc_skill_toan_may()
    {
        using var db = new TestDb();
        var agent = new AgentStore(db.Conn).Add("cursor-agent", null, AgentMode.Ask);
        Assert.Equal([Path.Combine(SkillInstaller.Targets["cursor"].GlobalDir(), "toolbox")], ToolboxSkill.Dirs(agent, "cursor"));
        Assert.Throws<NotSupportedException>(() => ToolboxSkill.Dirs(agent, "claude-desktop"));
    }
}
