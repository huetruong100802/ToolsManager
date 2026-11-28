using System.Text.Json;
using Microsoft.Data.Sqlite;
using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Workers;

public static class WorkerStatus
{
    public const string Active = "active";
    public const string Revoked = "revoked";
}

public sealed record WorkerRecord(
    string Id, string HostId, string Hostname, string Context, string? Os, string? Arch, string? WorkerVersion,
    string Status, string ApprovedBy, long CreatedAt, long? RevokedAt, long? LastSeenAt, long? LastPid,
    string? CapabilitiesJson, long? CapabilitiesAt);

public sealed record CapabilityParam(string Name, string Kind, bool Required);
public sealed record CapabilityEntry(string ActionId, int Version, string Risk, IReadOnlyList<CapabilityParam> Params);

/// <summary>Worker đã được approve; credential chỉ lưu SHA-256 (ADR-006).</summary>
public sealed class WorkerStore
{
    private const string Cols =
        "id, host_id, hostname, context, os, arch, worker_version, status, approved_by, created_at, revoked_at, " +
        "last_seen_at, last_pid, capabilities_json, capabilities_at";

    private readonly SqliteDatabase _db;
    private readonly TimeProvider _clock;

    public WorkerStore(SqliteDatabase db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>Tạo dòng worker khi claim enrollment. <paramref name="credentialHash"/> là SHA-256 hex của credential.</summary>
    public WorkerRecord Register(string workerId, EnrollmentRecord e, string credentialHash, string approvedBy)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "INSERT INTO workers(id, host_id, hostname, context, os, arch, worker_version, credential_hash, status, approved_by, created_at) " +
            "VALUES(@id,@h,@hn,@ctx,@os,@arch,@v,@ch,'active',@by,@now)",
            ("@id", workerId), ("@h", e.HostId), ("@hn", e.Hostname), ("@ctx", e.Context), ("@os", e.Os),
            ("@arch", e.Arch), ("@v", e.WorkerVersion), ("@ch", credentialHash), ("@by", approvedBy), ("@now", Now));
        cmd.ExecuteNonQuery();
        return Get(workerId)!;
    }

    public WorkerRecord? Get(string id)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {Cols} FROM workers WHERE id=@id", ("@id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? Map(r) : null;
    }

    /// <summary>Tra worker từ credential plaintext (hash rồi tìm). Trả cả worker đã revoke để caller phân biệt.</summary>
    public WorkerRecord? FindByCredential(string credential) => FindByCredentialHash(Hashing.Sha256Hex(credential));

    public WorkerRecord? FindByCredentialHash(string hash)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {Cols} FROM workers WHERE credential_hash=@h", ("@h", hash));
        using var r = cmd.ExecuteReader();
        return r.Read() ? Map(r) : null;
    }

    public IReadOnlyList<WorkerRecord> List(int limit = 50)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {Cols} FROM workers ORDER BY created_at DESC LIMIT @n",
            ("@n", SqliteDatabase.ClampLimit(limit)));
        using var r = cmd.ExecuteReader();
        var list = new List<WorkerRecord>();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    /// <summary>Đánh dấu revoked; false nếu không có worker hoặc đã revoked.</summary>
    public bool Revoke(string id)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd("UPDATE workers SET status='revoked', revoked_at=@now WHERE id=@id AND status='active'",
            ("@now", Now), ("@id", id));
        return cmd.ExecuteNonQuery() == 1;
    }

    public void TouchSeen(string id, long? pid = null)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd("UPDATE workers SET last_seen_at=@now, last_pid=COALESCE(@pid,last_pid) WHERE id=@id",
            ("@now", Now), ("@pid", pid), ("@id", id));
        cmd.ExecuteNonQuery();
    }

    public void SaveCapabilities(string id, string capabilitiesJson)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd("UPDATE workers SET capabilities_json=@j, capabilities_at=@now WHERE id=@id",
            ("@j", capabilitiesJson), ("@now", Now), ("@id", id));
        cmd.ExecuteNonQuery();
    }

    // ---- capability snapshot <-> JSON ----

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string CapabilitiesToJson(CapabilitySnapshot snapshot) =>
        JsonSerializer.Serialize(snapshot.Actions.Select(a => new CapabilityEntry(
            a.ActionId, (int)a.Version, a.Risk.ToString(),
            a.Params.Select(p => new CapabilityParam(p.Name, p.Kind, p.Required)).ToList())).ToList(), Json);

    public static IReadOnlyList<CapabilityEntry> ParseCapabilities(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? Array.Empty<CapabilityEntry>()
            : JsonSerializer.Deserialize<List<CapabilityEntry>>(json, Json) ?? new List<CapabilityEntry>();

    public static bool Provides(string? capabilitiesJson, string actionId, int version) =>
        ParseCapabilities(capabilitiesJson).Any(a => a.ActionId == actionId && a.Version == version);

    private static WorkerRecord Map(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.Str("os"), r.Str("arch"), r.Str("worker_version"),
        r.GetString(7), r.GetString(8), r.GetInt64(9), r.Long("revoked_at"), r.Long("last_seen_at"), r.Long("last_pid"),
        r.Str("capabilities_json"), r.Long("capabilities_at"));
}
