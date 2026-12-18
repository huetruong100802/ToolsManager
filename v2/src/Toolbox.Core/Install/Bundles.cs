using Microsoft.Data.Sqlite;
using Toolbox.Core.Clients;
using Toolbox.Core.Health;

namespace Toolbox.Core.Install;

/// <summary>Một bộ công cụ (R-30): tên và các mục đã cài trong bộ.</summary>
public sealed record Bundle(long Id, string Name, IReadOnlyList<long> Items);

/// <summary>Bộ công cụ (bảng <c>bundle</c>, <c>bundle_item</c>): tạo, đổi tên, xoá, thêm/bớt mục (R-30).</summary>
public sealed class BundleStore(SqliteConnection conn)
{
    public long Create(string name)
    {
        name = Clean(name);
        using var cmd = Cmd("INSERT INTO bundle (name) VALUES ($a) RETURNING id;", name);
        try { return (long)cmd.ExecuteScalar()!; }
        catch (SqliteException e) when (e.SqliteErrorCode == 19) { throw new InvalidOperationException($"Đã có bộ tên '{name}'."); }
    }

    public void Rename(long id, string name)
    {
        name = Clean(name);
        using var cmd = Cmd("UPDATE bundle SET name = $a WHERE id = $b;", name, id);
        try { cmd.ExecuteNonQuery(); }
        catch (SqliteException e) when (e.SqliteErrorCode == 19) { throw new InvalidOperationException($"Đã có bộ tên '{name}'."); }
    }

    public void Delete(long id) { using var cmd = Cmd("DELETE FROM bundle WHERE id = $a;", id); cmd.ExecuteNonQuery(); }

    public void Add(long bundleId, long installedId)
    {
        using var cmd = Cmd("INSERT OR IGNORE INTO bundle_item (bundle_id, installed_id) VALUES ($a, $b);", bundleId, installedId);
        cmd.ExecuteNonQuery();
    }

    public void Remove(long bundleId, long installedId)
    {
        using var cmd = Cmd("DELETE FROM bundle_item WHERE bundle_id = $a AND installed_id = $b;", bundleId, installedId);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<Bundle> List()
    {
        var items = new Dictionary<long, List<long>>();
        using (var c = Cmd("SELECT bundle_id, installed_id FROM bundle_item ORDER BY installed_id;"))
        using (var r = c.ExecuteReader())
            while (r.Read())
            {
                if (!items.TryGetValue(r.GetInt64(0), out var l)) items[r.GetInt64(0)] = l = [];
                l.Add(r.GetInt64(1));
            }
        var list = new List<Bundle>();
        using (var c = Cmd("SELECT id, name FROM bundle ORDER BY name COLLATE NOCASE;"))
        using (var r = c.ExecuteReader())
            while (r.Read()) list.Add(new Bundle(r.GetInt64(0), r.GetString(1), items.GetValueOrDefault(r.GetInt64(0)) ?? []));
        return list;
    }

    private static string Clean(string name) =>
        string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("Tên bộ không được trống.") : name.Trim();

    private SqliteCommand Cmd(string sql, params object[] args)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + (char)('a' + i), args[i]);
        return cmd;
    }
}

/// <summary>Lần kiểm sức khoẻ gần nhất của mỗi mục (bảng <c>health_check</c>), để thẻ hiện trạng thái mà không kiểm lại.</summary>
public sealed class HealthStore(SqliteConnection conn)
{
    public void Record(long installedId, HealthResult h)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO health_check (installed_id, at, ok, tool_count, startup_ms, token_estimate, error_code, detail, fix)
            VALUES ($id, $at, $ok, $tc, $ms, $tok, $code, $detail, $fix);
            """;
        cmd.Parameters.AddWithValue("$id", installedId);
        cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$ok", h.Ok ? 1 : 0);
        cmd.Parameters.AddWithValue("$tc", h.ToolCount);
        cmd.Parameters.AddWithValue("$ms", h.StartupMs);
        cmd.Parameters.AddWithValue("$tok", h.TokenEstimate);
        cmd.Parameters.AddWithValue("$code", h.Code);
        // Chi tiết: tên tool (một dòng một tên) khi chạy được, thông điệp lỗi khi hỏng. Không chứa bí mật (HealthResult không có).
        cmd.Parameters.AddWithValue("$detail", (object?)(h.Ok ? string.Join('\n', h.ToolNames) : h.Error) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fix", (object?)h.Fix ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Lần kiểm gần nhất theo id mục.</summary>
    public IReadOnlyDictionary<long, HealthResult> Latest()
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT h.installed_id, h.ok, h.tool_count, h.startup_ms, h.token_estimate, h.error_code, h.detail, h.fix
            FROM health_check h
            WHERE h.id = (SELECT MAX(id) FROM health_check WHERE installed_id = h.installed_id);
            """;
        using var r = cmd.ExecuteReader();
        var map = new Dictionary<long, HealthResult>();
        while (r.Read())
        {
            var ok = r.GetInt64(1) == 1;
            var detail = r.IsDBNull(6) ? null : r.GetString(6);
            map[r.GetInt64(0)] = new HealthResult(ok, r.IsDBNull(2) ? 0 : (int)r.GetInt64(2),
                ok && detail is not null ? detail.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [],
                r.IsDBNull(3) ? 0 : r.GetInt64(3), r.IsDBNull(4) ? 0 : (int)r.GetInt64(4), ok ? null : detail,
                r.IsDBNull(5) ? HealthCode.Ok : r.GetString(5), r.IsDBNull(7) ? null : r.GetString(7));
        }
        return map;
    }
}

/// <summary>Một server có trong cấu hình client nhưng Toolbox không quản lý (R-06).</summary>
public sealed record UnmanagedEntry(string Client, string ClientName, ClientScope Scope, ClientEntry Entry);

/// <summary>Phát hiện và nhận quản lý server có sẵn trong client (R-06).</summary>
public static class Discovery
{
    /// <summary>
    /// Đọc cấu hình mọi client đã cài (toàn máy, và dự án nếu có), trả các mục không khớp tên với kết nối nào Toolbox đã ghi.
    /// Client đọc lỗi (file hỏng, CLI thiếu) thì bỏ qua: phát hiện không được chặn phần còn lại.
    /// </summary>
    public static IReadOnlyList<UnmanagedEntry> FindUnmanaged(IReadOnlyDictionary<string, IClientAdapter> adapters,
        IReadOnlyList<ConnectionRow> connections, string? projectDir = null)
    {
        var known = connections.Select(c => (c.Client, c.Scope, c.Name)).ToHashSet();
        var list = new List<UnmanagedEntry>();
        foreach (var a in adapters.Values)
        {
            ClientPresence presence;
            try { presence = a.Detect(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { continue; }
            if (!presence.Installed) continue;
            var scopes = new List<ClientScope> { ClientScope.User };
            if (projectDir is not null && a.SupportsProject) scopes.Add(ClientScope.Project(projectDir));
            foreach (var scope in scopes)
            {
                IReadOnlyList<ClientEntry> entries;
                try { entries = a.Read(scope); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException) { continue; }
                foreach (var e in entries.Where(e => !known.Contains((a.Id, scope, e.Name))))
                    list.Add(new UnmanagedEntry(a.Id, a.DisplayName, scope, e));
            }
        }
        return list;
    }

    /// <summary>
    /// Nhận quản lý: ghi vào lock cách chạy đang có trong client, <c>managed = 0</c> (Toolbox không sở hữu file cài nào của nó),
    /// và ghi kết nối kèm dấu vân tay để phát hiện lệch sau này. Không ghi gì vào client.
    /// Mọi giá trị env và header đều coi là bí mật (không biết cái nào là token): bản mẫu chỉ giữ <c>${input:TÊN}</c>,
    /// giá trị cất bằng DPAPI khi có (<paramref name="secrets"/>), không bao giờ vào lock. Tham số dòng lệnh giữ nguyên
    /// (giới hạn: token đặt trong args sẽ nằm trong lock như cấu hình client vốn có).
    /// </summary>
    public static long Adopt(SqliteConnection conn, UnmanagedEntry u, Secrets.SecretStore? secrets)
    {
        var store = new InstalledStore(conn);
        var spec = u.Entry.Spec;
        if ((Places.At(conn, "mcp", spec.Name, u.Scope) ?? store.Find("mcp", spec.Name)) is { } existing)
        {
            new Connections(conn).Record(existing.Id, u.Client, u.Scope, spec);
            return existing.Id;
        }
        var inputs = new List<InputVariable>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        Dictionary<string, string> Mask(IReadOnlyDictionary<string, string> m, string prefix) => m.ToDictionary(kv => kv.Key, kv =>
        {
            var id = prefix + kv.Key;
            inputs.Add(new InputVariable(id, prefix.Length == 0 ? $"Biến môi trường {kv.Key}" : $"Header {kv.Key}", true, true, null, null));
            values[id] = kv.Value;
            return "${input:" + id + "}";
        }, StringComparer.Ordinal);
        var template = spec with { Env = Mask(spec.Env, ""), Headers = Mask(spec.Headers, "header:") };
        var id = store.Add("mcp", spec.Name, null, null, null, new McpInstallMeta("adopted", null, template, inputs, new Dictionary<string, string>()).ToJson(), managed: false);
        if (secrets is not null) foreach (var (k, v) in values) secrets.Set(id, k, v);
        new Connections(conn).Record(id, u.Client, u.Scope, spec);
        return id;
    }
}
