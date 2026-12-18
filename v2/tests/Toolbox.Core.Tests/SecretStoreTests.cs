using System.Text;
using Toolbox.Core.Data;
using Toolbox.Core.Secrets;

namespace Toolbox.Core.Tests;

/// <summary>T-206. Mã hoá thật chỉ chạy trên Windows (CI windows-latest); nơi khác kiểm là báo lỗi rõ, không lưu dạng rõ.</summary>
public sealed class SecretStoreTests
{
    private static long Owner(TestDb db)
    {
        Db.Exec(db.Conn, "INSERT INTO installed (kind, name, installed_at) VALUES ('mcp', 'x', '2026-12-17T00:00:00Z');");
        return (long)Db.Scalar(db.Conn, "SELECT last_insert_rowid();")!;
    }

    [Fact]
    public void Ma_hoa_giai_ma_va_khong_luu_dang_ro()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("DPAPI chỉ có trên Windows; chạy trên CI windows-latest.");
        using var db = new TestDb();
        var store = new SecretStore(db.Conn);
        var id = Owner(db);
        store.Set(id, "BRAVE_API_KEY", "bí-mật-123");
        store.Set(id, "OTHER", "x");

        Assert.Equal(["BRAVE_API_KEY", "OTHER"], store.Names(id));
        Assert.Equal("bí-mật-123", store.Reveal(id, "BRAVE_API_KEY"));
        var blob = (byte[])Db.Scalar(db.Conn, "SELECT blob FROM secret WHERE name = 'BRAVE_API_KEY';")!;
        Assert.DoesNotContain("bí-mật-123", Encoding.UTF8.GetString(blob));
        Assert.DoesNotContain("bí-mật-123", Encoding.Unicode.GetString(blob));

        store.Set(id, "BRAVE_API_KEY", "moi");
        Assert.Equal("moi", store.Reveal(id, "BRAVE_API_KEY"));
        store.Delete(id, "OTHER");
        Assert.Equal(["BRAVE_API_KEY"], store.Names(id));
        Db.Exec(db.Conn, "DELETE FROM installed;"); // xoá mục thì xoá bí mật (ON DELETE CASCADE)
        Assert.Empty(store.Names(id));
    }

    [Fact]
    public void Ngoai_Windows_bao_loi_khong_luu()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Chỉ kiểm ngoài Windows.");
        using var db = new TestDb();
        var store = new SecretStore(db.Conn);
        var id = Owner(db);
        Assert.Throws<PlatformNotSupportedException>(() => store.Set(id, "K", "v"));
        Assert.Empty(store.Names(id));
        Assert.False(SecretStore.IsSupported);
    }
}
