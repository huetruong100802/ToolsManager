using Microsoft.Data.Sqlite;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Workers;

public static class EnrollmentStates
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Claimed = "claimed";
    public const string Expired = "expired";
}

public sealed record EnrollmentRecord(
    string Id, string HostId, string Hostname, string Context, string? Os, string? Arch, string? WorkerVersion,
    string Status, string? WorkerId, long CreatedAt, long ExpiresAt, string? DecidedBy, long? DecidedAt);

public sealed record NewEnrollment(string HostId, string Hostname, string Context, string? Os, string? Arch, string? WorkerVersion);

/// <summary>Enrollment token (chỉ lưu hash) và enrollment request của Worker (plan §5.7).</summary>
public sealed class EnrollmentStore
{
    public static readonly TimeSpan EnrollmentLifetime = TimeSpan.FromMinutes(30);

    private const string Cols =
        "id, host_id, hostname, context, os, arch, worker_version, status, worker_id, created_at, expires_at, decided_by, decided_at";

    private readonly SqliteDatabase _db;
    private readonly TimeProvider _clock;

    public EnrollmentStore(SqliteDatabase db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    // ---- token ----

    /// <summary>Tạo token; trả plaintext một lần duy nhất kèm expiresAt (unix ms).</summary>
    public (string Token, long ExpiresAt) CreateToken(string createdBy, int ttlMinutes, int maxUses)
    {
        ttlMinutes = Math.Clamp(ttlMinutes, 1, 60);
        maxUses = Math.Clamp(maxUses, 1, 10);
        var token = Hashing.NewSecret();
        var now = Now;
        var expires = now + (long)ttlMinutes * 60_000;
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "INSERT INTO enrollment_tokens(token_hash, created_by, created_at, expires_at, max_uses) VALUES(@h,@by,@now,@exp,@max)",
            ("@h", Hashing.Sha256Hex(token)), ("@by", createdBy), ("@now", now), ("@exp", expires), ("@max", maxUses));
        cmd.ExecuteNonQuery();
        return (token, expires);
    }

    /// <summary>Tiêu thụ một lượt của token theo kiểu nguyên tử; false nếu không có, hết hạn hoặc hết lượt.</summary>
    public bool TryConsumeToken(string token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "UPDATE enrollment_tokens SET used_count=used_count+1 WHERE token_hash=@h AND expires_at>@now AND used_count<max_uses",
            ("@h", Hashing.Sha256Hex(token)), ("@now", Now));
        return cmd.ExecuteNonQuery() == 1;
    }

    // ---- enrollment ----

    /// <summary>Tạo enrollment pending (hạn 30 phút). Trả id và poll secret plaintext (chỉ lưu hash).</summary>
    public (string Id, string PollSecret) Create(NewEnrollment e)
    {
        var id = Hashing.NewId();
        var secret = Hashing.NewSecret();
        var now = Now;
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "INSERT INTO enrollments(id, poll_secret_hash, host_id, hostname, context, os, arch, worker_version, status, created_at, expires_at) " +
            "VALUES(@id,@ph,@h,@hn,@ctx,@os,@arch,@v,'pending',@now,@exp)",
            ("@id", id), ("@ph", Hashing.Sha256Hex(secret)), ("@h", e.HostId), ("@hn", e.Hostname), ("@ctx", e.Context),
            ("@os", e.Os), ("@arch", e.Arch), ("@v", e.WorkerVersion), ("@now", now),
            ("@exp", now + (long)EnrollmentLifetime.TotalMilliseconds));
        cmd.ExecuteNonQuery();
        return (id, secret);
    }

    public EnrollmentRecord? Get(string id)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {Cols} FROM enrollments WHERE id=@id", ("@id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? Map(r) : null;
    }

    public IReadOnlyList<EnrollmentRecord> List(string? status = null, int limit = 50)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            $"SELECT {Cols} FROM enrollments WHERE (@s IS NULL OR status=@s) ORDER BY created_at DESC LIMIT @n",
            ("@s", status), ("@n", SqliteDatabase.ClampLimit(limit)));
        using var r = cmd.ExecuteReader();
        var list = new List<EnrollmentRecord>();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    /// <summary>Kiểm poll secret theo thời gian hằng; sai hoặc không có enrollment thì false.</summary>
    public bool VerifyPollSecret(string enrollmentId, string secret)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd("SELECT poll_secret_hash FROM enrollments WHERE id=@id", ("@id", enrollmentId));
        var stored = cmd.ExecuteScalar() as string;
        // Luôn băm secret để thời gian không lộ sự tồn tại của enrollment.
        var hash = Hashing.Sha256Hex(secret ?? "");
        return stored is not null && Hashing.HashEquals(stored, hash);
    }

    /// <summary>pending → approved/rejected. False nếu không còn pending (đã quyết định hoặc hết hạn).</summary>
    public bool Decide(string id, bool approve, string decidedBy)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "UPDATE enrollments SET status=@s, decided_by=@by, decided_at=@now WHERE id=@id AND status='pending' AND expires_at>@now",
            ("@s", approve ? EnrollmentStates.Approved : EnrollmentStates.Rejected), ("@by", decidedBy),
            ("@now", Now), ("@id", id));
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>approved → claimed theo kiểu nguyên tử; chỉ một caller thắng nên credential chỉ phát một lần.</summary>
    public bool TryClaim(string id, string workerId)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "UPDATE enrollments SET status='claimed', worker_id=@w WHERE id=@id AND status='approved'",
            ("@w", workerId), ("@id", id));
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>Chuyển enrollment pending quá hạn sang expired; trả số dòng.</summary>
    public int ExpireOld()
    {
        using var c = _db.Open();
        using var cmd = c.Cmd("UPDATE enrollments SET status='expired' WHERE status='pending' AND expires_at<=@now", ("@now", Now));
        return cmd.ExecuteNonQuery();
    }

    private static EnrollmentRecord Map(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.Str("os"), r.Str("arch"), r.Str("worker_version"),
        r.GetString(7), r.Str("worker_id"), r.GetInt64(9), r.GetInt64(10), r.Str("decided_by"), r.Long("decided_at"));
}
