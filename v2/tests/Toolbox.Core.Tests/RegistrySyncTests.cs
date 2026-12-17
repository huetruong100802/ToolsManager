using System.Text.Json;
using Toolbox.Core.Catalog;

namespace Toolbox.Core.Tests;

public sealed class RegistrySyncTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static (RegistryClient client, FakeHttp http) Fake(Func<HttpRequestMessage, string> respond)
    {
        var http = new FakeHttp(respond);
        return (new RegistryClient(new HttpClient(http) { BaseAddress = new Uri("https://registry.test/") }), http);
    }

    private static string FullSync(HttpRequestMessage req) =>
        req.RequestUri!.Query.Contains("cursor=") ? FakeHttp.Fixture("registry", "page2.json") : FakeHttp.Fixture("registry", "page1.json");

    [Fact]
    public async Task Lan_dau_lay_tron_theo_trang_va_dat_moc()
    {
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var (client, http) = Fake(FullSync);

        var r = await RegistrySync.RunAsync(store, client, clock: () => T0, ct: TestContext.Current.CancellationToken);

        Assert.True(r.Full);
        Assert.Equal(2, r.Pages);
        Assert.Equal(6, r.Upserted);
        Assert.Equal(6, store.Count());
        Assert.All(http.Requests, u => Assert.Contains("version=latest", u.Query));
        Assert.DoesNotContain("updated_since", http.Requests[0].Query);
        Assert.Contains("cursor=ac.mizan%2Fregistry%3A1.2.0", http.Requests[1].Query);
        var src = store.GetSource(RegistrySync.OfficialSourceId)!;
        Assert.Equal(T0 - RegistrySync.Overlap, src.LastSync);
        Assert.Null(src.Cursor);

        // payload giữ nguyên server.json gốc
        var payload = store.GetPayload(RegistrySync.OfficialSourceId, CatalogKind.Mcp, "ac.compare/air-conditioners")!;
        Assert.Equal("ac.compare/air-conditioners", JsonDocument.Parse(payload).RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Lan_sau_dung_updated_since_xoa_muc_deleted_danh_dau_deprecated()
    {
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var (client1, _) = Fake(FullSync);
        await RegistrySync.RunAsync(store, client1, clock: () => T0, ct: TestContext.Current.CancellationToken);
        // Giả sử mục sau này bị xoá đã có trong catalog từ trước.
        store.Upsert(RegistrySync.OfficialSourceId, new CatalogRecord(CatalogKind.Mcp, "ac.inference.sh/inference", "1", null, "cũ", "{}", T0));
        Assert.Equal(7, store.Count());

        var (client2, http2) = Fake(_ => FakeHttp.Fixture("registry", "incremental.json"));
        var r = await RegistrySync.RunAsync(store, client2, clock: () => T0.AddHours(1), ct: TestContext.Current.CancellationToken);

        Assert.False(r.Full);
        Assert.Contains("updated_since=2026-12-17T09%3A55%3A00.000Z", http2.Requests.Single().Query);
        Assert.Equal(1, r.Deleted);
        Assert.Equal(1, r.Upserted);
        Assert.DoesNotContain(store.Search("inference.sh inference"), h => h.Name == "ac.inference.sh/inference");
        var dep = store.Search("ai-visibility-tracker").Single();
        Assert.True(dep.Deprecated);
    }

    [Fact]
    public async Task Bi_ngat_giua_chung_thi_lan_sau_chay_tiep_tu_con_tro()
    {
        using var db = new TestDb();
        var store = new CatalogStore(db.Conn);
        var calls = 0;
        var (client, _) = Fake(req =>
        {
            if (++calls == 2) throw new HttpRequestException("mất mạng");
            return FullSync(req);
        });
        await Assert.ThrowsAsync<HttpRequestException>(() => RegistrySync.RunAsync(store, client, clock: () => T0, ct: TestContext.Current.CancellationToken));
        var src = store.GetSource(RegistrySync.OfficialSourceId)!;
        Assert.Equal("ac.mizan/registry:1.2.0", src.Cursor);
        Assert.Null(src.LastSync);
        Assert.Equal(3, store.Count());

        var (client2, http2) = Fake(FullSync);
        var r = await RegistrySync.RunAsync(store, client2, clock: () => T0, ct: TestContext.Current.CancellationToken);
        Assert.Contains("cursor=", http2.Requests[0].Query);
        Assert.Equal(6, store.Count());
        Assert.Null(store.GetSource(RegistrySync.OfficialSourceId)!.Cursor);
        Assert.True(r.Full);
    }
}
