using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Toolbox.Core.Agents;

/// <summary>Cách agent được chạy task (R-52, v1 <c>RunModes</c>): tự chạy, hỏi trước mỗi lần, hoặc cấm.</summary>
public enum AgentMode { Auto, Ask, Deny }

/// <summary>Một agent đã đăng ký (v1 <c>AgentRecord</c>). <see cref="ProjectPath"/> null: agent toàn máy.</summary>
public sealed record AgentRecord(long Id, string Name, long? ProjectId, string? ProjectPath, AgentMode Mode,
    DateTime CreatedAt, DateTime? LastSeenAt, string? ClientName, string? ClientVersion)
{
    public bool IsGlobal => ProjectId is null;

    /// <summary>Agent thấy được dự án này không: agent toàn máy thấy mọi dự án, agent dự án chỉ thấy đúng thư mục của nó.</summary>
    public bool CanSee(string? projectDir) =>
        IsGlobal || (projectDir is not null && string.Equals(ProjectPath, Path.GetFullPath(projectDir), PathComparison));

    internal static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}

/// <summary>Đọc/ghi giờ dạng ISO 8601 UTC như các bảng khác.</summary>
internal static class Time
{
    public static string Now() => Iso(DateTime.UtcNow);
    public static string Iso(DateTime t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    public static DateTime Parse(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
    public static DateTime? ParseOrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Parse(r.GetString(i));
    public static string? StringOrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}

/// <summary>
/// Danh sách agent (bảng <c>agent</c>, chuyển từ v1 <c>AgentStore</c>). MCP/CLI đọc lại mỗi lần gọi nên đổi quyền trong giao
/// diện có hiệu lực ngay. Chỉ giao diện thêm/sửa/gỡ agent.
/// </summary>
public sealed class AgentStore(SqliteConnection conn)
{
    /// <summary>Số lệnh "luôn cho" tối đa mỗi agent (như v1).</summary>
    public const int MaxAllowedRuns = 100;

    private const string Select = """
        SELECT a.id, a.name, a.scope_project_id, p.path, a.mode, a.created_at, a.last_seen_at, a.client_name, a.client_version
        FROM agent a LEFT JOIN project p ON p.id = a.scope_project_id
        """;

    public IReadOnlyList<AgentRecord> All() => Query(Select + " ORDER BY a.name COLLATE NOCASE", null);

    /// <summary>Agent theo tên (không phân biệt hoa thường); null nếu chưa đăng ký.</summary>
    public AgentRecord? Find(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : Query(Select + " WHERE a.name = $n", ("$n", name.Trim())).FirstOrDefault();

    public AgentRecord? Get(long id) => Query(Select + " WHERE a.id = $id", ("$id", id)).FirstOrDefault();

    /// <summary>Thêm agent. <paramref name="projectDir"/> null: toàn máy. Tên trống hoặc trùng thì ném lỗi.</summary>
    public AgentRecord Add(string name, string? projectDir, AgentMode mode = AgentMode.Ask)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Agent cần có tên.", nameof(name));
        if (Find(name) is not null) throw new InvalidOperationException($"Đã có agent \"{name.Trim()}\".");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO agent (name, scope_project_id, mode, created_at) VALUES ($n, $p, $m, $t) RETURNING id";
        cmd.Parameters.AddWithValue("$n", name.Trim());
        cmd.Parameters.AddWithValue("$p", projectDir is null ? DBNull.Value : EnsureProject(projectDir));
        cmd.Parameters.AddWithValue("$m", ModeText(mode));
        cmd.Parameters.AddWithValue("$t", Time.Now());
        return Get((long)cmd.ExecuteScalar()!)!;
    }

    public bool SetMode(long id, AgentMode mode) => Exec("UPDATE agent SET mode = $m WHERE id = $id", ("$m", ModeText(mode)), ("$id", id)) > 0;

    /// <summary>Đổi phạm vi: một dự án hoặc toàn máy (null).</summary>
    public bool SetScope(long id, string? projectDir) =>
        Exec("UPDATE agent SET scope_project_id = $p WHERE id = $id", ("$p", projectDir is null ? DBNull.Value : EnsureProject(projectDir)), ("$id", id)) > 0;

    /// <summary>Gỡ agent. Đề xuất và nhật ký của nó vẫn giữ (agent_id thành NULL, còn tên).</summary>
    public bool Remove(long id) => Exec("DELETE FROM agent WHERE id = $id", ("$id", id)) > 0;

    /// <summary>Ghi lần cuối agent hoạt động, kèm tên/phiên bản app nếu có (clientInfo lúc bắt tay MCP). Không có agent thì bỏ qua.</summary>
    public void Touch(long id, string? clientName = null, string? clientVersion = null)
    {
        if (string.IsNullOrWhiteSpace(clientName))
            Exec("UPDATE agent SET last_seen_at = $t WHERE id = $id", ("$t", Time.Now()), ("$id", id));
        else
            Exec("UPDATE agent SET last_seen_at = $t, client_name = $c, client_version = $v WHERE id = $id",
                ("$t", Time.Now()), ("$c", clientName.Trim()), ("$v", string.IsNullOrWhiteSpace(clientVersion) ? DBNull.Value : clientVersion.Trim()), ("$id", id));
    }

    public IReadOnlyList<string> AllowedRuns(long id)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT print FROM agent_allow_run WHERE agent_id = $id ORDER BY added_at, rowid";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public bool IsAllowed(long id, string print)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM agent_allow_run WHERE agent_id = $id AND print = $p";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$p", print);
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>Ghi nhớ lệnh cho agent: lần sau chạy luôn. Quá <see cref="MaxAllowedRuns"/> thì quên lệnh cũ nhất.</summary>
    public void AllowAlways(long id, string print)
    {
        if (string.IsNullOrEmpty(print) || Get(id) is null) return;
        // Một lệnh hai câu (không mở giao dịch riêng: RunApprovals.Decide gọi trong giao dịch của nó).
        Exec("""
            INSERT OR IGNORE INTO agent_allow_run (agent_id, print, added_at) VALUES ($id, $p, $t);
            DELETE FROM agent_allow_run WHERE agent_id = $id AND rowid NOT IN
                (SELECT rowid FROM agent_allow_run WHERE agent_id = $id ORDER BY added_at DESC, rowid DESC LIMIT $max);
            """, ("$id", id), ("$p", print), ("$t", Time.Now()), ("$max", MaxAllowedRuns));
    }

    /// <summary>Quên mọi lệnh đã cho luôn; trả số lệnh đã quên.</summary>
    public int ForgetAllowed(long id) => Exec("DELETE FROM agent_allow_run WHERE agent_id = $id", ("$id", id));

    public static string ModeText(AgentMode m) => m switch { AgentMode.Auto => "auto", AgentMode.Deny => "deny", _ => "ask" };

    /// <summary>Chế độ từ chuỗi; lạ hoặc thiếu thì "hỏi" (an toàn hơn v1, §11 P5). Nhận cả <c>none</c> của v1 là cấm.</summary>
    public static AgentMode ParseMode(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "auto" => AgentMode.Auto,
        "deny" or "none" => AgentMode.Deny,
        _ => AgentMode.Ask,
    };

    private long EnsureProject(string dir)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO project (path) VALUES ($p) ON CONFLICT (path) DO UPDATE SET path = path RETURNING id";
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(dir));
        return (long)cmd.ExecuteScalar()!;
    }

    private int Exec(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return cmd.ExecuteNonQuery();
    }

    private List<AgentRecord> Query(string sql, (string Name, object Value)? arg)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (arg is { } a) cmd.Parameters.AddWithValue(a.Name, a.Value);
        using var r = cmd.ExecuteReader();
        var list = new List<AgentRecord>();
        while (r.Read())
            list.Add(new AgentRecord(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt64(2), Time.StringOrNull(r, 3),
                ParseMode(r.GetString(4)), Time.Parse(r.GetString(5)), Time.ParseOrNull(r, 6), Time.StringOrNull(r, 7), Time.StringOrNull(r, 8)));
        return list;
    }
}

/// <summary>Agent hiện diện (v1 <c>AgentPresence</c>): gọi Toolbox trong 2 phút gần nhất thì coi là đang kết nối.</summary>
public static class AgentPresence
{
    public static readonly TimeSpan ConnectedWindow = TimeSpan.FromMinutes(2);

    public static bool IsConnected(AgentRecord? agent, DateTime utcNow) =>
        agent?.LastSeenAt is { } seen && utcNow - seen < ConnectedWindow;
}
