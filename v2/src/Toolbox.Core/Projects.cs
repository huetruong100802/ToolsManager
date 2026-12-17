using Microsoft.Data.Sqlite;

namespace Toolbox.Core;

/// <summary>Một dự án đã mở (bảng <c>project</c>).</summary>
public sealed record ProjectRow(long Id, string Path, bool Trusted, string? LastOpened);

/// <summary>Danh sách dự án gần đây cho "Mở thư mục…" và omnibar <c>#</c> (§5.2, §5.3).</summary>
public sealed class ProjectStore(SqliteConnection conn)
{
    /// <summary>Ghi nhận vừa mở dự án; trả id.</summary>
    public long Touch(string dir)
    {
        var path = System.IO.Path.GetFullPath(dir);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO project (path, last_opened) VALUES ($p, $t)
            ON CONFLICT (path) DO UPDATE SET last_opened = $t
            RETURNING id;
            """;
        cmd.Parameters.AddWithValue("$p", path);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>
    /// Dự án đã được người dùng tin chưa (R-33). Tin theo đường dẫn thư mục, như "Workspace Trust" của VS Code: Toolbox không chạy
    /// task, không cài từ <c>project.toml</c>/lock của dự án chưa tin. Agent không tin hộ được (chỉ giao diện gọi <see cref="SetTrusted"/>).
    /// </summary>
    public bool IsTrusted(string dir)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT trusted FROM project WHERE path = $p;";
        cmd.Parameters.AddWithValue("$p", System.IO.Path.GetFullPath(dir));
        return cmd.ExecuteScalar() is long v && v == 1;
    }

    public void SetTrusted(string dir, bool trusted)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO project (path, trusted) VALUES ($p, $t)
            ON CONFLICT (path) DO UPDATE SET trusted = $t;
            """;
        cmd.Parameters.AddWithValue("$p", System.IO.Path.GetFullPath(dir));
        cmd.Parameters.AddWithValue("$t", trusted ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Dự án mở gần nhất trước (dự án chỉ có kết nối, chưa mở lần nào, xếp sau).</summary>
    public IReadOnlyList<ProjectRow> Recent(int limit = 10)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, path, trusted, last_opened FROM project ORDER BY last_opened IS NULL, last_opened DESC, path LIMIT $n;";
        cmd.Parameters.AddWithValue("$n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<ProjectRow>();
        while (r.Read()) list.Add(new ProjectRow(r.GetInt64(0), r.GetString(1), r.GetInt64(2) == 1, r.IsDBNull(3) ? null : r.GetString(3)));
        return list;
    }
}
