using Toolbox.Core.Catalog;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-102: đồng bộ registry chính thức thật, lần đầu trọn vẹn rồi một lần tăng dần. Cần mạng; bật bằng biến
/// <c>TOOLBOX_LIVE_REGISTRY=1</c> để CI thường không phụ thuộc registry. Kết quả ghi vào <c>TOOLBOX_LIVE_OUT</c> nếu có.
/// </summary>
public sealed class RegistryLiveTests
{
    [Fact, Trait("Category", "Live")]
    public async Task Dong_bo_registry_that()
    {
        if (Environment.GetEnvironmentVariable("TOOLBOX_LIVE_REGISTRY") != "1") Assert.Skip("Đặt TOOLBOX_LIVE_REGISTRY=1 để chạy.");
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        using var http = RegistryClient.CreateHttpClient();
        var client = new RegistryClient(http);
        var ct = TestContext.Current.CancellationToken;

        var full = await RegistrySync.RunAsync(store, client, ct: ct);
        var count = store.Count();
        var inc = await RegistrySync.RunAsync(store, client, ct: ct);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var hits = store.Search("github");
        var searchMs = sw.Elapsed.TotalMilliseconds;

        var report = $"full: {full.Pages} trang, {full.Upserted} mục, {full.Elapsed.TotalSeconds:0.0} s; " +
                     $"catalog: {count} mục; tăng dần: {inc.Pages} trang, {inc.Upserted} cập nhật, {inc.Deleted} xoá, {inc.Elapsed.TotalSeconds:0.0} s; " +
                     $"tìm 'github': {hits.Count} kết quả, {searchMs:0.0} ms";
        var outFile = Environment.GetEnvironmentVariable("TOOLBOX_LIVE_OUT");
        if (!string.IsNullOrEmpty(outFile)) await File.AppendAllTextAsync(outFile, "\n" + report, ct);

        Assert.True(full.Full);
        Assert.False(inc.Full);
        Assert.True(count > 1000, report);
        Assert.NotEmpty(hits);
    }

    /// <summary>T-105: đọc repo skill công khai thật. Bật bằng <c>TOOLBOX_LIVE_REGISTRY=1</c>.</summary>
    [Theory, Trait("Category", "Live")]
    [InlineData("https://github.com/anthropics/skills")]
    [InlineData("https://github.com/vercel-labs/agent-skills")]
    public async Task Doc_repo_skill_that(string url)
    {
        if (Environment.GetEnvironmentVariable("TOOLBOX_LIVE_REGISTRY") != "1") Assert.Skip("Đặt TOOLBOX_LIVE_REGISTRY=1 để chạy.");
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var n = await GitSkillSource.SyncAsync(store, url, System.IO.Path.Combine(db.Dir, "cache"), TestContext.Current.CancellationToken);
        var names = store.Search(null, CatalogKind.Skill, 500).Select(h => h.Name).Order().ToList();
        var outFile = Environment.GetEnvironmentVariable("TOOLBOX_LIVE_OUT");
        if (!string.IsNullOrEmpty(outFile)) await File.AppendAllTextAsync(outFile, $"\n{url}: {n} skill: {string.Join(", ", names)}", TestContext.Current.CancellationToken);
        Assert.True(n > 0);
    }

    /// <summary>T-106: nạp marketplace plugin thật qua git. Bật bằng <c>TOOLBOX_LIVE_REGISTRY=1</c>.</summary>
    [Fact, Trait("Category", "Live")]
    public async Task Nap_marketplace_that()
    {
        if (Environment.GetEnvironmentVariable("TOOLBOX_LIVE_REGISTRY") != "1") Assert.Skip("Đặt TOOLBOX_LIVE_REGISTRY=1 để chạy.");
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        const string url = "https://github.com/anthropics/claude-plugins-official";
        var (info, n) = await MarketplaceCatalog.LoadAsync(store, url, System.IO.Path.Combine(db.Dir, "cache"), ct: TestContext.Current.CancellationToken);
        var outFile = Environment.GetEnvironmentVariable("TOOLBOX_LIVE_OUT");
        if (!string.IsNullOrEmpty(outFile)) await File.AppendAllTextAsync(outFile, $"\n{url}: {info.Name}, {n} plugin, bỏ {info.Skipped}", TestContext.Current.CancellationToken);
        Assert.True(n > 0);
    }

    /// <summary>T-205: tải gói mcpb thật trong fixture registry, kiểm sha256, đọc manifest. Bật bằng <c>TOOLBOX_LIVE_REGISTRY=1</c>.</summary>
    [Fact, Trait("Category", "Live")]
    public async Task Tai_mcpb_that()
    {
        if (Environment.GetEnvironmentVariable("TOOLBOX_LIVE_REGISTRY") != "1") Assert.Skip("Đặt TOOLBOX_LIVE_REGISTRY=1 để chạy.");
        using var doc = System.Text.Json.JsonDocument.Parse(FakeHttp.Fixture("serverjson", "mcpb.json"));
        var pkg = doc.RootElement.GetProperty("packages")[0];
        var dest = Directory.CreateTempSubdirectory("tbx-live-mcpb-").FullName;
        try
        {
            using var http = new HttpClient();
            await Toolbox.Core.Install.McpbInstaller.DownloadAndExtractAsync(pkg.GetProperty("identifier").GetString()!,
                pkg.GetProperty("fileSha256").GetString(), dest, http, TestContext.Current.CancellationToken);
            var m = Toolbox.Core.Install.McpbInstaller.ReadManifest(dest);
            var spec = Toolbox.Core.Install.McpbInstaller.BuildSpec(m, "alchemyagent", dest, new Dictionary<string, IReadOnlyList<string>>());
            var outFile = Environment.GetEnvironmentVariable("TOOLBOX_LIVE_OUT");
            var opts = string.Join(",", Toolbox.Core.Install.McpbInstaller.ConfigOptions(m).Select(o => o.Key + (o.Required ? "*" : "")));
            if (!string.IsNullOrEmpty(outFile)) await File.AppendAllTextAsync(outFile,
                $"\nmcpb {m.GetProperty("name")}: user_config [{opts}], lệnh: {(spec is null ? "(thiếu cấu hình bắt buộc)" : spec.Command + " " + string.Join(' ', spec.Args))}",
                TestContext.Current.CancellationToken);
        }
        finally { Directory.Delete(dest, true); }
    }
}
