using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Workflows;

public sealed record RunRecord(
    string Id, string WorkflowId, int WorkflowVersion, string InputsJson, string RequestedBy, string PrincipalKind,
    string? IdempotencyKey, RunState State, string? StateReason, string? CancelRequestedBy, long CreatedAt, long? EndedAt);

public sealed record StepRecord(
    string RunId, string StepId, int Position, StepState State, string? StateReason, int Attempt,
    long? SchedulingSince, long? StartedAt, long? EndedAt);

public sealed record AttemptRecord(
    string RunId, string StepId, int Attempt, string? ExecutionId, string? WorkerId, string SelectionJson, long CreatedAt);

public sealed record NewRun(
    string WorkflowId, int WorkflowVersion, string InputsJson, string RequestedBy, string PrincipalKind, string? IdempotencyKey);

/// <summary>Cột phụ cập nhật cùng lúc với chuyển state bước (null = giữ nguyên).</summary>
public sealed record StepFields
{
    public int? Attempt { get; init; }
    public long? SchedulingSince { get; init; }
    public long? StartedAt { get; init; }
}

/// <summary>
/// Run, bước và từng lần thử. Mọi đổi state đi qua TryTransitionRun/TryTransitionStep: UPDATE ... WHERE state IN (from),
/// kèm audit. Giống ExecutionStore của G1.
/// </summary>
public sealed class RunStore
{
    private const string RunCols =
        "id, workflow_id, workflow_version, inputs_json, requested_by, principal_kind, idempotency_key, state, state_reason, " +
        "cancel_requested_by, created_at, ended_at";
    private const string StepCols =
        "run_id, step_id, position, state, state_reason, attempt, scheduling_since, started_at, ended_at";
    private const string AttemptCols = "run_id, step_id, attempt, execution_id, worker_id, selection_json, created_at";

    private readonly SqliteDatabase _db;
    private readonly AuditStore _audit;
    private readonly TimeProvider _clock;
    private readonly ILogger<RunStore> _log;

    public RunStore(SqliteDatabase db, AuditStore audit, TimeProvider clock, ILogger<RunStore> log)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
        _log = log;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    // ---- run ----

    /// <summary>Tạo run (Pending) và mọi bước (Waiting) trong một transaction. Cùng (requested_by, key) thì trả run cũ.</summary>
    public (RunRecord Run, bool Created) CreateRun(NewRun n, IReadOnlyList<string> stepIds)
    {
        if (n.IdempotencyKey is not null && FindByIdempotency(n.RequestedBy, n.IdempotencyKey) is { } existing)
            return (existing, false);

        var id = "r-" + Hashing.NewId();
        try
        {
            using var c = _db.Open();
            using var tx = c.BeginTransaction();
            using (var cmd = c.Cmd(
                       "INSERT INTO workflow_runs(id, workflow_id, workflow_version, inputs_json, requested_by, principal_kind, " +
                       "idempotency_key, state, created_at) VALUES(@id,@w,@v,@in,@by,@pk,@k,'Pending',@now)",
                       ("@id", id), ("@w", n.WorkflowId), ("@v", n.WorkflowVersion), ("@in", n.InputsJson),
                       ("@by", n.RequestedBy), ("@pk", n.PrincipalKind), ("@k", n.IdempotencyKey), ("@now", Now)))
            {
                cmd.Transaction = tx;
                cmd.ExecuteNonQuery();
            }
            for (var i = 0; i < stepIds.Count; i++)
            {
                using var s = c.Cmd("INSERT INTO workflow_run_steps(run_id, step_id, position, state) VALUES(@r,@s,@p,'Waiting')",
                    ("@r", id), ("@s", stepIds[i]), ("@p", i));
                s.Transaction = tx;
                s.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && n.IdempotencyKey is not null)
        {
            if (FindByIdempotency(n.RequestedBy, n.IdempotencyKey) is { } raced) return (raced, false);
            throw;
        }
        _audit.Append(n.RequestedBy, "workflow_run", "create", id,
            JsonSerializer.Serialize(new { workflow = n.WorkflowId, version = n.WorkflowVersion }));
        return (GetRun(id)!, true);
    }

    public RunRecord? GetRun(string id)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {RunCols} FROM workflow_runs WHERE id=@id", ("@id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapRun(r) : null;
    }

    public RunRecord? FindByIdempotency(string requestedBy, string key)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {RunCols} FROM workflow_runs WHERE requested_by=@by AND idempotency_key=@k",
            ("@by", requestedBy), ("@k", key));
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapRun(r) : null;
    }

    /// <summary>Mới nhất trước; LIMIT tối đa 200.</summary>
    public IReadOnlyList<RunRecord> ListRuns(int limit = 50, RunState? state = null, string? workflowId = null)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            $"SELECT {RunCols} FROM workflow_runs WHERE (@s IS NULL OR state=@s) AND (@w IS NULL OR workflow_id=@w) " +
            "ORDER BY created_at DESC, id DESC LIMIT @n",
            ("@s", state?.ToString()), ("@w", workflowId), ("@n", SqliteDatabase.ClampLimit(limit)));
        return ReadRuns(cmd);
    }

    /// <summary>Run chưa kết thúc, cũ trước (thứ tự xử lý của tick).</summary>
    public IReadOnlyList<RunRecord> ListActive()
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            $"SELECT {RunCols} FROM workflow_runs WHERE state IN ('Pending','Running','Cancelling') ORDER BY created_at, id LIMIT @n",
            ("@n", SqliteDatabase.MaxListLimit));
        return ReadRuns(cmd);
    }

    public bool TryTransitionRun(string id, RunState[] from, RunState to, string reason, string principal,
        string? cancelRequestedBy = null)
    {
        var allowed = from.Where(f => RunStateMachine.CanTransition(f, to)).Distinct().ToArray();
        var rows = 0;
        if (allowed.Length > 0)
        {
            var inList = string.Join(",", allowed.Select((_, i) => $"@f{i}"));
            var ps = new List<(string, object?)>
            {
                ("@to", to.ToString()), ("@reason", reason), ("@now", Now), ("@terminal", RunStateMachine.IsTerminal(to) ? 1 : 0),
                ("@cancel", cancelRequestedBy), ("@id", id),
            };
            for (var i = 0; i < allowed.Length; i++) ps.Add(($"@f{i}", allowed[i].ToString()));
            using var c = _db.Open();
            using var cmd = c.Cmd(
                "UPDATE workflow_runs SET state=@to, state_reason=@reason, " +
                "ended_at = CASE WHEN @terminal=1 THEN @now ELSE ended_at END, " +
                "cancel_requested_by = COALESCE(@cancel, cancel_requested_by) " +
                $"WHERE id=@id AND state IN ({inList})", ps.ToArray());
            rows = cmd.ExecuteNonQuery();
        }
        var detail = JsonSerializer.Serialize(new { from = string.Join("|", from), to = to.ToString(), reason });
        if (rows == 1)
        {
            _audit.Append(principal, "workflow_run", "transition", id, detail);
            _log.LogInformation("RunId={RunId} state -> {State} ({Reason})", id, to, reason);
            return true;
        }
        _audit.Append(principal, "workflow_run", "invalid_transition", id, detail);
        return false;
    }

    // ---- step ----

    public IReadOnlyList<StepRecord> ListSteps(string runId)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {StepCols} FROM workflow_run_steps WHERE run_id=@r ORDER BY position", ("@r", runId));
        using var r = cmd.ExecuteReader();
        var list = new List<StepRecord>();
        while (r.Read()) list.Add(MapStep(r));
        return list;
    }

    public StepRecord? GetStep(string runId, string stepId)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {StepCols} FROM workflow_run_steps WHERE run_id=@r AND step_id=@s", ("@r", runId), ("@s", stepId));
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapStep(r) : null;
    }

    public bool TryTransitionStep(string runId, string stepId, StepState[] from, StepState to, string reason, string principal,
        StepFields? fields = null)
    {
        var allowed = from.Where(f => StepStateMachine.CanTransition(f, to)).Distinct().ToArray();
        var rows = 0;
        if (allowed.Length > 0)
        {
            var f = fields ?? new StepFields();
            var inList = string.Join(",", allowed.Select((_, i) => $"@f{i}"));
            var sql = new StringBuilder("UPDATE workflow_run_steps SET state=@to, state_reason=@reason, ");
            sql.Append("attempt=COALESCE(@attempt, attempt), scheduling_since=COALESCE(@since, scheduling_since), ");
            sql.Append("started_at=COALESCE(started_at, @started), ");
            sql.Append("ended_at = CASE WHEN @terminal=1 THEN @now ELSE ended_at END ");
            sql.Append($"WHERE run_id=@r AND step_id=@s AND state IN ({inList})");
            var ps = new List<(string, object?)>
            {
                ("@to", to.ToString()), ("@reason", reason), ("@attempt", f.Attempt), ("@since", f.SchedulingSince),
                ("@started", f.StartedAt), ("@terminal", StepStateMachine.IsTerminal(to) ? 1 : 0), ("@now", Now),
                ("@r", runId), ("@s", stepId),
            };
            for (var i = 0; i < allowed.Length; i++) ps.Add(($"@f{i}", allowed[i].ToString()));
            using var c = _db.Open();
            using var cmd = c.Cmd(sql.ToString(), ps.ToArray());
            rows = cmd.ExecuteNonQuery();
        }
        var detail = JsonSerializer.Serialize(new { step = stepId, from = string.Join("|", from), to = to.ToString(), reason });
        if (rows == 1)
        {
            _audit.Append(principal, "workflow_step", "transition", runId, detail);
            _log.LogInformation("RunId={RunId} Step={Step} state -> {State} ({Reason})", runId, stepId, to, reason);
            return true;
        }
        _audit.Append(principal, "workflow_step", "invalid_transition", runId, detail);
        return false;
    }

    // ---- attempt ----

    /// <summary>Ghi (hoặc cập nhật) lý do chọn Worker của một lần thử, chỉ khi lần thử đó chưa gắn execution.</summary>
    public void UpsertAttempt(string runId, string stepId, int attempt, string selectionJson)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "INSERT INTO workflow_step_attempts(run_id, step_id, attempt, selection_json, created_at) VALUES(@r,@s,@a,@j,@now) " +
            "ON CONFLICT(run_id, step_id, attempt) DO UPDATE SET selection_json=excluded.selection_json " +
            "WHERE workflow_step_attempts.execution_id IS NULL",
            ("@r", runId), ("@s", stepId), ("@a", attempt), ("@j", selectionJson), ("@now", Now));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Gắn execution cho lần thử. Gắn một lần; lần sau bị bỏ qua (trả false).</summary>
    public bool LinkExecution(string runId, string stepId, int attempt, string executionId, string workerId)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd(
            "UPDATE workflow_step_attempts SET execution_id=@e, worker_id=@w " +
            "WHERE run_id=@r AND step_id=@s AND attempt=@a AND execution_id IS NULL",
            ("@e", executionId), ("@w", workerId), ("@r", runId), ("@s", stepId), ("@a", attempt));
        return cmd.ExecuteNonQuery() == 1;
    }

    public AttemptRecord? GetAttempt(string runId, string stepId, int attempt)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {AttemptCols} FROM workflow_step_attempts WHERE run_id=@r AND step_id=@s AND attempt=@a",
            ("@r", runId), ("@s", stepId), ("@a", attempt));
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapAttempt(r) : null;
    }

    public IReadOnlyList<AttemptRecord> ListAttempts(string runId)
    {
        using var c = _db.Open();
        using var cmd = c.Cmd($"SELECT {AttemptCols} FROM workflow_step_attempts WHERE run_id=@r ORDER BY step_id, attempt", ("@r", runId));
        using var r = cmd.ExecuteReader();
        var list = new List<AttemptRecord>();
        while (r.Read()) list.Add(MapAttempt(r));
        return list;
    }

    /// <summary>Khoá idempotency của một lần thử (ADR-007 D9). Dài tối đa ~110 ký tự, dưới giới hạn 128 của G1.</summary>
    public static string IdempotencyKey(string runId, string stepId, int attempt) => $"wf:{runId}:{stepId}:{attempt}";

    // ---- map ----

    private static IReadOnlyList<RunRecord> ReadRuns(SqliteCommand cmd)
    {
        using var r = cmd.ExecuteReader();
        var list = new List<RunRecord>();
        while (r.Read()) list.Add(MapRun(r));
        return list;
    }

    private static RunRecord MapRun(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5), r.Str("idempotency_key"),
        Enum.Parse<RunState>(r.GetString(7)), r.Str("state_reason"), r.Str("cancel_requested_by"), r.GetInt64(10), r.Long("ended_at"));

    private static StepRecord MapStep(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetInt32(2), Enum.Parse<StepState>(r.GetString(3)), r.Str("state_reason"), r.GetInt32(5),
        r.Long("scheduling_since"), r.Long("started_at"), r.Long("ended_at"));

    private static AttemptRecord MapAttempt(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetInt32(2), r.Str("execution_id"), r.Str("worker_id"), r.GetString(5), r.GetInt64(6));
}
