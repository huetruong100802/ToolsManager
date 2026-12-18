using System.Diagnostics;
using System.Text.Json;
using Toolbox.Core.Catalog;

namespace Toolbox.Core.Tests;

public sealed class SkillSourceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-skill-").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private static string Skill(string name, string desc, string extra = "") => $"---\nname: {name}\ndescription: {desc}\n{extra}---\n\n# {name}\n";

    private void Write(string root, string rel, string content)
    {
        var path = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string MakeRepo(string name, params (string Path, string Content)[] files)
    {
        var root = Path.Combine(_dir, name);
        Directory.CreateDirectory(root);
        foreach (var (p, c) in files) Write(root, p, c);
        Run(root, "init", "-q", "-b", "main");
        Run(root, "add", "-A");
        Run(root, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        return root;
    }

    private static void Run(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, p.StandardError.ReadToEnd());
    }

    [Fact]
    public void Frontmatter_doc_chuoi_nhay_khoi_va_metadata()
    {
        var m = SkillFrontmatter.Parse("---\nname: \"pdf-tools\"\ndescription: >\n  Đọc và tách\n  file PDF.\nlicense: MIT # ghi chú\nmetadata:\n  internal: true\n---\nnội dung")!;
        Assert.Equal("pdf-tools", m.Name);
        Assert.Equal("Đọc và tách file PDF.", m.Description);
        Assert.True(m.Internal);

        var lit = SkillFrontmatter.Parse("---\nname: a\ndescription: |\n  dòng 1\n  dòng 2\n---\n")!;
        Assert.Equal("dòng 1\ndòng 2", lit.Description);
        Assert.Equal("it's", SkillFrontmatter.Parse("---\nname: x\ndescription: 'it''s'\n---")!.Description);
    }

    [Theory]
    [InlineData("không có frontmatter")]
    [InlineData("---\ndescription: thiếu name\n---\n")]
    [InlineData("---\nname: chưa đóng\n")]
    public void Frontmatter_hong_tra_null(string text) => Assert.Null(SkillFrontmatter.Parse(text));

    [Fact]
    public void Tim_skill_theo_quy_tac_vercel_skills()
    {
        var root = MakeRepo("repo",
            ("skills/web/SKILL.md", Skill("web-design", "Thiết kế web")),
            ("skills/cat/one/SKILL.md", Skill("one", "Danh mục cấp 1")),
            ("skills/cat/one/nested/SKILL.md", Skill("nested", "Bị che bởi one")),
            ("skills/a/b/c/d/SKILL.md", Skill("qua-sau", "Sâu hơn 3 cấp")),
            ("skills/hidden/SKILL.md", Skill("hidden", "Nội bộ", "metadata:\n  internal: true\n")),
            (".claude/skills/dup/SKILL.md", Skill("web-design", "Trùng tên, gặp sau")),
            (".claude/skills/review/SKILL.md", Skill("review", "Review code")),
            ("examples/x/SKILL.md", Skill("example", "Ngoài thư mục chứa")));

        var found = SkillDiscovery.Find(root);
        Assert.Equal(["one", "web-design", "review"], found.Select(f => f.Meta.Name));
        Assert.Equal("skills/web", found.Single(f => f.Meta.Name == "web-design").RelativePath);
    }

    [Fact]
    public void Khong_co_o_vi_tri_chuan_thi_tim_de_quy()
    {
        var root = MakeRepo("lone", ("docs/deep/a/b/c/SKILL.md", Skill("lone", "Ở chỗ lạ")));
        Assert.Equal("docs/deep/a/b/c", SkillDiscovery.Find(root).Single().RelativePath);

        var atRoot = MakeRepo("root", ("SKILL.md", Skill("goc", "Skill ở gốc")), ("skills/x/SKILL.md", Skill("x", "x")));
        // discovery.ts: gốc có SKILL.md thì chỉ trả skill đó (không bật fullDepth).
        Assert.Equal(["goc"], SkillDiscovery.Find(atRoot).Select(f => f.Meta.Name));
    }

    [Fact]
    public void Con_truc_tiep_cua_goc_duoc_quet_mot_cap()
    {
        // Giống anthropics/skills: template/SKILL.md nằm ngay dưới gốc, CLI chính thức có liệt kê.
        var root = MakeRepo("onelevel",
            ("skills/pdf/SKILL.md", Skill("pdf", "PDF")),
            ("template/SKILL.md", Skill("template-skill", "Mẫu")),
            ("examples/x/SKILL.md", Skill("qua-sau", "Gốc chỉ quét 1 cấp")));
        Assert.Equal(["template-skill", "pdf"], SkillDiscovery.Find(root).Select(f => f.Meta.Name));
    }

    [Fact]
    public void Doc_duong_dan_skill_trong_manifest_plugin()
    {
        var root = MakeRepo("plug",
            (".claude-plugin/marketplace.json", """
                {"name":"m","owner":{"name":"o"},"metadata":{"pluginRoot":"./plugins"},
                 "plugins":[
                  {"name":"a","source":"./alpha","skills":["./tools/lint","./group"]},
                  {"name":"remote","source":{"source":"github","repo":"x/y"},"skills":["./remote/z"]},
                  {"name":"escape","source":"./alpha","skills":["./../../../outside"]}
                 ]}
                """),
            ("plugins/alpha/tools/lint/SKILL.md", Skill("lint", "Thư mục skill khai thẳng")),
            ("plugins/alpha/group/one/SKILL.md", Skill("one", "Cha của <tên>/SKILL.md")),
            ("plugins/alpha/group/one/deeper/two/SKILL.md", Skill("two", "Quá 1 cấp")),
            ("plugins/alpha/skills/fmt/SKILL.md", Skill("fmt", "<plugin>/skills")),
            ("remote/z/SKILL.md", Skill("z", "Plugin từ xa không được đọc")));
        Assert.Equal(["lint", "one", "fmt"], SkillDiscovery.Find(root).Select(f => f.Meta.Name));
    }

    [Fact]
    public void Manifest_hong_thi_bo_qua()
    {
        var root = MakeRepo("badplug",
            (".claude-plugin/plugin.json", "{ khong phai json"),
            ("skills/a/SKILL.md", Skill("a", "a")));
        Assert.Equal(["a"], SkillDiscovery.Find(root).Select(f => f.Meta.Name));
    }

    [Fact]
    public async Task Clone_nong_ghi_catalog_va_dong_bo_lai_thay_tron()
    {
        var repo = MakeRepo("src", ("skills/web/SKILL.md", Skill("web-design", "Thiết kế web")), ("skills/pdf/SKILL.md", Skill("pdf", "Xử lý PDF")));
        var url = new Uri(repo).AbsoluteUri; // file:// để --depth có tác dụng
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var cache = Path.Combine(_dir, "cache");

        Assert.Equal(2, await GitSkillSource.SyncAsync(store, url, cache, TestContext.Current.CancellationToken));
        var hit = store.Search("thiet ke", CatalogKind.Skill).Single();
        Assert.Equal("web-design", hit.Name);
        Assert.Equal(12, hit.Version!.Length);
        var payload = JsonDocument.Parse(store.GetPayload(GitSkillSource.SourceId(url), CatalogKind.Skill, "pdf")!).RootElement;
        Assert.Equal("skills/pdf", payload.GetProperty("path").GetString());

        File.Delete(Path.Combine(repo, "skills/pdf/SKILL.md"));
        Run(repo, "add", "-A");
        Run(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "xoá pdf");
        Assert.Equal(1, await GitSkillSource.SyncAsync(store, url, cache, TestContext.Current.CancellationToken));
        Assert.Empty(store.Search("pdf", CatalogKind.Skill));
    }

    [Fact]
    public async Task Repo_khong_ton_tai_thi_bao_loi_ro()
    {
        using var db = new TestDb();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GitSkillSource.SyncAsync(new CatalogStore(db.Conn), new Uri(Path.Combine(_dir, "khong-co")).AbsoluteUri, Path.Combine(_dir, "c"), TestContext.Current.CancellationToken));
        Assert.Contains("git clone", ex.Message);
    }
}
