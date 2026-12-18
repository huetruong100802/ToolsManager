using Microsoft.Data.Sqlite;

namespace Toolbox.Core.Data;

/// <summary>
/// Mở cơ sở dữ liệu SQLite của Toolbox ở chế độ WAL (ADR-014 D7). GUI và các tiến trình CLI/MCP cùng ghi một file;
/// WAL + giao dịch + busy_timeout thay cho mutex và merge ba chiều của v1.
/// </summary>
public static class Db
{
    /// <summary>Thời gian chờ khi file đang bị tiến trình khác khoá ghi.</summary>
    public const int BusyTimeoutMs = 5000;

    public static SqliteConnection Open(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = BusyTimeoutMs / 1000,
        }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        Exec(conn, "PRAGMA journal_mode=WAL;");
        Exec(conn, $"PRAGMA busy_timeout={BusyTimeoutMs};");
        Exec(conn, "PRAGMA synchronous=NORMAL;");
        Exec(conn, "PRAGMA foreign_keys=ON;");
        return conn;
    }

    public static int Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    /// <summary>Bản SQLite đi kèm có biên dịch FTS5 không (cần cho tìm kiếm catalog, R-02).</summary>
    public static bool HasFts5(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT sqlite_compileoption_used('ENABLE_FTS5');";
        return Convert.ToInt64(cmd.ExecuteScalar()) == 1;
    }
}
