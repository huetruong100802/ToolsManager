using System.Reflection;
using Microsoft.Data.Sqlite;

namespace ToolBox.ControlPlane.Persistence;

/// <summary>
/// SQLite (Microsoft.Data.Sqlite, không EF). Mỗi thao tác mở connection riêng; khi mở chạy
/// PRAGMA journal_mode=WAL / busy_timeout / foreign_keys. Plan §5.2.
/// </summary>
public sealed class SqliteDatabase
{
    public const int SchemaVersion = 2;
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

    /// <summary>Migration theo thứ tự: chỉ số i chuyển schema từ v(i+1) lên v(i+2). Chỉ thêm, không sửa bảng cũ.</summary>
    private static readonly string[] Migrations = { "ToolBox.ControlPlane.Migrations.002_workflows.sql" };

    private void Initialize()
    {
        using var c = Open();
        bool exists;
        using (var probe = c.CreateCommand())
        {
            probe.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='schema_version'";
            exists = Convert.ToInt64(probe.ExecuteScalar()) > 0;
        }
        if (!exists) Apply(c, ReadResource("ToolBox.ControlPlane.Schema.sql"), version: 1);

        for (var target = 2; target <= SchemaVersion; target++)
        {
            long current;
            using (var v = c.CreateCommand())
            {
                v.CommandText = "SELECT version FROM schema_version";
                current = Convert.ToInt64(v.ExecuteScalar());
            }
            if (current > SchemaVersion)
                throw new InvalidOperationException(
                    $"Database schema v{current} is newer than this Control Plane (v{SchemaVersion}). Use a newer build.");
            if (current >= target) continue;
            Apply(c, ReadResource(Migrations[target - 2]), target);
        }
    }

    /// <summary>Chạy một script và đặt schema_version trong cùng transaction.</summary>
    private static void Apply(SqliteConnection c, string sql, int version)
    {
        using var tx = c.BeginTransaction();
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        using (var set = c.CreateCommand())
        {
            set.Transaction = tx;
            set.CommandText = "UPDATE schema_version SET version=@v";
            set.Parameters.AddWithValue("@v", version);
            set.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static string ReadResource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                      ?? throw new InvalidOperationException($"Embedded resource {name} not found.");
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
