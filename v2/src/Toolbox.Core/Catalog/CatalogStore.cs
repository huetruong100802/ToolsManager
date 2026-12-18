using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using Toolbox.Core.Data;

namespace Toolbox.Core.Catalog;

public enum CatalogKind { Mcp, Skill, Plugin, Tool }

public enum SourceKind { Registry, Custom, GitSkill, Marketplace }

/// <summary>Một mục ghi vào catalog.</summary>
public sealed record CatalogRecord(CatalogKind Kind, string Name, string? Version, string? Title, string? Description,
    string PayloadJson, DateTimeOffset? UpdatedAt, bool Deprecated = false);

/// <summary>Một kết quả tìm.</summary>
public sealed record CatalogHit(long Id, CatalogKind Kind, string SourceId, string Name, string? Version, string? Title,
    string? Description, bool Deprecated);

public sealed record CatalogSource(string Id, SourceKind Kind, string Url, DateTimeOffset? LastSync, string? Cursor);

/// <summary>
/// Đọc/ghi catalog trong SQLite (bảng <c>source</c>, <c>catalog_item</c>, <c>catalog_fts</c>). Tìm offline bằng FTS5 (R-02).
/// </summary>
public sealed class CatalogStore(SqliteConnection conn)
{
    public SqliteConnection Connection => conn;

    public static string KindText(CatalogKind k) => k switch
    {
        CatalogKind.Mcp => "mcp", CatalogKind.Skill => "skill", CatalogKind.Plugin => "plugin", _ => "tool",
    };

    public static CatalogKind ParseKind(string s) => s switch
    {
        "mcp" => CatalogKind.Mcp, "skill" => CatalogKind.Skill, "plugin" => CatalogKind.Plugin, _ => CatalogKind.Tool,
    };

    private static string SourceKindText(SourceKind k) => k switch
    {
        SourceKind.Registry => "registry", SourceKind.Custom => "custom", SourceKind.GitSkill => "git-skill", _ => "marketplace",
    };

    private static SourceKind ParseSourceKind(string s) => s switch
    {
        "registry" => SourceKind.Registry, "custom" => SourceKind.Custom, "git-skill" => SourceKind.GitSkill, _ => SourceKind.Marketplace,
    };

    public void SaveSource(CatalogSource s, SqliteTransaction? tx = null)
    {
        using var cmd = Command(tx, """
            INSERT INTO source (id, kind, url, last_sync, cursor) VALUES ($id, $kind, $url, $last, $cursor)
            ON CONFLICT (id) DO UPDATE SET kind = excluded.kind, url = excluded.url, last_sync = excluded.last_sync, cursor = excluded.cursor;
            """);
        cmd.Parameters.AddWithValue("$id", s.Id);
        cmd.Parameters.AddWithValue("$kind", SourceKindText(s.Kind));
        cmd.Parameters.AddWithValue("$url", s.Url);
        cmd.Parameters.AddWithValue("$last", (object?)s.LastSync?.UtcDateTime.ToString("o") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cursor", (object?)s.Cursor ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public CatalogSource? GetSource(string id)
    {
        using var cmd = Command(null, "SELECT id, kind, url, last_sync, cursor FROM source WHERE id = $id;");
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new CatalogSource(r.GetString(0), ParseSourceKind(r.GetString(1)), r.GetString(2),
            r.IsDBNull(3) ? null : DateTimeOffset.Parse(r.GetString(3), System.Globalization.CultureInfo.InvariantCulture),
            r.IsDBNull(4) ? null : r.GetString(4));
    }

    public IReadOnlyList<CatalogSource> Sources()
    {
        using var cmd = Command(null, "SELECT id FROM source ORDER BY id;");
        using var r = cmd.ExecuteReader();
        var ids = new List<string>();
        while (r.Read()) ids.Add(r.GetString(0));
        return ids.Select(id => GetSource(id)!).ToList();
    }

    public void Upsert(string sourceId, CatalogRecord rec, SqliteTransaction? tx = null)
    {
        using var cmd = Command(tx, """
            INSERT INTO catalog_item (kind, source_id, name, version, title, description, status, payload_json, updated_at)
            VALUES ($kind, $src, $name, $ver, $title, $desc, $status, $payload, $upd)
            ON CONFLICT (source_id, kind, name) DO UPDATE SET
              version = excluded.version, title = excluded.title, description = excluded.description,
              status = excluded.status, payload_json = excluded.payload_json, updated_at = excluded.updated_at;
            """);
        cmd.Parameters.AddWithValue("$kind", KindText(rec.Kind));
        cmd.Parameters.AddWithValue("$src", sourceId);
        cmd.Parameters.AddWithValue("$name", rec.Name);
        cmd.Parameters.AddWithValue("$ver", (object?)rec.Version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$title", (object?)rec.Title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$desc", (object?)rec.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", rec.Deprecated ? "deprecated" : "active");
        cmd.Parameters.AddWithValue("$payload", rec.PayloadJson);
        cmd.Parameters.AddWithValue("$upd", (object?)rec.UpdatedAt?.UtcDateTime.ToString("o") ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public int Delete(string sourceId, CatalogKind kind, string name, SqliteTransaction? tx = null)
    {
        using var cmd = Command(tx, "DELETE FROM catalog_item WHERE source_id = $src AND kind = $kind AND name = $name;");
        cmd.Parameters.AddWithValue("$src", sourceId);
        cmd.Parameters.AddWithValue("$kind", KindText(kind));
        cmd.Parameters.AddWithValue("$name", name);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>Thay toàn bộ mục của một nguồn bằng danh sách mới (dùng cho nguồn đọc trọn một lần: catalog riêng, repo skill, marketplace).</summary>
    public int ReplaceAll(string sourceId, IEnumerable<CatalogRecord> records)
    {
        using var tx = conn.BeginTransaction();
        using (var del = Command(tx, "DELETE FROM catalog_item WHERE source_id = $src;"))
        {
            del.Parameters.AddWithValue("$src", sourceId);
            del.ExecuteNonQuery();
        }
        var n = 0;
        foreach (var r in records) { Upsert(sourceId, r, tx); n++; }
        tx.Commit();
        return n;
    }

    public long Count(string? sourceId = null)
    {
        using var cmd = Command(null, sourceId is null ? "SELECT COUNT(*) FROM catalog_item;" : "SELECT COUNT(*) FROM catalog_item WHERE source_id = $src;");
        if (sourceId is not null) cmd.Parameters.AddWithValue("$src", sourceId);
        return (long)cmd.ExecuteScalar()!;
    }

    public string? GetPayload(string sourceId, CatalogKind kind, string name)
    {
        using var cmd = Command(null, "SELECT payload_json FROM catalog_item WHERE source_id = $src AND kind = $kind AND name = $name;");
        cmd.Parameters.AddWithValue("$src", sourceId);
        cmd.Parameters.AddWithValue("$kind", KindText(kind));
        cmd.Parameters.AddWithValue("$name", name);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// Tìm offline. Mỗi từ trong <paramref name="query"/> phải khớp (AND), khớp tiền tố, không phân biệt dấu.
    /// Xếp hạng bm25, trọng số name 10, title 5, description 1. Ô trống thì trả mục mới cập nhật nhất.
    /// </summary>
    public IReadOnlyList<CatalogHit> Search(string? query, CatalogKind? kind = null, int limit = 50)
    {
        var match = ToFtsQuery(query);
        var kindFilter = kind is null ? "" : " AND c.kind = $kind";
        var sql = match is null
            ? $"SELECT c.id, c.kind, c.source_id, c.name, c.version, c.title, c.description, c.status FROM catalog_item c WHERE 1=1{kindFilter} ORDER BY c.updated_at DESC, c.name LIMIT $limit;"
            : $"""
              SELECT c.id, c.kind, c.source_id, c.name, c.version, c.title, c.description, c.status
              FROM catalog_fts f JOIN catalog_item c ON c.id = f.rowid
              WHERE catalog_fts MATCH $match{kindFilter}
              ORDER BY bm25(catalog_fts, 10.0, 5.0, 1.0), c.name LIMIT $limit;
              """;
        using var cmd = Command(null, sql);
        if (match is not null) cmd.Parameters.AddWithValue("$match", match);
        if (kind is not null) cmd.Parameters.AddWithValue("$kind", KindText(kind.Value));
        cmd.Parameters.AddWithValue("$limit", limit);
        using var r = cmd.ExecuteReader();
        var hits = new List<CatalogHit>();
        while (r.Read())
        {
            hits.Add(new CatalogHit(r.GetInt64(0), ParseKind(r.GetString(1)), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6), r.GetString(7) == "deprecated"));
        }
        return hits;
    }

    /// <summary>Mục có đúng tên này (mọi loại, mọi nguồn); trùng tên thì ưu tiên MCP rồi mục mới cập nhật. Null nếu không có.</summary>
    public CatalogHit? Find(string name)
    {
        using var cmd = Command(null, """
            SELECT c.id, c.kind, c.source_id, c.name, c.version, c.title, c.description, c.status FROM catalog_item c
            WHERE c.name = $n ORDER BY c.kind = 'mcp' DESC, c.updated_at DESC LIMIT 1;
            """);
        cmd.Parameters.AddWithValue("$n", name);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new CatalogHit(r.GetInt64(0), ParseKind(r.GetString(1)), r.GetString(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetString(6), r.GetString(7) == "deprecated");
    }

    /// <summary>
    /// Đổi chữ người dùng gõ thành biểu thức FTS5 an toàn: tách theo ký tự không phải chữ/số (giống tokenizer unicode61),
    /// bọc từng từ trong ngoặc kép và thêm <c>*</c> để khớp tiền tố. Không có từ nào thì null.
    /// </summary>
    internal static string? ToFtsQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var tokens = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in query)
        {
            if (char.IsLetterOrDigit(ch)) { sb.Append(ch); continue; }
            if (sb.Length > 0) { tokens.Add(sb.ToString()); sb.Clear(); }
        }
        if (sb.Length > 0) tokens.Add(sb.ToString());
        return tokens.Count == 0 ? null : string.Join(' ', tokens.Select(t => "\"" + t + "\"*"));
    }

    private SqliteCommand Command(SqliteTransaction? tx, string sql)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    /// <summary>Đo thời gian một lần tìm (dùng cho test hiệu năng T-103).</summary>
    internal TimeSpan TimeSearch(string query, int limit = 50)
    {
        var sw = Stopwatch.StartNew();
        _ = Search(query, null, limit);
        return sw.Elapsed;
    }
}
