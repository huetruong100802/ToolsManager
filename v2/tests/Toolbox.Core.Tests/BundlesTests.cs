using Toolbox.Core.Clients;
using Toolbox.Core.Data;
using Toolbox.Core.Health;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>R-30 bộ công cụ, lần kiểm gần nhất, R-06 phát hiện và nhận quản lý.</summary>
public sealed class BundlesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-bundle-").FullName;
    private readonly Microsoft.Data.Sqlite.SqliteConnection _conn;

    public BundlesTests() => _conn = Schema.OpenAndMigrate(Path.Combine(_dir, "t.db"));

    public void Dispose()
    {
        _conn.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private long Installed(string name) => new InstalledStore(_conn).Add("mcp", name, "1", null, null, null);

    [Fact]
    public void Tao_doi_ten_them_bot_xoa_bo()
    {
        var b = new BundleStore(_conn);
        var a = Installed("a");
        var c = Installed("c");
        var id = b.Create("  Web  ");
        b.Add(id, a);
        b.Add(id, a);
        b.Add(id, c);
        Assert.Equal([new Bundle(id, "Web", [a, c])], b.List(), new BundleEq());
        Assert.Throws<InvalidOperationException>(() => b.Create("Web"));
        Assert.Throws<ArgumentException>(() => b.Create(" "));
        b.Rename(id, "Frontend");
        b.Remove(id, a);
        Assert.Equal("Frontend", b.List().Single().Name);
        Assert.Equal([c], b.List().Single().Items);
        new InstalledStore(_conn).Delete(c);
        Assert.Empty(b.List().Single().Items);
        b.Delete(id);
        Assert.Empty(b.List());
    }

    private sealed class BundleEq : IEqualityComparer<Bundle>
    {
        public bool Equals(Bundle? x, Bundle? y) => x!.Id == y!.Id && x.Name == y.Name && x.Items.SequenceEqual(y.Items);
        public int GetHashCode(Bundle b) => b.Id.GetHashCode();
    }

    [Fact]
    public void Lan_kiem_gan_nhat_moi_muc()
    {
        var a = Installed("a");
        var h = new HealthStore(_conn);
        h.Record(a, new HealthResult(false, 0, [], 10, 0, "hỏng", HealthCode.Unauthorized));
        h.Record(a, new HealthResult(true, 2, ["x", "y"], 120, 40, null));
        var last = h.Latest()[a];
        Assert.True(last.Ok);
        Assert.Equal(["x", "y"], last.ToolNames);
        Assert.Equal(120, last.StartupMs);
        h.Record(a, new HealthResult(false, 0, [], 5, 0, "401", HealthCode.Unauthorized));
        Assert.Equal(HealthCode.Unauthorized, h.Latest()[a].Code);
        Assert.Equal("401", h.Latest()[a].Error);
    }

    [Fact]
    public async Task Phat_hien_muc_chua_quan_ly_va_nhan_quan_ly_khong_luu_bi_mat_vao_lock()
    {
        var cfg = Path.Combine(_dir, "cursor", "mcp.json");
        var cursor = new JsonFileClient("cursor", "Cursor", () => cfg, ".cursor/mcp.json", "mcpServers", JsonDialect.Cursor,
            [SpecType.Stdio, SpecType.Http], () => true, Path.Combine(_dir, "backup"));
        var adapters = new Dictionary<string, IClientAdapter> { ["cursor"] = cursor };
        var ct = TestContext.Current.CancellationToken;
        await cursor.WriteAsync(ClientScope.User, ServerRunSpec.Stdio("tay", "npx", ["-y", "x"], new Dictionary<string, string> { ["TOKEN"] = "bi-mat-123" }), ct);

        var found = Discovery.FindUnmanaged(adapters, new Connections(_conn).List());
        var u = Assert.Single(found);
        Assert.Equal("tay", u.Entry.Name);

        var id = Discovery.Adopt(_conn, u, null);
        var item = new InstalledStore(_conn).Get(id)!;
        Assert.False(item.Managed);
        Assert.DoesNotContain("bi-mat-123", item.MetaJson);
        Assert.Contains("${input:TOKEN}", item.MetaJson);
        Assert.Empty(Discovery.FindUnmanaged(adapters, new Connections(_conn).List()));
        Assert.Equal(DriftState.Khop, Connections.Check(new Connections(_conn).List(), adapters).Single().State);
    }
}
