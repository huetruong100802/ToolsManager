using System.Text.Json;
using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Execution;

public sealed record SubmitRequest(
    string? WorkerId, string? ActionId, int? ActionVersion, Dictionary<string, string>? Params,
    string? IdempotencyKey, int? TimeoutSeconds, int? ExpiresInSeconds);

/// <summary>Kết quả một thao tác trên execution: Status là mã HTTP đề xuất.</summary>
public sealed record ExecutionOutcome(int Status, string? Error, ExecutionRecord? Execution);

/// <summary>
/// Trung tâm logic thực thi (plan §5.5–§5.7): tiếp nhận request qua policy, dispatch, xử lý message từ Worker,
/// cancel, expiry, reconcile và phục hồi sau restart. Mọi đổi state đi qua ExecutionStore.TryTransition.
/// CONTRACT với gateway: OnWorkerConnected gọi sau HelloAck + đăng ký session; OnWorkerMessage cho mọi payload trừ
/// Hello/Heartbeat/Capabilities; OnWorkerDisconnected khi không còn session nào của Worker.
/// </summary>
public class ExecutionCoordinator
{
    private const string SystemPrincipal = "system";

    private static readonly ExecutionState[] InFlight =
    {
        ExecutionState.Dispatched, ExecutionState.DispatchUncertain, ExecutionState.Accepted,
        ExecutionState.Running, ExecutionState.CancelRequested, ExecutionState.ReconciliationRequired,
    };

    private readonly ExecutionStore _executions;
    private readonly WorkerStore _workers;
    private readonly WorkerSessions _sessions;
    private readonly AuditStore _audit;
    private readonly ActionCatalog _catalog;
    private readonly PolicyEngine _policy;
    private readonly ControlPlaneOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<ExecutionCoordinator> _log;

    public ExecutionCoordinator(ExecutionStore executions, WorkerStore workers, WorkerSessions sessions, AuditStore audit,
        ActionCatalog catalog, PolicyEngine policy, ControlPlaneOptions options, TimeProvider clock,
        ILogger<ExecutionCoordinator> log)
    {
        _executions = executions;
        _workers = workers;
        _sessions = sessions;
        _audit = audit;
        _catalog = catalog;
        _policy = policy;
        _options = options;
        _clock = clock;
        _log = log;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    // ------------------------------------------------------------------ request / approve / deny / cancel

    /// <summary>POST /executions: kiểm tra theo thứ tự plan §5.5. Bước 1–2 chỉ ghi audit; từ bước 3 mới lưu execution.</summary>
    public ExecutionOutcome Submit(Principal principal, SubmitRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.WorkerId) || string.IsNullOrWhiteSpace(r.ActionId) || r.ActionVersion is null)
            return Rejected(principal, r, 400, "workerId, actionId and actionVersion are required.");
        if (r.IdempotencyKey is { Length: > 128 })
            return Rejected(principal, r, 400, "idempotencyKey must be at most 128 characters.");

        if (r.IdempotencyKey is not null && _executions.FindByIdempotency(principal.Name, r.IdempotencyKey) is { } existing)
            return new ExecutionOutcome(200, null, existing);

        var action = _catalog.Find(r.ActionId, r.ActionVersion.Value);
        if (action is null)
            return Rejected(principal, r, 400, $"unknown action {r.ActionId}@{r.ActionVersion}.");
        var values = r.Params ?? new Dictionary<string, string>();
        var valid = ParamValidator.Validate(action, values);
        if (!valid.Ok) return Rejected(principal, r, 400, valid.Error!);

        var timeout = r.TimeoutSeconds ?? _options.DefaultTimeoutSeconds;
        if (timeout < 1 || timeout > _options.MaxTimeoutSeconds)
            return Rejected(principal, r, 400, $"timeoutSeconds must be 1..{_options.MaxTimeoutSeconds}.");
        var expiresIn = r.ExpiresInSeconds ?? _options.DefaultExpirySeconds;
        if (expiresIn < 1 || expiresIn > _options.MaxExpirySeconds)
            return Rejected(principal, r, 400, $"expiresInSeconds must be 1..{_options.MaxExpirySeconds}.");

        var worker = _workers.Get(r.WorkerId);
        switch (_policy.CheckWorker(worker, action))
        {
            case WorkerCheckResult.NotFound: return Rejected(principal, r, 404, "worker not found.");
            case WorkerCheckResult.Revoked: return Rejected(principal, r, 409, "worker is revoked.");
            case WorkerCheckResult.ActionNotProvided: return Rejected(principal, r, 409, "action not provided by worker");
        }

        var decision = _policy.Decide(principal, action);
        var decided = decision.Outcome switch
        {
            PolicyOutcome.Deny => ExecutionState.Denied,
            PolicyOutcome.RequireApproval => ExecutionState.AwaitingApproval,
            _ => ExecutionState.Queued,
        };
        var created = _executions.Create(new NewExecution(
            principal.Name, principal.Kind.ToString(), r.WorkerId, action.ActionId, action.Version,
            ParamValidator.CanonicalJson(values), ParamValidator.Fingerprint(action.ActionId, action.Version, values),
            r.IdempotencyKey, decision.Outcome.ToString(), decision.Version, timeout, _options.DefaultMaxOutputBytes,
            Now + expiresIn * 1000L), decided, decision.Reason);

        if (!created.Created) return new ExecutionOutcome(200, null, created.Execution);
        _log.LogInformation("ExecutionId={ExecutionId} WorkerId={WorkerId} requested {Action} by {Principal} -> {State}",
            created.Execution.Id, r.WorkerId, action.Key, principal.Name, decided);
        return new ExecutionOutcome(decided == ExecutionState.Denied ? 403 : 202,
            decided == ExecutionState.Denied ? decision.Reason : null, created.Execution);
    }

    private ExecutionOutcome Rejected(Principal p, SubmitRequest r, int status, string reason)
    {
        _audit.Append(p.Name, "execution", "request_rejected", r.WorkerId,
            JsonSerializer.Serialize(new { status, reason, action = $"{r.ActionId}@{r.ActionVersion}" }));
        return new ExecutionOutcome(status, reason, null);
    }

    public ExecutionOutcome Approve(Principal p, string id)
    {
        var e = _executions.Get(id);
        if (e is null) return new ExecutionOutcome(404, "execution not found.", null);
        if (!_executions.TryTransition(id, new[] { ExecutionState.AwaitingApproval }, ExecutionState.Queued,
                $"approved by {p.Name}", p.Name, new TransitionFields { ApprovedBy = p.Name }))
            return new ExecutionOutcome(409, $"execution is {e.State}, not awaiting approval.", e);
        if (e.RequestedBy == p.Name)
            _audit.Append(p.Name, "execution", "self_approval", id, "{\"note\":\"requester approved own request\"}");
        _log.LogInformation("ExecutionId={ExecutionId} WorkerId={WorkerId} approved by {Principal}", id, e.WorkerId, p.Name);
        return new ExecutionOutcome(200, null, _executions.Get(id));
    }

    public ExecutionOutcome Deny(Principal p, string id)
    {
        var e = _executions.Get(id);
        if (e is null) return new ExecutionOutcome(404, "execution not found.", null);
        if (!_executions.TryTransition(id, new[] { ExecutionState.AwaitingApproval }, ExecutionState.Denied,
                $"denied by {p.Name}", p.Name))
            return new ExecutionOutcome(409, $"execution is {e.State}, not awaiting approval.", e);
        return new ExecutionOutcome(200, null, _executions.Get(id));
    }

    public async Task<ExecutionOutcome> CancelAsync(Principal p, string id, CancellationToken ct = default)
    {
        var e = _executions.Get(id);
        if (e is null) return new ExecutionOutcome(404, "execution not found.", null);
        var reason = $"cancel requested by {p.Name}";
        switch (e.State)
        {
            case ExecutionState.Queued:
            case ExecutionState.AwaitingApproval:
                return _executions.TryTransition(id, new[] { e.State }, ExecutionState.Cancelled, reason, p.Name)
                    ? new ExecutionOutcome(200, null, _executions.Get(id))
                    : new ExecutionOutcome(409, "execution changed state concurrently; retry.", _executions.Get(id));
            case ExecutionState.Accepted:
            case ExecutionState.Running:
            case ExecutionState.ReconciliationRequired:
                if (!_executions.TryTransition(id, new[] { e.State }, ExecutionState.CancelRequested, reason, p.Name))
                    return new ExecutionOutcome(409, "execution changed state concurrently; retry.", _executions.Get(id));
                await SendCancelAsync(e, reason, ct);
                return new ExecutionOutcome(202, null, _executions.Get(id));
            case ExecutionState.CancelRequested:
                await SendCancelAsync(e, reason, ct); // idempotent: gửi lại khi session còn
                return new ExecutionOutcome(202, null, e);
            default:
                return new ExecutionOutcome(409, $"cannot cancel an execution in state {e.State}.", e);
        }
    }

    /// <summary>DevTools (A-10): gửi lại nguyên JobDispatch cũ, bất kể state hiện tại.</summary>
    public async Task<ExecutionOutcome> RedispatchAsync(Principal p, string id, CancellationToken ct = default)
    {
        var e = _executions.Get(id);
        if (e is null) return new ExecutionOutcome(404, "execution not found.", null);
        if (!_sessions.TryGet(e.WorkerId, out var session))
            return new ExecutionOutcome(409, "worker is offline.", e);
        if (!await session.SendAsync(BuildDispatch(e), ct))
            return new ExecutionOutcome(409, "worker session closed.", e);
        _audit.Append(p.Name, "execution", "dev_redispatch", id, $"{{\"state\":\"{e.State}\"}}");
        _log.LogWarning("ExecutionId={ExecutionId} WorkerId={WorkerId} re-dispatched by DevTools ({Principal})", id, e.WorkerId, p.Name);
        return new ExecutionOutcome(202, null, e);
    }

    // ------------------------------------------------------------------ dispatcher

    /// <summary>Khởi động Control Plane: mọi execution đang bay chuyển sang ReconciliationRequired (plan §5.7).</summary>
    public int RecoverAfterRestart()
    {
        var moved = _executions.MarkInFlightForReconciliation(null, "control plane restarted", SystemPrincipal);
        if (moved > 0) _log.LogWarning("Control Plane restarted: {Count} in-flight execution(s) need reconciliation", moved);
        return moved;
    }

    /// <summary>Một tick của dispatcher (500 ms): expiry, accept-timeout, dispatch.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var now = Now;

        foreach (var e in _executions.ListByStates(null, ExecutionState.Queued, ExecutionState.AwaitingApproval))
            if (e.ExpiresAt <= now)
                _executions.TryTransition(e.Id, new[] { e.State }, ExecutionState.Expired, "expired before dispatch", SystemPrincipal);

        foreach (var e in _executions.ListByStates(null, ExecutionState.Dispatched))
        {
            if (e.DispatchedAt is not { } at || now - at < _options.AcceptTimeoutSeconds * 1000L) continue;
            if (!_executions.TryTransition(e.Id, new[] { ExecutionState.Dispatched }, ExecutionState.DispatchUncertain,
                    $"no accept/reject within {_options.AcceptTimeoutSeconds}s", SystemPrincipal))
                continue;
            _log.LogWarning("ExecutionId={ExecutionId} WorkerId={WorkerId} dispatch uncertain", e.Id, e.WorkerId);
            if (_sessions.TryGet(e.WorkerId, out var s) && _executions.Get(e.Id) is { } fresh)
                await SendReconcileAsync(s, new[] { fresh }, ct);
        }

        foreach (var e in _executions.ListByStates(null, ExecutionState.Queued))
        {
            ct.ThrowIfCancellationRequested();
            await DispatchAsync(e, ct);
        }
    }

    private async Task DispatchAsync(ExecutionRecord e, CancellationToken ct)
    {
        if (!_sessions.TryGet(e.WorkerId, out var session)) return;
        if (_workers.Get(e.WorkerId)?.Status != WorkerStatus.Active) return;
        if (!_executions.TryTransition(e.Id, new[] { ExecutionState.Queued }, ExecutionState.Dispatched, "dispatching", SystemPrincipal))
            return;
        var current = _executions.Get(e.Id) ?? e;
        if (await session.SendAsync(BuildDispatch(current), ct))
        {
            _log.LogInformation("ExecutionId={ExecutionId} WorkerId={WorkerId} dispatched {Action}@{Version}",
                e.Id, e.WorkerId, e.ActionId, e.ActionVersion);
            return;
        }
        // Chưa chắc Worker đã nhận hay chưa: reconcile khi kết nối lại (known=false cho phép Queued vì reconcile_from=Dispatched).
        _executions.TryTransition(e.Id, new[] { ExecutionState.Dispatched }, ExecutionState.ReconciliationRequired,
            "dispatch send failed (session closed)", SystemPrincipal);
    }

    public static ControlMessage BuildDispatch(ExecutionRecord e)
    {
        var dispatch = new JobDispatch
        {
            JobId = e.Id,
            IdempotencyKey = e.IdempotencyKey ?? e.Id,
            ActionId = e.ActionId,
            ActionVersion = (uint)e.ActionVersion,
            TimeoutSeconds = (uint)e.TimeoutSeconds,
            ExpiresAtUnixMs = e.ExpiresAt,
            MaxOutputBytes = (ulong)e.MaxOutputBytes,
            PolicyDecisionId = $"{e.PolicyVersion}:{e.PolicyDecision}",
            CorrelationId = e.Id,
        };
        var values = JsonSerializer.Deserialize<Dictionary<string, string>>(e.ParamsJson) ?? new();
        foreach (var kv in values.OrderBy(k => k.Key, StringComparer.Ordinal))
            dispatch.Params.Add(new Param { Name = kv.Key, Value = kv.Value });
        return new ControlMessage { Dispatch = dispatch };
    }

    private ValueTask<bool> SendReconcileAsync(WorkerSession session, IEnumerable<ExecutionRecord> jobs, CancellationToken ct)
    {
        var request = new ReconcileRequest();
        foreach (var j in jobs)
            request.Jobs.Add(new JobCursor { JobId = j.Id, LastSeq = (ulong)j.LastSeq });
        return session.SendAsync(new ControlMessage { Reconcile = request }, ct);
    }

    private async Task SendCancelAsync(ExecutionRecord e, string reason, CancellationToken ct)
    {
        if (_sessions.TryGet(e.WorkerId, out var session))
            await session.SendAsync(new ControlMessage { Cancel = new CancelJob { JobId = e.Id, Reason = reason } }, ct);
        // Offline: CancelJob được gửi lại sau reconcile khi Worker kết nối (state CancelRequested được giữ).
    }

    // ------------------------------------------------------------------ gateway hooks

    /// <summary>
    /// Worker (kết nối lại) luôn nhận ReconcileRequest (cả khi danh sách rỗng): Worker chỉ replay event/Result khi nhận nó.
    /// </summary>
    public virtual async Task OnWorkerConnected(WorkerSession session, CancellationToken ct)
    {
        var jobs = _executions.ListByStates(session.WorkerId, InFlight);
        _log.LogInformation("WorkerId {WorkerId} connected; reconciling {Count} in-flight execution(s)", session.WorkerId, jobs.Count);
        await SendReconcileAsync(session, jobs, ct);
    }

    public virtual Task OnWorkerMessage(WorkerSession session, WorkerMessage message, CancellationToken ct)
    {
        switch (message.PayloadCase)
        {
            case WorkerMessage.PayloadOneofCase.JobAccepted: OnAccepted(session, message.JobAccepted); break;
            case WorkerMessage.PayloadOneofCase.JobRejected: OnRejected(session, message.JobRejected); break;
            case WorkerMessage.PayloadOneofCase.Event: OnEvent(session, message.Event); break;
            case WorkerMessage.PayloadOneofCase.Result: OnResult(session, message.Result); break;
            case WorkerMessage.PayloadOneofCase.Reconcile: return OnReconcileAsync(session, message.Reconcile, ct);
            case WorkerMessage.PayloadOneofCase.CancelAck: OnCancelAck(session, message.CancelAck); break;
        }
        return Task.CompletedTask;
    }

    public virtual Task OnWorkerDisconnected(WorkerSession session)
    {
        var moved = _executions.MarkInFlightForReconciliation(session.WorkerId, "worker session lost", SystemPrincipal);
        if (moved > 0)
            _log.LogWarning("WorkerId {WorkerId} session lost: {Count} execution(s) need reconciliation", session.WorkerId, moved);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ worker messages

    /// <summary>Execution phải tồn tại và thuộc đúng Worker của kết nối (Worker không được báo cáo job của Worker khác).</summary>
    private ExecutionRecord? Owned(WorkerSession session, string jobId, string what)
    {
        var e = _executions.Get(jobId);
        if (e is null || e.WorkerId != session.WorkerId)
        {
            _log.LogWarning("WorkerId {WorkerId} sent {What} for unknown or foreign job {JobId}; ignored", session.WorkerId, what, jobId);
            _audit.Append(session.WorkerId, "security", "foreign_job_message", jobId, $"{{\"what\":\"{what}\"}}");
            return null;
        }
        return e;
    }

    private void OnAccepted(WorkerSession session, JobAccepted m)
    {
        if (Owned(session, m.JobId, "JobAccepted") is not { } e) return;
        if (m.Duplicate)
        {
            _audit.Append(session.WorkerId, "execution", "duplicate_accept", e.Id, $"{{\"state\":\"{e.State}\"}}");
            _log.LogInformation("ExecutionId={ExecutionId} WorkerId={WorkerId} Worker reports duplicate dispatch", e.Id, e.WorkerId);
            return;
        }
        if (e.State is ExecutionState.Dispatched or ExecutionState.DispatchUncertain or ExecutionState.ReconciliationRequired)
            _executions.TryTransition(e.Id, new[] { e.State }, ExecutionState.Accepted, "accepted by worker", session.WorkerId);
    }

    private void OnRejected(WorkerSession session, JobRejected m)
    {
        if (Owned(session, m.JobId, "JobRejected") is not { } e) return;
        var reason = $"rejected by worker: {m.Reason} {m.Detail}".Trim();
        switch (e.State)
        {
            case ExecutionState.Dispatched:
                _executions.TryTransition(e.Id, new[] { ExecutionState.Dispatched }, ExecutionState.Rejected, reason, session.WorkerId);
                break;
            case ExecutionState.DispatchUncertain: // bảng chuyển không có cạnh Rejected từ đây
                _executions.TryTransition(e.Id, new[] { ExecutionState.DispatchUncertain }, ExecutionState.Failed, reason, session.WorkerId);
                break;
            default:
                _audit.Append(session.WorkerId, "execution", "late_reject_ignored", e.Id, $"{{\"state\":\"{e.State}\"}}");
                break;
        }
    }

    private void OnEvent(WorkerSession session, ExecutionEvent ev)
    {
        if (Owned(session, ev.JobId, "ExecutionEvent") is not { } e) return;
        var isNew = _executions.AppendEvent(e.Id, (long)ev.Seq, ExecutionStore.KindName(ev.Kind), ev.AtUnixMs, ev.Data.ToByteArray());
        if (!isNew || ev.Kind != EventKind.Started) return;
        if (e.State is ExecutionState.Dispatched or ExecutionState.DispatchUncertain or ExecutionState.Accepted
            or ExecutionState.ReconciliationRequired)
        {
            _executions.TryTransition(e.Id, new[] { e.State }, ExecutionState.Running, "process started", session.WorkerId,
                new TransitionFields { StartedAt = ev.AtUnixMs, Pid = ev.Pid == 0 ? null : ev.Pid });
            _log.LogInformation("ExecutionId={ExecutionId} WorkerId={WorkerId} running (pid {Pid})", e.Id, e.WorkerId, ev.Pid);
        }
    }

    private void OnResult(WorkerSession session, JobResult r)
    {
        if (Owned(session, r.JobId, "JobResult") is not { } e) return;
        if (ExecutionStateMachine.IsTerminal(e.State))
        {
            _audit.Append(session.WorkerId, "execution", "late_result_ignored", e.Id, $"{{\"state\":\"{e.State}\"}}");
            return;
        }
        ExecutionState? target = r.State switch
        {
            JobState.Succeeded => ExecutionState.Succeeded,
            JobState.Failed => ExecutionState.Failed,
            JobState.TimedOut => ExecutionState.TimedOut,
            JobState.Cancelled => ExecutionState.Cancelled,
            JobState.Lost => ExecutionState.ManualReview,
            _ => null,
        };
        if (target is null)
        {
            _log.LogWarning("ExecutionId={ExecutionId} WorkerId={WorkerId} result with non-terminal state {State}; ignored",
                e.Id, e.WorkerId, r.State);
            return;
        }
        var fields = new TransitionFields
        {
            ExitCode = r.HasExitCode ? r.ExitCode : null,
            StartedAt = r.StartedAtUnixMs > 0 ? r.StartedAtUnixMs : null,
            EndedAt = r.EndedAtUnixMs > 0 ? r.EndedAtUnixMs : null,
            StdoutBytes = (long)r.StdoutBytes,
            StderrBytes = (long)r.StderrBytes,
            Truncated = r.Truncated,
            OutputIncomplete = r.OutputIncomplete,
            LastSeq = (long)r.LastSeq,
        };
        var reason = string.IsNullOrWhiteSpace(r.Detail) ? $"worker result {r.State}" : $"worker result {r.State}: {r.Detail}";
        if (ApplyTerminal(e, target.Value, reason, fields, session.WorkerId))
            _log.LogInformation("ExecutionId={ExecutionId} WorkerId={WorkerId} finished {State} (exit {Exit})",
                e.Id, e.WorkerId, target, r.HasExitCode ? r.ExitCode : null);
    }

    /// <summary>
    /// Chuyển sang state terminal. Nếu bảng không có cạnh trực tiếp (vd Running → ManualReview) thì đi qua
    /// ReconciliationRequired, vì Worker là nguồn sự thật về kết quả.
    /// </summary>
    private bool ApplyTerminal(ExecutionRecord e, ExecutionState target, string reason, TransitionFields? fields, string principal)
    {
        if (ExecutionStateMachine.CanTransition(e.State, target))
            return _executions.TryTransition(e.Id, new[] { e.State }, target, reason, principal, fields);
        if (e.State != ExecutionState.ReconciliationRequired
            && !_executions.TryTransition(e.Id, new[] { e.State }, ExecutionState.ReconciliationRequired, reason, principal))
            return false;
        return _executions.TryTransition(e.Id, new[] { ExecutionState.ReconciliationRequired }, target, reason, principal, fields);
    }

    private async Task OnReconcileAsync(WorkerSession session, ReconcileResponse response, CancellationToken ct)
    {
        foreach (var js in response.Jobs)
        {
            if (Owned(session, js.JobId, "ReconcileResponse") is not { } e) continue;
            if (!js.Known)
            {
                if (_executions.ResolveUnknown(e.Id, session.WorkerId) is { } next)
                    _log.LogWarning("ExecutionId={ExecutionId} WorkerId={WorkerId} unknown to worker -> {State}", e.Id, e.WorkerId, next);
                continue;
            }

            if (!ExecutionStateMachine.IsInFlight(e.State)) continue;

            // Cancel đang chờ (đặt khi offline hoặc trước khi mất session): giữ CancelRequested và gửi lại CancelJob.
            var wantsCancel = e.State == ExecutionState.CancelRequested
                              || (e.State == ExecutionState.ReconciliationRequired && e.ReconcileFrom == ExecutionState.CancelRequested);
            if (wantsCancel)
            {
                if (e.State == ExecutionState.ReconciliationRequired)
                    _executions.TryTransition(e.Id, new[] { e.State }, ExecutionState.CancelRequested,
                        "reconciled; cancel still pending", session.WorkerId);
                await SendCancelAsync(e, "cancel pending after reconcile", ct);
                continue;
            }

            // Trạng thái terminal của Worker sẽ đến qua JobResult ngay sau đó (Worker replay).
            ExecutionState? target = js.State switch
            {
                JobState.Accepted => ExecutionState.Accepted,
                JobState.Running => ExecutionState.Running,
                _ => null,
            };
            if (target is null || e.State == target || (e.State == ExecutionState.Running && target == ExecutionState.Accepted)) continue;
            _executions.TryTransition(e.Id, new[] { e.State }, target.Value, $"reconciled: worker reports {js.State}", session.WorkerId);
        }
    }

    private void OnCancelAck(WorkerSession session, CancelAck ack)
    {
        if (Owned(session, ack.JobId, "CancelAck") is not { } e) return;
        _audit.Append(session.WorkerId, "execution", "cancel_ack", e.Id, $"{{\"outcome\":\"{ack.Outcome}\"}}");
        // State terminal đến từ JobResult. NOT_FOUND nghĩa là Worker không còn biết job → ManualReview.
        if (ack.Outcome == CancelOutcome.NotFound && e.State == ExecutionState.CancelRequested)
            ApplyTerminal(e, ExecutionState.ManualReview, "cancel: job not found at worker", null, session.WorkerId);
    }
}
