using System.Diagnostics;
using Toolbox.Core.Catalog;

namespace Toolbox.Core.Tests;

public sealed class CatalogSearchTests
{
    private static CatalogStore Seed(TestDb db)
    {
        var store = new CatalogStore(db.Conn);
        store.SaveSource(new CatalogSource("s", SourceKind.Custom, "file://x", null, null));
        store.Upsert("s", new CatalogRecord(CatalogKind.Mcp, "io.github.microsoft/playwright-mcp", "1.0", "Playwright", "Điều khiển trình duyệt cho kiểm thử", "{}", null));
        store.Upsert("s", new CatalogRecord(CatalogKind.Mcp, "io.github.github/github-mcp-server", "1.0", "GitHub", "Làm việc với repo, issue, PR", "{}", null));
        store.Upsert("s", new CatalogRecord(CatalogKind.Skill, "web-design-guidelines", null, null, "Hướng dẫn thiết kế web, có nhắc playwright", "{}", null));
        return store;
    }

    [Fact]
    public void Tim_khong_dau_khop_co_dau_va_khop_tien_to()
    {
        using var db = new TestDb();
        var s = Seed(db);
        Assert.Equal("io.github.microsoft/playwright-mcp", s.Search("trinh duyet").Single().Name);
        Assert.Equal("io.github.microsoft/playwright-mcp", s.Search("kiểm thử").Single().Name);
        Assert.Contains(s.Search("play"), h => h.Name == "io.github.microsoft/playwright-mcp");
    }

    [Fact]
    public void Khop_ten_xep_truoc_khop_mo_ta_va_loc_theo_loai()
    {
        using var db = new TestDb();
        var s = Seed(db);
        var hits = s.Search("playwright");
        Assert.Equal(2, hits.Count);
        Assert.Equal(CatalogKind.Mcp, hits[0].Kind);
        Assert.Equal(CatalogKind.Skill, s.Search("playwright", CatalogKind.Skill).Single().Kind);
    }

    [Theory]
    [InlineData("\"; DROP TABLE x; --")]
    [InlineData("NEAR(a b)")]
    [InlineData("***")]
    [InlineData("a OR b AND NOT c")]
    public void Ky_tu_dac_biet_khong_lam_hong_truy_van(string q)
    {
        using var db = new TestDb();
        var s = Seed(db);
        _ = s.Search(q);
    }

    [Fact]
    public void Sua_mo_ta_thi_chi_muc_cap_nhat_xoa_thi_mat()
    {
        using var db = new TestDb();
        var s = Seed(db);
        s.Upsert("s", new CatalogRecord(CatalogKind.Mcp, "io.github.github/github-mcp-server", "2.0", "GitHub", "Quản lý pull request", "{}", null));
        Assert.Empty(s.Search("issue"));
        Assert.Single(s.Search("pull request"));
        s.Delete("s", CatalogKind.Mcp, "io.github.github/github-mcp-server");
        Assert.Empty(s.Search("pull"));
    }

    /// <summary>T-103: 10 000 mục, mỗi lần tìm ≤ 100 ms.</summary>
    [Fact, Trait("Category", "Performance")]
    public void Muoi_nghin_muc_tim_duoi_100ms()
    {
        using var db = new TestDb();
        var s = new CatalogStore(db.Conn);
        s.SaveSource(new CatalogSource("perf", SourceKind.Custom, "x", null, null));
        string[] words = ["browser", "database", "github", "slack", "postgres", "kubernetes", "figma", "notion", "search", "files", "trình", "duyệt", "kiểm", "thử"];
        var rnd = new Random(42);
        var records = Enumerable.Range(0, 10_000).Select(i => new CatalogRecord(CatalogKind.Mcp, $"io.example{i % 97}/server-{i}", "1.0.0",
            $"{words[rnd.Next(words.Length)]} {words[rnd.Next(words.Length)]} server {i}",
            string.Join(' ', Enumerable.Range(0, 30).Select(_ => words[rnd.Next(words.Length)])) + $" mô tả số {i}", "{}", null));
        s.ReplaceAll("perf", records);
        Assert.Equal(10_000, s.Count("perf"));

        string[] queries = ["browser", "git", "trinh duyet", "postgres kubernetes", "server-9999", "kiểm thử figma", "a"];
        foreach (var q in queries) s.Search(q); // làm nóng
        var worst = TimeSpan.Zero;
        foreach (var q in queries)
            for (var i = 0; i < 5; i++)
            {
                var t = s.TimeSearch(q);
                if (t > worst) worst = t;
            }
        TestContext.Current.SendDiagnosticMessage($"T-103: lần tìm chậm nhất {worst.TotalMilliseconds:0.0} ms trên 10 000 mục");
        Assert.True(worst < TimeSpan.FromMilliseconds(100), $"chậm nhất {worst.TotalMilliseconds} ms");
    }
}
