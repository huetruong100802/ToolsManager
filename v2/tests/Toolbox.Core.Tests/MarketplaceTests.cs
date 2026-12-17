using System.Diagnostics;
using System.Text.Json;
using Toolbox.Core.Catalog;

namespace Toolbox.Core.Tests;

public sealed class MarketplaceTests
{
    private static string Real => FakeHttp.Fixture("marketplace", "claude-plugins-official.subset.json");

    [Fact]
    public void Doc_marketplace_that_cua_anthropic()
    {
        var (info, recs) = MarketplaceCatalog.Parse(Real);
        Assert.Equal("claude-plugins-official", info.Name);
        Assert.Equal("Anthropic", info.Owner);
        Assert.Equal(0, info.Skipped);
        Assert.Equal(8, recs.Count);
        Assert.All(recs, r => Assert.Equal(CatalogKind.Plugin, r.Kind));
        Assert.Equal("Xcode", recs.Single(r => r.Name == "xcode").Title);
    }

    [Fact]
    public void Mo_ta_nguon_moi_loai()
    {
        var (_, recs) = MarketplaceCatalog.Parse(Real);
        string Src(string name)
        {
            using var doc = JsonDocument.Parse(recs.Single(r => r.Name == name).PayloadJson);
            return MarketplaceCatalog.DescribeSource(doc.RootElement.GetProperty("plugin").GetProperty("source"));
        }
        Assert.Equal("./plugins/agent-sdk-dev", Src("agent-sdk-dev"));
        Assert.Equal("url:https://github.com/endorlabs/ai-plugins.git", Src("ai-plugins"));
        Assert.Equal("git-subdir:https://github.com/42Crunch-AI/claude-plugins.git#plugins/api-security-testing", Src("42crunch-api-security-testing"));
        Assert.Equal("command", Src("xcode"));
    }

    [Fact]
    public void Doc_file_mau_theo_tai_lieu_du_loai_nguon()
    {
        var (info, recs) = MarketplaceCatalog.Parse(FakeHttp.Fixture("marketplace", "docs-sample.json"));
        Assert.Equal(("my-marketplace", "Your Name", "Plugins for my team", 0), (info.Name, info.Owner, info.Description, info.Skipped));
        var src = recs.ToDictionary(r => r.Name, r =>
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            return MarketplaceCatalog.DescribeSource(doc.RootElement.GetProperty("plugin").GetProperty("source"));
        });
        Assert.Equal("github:your-org/formatter", src["formatter"]);
        Assert.Equal("bare-name", src["bare-name"]);
        Assert.Equal("git-subdir:owner/monorepo#tools/claude-plugin", src["from-subdir"]);
        Assert.Equal("npm:@acme/claude-plugin", src["from-npm"]);
        Assert.Equal("archive:https://example.com/plugin.zip", src["from-archive"]);
        Assert.Equal("command", src["from-command"]);
        Assert.Equal("2.1.0", recs.Single(r => r.Name == "from-npm").Version);
        Assert.Equal("From Archive", recs.Single(r => r.Name == "from-archive").Title);
    }

    [Theory]
    [InlineData("""{"owner":{"name":"o"},"plugins":[]}""")]
    [InlineData("""{"name":"m","plugins":[]}""")]
    [InlineData("""{"name":"m","owner":{"name":"o"}}""")]
    [InlineData("[]")]
    public void Thieu_truong_bat_buoc_thi_bao_loi(string json) => Assert.Throws<FormatException>(() => MarketplaceCatalog.Parse(json));

    [Fact]
    public void Muc_plugin_hong_bi_bo_va_dem()
    {
        var (info, recs) = MarketplaceCatalog.Parse("""
            {"name":"m","owner":{"name":"o"},"plugins":[
              {"name":"ok","source":"./ok"},
              {"name":"no-source"},
              {"source":"./no-name"},
              {"name":"ok","source":"./trung-ten"},
              {"name":"bad-source","source":{"repo":"x/y"}},
              "khong-phai-object"
            ]}
            """);
        Assert.Equal(["ok"], recs.Select(r => r.Name));
        Assert.Equal(5, info.Skipped);
    }

    [Fact]
    public async Task Nap_tu_thu_muc_va_tim_duoc()
    {
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var repo = Path.Combine(db.Dir, "repo");
        Directory.CreateDirectory(Path.Combine(repo, ".claude-plugin"));
        await File.WriteAllTextAsync(Path.Combine(repo, ".claude-plugin", "marketplace.json"), Real, TestContext.Current.CancellationToken);

        var (info, n) = await MarketplaceCatalog.LoadAsync(store, repo, Path.Combine(db.Dir, "cache"), ct: TestContext.Current.CancellationToken);
        Assert.Equal(8, n);
        Assert.Equal("claude-plugins-official", info.Name);
        Assert.Equal(SourceKind.Marketplace, store.GetSource(MarketplaceCatalog.SourceId(repo))!.Kind);
        Assert.Contains(store.Search("xcode", CatalogKind.Plugin, 10), h => h.Name == "xcode");
        Assert.Empty(store.Search("xcode", CatalogKind.Mcp, 10));

        // Nạp lại sau khi bớt plugin: thay trọn, không còn mục cũ.
        await File.WriteAllTextAsync(Path.Combine(repo, ".claude-plugin", "marketplace.json"),
            """{"name":"m","owner":{"name":"o"},"plugins":[{"name":"only","source":"./only"}]}""", TestContext.Current.CancellationToken);
        (_, n) = await MarketplaceCatalog.LoadAsync(store, repo, Path.Combine(db.Dir, "cache"), ct: TestContext.Current.CancellationToken);
        Assert.Equal(1, n);
        Assert.Empty(store.Search("xcode", CatalogKind.Plugin, 10));
    }

    [Fact]
    public async Task Nap_tu_repo_git_va_url_json()
    {
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var repo = Path.Combine(db.Dir, "gitrepo");
        Directory.CreateDirectory(Path.Combine(repo, ".claude-plugin"));
        await File.WriteAllTextAsync(Path.Combine(repo, ".claude-plugin", "marketplace.json"), Real, TestContext.Current.CancellationToken);
        Git(repo, "init", "-q", "-b", "main");
        Git(repo, "add", "-A");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");

        var (_, n) = await MarketplaceCatalog.LoadAsync(store, "file://" + repo, Path.Combine(db.Dir, "cache"), ct: TestContext.Current.CancellationToken);
        Assert.Equal(8, n);

        using var http = new HttpClient(new FakeHttp(_ => Real));
        (_, n) = await MarketplaceCatalog.LoadAsync(store, "https://example.test/.claude-plugin/marketplace.json", Path.Combine(db.Dir, "cache"), http,
            TestContext.Current.CancellationToken);
        Assert.Equal(8, n);
        Assert.Equal(16L, store.Count(null));
    }

    private static void Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}
