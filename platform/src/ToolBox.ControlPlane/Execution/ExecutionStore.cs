using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Execution;

public sealed record ExecutionRecord(
    string Id, string RequestedBy, string PrincipalKind, string WorkerId, string ActionId, int ActionVersion,
    string ParamsJson, string ParamsFingerprint, string? IdempotencyKey, ExecutionState State, string? StateReason,
    ExecutionState? ReconcileFrom, string PolicyDecision, string PolicyVersion, string? ApprovedBy,
    int TimeoutSeconds, long MaxOutputBytes, long ExpiresAt, long CreatedAt, long? DispatchedAt, long? StartedAt,
    long? EndedAt, int? ExitCode, long? Pid, long StdoutBytes, long StderrBytes, bool Truncated, bool OutputIncomplete,
    long LastSeq);

public sealed record NewExecution(
    string RequestedBy, string PrincipalKind, string WorkerId, string ActionId, int ActionVersion, string ParamsJson,
    string ParamsFingerprint, string? IdempotencyKey, string PolicyDecision, string PolicyVersion,
    int TimeoutSeconds, long MaxOutputBytes, long ExpiresAt);

/// <summary>Cột phụ cập nhật cùng lúc với chuyển state (null = giữ nguyên).</summary>
public sealed record TransitionFields
{
    public string? ApprovedBy { get; init; }
    public long? StartedAt { get; init; }
    public long? EndedAt { get; init; }
    public int? ExitCode { get; init; }
    public long? Pid { get; init; }
    public long? StdoutBytes { get; init; }
    public long? StderrBytes { get; init; }
    public bool? Truncated { get; init; }
    public bool? OutputIncomplete { get; init; }
    public long? LastSeq { get; init; }
}

public sealed record StoredEvent(string ExecutionId, long Seq, string Kind, long At, byte[] Data);

/// <summary>
/// Lưu execution và event. Mọi thay đổi state đều đi qua <see cref="TryTransition"/> (kèm audit).
/// </summary>
public sealed class ExecutionStore
{
    public const int TailMaxBytes = 16 * 1024;

    private const string Cols =
        "id, requested_by, principal_kind, worker_id, action_id, action_version, params_json, params_fingerprint, " +
        "idempotency_key, state, state_reason, reconcile_from, policy_decision, policy_version, approved_by, " +
        "timeout_seconds, max_output_bytes, expires_at, created_at, dispatched_at, started_at, ended_at, exit_code, " +
        "pid, stdout_bytes, stderr_bytes, truncated, output_incomplete, last_seq";

    private readonly SqliteDatabase _db;
    private readonly AuditStore _audit;
    private readonly TimeProvider _clock;
    private readonly ILogger<ExecutionStore> _log;

    public ExecutionStore(SqliteDatabase db, AuditStore audit, TimeProvider clock, ILogger<ExecutionStore> log)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
        _log = log;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    // ---- create / read ----

    /// <summary>
    /// Tạo execution với state Requested rồi chuyển sang <paramref name="decided"/> (Denied, AwaitingApproval hoặc Queued)
    /// qua TryTransition. Idempotency: cùng (requested_by, idempotencyKey) thì trả bản cũ với Created=false.
    /// </summary>
    public (ExecutionRecord Execution, bool Created) Create(NewExecution n, ExecutionState decided, string reason)
    {
        if (n.IdempotencyKey is not null)
        {
            var existing = FindByIdempotency(n.RequestedBy, n.IdempotencyKey);
            if (existing is not null) return (existing, false);
        }

        var id = Hashing.NewId();
        try
        {
            using var c = _db.Open();
            using var cmd = c.Cmd(
                "INSERT INTO executions(id, requested_by, principal_kind, worker_id, action_id, action_version, params_json, " +
                "params_fingerprint, idempotency_key, state, policy_decision, policy_version, timeout_seconds, max_output_bytes, " +
                "expires_at, created_at) VALUES(@id,@by,@pk,@w,@a,@av,@pj,@pf,@ik,'Requested',@pd,@pv,@to,@mo,@exp,@now)",
                ("@id", id), ("@by", n.RequestedBy), ("@pk", n.PrincipalKind), ("@w", n.WorkerId), ("@a", n.ActionId),
                ("@av", n.ActionVersion), ("@pj", n.ParamsJson), ("@pf", n.ParamsFingerprint), ("@ik", n.IdempotencyKey),
                ("@pd", n.PolicyDecision), ("@pv", n.PolicyVersion), ("@to", n.TimeoutSeconds), ("@mo", n.MaxOutputBytes),
                ("@exp", n.ExpiresAt), ("@now", Now));
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && n.IdempotencyKey is not null)
        {
            // Race: request song song cùng idempotencyKey; request kia thắng.
            var existing = FindByIdempotency(n.RequestedBy, n.IdempotencyKey);
            if (existing is not null) return (existing, false);
            throw;
        }

        _audit.Append(n.RequestedBy, "execution", "create", id,
            $"{{\"worker\":\"{n.WorkerId}\",\"action\":\"{n.ActionId}@{n.ActionVersion}\",\"decision\":\"{n.PolicyDecision}\"}}");
        if (!TryTransition(id, new[] { ExecutionState.Requested }, decided, reason, n.RequestedBy))
            throw new InvalidOperationException($"Cannot move new execution {id} to {decided}.");
        return (Get(id)!, true);
    }

    public ExecutionRecord? Get(string id)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {Cols} FROM executions WHERE id=@id", ("@id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? Map(r) : null;
    }

    public ExecutionRecord? FindByIdempotency(string requestedBy, string key)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {Cols} FROM executions WHERE requested_by=@by AND idempotency_key=@k",
            ("@by", requestedBy), ("@k", key));
        using var r = cmd.ExecuteReader();
        return r.Read() ? Map(r) : null;
    }

    /// <summary>Mới nhất trước; LIMIT tối đa 200.</summary>
    public IReadOnlyList<ExecutionRecord> List(int limit = 50, string? workerId = null, ExecutionState? state = null)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            $"SELECT {Cols} FROM executions WHERE (@w IS NULL OR worker_id=@w) AND (@s IS NULL OR state=@s) " +
            "ORDER BY created_at DESC, id DESC LIMIT @n",
            ("@w", workerId), ("@s", state?.ToString()), ("@n", SqliteDatabase.ClampLimit(limit)));
        return ReadAll(cmd);
    }

    /// <summary>Execution của Worker (hoặc tất cả khi null) đang ở một trong các state; tối đa 200 dòng mỗi lần gọi.</summary>
    public IReadOnlyList<ExecutionRecord> ListByStates(string? workerId, params ExecutionState[] states)
    {
        if (states.Length == 0) return Array.Empty<ExecutionRecord>();
        using var c = _db.Open();
        var names = states.Select((s, i) => ($"@s{i}", (object?)s.ToString())).ToArray();
        var sql = $"SELECT {Cols} FROM executions WHERE state IN ({string.Join(",", names.Select(x => x.Item1))}) " +
                  "AND (@w IS NULL OR worker_id=@w) ORDER BY created_at LIMIT @n";
        using var cmd = c.Cmd(sql, names.Append(("@w", workerId)).Append(("@n", (object?)SqliteDatabase.MaxListLimit)).ToArray());
        return ReadAll(cmd);
    }

    // ---- transition ----

    /// <summary>
    /// Chuyển state theo kiểu nguyên tử: UPDATE ... WHERE id AND state IN (from). 0 dòng thì không đổi gì, ghi audit
    /// "invalid_transition" và log warning. Chỉ những from hợp lệ theo bảng mới được đưa vào WHERE; Queued* được
    /// bảo vệ thêm trong SQL (xem <see cref="ExecutionStateMachine.CanReturnToQueued"/>).
    /// </summary>
    public bool TryTransition(string id, ExecutionState[] from, ExecutionState to, string reason, string principal,
        TransitionFields? fields = null)
    {
        var allowedFrom = from.Where(f => ExecutionStateMachine.CanTransition(f, to)).Distinct().ToArray();
        int rows = 0;
        if (allowedFrom.Length > 0)
        {
            var f = fields ?? new TransitionFields();
            var inList = string.Join(",", allowedFrom.Select((_, i) => $"@f{i}"));
            var terminal = ExecutionStateMachine.IsTerminal(to);
            var sql = new StringBuilder("UPDATE executions SET ");
            sql.Append("reconcile_from = CASE WHEN @to='ReconciliationRequired' THEN state ELSE reconcile_from END, ");
            sql.Append("state=@to, state_reason=@reason, ");
            sql.Append("dispatched_at = CASE WHEN @to='Dispatched' THEN @now ELSE dispatched_at END, ");
            sql.Append("ended_at = COALESCE(@ended, CASE WHEN @terminal=1 THEN @now ELSE ended_at END), ");
            sql.Append("approved_by=COALESCE(@approvedBy, approved_by), started_at=COALESCE(@started, started_at), ");
            sql.Append("exit_code=COALESCE(@exit, exit_code), pid=COALESCE(@pid, pid), ");
            sql.Append("stdout_bytes=COALESCE(@so, stdout_bytes), stderr_bytes=COALESCE(@se, stderr_bytes), ");
            sql.Append("truncated=COALESCE(@trunc, truncated), output_incomplete=COALESCE(@inc, output_incomplete), ");
            sql.Append("last_seq=MAX(last_seq, COALESCE(@seq, last_seq)) ");
            sql.Append($"WHERE id=@id AND state IN ({inList})");
            if (to == ExecutionState.Queued)
                sql.Append(" AND (state NOT IN ('DispatchUncertain','ReconciliationRequired') OR state='DispatchUncertain' " +
                           "OR reconcile_from IN ('Dispatched','DispatchUncertain'))");

            var ps = new List<(string, object?)>
            {
                ("@to", to.ToString()), ("@reason", reason), ("@now", Now), ("@ended", f.EndedAt), ("@terminal", terminal ? 1 : 0),
                ("@approvedBy", f.ApprovedBy), ("@started", f.StartedAt), ("@exit", f.ExitCode), ("@pid", f.Pid),
                ("@so", f.StdoutBytes), ("@se", f.StderrBytes), ("@trunc", f.Truncated is null ? null : f.Truncated.Value ? 1 : 0),
                ("@inc", f.OutputIncomplete is null ? null : f.OutputIncomplete.Value ? 1 : 0), ("@seq", f.LastSeq), ("@id", id),
            };
            for (var i = 0; i < allowedFrom.Length; i++) ps.Add(($"@f{i}", allowedFrom[i].ToString()));

            using var c = _db.Open();
            using var cmd = c.Cmd(sql.ToString(), ps.ToArray());
            rows = cmd.ExecuteNonQuery();
        }

        if (rows == 1)
        {
            _audit.Append(principal, "execution", "transition", id,
                $"{{\"from\":\"{string.Join("|", allowedFrom)}\",\"to\":\"{to}\",\"reason\":{System.Text.Json.JsonSerializer.Serialize(reason)}}}");
            _log.LogInformation("ExecutionId={ExecutionId} state -> {State} ({Reason})", id, to, reason);
            return true;
        }

        _audit.Append(principal, "execution", "invalid_transition", id,
            $"{{\"from\":\"{string.Join("|", from)}\",\"to\":\"{to}\",\"reason\":{System.Text.Json.JsonSerializer.Serialize(reason)}}}");
        _log.LogWarning("ExecutionId={ExecutionId} invalid transition {From} -> {To} ({Reason})", id, string.Join("|", from), to, reason);
        return false;
    }

    /// <summary>
    /// Worker trả known=false: Queued nếu job chắc chắn chưa chạy (Dispatched/DispatchUncertain), ngược lại ManualReview.
    /// Trả state đích đã áp dụng, hoặc null khi execution không còn ở state có thể reconcile.
    /// </summary>
    public ExecutionState? ResolveUnknown(string id, string principal)
    {
        var e = Get(id);
        if (e is null) return null;
        if (e.State is not (ExecutionState.Dispatched or ExecutionState.DispatchUncertain or ExecutionState.ReconciliationRequired
            or ExecutionState.Accepted or ExecutionState.Running or ExecutionState.CancelRequested))
            return null;
        var target = ExecutionStateMachine.ResolveUnknownJob(e.State, e.ReconcileFrom);
        var reason = target == ExecutionState.Queued
            ? "worker reports job unknown; never started, requeued"
            : "worker reports job unknown after it may have run (journal lost)";
        // Dispatched/Accepted/Running/CancelRequested không có cạnh trực tiếp sang đích: đi qua ReconciliationRequired
        // (reconcile_from ghi lại trạng thái trước nên quy tắc Queued* vẫn đúng).
        if (!ExecutionStateMachine.CanTransition(e.State, target))
        {
            if (!TryTransition(id, new[] { e.State }, ExecutionState.ReconciliationRequired, reason, principal)) return null;
            return TryTransition(id, new[] { ExecutionState.ReconciliationRequired }, target, reason, principal) ? target : null;
        }
        return TryTransition(id, new[] { e.State }, target, reason, principal) ? target : null;
    }

    /// <summary>
    /// Chuyển mọi execution in-flight (Dispatched, DispatchUncertain, Accepted, Running, CancelRequested) sang
    /// ReconciliationRequired. workerId=null: khi Control Plane khởi động lại; ngược lại khi mất session của Worker.
    /// </summary>
    public int MarkInFlightForReconciliation(string? workerId, string reason, string principal)
    {
        var states = new[]
        {
            ExecutionState.Dispatched, ExecutionState.DispatchUncertain, ExecutionState.Accepted,
            ExecutionState.Running, ExecutionState.CancelRequested,
        };
        var moved = 0;
        while (true)
        {
            var batch = ListByStates(workerId, states);
            if (batch.Count == 0) return moved;
            var progress = 0;
            foreach (var e in batch)
                if (TryTransition(e.Id, new[] { e.State }, ExecutionState.ReconciliationRequired, reason, principal)) progress++;
            moved += progress;
            if (progress == 0) return moved;
        }
    }

    // ---- events ----

    /// <summary>INSERT OR IGNORE theo (execution_id, seq): trùng thì bị bỏ. Trả true nếu event mới; cập nhật last_seq = MAX.</summary>
    public bool AppendEvent(string executionId, long seq, string kind, long at, byte[]? data)
    {
        data ??= Array.Empty<byte>();
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        int inserted;
        using (var ins = c.Cmd(
                   "INSERT OR IGNORE INTO execution_events(execution_id, seq, kind, at, data) VALUES(@id,@seq,@k,@at,@d)",
                   ("@id", executionId), ("@seq", seq), ("@k", kind), ("@at", at), ("@d", data)))
        {
            ins.Transaction = tx;
            inserted = ins.ExecuteNonQuery();
        }
        if (inserted == 1)
        {
            using var upd = c.Cmd(
                "UPDATE executions SET last_seq=MAX(last_seq,@seq), " +
                "stdout_bytes=stdout_bytes+CASE WHEN @k='STDOUT' THEN @len ELSE 0 END, " +
                "stderr_bytes=stderr_bytes+CASE WHEN @k='STDERR' THEN @len ELSE 0 END WHERE id=@id",
                ("@seq", seq), ("@k", kind), ("@len", data.Length), ("@id", executionId));
            upd.Transaction = tx;
            upd.ExecuteNonQuery();
        }
        tx.Commit();
        return inserted == 1;
    }

    public IReadOnlyList<StoredEvent> ListEvents(string executionId, long afterSeq = 0, int limit = 200)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "SELECT execution_id, seq, kind, at, data FROM execution_events WHERE execution_id=@id AND seq>@after ORDER BY seq LIMIT @n",
            ("@id", executionId), ("@after", afterSeq), ("@n", SqliteDatabase.ClampLimit(limit, 200)));
        using var r = cmd.ExecuteReader();
        var list = new List<StoredEvent>();
        while (r.Read())
            list.Add(new StoredEvent(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3),
                r.IsDBNull(4) ? Array.Empty<byte>() : (byte[])r[4]));
        return list;
    }

    /// <summary>Tên kind lưu trong DB: tên enum proto viết hoa (STARTED, STDOUT, STDERR, TRUNCATED, WARNING).</summary>
    public static string KindName(ToolBox.Contracts.Worker.V1.EventKind kind) => kind.ToString().ToUpperInvariant();

    /// <summary>Đuôi output (≤16 KB) của một kênh (STDOUT/STDERR), UTF-8 lossy.</summary>
    public string Tail(string executionId, string kind, int maxBytes = TailMaxBytes)
    {
        maxBytes = Math.Clamp(maxBytes, 1, TailMaxBytes);
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "SELECT data FROM execution_events WHERE execution_id=@id AND kind=@k ORDER BY seq DESC LIMIT 256",
            ("@id", executionId), ("@k", kind));
        using var r = cmd.ExecuteReader();
        var chunks = new List<byte[]>();
        var total = 0;
        while (r.Read() && total < maxBytes)
        {
            var d = r.IsDBNull(0) ? Array.Empty<byte>() : (byte[])r[0];
            chunks.Add(d);
            total += d.Length;
        }
        chunks.Reverse();
        var all = chunks.SelectMany(x => x).ToArray();
        var slice = all.Length > maxBytes ? all[^maxBytes..] : all;
        return Encoding.UTF8.GetString(slice);
    }

    // ---- mapping ----

    private static IReadOnlyList<ExecutionRecord> ReadAll(SqliteCommand cmd)
    {
        using var r = cmd.ExecuteReader();
        var list = new List<ExecutionRecord>();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    private static ExecutionRecord Map(SqliteDataReader r)
    {
        var rf = r.Str("reconcile_from");
        return new ExecutionRecord(
            r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), (int)r.GetInt64(5),
            r.GetString(6), r.GetString(7), r.Str("idempotency_key"), Enum.Parse<ExecutionState>(r.GetString(9)),
            r.Str("state_reason"), rf is null ? null : Enum.Parse<ExecutionState>(rf), r.GetString(12), r.GetString(13),
            r.Str("approved_by"), (int)r.GetInt64(15), r.GetInt64(16), r.GetInt64(17), r.GetInt64(18), r.Long("dispatched_at"),
            r.Long("started_at"), r.Long("ended_at"), (int?)r.Long("exit_code"), r.Long("pid"), r.LongOr0("stdout_bytes"),
            r.LongOr0("stderr_bytes"), r.LongOr0("truncated") != 0, r.LongOr0("output_incomplete") != 0, r.LongOr0("last_seq"));
    }
}
