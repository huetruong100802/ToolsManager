using Microsoft.Data.Sqlite;
using ToolBox.ControlPlane.Persistence;

namespace ToolBox.ControlPlane.Workflows;

public sealed record WorkflowRecord(string Id, string Name, string CreatedBy, long CreatedAt, int LatestVersion);

public sealed record WorkflowVersionRecord(
    string WorkflowId, int Version, string DefinitionJson, string DefinitionSha256, string PublishedBy, long PublishedAt);

/// <summary>
/// Workflow và version (ADR-007 D6). Version bất biến: lớp này cố ý không có lệnh UPDATE hay DELETE
/// trên workflow_versions (test reflection khẳng định).
/// </summary>
public sealed class WorkflowStore
{
    private readonly SqliteDatabase _db;
    private readonly AuditStore _audit;
    private readonly TimeProvider _clock;

    public WorkflowStore(SqliteDatabase db, AuditStore audit, TimeProvider clock)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>Tạo workflow kèm v1. Null khi id đã tồn tại.</summary>
    public WorkflowVersionRecord? Create(string id, string name, string canonicalJson, string principal)
    {
        var sha = WorkflowJson.Sha256(canonicalJson);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        try
        {
            using (var w = c.Cmd("INSERT INTO workflows(id, name, created_by, created_at) VALUES(@id,@n,@by,@now)",
                       ("@id", id), ("@n", name), ("@by", principal), ("@now", Now)))
            {
                w.Transaction = tx;
                w.ExecuteNonQuery();
            }
            InsertVersion(c, tx, id, 1, canonicalJson, sha, principal);
            tx.Commit();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return null;
        }
        _audit.Append(principal, "workflow", "create", id, $"{{\"version\":1,\"sha256\":\"{sha}\"}}");
        return GetVersion(id, 1);
    }

    /// <summary>Thêm vN+1. Null khi workflow không tồn tại. Version tính trong cùng transaction ghi (BEGIN IMMEDIATE).</summary>
    public WorkflowVersionRecord? AddVersion(string id, string canonicalJson, string principal)
    {
        var sha = WorkflowJson.Sha256(canonicalJson);
        int version;
        using (var c = _db.Open())
        {
            // Microsoft.Data.Sqlite: BeginTransaction() không deferred = BEGIN IMMEDIATE, nên hai publish song song không lấy trùng số.
            using var tx = c.BeginTransaction(deferred: false);
            using (var ex = c.Cmd("SELECT count(*) FROM workflows WHERE id=@id", ("@id", id)))
            {
                ex.Transaction = tx;
                if (Convert.ToInt64(ex.ExecuteScalar()) == 0) return null;
            }
            using (var mx = c.Cmd("SELECT COALESCE(MAX(version),0) FROM workflow_versions WHERE workflow_id=@id", ("@id", id)))
            {
                mx.Transaction = tx;
                version = Convert.ToInt32(mx.ExecuteScalar()) + 1;
            }
            InsertVersion(c, tx, id, version, canonicalJson, sha, principal);
            tx.Commit();
        }
        _audit.Append(principal, "workflow", "publish_version", id, $"{{\"version\":{version},\"sha256\":\"{sha}\"}}");
        return GetVersion(id, version);
    }

    private void InsertVersion(SqliteConnection c, SqliteTransaction? tx, string id, int version, string json, string sha, string principal)
    {
        using var v = c.Cmd(
            "INSERT INTO workflow_versions(workflow_id, version, definition_json, definition_sha256, published_by, published_at) " +
            "VALUES(@id,@v,@j,@s,@by,@now)",
            ("@id", id), ("@v", version), ("@j", json), ("@s", sha), ("@by", principal), ("@now", Now));
        v.Transaction = tx;
        v.ExecuteNonQuery();
    }

    private const string WorkflowCols =
        "w.id, w.name, w.created_by, w.created_at, (SELECT MAX(version) FROM workflow_versions v WHERE v.workflow_id=w.id) AS latest";

    public WorkflowRecord? Get(string id)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {WorkflowCols} FROM workflows w WHERE w.id=@id", ("@id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapWorkflow(r) : null;
    }

    public IReadOnlyList<WorkflowRecord> List(int limit = 50)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {WorkflowCols} FROM workflows w ORDER BY w.id LIMIT @n", ("@n", SqliteDatabase.ClampLimit(limit)));
        using var r = cmd.ExecuteReader();
        var list = new List<WorkflowRecord>();
        while (r.Read()) list.Add(MapWorkflow(r));
        return list;
    }

    public WorkflowVersionRecord? GetVersion(string id, int version)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "SELECT workflow_id, version, definition_json, definition_sha256, published_by, published_at FROM workflow_versions " +
            "WHERE workflow_id=@id AND version=@v", ("@id", id), ("@v", version));
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapVersion(r) : null;
    }

    public IReadOnlyList<WorkflowVersionRecord> ListVersions(string id)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "SELECT workflow_id, version, definition_json, definition_sha256, published_by, published_at FROM workflow_versions " +
            "WHERE workflow_id=@id ORDER BY version DESC LIMIT 200", ("@id", id));
        using var r = cmd.ExecuteReader();
        var list = new List<WorkflowVersionRecord>();
        while (r.Read()) list.Add(MapVersion(r));
        return list;
    }

    private static WorkflowRecord MapWorkflow(SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.IsDBNull(4) ? 0 : r.GetInt32(4));

    private static WorkflowVersionRecord MapVersion(SqliteDataReader r) =>
        new(r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5));
}
