using Microsoft.Data.Sqlite;

namespace Toolbox.Core.Data;

/// <summary>
/// Nâng cấp schema theo số phiên bản trong <c>PRAGMA user_version</c> (cùng quy tắc với Platform: script chỉ thêm, không sửa).
/// Mỗi script là tài nguyên nhúng <c>Data/Migrations/00N_*.sql</c>, chạy trong một giao dịch.
/// </summary>
public static class Schema
{
    /// <summary>Danh sách script theo thứ tự. Thêm script mới vào cuối và tăng <see cref="Version"/>.</summary>
    internal static readonly string[] Migrations = ["001_init.sql", "002_health_fix.sql", "003_catalog_updated_idx.sql", "004_agents.sql", "005_run_owner.sql"];

    public static int Version => Migrations.Length;

    public static int CurrentVersion(SqliteConnection conn) => Convert.ToInt32(Db.Scalar(conn, "PRAGMA user_version;"));

    /// <summary>Đưa cơ sở dữ liệu lên <see cref="Version"/>. Trả về số script đã chạy.</summary>
    public static int Migrate(SqliteConnection conn)
    {
        var current = CurrentVersion(conn);
        if (current > Version)
            throw new InvalidOperationException($"Dữ liệu ở schema {current}, mới hơn bản Toolbox này (schema {Version}). Hãy cập nhật Toolbox.");

        var applied = 0;
        for (var v = current; v < Version; v++)
        {
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = ReadScript(Migrations[v]) + $"\nPRAGMA user_version = {v + 1};";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            applied++;
        }
        return applied;
    }

    /// <summary>Mở cơ sở dữ liệu ở chế độ WAL và nâng cấp schema.</summary>
    public static SqliteConnection OpenAndMigrate(string path)
    {
        var conn = Db.Open(path);
        Migrate(conn);
        return conn;
    }

    private static string ReadScript(string name)
    {
        var asm = typeof(Schema).Assembly;
        var resource = asm.GetManifestResourceNames().Single(n => n.EndsWith(".Migrations." + name, StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
