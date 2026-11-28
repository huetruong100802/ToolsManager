namespace ToolBox.ControlPlane.Persistence;

public sealed record AuditEntry(long Id, long At, string Principal, string Kind, string Action, string? Target, string? DetailJson);

/// <summary>
/// Audit chỉ INSERT: lớp này cố ý không có hàm sửa hoặc xoá (test reflection khẳng định, plan §5.2).
/// </summary>
public sealed class AuditStore
{
    private readonly SqliteDatabase _db;
    private readonly TimeProvider _clock;

    public AuditStore(SqliteDatabase db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public void Append(string principal, string kind, string action, string? target = null, string? detailJson = null)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "INSERT INTO audit(at, principal, kind, action, target, detail_json) VALUES(@at,@p,@k,@a,@t,@d)",
            ("@at", _clock.GetUtcNow().ToUnixTimeMilliseconds()), ("@p", principal), ("@k", kind),
            ("@a", action), ("@t", target), ("@d", detailJson));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Mới nhất trước; LIMIT tối đa 200.</summary>
    public IReadOnlyList<AuditEntry> List(int limit = 100)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "SELECT id, at, principal, kind, action, target, detail_json FROM audit ORDER BY id DESC LIMIT @n",
            ("@n", SqliteDatabase.ClampLimit(limit, 100)));
        using var r = cmd.ExecuteReader();
        var list = new List<AuditEntry>();
        while (r.Read())
            list.Add(new AuditEntry(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.Str("target"), r.Str("detail_json")));
        return list;
    }
}
