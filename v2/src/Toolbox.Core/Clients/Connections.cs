using Microsoft.Data.Sqlite;
using Toolbox.Core.Install;

namespace Toolbox.Core.Clients;

/// <summary>Trạng thái một kết nối so với lock (R-22).</summary>
public enum DriftState
{
    /// <summary>Client còn đúng cách chạy Toolbox đã ghi.</summary>
    Khop,
    /// <summary>Không còn mục trong cấu hình client (bị xoá tay).</summary>
    Mat,
    /// <summary>Có mục nhưng khác bản Toolbox đã ghi (bị sửa tay).</summary>
    Lech,
}

public sealed record ConnectionRow(long Id, long InstalledId, string Name, string Client, ClientScope Scope, long? ProjectId, string? Fingerprint);

public sealed record DriftReport(ConnectionRow Connection, DriftState State, ServerRunSpec? Current);

/// <summary>
/// Bảng <c>connection</c> (T-210): mục nào đã ghi vào client nào, phạm vi nào, kèm dấu vân tay để phát hiện lệch.
/// "Giữ bản nào" (R-22): <see cref="Accept"/> nhận bản trong client làm chuẩn; giữ bản của Toolbox thì ghi lại bằng adapter rồi <see cref="Record"/>.
/// </summary>
public sealed class Connections(SqliteConnection conn)
{
    public long ProjectId(string dir)
    {
        var path = Path.GetFullPath(dir);
        using (var ins = conn.CreateCommand())
        {
            ins.CommandText = "INSERT INTO project (path) VALUES ($p) ON CONFLICT (path) DO NOTHING;";
            ins.Parameters.AddWithValue("$p", path);
            ins.ExecuteNonQuery();
        }
        using var q = conn.CreateCommand();
        q.CommandText = "SELECT id FROM project WHERE path = $p;";
        q.Parameters.AddWithValue("$p", path);
        return (long)q.ExecuteScalar()!;
    }

    /// <summary>
    /// Ghi vào client, đọc lại, rồi lưu dấu vân tay của bản đọc lại (không phải bản định ghi): client có thể biểu diễn ít hơn
    /// (Cursor không lưu <c>type</c> nên SSE đọc lại là HTTP), lấy bản đọc lại thì lần kiểm sau không báo lệch giả.
    /// </summary>
    public async Task<string?> ConnectAsync(long installedId, IClientAdapter adapter, ClientScope scope, ServerRunSpec spec, CancellationToken ct = default)
    {
        var note = await adapter.WriteAsync(scope, spec, ct);
        var stored = adapter.Read(scope).FirstOrDefault(e => e.Name == spec.Name)?.Spec
            ?? throw new InvalidOperationException($"Đã ghi '{spec.Name}' vào {adapter.DisplayName} nhưng đọc lại không thấy.");
        Record(installedId, adapter.Id, scope, stored);
        return note;
    }

    public async Task DisconnectAsync(long installedId, IClientAdapter adapter, ClientScope scope, string name, CancellationToken ct = default)
    {
        await adapter.RemoveAsync(scope, name, ct);
        Forget(installedId, adapter.Id, scope);
    }

    /// <summary>Lưu (hoặc cập nhật) kết nối với dấu vân tay của <paramref name="written"/> như client đang lưu.</summary>
    public void Record(long installedId, string client, ClientScope scope, ServerRunSpec written)
    {
        long? project = scope.Kind == ScopeKind.Project ? ProjectId(scope.ProjectDir!) : null;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO connection (installed_id, client, scope, project_id, written_at, fingerprint)
            VALUES ($i, $c, $s, $p, $t, $f)
            ON CONFLICT (installed_id, client, scope, ifnull(project_id, 0)) DO UPDATE SET written_at = $t, fingerprint = $f;
            """;
        cmd.Parameters.AddWithValue("$i", installedId);
        cmd.Parameters.AddWithValue("$c", client);
        cmd.Parameters.AddWithValue("$s", scope.Text);
        cmd.Parameters.AddWithValue("$p", (object?)project ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$f", SpecFingerprint.Of(written));
        cmd.ExecuteNonQuery();
    }

    public void Forget(long installedId, string client, ClientScope scope)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM connection WHERE installed_id = $i AND client = $c AND scope = $s
              AND ifnull(project_id, 0) = ifnull((SELECT id FROM project WHERE path = $path), 0);
            """;
        cmd.Parameters.AddWithValue("$i", installedId);
        cmd.Parameters.AddWithValue("$c", client);
        cmd.Parameters.AddWithValue("$s", scope.Text);
        cmd.Parameters.AddWithValue("$path", (object?)scope.ProjectDir ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Nhận bản đang có trong client làm chuẩn (người dùng chọn "giữ bản đã sửa").</summary>
    public void Accept(ConnectionRow row, ServerRunSpec current)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE connection SET fingerprint = $f, written_at = $t WHERE id = $id;";
        cmd.Parameters.AddWithValue("$f", SpecFingerprint.Of(current));
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", row.Id);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ConnectionRow> List()
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.id, c.installed_id, i.name, c.client, c.scope, c.project_id, p.path, c.fingerprint
            FROM connection c JOIN installed i ON i.id = c.installed_id LEFT JOIN project p ON p.id = c.project_id
            ORDER BY c.id;
            """;
        using var r = cmd.ExecuteReader();
        var list = new List<ConnectionRow>();
        while (r.Read())
        {
            var scope = r.GetString(4) == "project" ? ClientScope.Project(r.GetString(6)) : ClientScope.User;
            list.Add(new ConnectionRow(r.GetInt64(0), r.GetInt64(1), ClientNames.FromRegistry(r.GetString(2)), r.GetString(3), scope,
                r.IsDBNull(5) ? null : r.GetInt64(5), r.IsDBNull(7) ? null : r.GetString(7)));
        }
        return list;
    }

    /// <summary>
    /// So mỗi kết nối với cấu hình client hiện tại. Tên mục trong client là <see cref="ConnectionRow.Name"/>.
    /// Client không có trong <paramref name="adapters"/> thì bỏ qua.
    /// </summary>
    public static IReadOnlyList<DriftReport> Check(IEnumerable<ConnectionRow> rows, IReadOnlyDictionary<string, IClientAdapter> adapters)
    {
        var reports = new List<DriftReport>();
        var cache = new Dictionary<(string, ClientScope), IReadOnlyList<ClientEntry>>();
        foreach (var row in rows)
        {
            if (!adapters.TryGetValue(row.Client, out var adapter)) continue;
            if (!cache.TryGetValue((row.Client, row.Scope), out var entries))
                cache[(row.Client, row.Scope)] = entries = adapter.Read(row.Scope);
            var current = entries.FirstOrDefault(e => e.Name == row.Name)?.Spec;
            var state = current is null ? DriftState.Mat
                : row.Fingerprint == SpecFingerprint.Of(current) ? DriftState.Khop : DriftState.Lech;
            reports.Add(new DriftReport(row, state, current));
        }
        return reports;
    }
}
