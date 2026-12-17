using Toolbox.Core.Data;

namespace Toolbox.Core.Tests;

public sealed class SchemaTests
{
    [Fact]
    public void Tao_moi_len_phien_ban_moi_nhat_co_du_bang()
    {
        using var db = new TestDb();
        Assert.Equal(Schema.Version, Schema.CurrentVersion(db.Conn));
        string[] tables = ["source", "catalog_item", "catalog_fts", "installed", "connection", "bundle", "bundle_item", "project",
            "secret", "health_check", "agent", "proposal", "activity", "run", "run_step"];
        foreach (var t in tables)
            Assert.Equal(1L, Db.Scalar(db.Conn, $"SELECT COUNT(*) FROM sqlite_master WHERE name = '{t}';"));
    }

    [Fact]
    public void Chay_lai_khong_lam_gi()
    {
        using var db = new TestDb();
        Assert.Equal(0, Schema.Migrate(db.Conn));
    }

    [Fact]
    public void Du_lieu_tu_ban_moi_hon_thi_tu_choi()
    {
        using var db = new TestDb();
        Db.Exec(db.Conn, $"PRAGMA user_version = {Schema.Version + 1};");
        Assert.Throws<InvalidOperationException>(() => Schema.Migrate(db.Conn));
    }

    [Fact]
    public void Ket_noi_project_phai_co_project_id()
    {
        using var db = new TestDb();
        Db.Exec(db.Conn, "INSERT INTO installed (id, kind, name, installed_at) VALUES (1, 'mcp', 'x', '2026-12-17');");
        var ex = Assert.ThrowsAny<Microsoft.Data.Sqlite.SqliteException>(() =>
            Db.Exec(db.Conn, "INSERT INTO connection (installed_id, client, scope, written_at) VALUES (1, 'claude-code', 'project', 'now');"));
        Assert.Contains("CHECK", ex.Message);
    }
}
