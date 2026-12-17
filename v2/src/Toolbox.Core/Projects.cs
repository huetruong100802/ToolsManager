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
