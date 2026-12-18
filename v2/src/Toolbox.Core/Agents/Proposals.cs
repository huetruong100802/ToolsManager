using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Toolbox.Core.Agents;

/// <summary>Loại đề xuất v2: cài một mục (R-51 <c>propose_install</c>) hoặc xin chạy một lệnh (chế độ "hỏi").</summary>
public enum ProposalKind { Install, Run }

/// <summary>Trạng thái đề xuất (v1 <c>ProposalStates</c>). <see cref="Used"/>: đã duyệt và đã dùng cho đúng một lần chạy.</summary>
public enum ProposalStatus { Pending, Approved, Rejected, Used }

/// <summary>Một đề xuất của agent. Chỉ có hiệu lực sau khi người dùng duyệt ở giao diện; agent không duyệt được.</summary>
public sealed record Proposal(long Id, long? AgentId, string AgentName, long? ProjectId, string? ProjectPath, ProposalKind Kind,
    string Target, string PayloadJson, string? Reason, ProposalStatus Status, DateTime CreatedAt, DateTime? DecidedAt)
{
    public bool IsPending => Status == ProposalStatus.Pending;
}

/// <summary>Hộp đề xuất chờ duyệt (bảng <c>proposal</c>, chuyển từ v1 <c>ProposalStore</c>).</summary>
public sealed class ProposalStore(SqliteConnection conn)
{
    private const string Select = """
        SELECT q.id, q.agent_id, q.agent_name, q.project_id, p.path, q.kind, q.target, q.payload_json, q.reason, q.status,
               q.created_at, q.decided_at
        FROM proposal q LEFT JOIN project p ON p.id = q.project_id
        """;

    /// <summary>
    /// Thêm đề xuất chờ duyệt. Giống hệt một đề xuất đang chờ (cùng agent, loại, đích, nội dung) thì trả cái cũ, để agent gọi lặp
    /// không làm đầy hộp duyệt (như v1).
    /// </summary>
    public Proposal Add(AgentRecord agent, ProposalKind kind, string target, string? payloadJson = null, string? reason = null, string? projectDir = null)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("Đề xuất cần có đích (mục cần cài hoặc lệnh).", nameof(target));
        var payload = string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson;
        var projectId = projectDir is null ? agent.ProjectId : ProjectId(projectDir);
        var same = Query(Select + """
             WHERE q.status = 'pending' AND q.agent_id = $a AND q.kind = $k AND q.target = $t AND q.payload_json = $j
               AND q.project_id IS $p
            """, ("$a", agent.Id), ("$k", KindText(kind)), ("$t", target), ("$j", payload), ("$p", (object?)projectId ?? DBNull.Value)).FirstOrDefault();
        if (same is not null) return same;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO proposal (agent_id, agent_name, project_id, kind, target, payload_json, reason, created_at)
            VALUES ($a, $n, $p, $k, $t, $j, $r, $c) RETURNING id
            """;
        cmd.Parameters.AddWithValue("$a", agent.Id);
        cmd.Parameters.AddWithValue("$n", agent.Name);
        cmd.Parameters.AddWithValue("$p", (object?)projectId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$k", KindText(kind));
        cmd.Parameters.AddWithValue("$t", target);
        cmd.Parameters.AddWithValue("$j", payload);
        cmd.Parameters.AddWithValue("$r", (object?)reason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c", Time.Now());
        return Get((long)cmd.ExecuteScalar()!)!;
    }

    public Proposal? Get(long id) => Query(Select + " WHERE q.id = $id", ("$id", id)).FirstOrDefault();

    /// <summary>Đề xuất đang chờ, cũ nhất trước.</summary>
    public IReadOnlyList<Proposal> Pending() => Query(Select + " WHERE q.status = 'pending' ORDER BY q.created_at, q.id");

    /// <summary>Mọi đề xuất của một agent, mới nhất trước.</summary>
    public IReadOnlyList<Proposal> OfAgent(long agentId) => Query(Select + " WHERE q.agent_id = $a ORDER BY q.created_at DESC, q.id DESC", ("$a", agentId));

    /// <summary>Duyệt hoặc từ chối. Chỉ đề xuất đang chờ mới đổi được (như v1).</summary>
    public Proposal Decide(long id, bool approve)
    {
        var found = Get(id) ?? throw new KeyNotFoundException($"Không có đề xuất {id}.");
        if (!found.IsPending) throw new InvalidOperationException("Đề xuất này đã được xử lý.");
        SetStatus(id, approve ? ProposalStatus.Approved : ProposalStatus.Rejected);
        return Get(id)!;
    }

    internal void SetStatus(long id, ProposalStatus status)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE proposal SET status = $s, decided_at = $t WHERE id = $id";
        cmd.Parameters.AddWithValue("$s", StatusText(status));
        cmd.Parameters.AddWithValue("$t", Time.Now());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Đề xuất chạy mới nhất của agent cho đúng lệnh này ở trạng thái <paramref name="status"/>.</summary>
    internal Proposal? FindRun(long agentId, string print, ProposalStatus status) =>
        Query(Select + " WHERE q.agent_id = $a AND q.kind = 'run' AND q.target = $t AND q.status = $s ORDER BY q.id DESC LIMIT 1",
            ("$a", agentId), ("$t", print), ("$s", StatusText(status))).FirstOrDefault();

    public static string KindText(ProposalKind k) => k == ProposalKind.Install ? "install" : "run";
    public static string StatusText(ProposalStatus s) => s.ToString().ToLowerInvariant();

    private long? ProjectId(string dir)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO project (path) VALUES ($p) ON CONFLICT (path) DO UPDATE SET path = path RETURNING id";
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(dir));
        return (long)cmd.ExecuteScalar()!;
    }

    private List<Proposal> Query(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        using var r = cmd.ExecuteReader();
        var list = new List<Proposal>();
        while (r.Read())
            list.Add(new Proposal(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt64(3),
                Time.StringOrNull(r, 4), r.GetString(5) == "install" ? ProposalKind.Install : ProposalKind.Run, r.GetString(6), r.GetString(7),
                Time.StringOrNull(r, 8), Enum.Parse<ProposalStatus>(r.GetString(9), ignoreCase: true), Time.Parse(r.GetString(10)), Time.ParseOrNull(r, 11)));
        return list;
    }
}

/// <summary>Một dòng nhật ký (v1 <c>ActivityEntry</c>). Result: applied, pending, rejected, failed, denied.</summary>
public sealed record ActivityEntry(long Id, DateTime At, long? AgentId, string? AgentName, string? ProjectPath, string Action, string? Target, string? Result);

/// <summary>Nhật ký việc của agent và quyết định của người dùng (bảng <c>activity</c>, v1 <c>activity.jsonl</c>). Chỉ ghi thêm.</summary>
public sealed class ActivityLog(SqliteConnection conn)
{
    /// <summary>Số dòng giữ lại (v1 cắt nửa file khi quá 2 MB; §11 P5).</summary>
    public const int MaxRows = 5000;

    public void Append(AgentRecord? agent, string action, string? target, string? result, string? projectDir = null, string? agentName = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO activity (at, agent_id, agent_name, project_id, action, target, result)
            VALUES ($t, $a, $n, (SELECT id FROM project WHERE path = $p), $act, $tg, $r);
            DELETE FROM activity WHERE id <= (SELECT id FROM activity ORDER BY id DESC LIMIT 1 OFFSET $max);
            """;
        cmd.Parameters.AddWithValue("$t", Time.Now());
        cmd.Parameters.AddWithValue("$a", (object?)agent?.Id ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$n", (object?)(agent?.Name ?? agentName) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$p", projectDir is null ? (object?)agent?.ProjectPath ?? DBNull.Value : Path.GetFullPath(projectDir));
        cmd.Parameters.AddWithValue("$act", action);
        cmd.Parameters.AddWithValue("$tg", (object?)target ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$r", (object?)result ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$max", MaxRows);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Tối đa <paramref name="max"/> dòng mới nhất, mới nhất trước.</summary>
    public IReadOnlyList<ActivityEntry> Read(int max = 200)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.id, a.at, a.agent_id, a.agent_name, p.path, a.action, a.target, a.result
            FROM activity a LEFT JOIN project p ON p.id = a.project_id ORDER BY a.id DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$n", max);
        using var r = cmd.ExecuteReader();
        var list = new List<ActivityEntry>();
        while (r.Read())
            list.Add(new ActivityEntry(r.GetInt64(0), Time.Parse(r.GetString(1)), r.IsDBNull(2) ? null : r.GetInt64(2), Time.StringOrNull(r, 3),
                Time.StringOrNull(r, 4), r.GetString(5), Time.StringOrNull(r, 6), Time.StringOrNull(r, 7)));
        return list;
    }
}

/// <summary>
/// Cổng chạy lệnh của agent (v1 <c>McpServer.AgentError</c> + <c>RunApprovals</c>). Chế độ "hỏi": lần đầu ghi đề xuất
/// <see cref="ProposalKind.Run"/> và trả lời agent là chưa chạy; người dùng duyệt ở giao diện, agent gọi lại đúng lệnh đó thì
/// được chạy và đề xuất thành "đã dùng" (lần sau phải xin lại). Khớp theo tên lệnh và tham số, không theo id.
/// </summary>
public static class RunApprovals
{
    public const string RejectedMessage = "Người dùng đã từ chối cho chạy lệnh này. Đừng gọi lại nếu chưa hỏi người dùng; hãy hỏi họ muốn làm gì khác.";
    public const string DeniedMessage = "Agent này không được phép chạy lệnh. Nhờ người dùng bật quyền chạy ở Toolbox (Cài đặt › Agent), hoặc tự chạy trong Toolbox.";
    public const string ScopeMessage = "Agent này được cấp cho phạm vi khác. Nhờ người dùng kiểm tra phạm vi ở Toolbox (Cài đặt › Agent).";

    /// <summary>
    /// Null nếu agent được chạy lệnh ngay (tự động, đã "luôn cho", hoặc có duyệt chưa dùng — duyệt bị tiêu thụ). Ngược lại trả lời
    /// cho agent. Lệnh giống hệt đang chờ thì dùng lại đề xuất đó.
    /// </summary>
    public static string? Check(SqliteConnection conn, AgentRecord agent, string toolName, IReadOnlyDictionary<string, string?>? arguments, string? projectDir = null)
    {
        if (projectDir is not null && !agent.CanSee(projectDir)) return ScopeMessage;
        switch (agent.Mode)
        {
            case AgentMode.Auto: return null;
            case AgentMode.Deny: return DeniedMessage;
        }
        var print = Print(toolName, arguments);
        var agents = new AgentStore(conn);
        if (agents.IsAllowed(agent.Id, print)) return null;
        var proposals = new ProposalStore(conn);
        using var tx = conn.BeginTransaction();
        string? message;
        if (proposals.FindRun(agent.Id, print, ProposalStatus.Approved) is { } approved)
        {
            proposals.SetStatus(approved.Id, ProposalStatus.Used);
            message = null;
        }
        else if (proposals.FindRun(agent.Id, print, ProposalStatus.Rejected) is { } rejected)
        {
            // Vừa bị từ chối: nói lý do một lần, không tạo đề xuất mới ngay (tránh hỏi dồn người dùng).
            proposals.SetStatus(rejected.Id, ProposalStatus.Used);
            message = RejectedMessage;
        }
        else
        {
            var p = proposals.Add(agent, ProposalKind.Run, print, reason: "Agent muốn chạy lệnh này.", projectDir: projectDir);
            message = $"Lệnh này cần người dùng duyệt trước khi chạy. Đã gửi đề xuất {p.Id} ở Toolbox (Của tôi › Cần chú ý). "
                + "Sau khi được duyệt, gọi lại đúng lệnh này để chạy.";
        }
        tx.Commit();
        return message;
    }

    /// <summary>
    /// Người dùng quyết định một đề xuất (chỉ giao diện gọi): duyệt một lần, duyệt luôn (<paramref name="always"/>, chỉ cho đề xuất
    /// chạy), hoặc từ chối. Ghi nhật ký.
    /// </summary>
    public static Proposal Decide(SqliteConnection conn, long proposalId, bool approve, bool always = false)
    {
        var proposals = new ProposalStore(conn);
        using var tx = conn.BeginTransaction();
        var p = proposals.Decide(proposalId, approve);
        if (approve && always && p.Kind == ProposalKind.Run && p.AgentId is { } a) new AgentStore(conn).AllowAlways(a, p.Target);
        new ActivityLog(conn).Append(null, approve ? "approve" : "reject", p.Target, approve ? "applied" : "rejected", p.ProjectPath, p.AgentName);
        tx.Commit();
        return p;
    }

    /// <summary>Số đề xuất chạy đang chờ.</summary>
    public static int PendingCount(IEnumerable<Proposal> proposals) => proposals.Count(p => p.Kind == ProposalKind.Run && p.IsPending);

    /// <summary>Chuỗi chuẩn hoá tên lệnh và tham số (khoá xếp thứ tự) để so khớp đề xuất với lần gọi lại.</summary>
    public static string Print(string toolName, IReadOnlyDictionary<string, string?>? arguments)
    {
        if (arguments is null || arguments.Count == 0) return toolName + " {}";
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            foreach (var (k, v) in arguments.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (v is null) w.WriteNull(k); else w.WriteString(k, v);
            }
            w.WriteEndObject();
        }
        return toolName + " " + Encoding.UTF8.GetString(ms.ToArray());
    }
}
