using System.Diagnostics;
using Toolbox.Core.Catalog;

namespace Toolbox.Core.Tests;

/// <summary>"Dán link GitHub" (§11, 2026-12-18 lần 4): nhận repo theo file mô tả cách cài, không đoán từ README.</summary>
public sealed class SourceAdderTests
{
    [Theory]
    [InlineData("https://github.com/o/r", "https://github.com/o/r")]
    [InlineData("https://github.com/o/r/", "https://github.com/o/r")]
    [InlineData("https://github.com/o/r.git", "https://github.com/o/r")]
    [InlineData("https://www.github.com/o/r/tree/main/skills", "https://github.com/o/r")]
    [InlineData("https://github.com/o/r/blob/main/.claude-plugin/marketplace.json", "https://raw.githubusercontent.com/o/r/main/.claude-plugin/marketplace.json")]
    [InlineData("  https://example.test/catalog.json ", "https://example.test/catalog.json")]
    public void Chuan_hoa_link_github(string input, string expected) => Assert.Equal(expected, SourceAdder.Normalize(input));

    private static string Repo(string root, params (string Path, string Content)[] files)
    {
        Directory.CreateDirectory(root);
        foreach (var (p, c) in files)
        {
            var path = Path.Combine(root, p);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, c);
        }
        Git(root, "init", "-q", "-b", "main");
        Git(root, "add", "-A");
        Git(root, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        return root;
    }

    private static void Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, p.StandardError.ReadToEnd());
    }

    [Fact]
    public async Task Repo_co_server_json_skill_va_marketplace_thi_them_du_ba_loai()
    {
        var ct = TestContext.Current.CancellationToken;
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var server = FakeHttp.Fixture("serverjson", "remote-url-variables.json");
        var repo = Repo(Path.Combine(db.Dir, "repo"),
            ("server.json", server),
            ("skills/pdf/SKILL.md", "---\nname: pdf\ndescription: Đọc PDF.\n---\n# pdf\n"),
            (".claude-plugin/marketplace.json", """{"name":"m","owner":{"name":"o"},"plugins":[{"name":"one","source":"./one","description":"Một"}]}"""));

        // Qua link file:// để đi đúng đường clone như link GitHub.
        var added = await SourceAdder.AddAsync(store, "file://" + repo, Path.Combine(db.Dir, "cache"), ct: ct);
        Assert.Equal([SourceKind.Custom, SourceKind.Marketplace, SourceKind.GitSkill], added.Select(a => a.Kind));
        Assert.All(added, a => Assert.Equal(1, a.Count));
        Assert.Single(store.Search("autorfp", CatalogKind.Mcp, 10));
        Assert.Single(store.Search("pdf", CatalogKind.Skill, 10));
        Assert.Single(store.Search("one", CatalogKind.Plugin, 10));
        // Bản sao tạm để dò đã xoá; server.json của repo không phải GitHub được chép vào bộ đệm.
        Assert.DoesNotContain(Directory.EnumerateDirectories(Path.Combine(db.Dir, "cache")), d => Path.GetFileName(d).StartsWith("probe-", StringComparison.Ordinal));
        Assert.True(File.Exists(added[0].Location));
    }

    [Fact]
    public async Task Repo_chi_co_readme_thi_bao_khong_biet_cai_the_nao()
    {
        using var db = new TestDb();
        var repo = Repo(Path.Combine(db.Dir, "readme-only"), ("README.md", "# x\nnpx -y x-mcp\n"));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SourceAdder.AddAsync(new CatalogStore(db.Conn), "file://" + repo, Path.Combine(db.Dir, "cache"), ct: TestContext.Current.CancellationToken));
        Assert.Contains("không đoán lệnh từ README", e.Message);
        Assert.Equal(0L, new CatalogStore(db.Conn).Count());
    }

    [Fact]
    public async Task Link_json_doc_thang_marketplace_hay_catalog()
    {
        var ct = TestContext.Current.CancellationToken;
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var file = Path.Combine(db.Dir, "catalog.json");
        await File.WriteAllTextAsync(file, FakeHttp.Fixture("serverjson", "remote-url-variables.json"), ct);
        var added = await SourceAdder.AddAsync(store, file, Path.Combine(db.Dir, "cache"), ct: ct);
        Assert.Equal(SourceKind.Custom, added.Single().Kind);

        using var http = new HttpClient(new FakeHttp(_ => """{"name":"m","owner":{"name":"o"},"plugins":[{"name":"two","source":"./two"}]}"""));
        added = await SourceAdder.AddAsync(store, "https://github.com/o/r/blob/main/.claude-plugin/marketplace.json", Path.Combine(db.Dir, "cache"), http, ct);
        Assert.Equal(SourceKind.Marketplace, added.Single().Kind);
        Assert.StartsWith("https://raw.githubusercontent.com/o/r/main/", added.Single().Location);
    }
}
