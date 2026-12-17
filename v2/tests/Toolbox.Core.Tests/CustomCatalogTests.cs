using Toolbox.Core.Catalog;

namespace Toolbox.Core.Tests;

public sealed class CustomCatalogTests
{
    private const string Single = """
        { "$schema": "https://static.modelcontextprotocol.io/schemas/2025-12-11/server.schema.json",
          "name": "com.acme/internal-db", "description": "CSDL nội bộ", "version": "0.4.0",
          "packages": [ { "registryType": "npm", "identifier": "@acme/db-mcp", "version": "0.4.0", "transport": { "type": "stdio" } } ] }
        """;

    [Fact]
    public void Doc_trang_ServerList_that_cua_registry()
    {
        var recs = CustomCatalog.Parse(FakeHttp.Fixture("registry", "page1.json"));
        Assert.Equal(["ac.compare/air-conditioners", "ac.inference.sh/mcp", "ac.mizan/registry"], recs.Select(r => r.Name));
    }

    [Fact]
    public void Doc_mang_server_json_va_mot_server_json()
    {
        Assert.Equal("com.acme/internal-db", CustomCatalog.Parse(Single).Single().Name);
        var two = CustomCatalog.Parse("[" + Single + ", " + Single.Replace("internal-db", "internal-queue") + "]");
        Assert.Equal(2, two.Count);
    }

    [Fact]
    public void Muc_deleted_bi_bo_muc_deprecated_duoc_danh_dau()
    {
        var recs = CustomCatalog.Parse(FakeHttp.Fixture("registry", "incremental.json"));
        Assert.True(recs.Single().Deprecated);
        Assert.Equal("ai.1alexander/ai-visibility-tracker", recs.Single().Name);
    }

    [Theory]
    [InlineData("""{ "description": "thiếu tên" }""")]
    [InlineData("42")]
    [InlineData("[{ \"name\": \"a/b\" }, { \"name\": \"a/b\" }]")]
    public void Catalog_sai_thi_bao_loi(string json)
    {
        Assert.Throws<InvalidDataException>(() => CustomCatalog.Parse(json));
    }

    [Fact]
    public async Task Tai_tu_file_va_URL_thay_tron_danh_sach()
    {
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var file = Path.Combine(db.Dir, "catalog.json");
        await File.WriteAllTextAsync(file, "[" + Single + "]", TestContext.Current.CancellationToken);
        Assert.Equal(1, await CustomCatalog.LoadAsync(store, file, ct: TestContext.Current.CancellationToken));
        Assert.Single(store.Search("nội bộ"));

        await File.WriteAllTextAsync(file, "[" + Single.Replace("internal-db", "internal-queue").Replace("CSDL", "Hàng đợi") + "]", TestContext.Current.CancellationToken);
        await CustomCatalog.LoadAsync(store, file, ct: TestContext.Current.CancellationToken);
        Assert.Equal("com.acme/internal-queue", store.Search("nội bộ").Single().Name);

        var http = new HttpClient(new FakeHttp(_ => FakeHttp.Fixture("registry", "page2.json")));
        Assert.Equal(3, await CustomCatalog.LoadAsync(store, "https://catalog.acme.test/mcp.json", http, TestContext.Current.CancellationToken));
        Assert.Equal(4, store.Count());
    }
}
