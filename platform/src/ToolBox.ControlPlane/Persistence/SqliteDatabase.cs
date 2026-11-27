using System.Reflection;
using Microsoft.Data.Sqlite;

namespace ToolBox.ControlPlane.Persistence;

/// <summary>
/// SQLite (Microsoft.Data.Sqlite, không EF). Mỗi thao tác mở connection riêng; khi mở chạy
/// PRAGMA journal_mode=WAL / busy_timeout / foreign_keys. Plan §5.2.
/// </summary>
public sealed class SqliteDatabase
{
    public const int SchemaVersion = 1;
    public const int MaxListLimit = 200;

    private readonly string _connectionString;

    public string Path { get; }

    public SqliteDatabase(ControlPlaneOptions options)
    {
        Directory.CreateDirectory(options.DataDir);
        Path = System.IO.Path.Combine(options.DataDir, "controlplane.db");
        _connectionString = new SqliteConnectionStringBuilder { DataSource = Path, Pooling = true }.ToString();
        Initialize();
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000; PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
        cmd.ExecuteNonQuery();
        return c;
    }

    /// <summary>Giới hạn LIMIT cho mọi lệnh list: 1..200.</summary>
    public static int ClampLimit(int limit, int fallback = 50) =>
        limit <= 0 ? Math.Min(fallback, MaxListLimit) : Math.Min(limit, MaxListLimit);

    private void Initialize()
    {
        using var c = Open();
        using (var probe = c.CreateCommand())
        {
            probe.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='schema_version'";
            if (Convert.ToInt64(probe.ExecuteScalar()) > 0) return;
        }
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = ReadSchema();
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private static string ReadSchema()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ToolBox.ControlPlane.Schema.sql")
                      ?? throw new InvalidOperationException("Embedded Schema.sql not found.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}

internal static class SqlExtensions
{
    public static SqliteCommand Cmd(this SqliteConnection c, string sql, params (string Name, object? Value)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static string? Str(this SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    public static long? Long(this SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetInt64(i);
    }

    public static long LongOr0(this SqliteDataReader r, string col) => r.Long(col) ?? 0;
}
