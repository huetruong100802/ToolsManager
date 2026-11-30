using System.Collections.Concurrent;
using System.Text.Json;
using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Workflows;

public sealed record StartRunRequest(string? WorkflowId, int? Version, Dictionary<string, string>? Inputs, string? IdempotencyKey);

/// <summary>Kết quả thao tác workflow: Status là mã HTTP đề xuất; Errors là lỗi validate (nếu có).</summary>
public sealed record WorkflowOutcome(int Status, string? Error, IReadOnlyList<WorkflowError>? Errors = null,
    WorkflowVersionRecord? Version = null, RunRecord? Run = null);

/// <summary>
/// Workflow engine (ADR-007). Đứng trước execution engine G1: mỗi lần thử của một bước là một execution thường,
/// tạo bằng <see cref="ExecutionCoordinator.Submit"/> và huỷ bằng <see cref="ExecutionCoordinator.CancelAsync"/>.
/// Không bao giờ gửi message tới Worker (test kiến trúc khẳng định). Trạng thái bước chỉ suy ra từ execution thật;
/// trạng thái run chỉ suy ra từ các bước.
/// </summary>
public sealed class WorkflowCoordinator
{
    private const string SystemPrincipal = "system";

    private static readonly ExecutionState[] Cancellable =
    {
        ExecutionState.Queued, ExecutionState.AwaitingApproval, ExecutionState.Accepted, ExecutionState.Running,
        ExecutionState.ReconciliationRequired,
    };

    private readonly WorkflowStore _workflows;
    private readonly RunStore _runs;
    private readonly ExecutionCoordinator _executionCoordinator;
    private readonly ExecutionStore _executions;
    private readonly WorkerSelector _selector;
    private readonly ActionCatalog _catalog;
    private readonly ControlPlaneOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<WorkflowCoordinator> _log;
    private readonly ConcurrentDictionary<(string, int), WorkflowDefinition> _defs = new();

    public WorkflowCoordinator(WorkflowStore workflows, RunStore runs, ExecutionCoordinator executionCoordinator,
        ExecutionStore executions, WorkerSelector selector, ActionCatalog catalog, ControlPlaneOptions options,
        TimeProvider clock, ILogger<WorkflowCoordinator> log)
    {
        _workflows = workflows;
        _runs = runs;
        _executionCoordinator = executionCoordinator;
        _executions = executions;
        _selector = selector;
        _catalog = catalog;
        _options = options;
        _clock = clock;
        _log = log;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    // ------------------------------------------------------------------ definitions

    /// <summary>Validate không lưu. Trả definition đã parse khi hợp lệ.</summary>
    public IReadOnlyList<WorkflowError> Validate(string json, out WorkflowDefinition? definition)
    {
        definition = WorkflowJson.TryParse(json, out var parseError);
        if (definition is null)
            return new[] { new WorkflowError("$", "parse", parseError ?? "invalid JSON") };
        var errors = WorkflowValidator.Validate(definition, _catalog, _options.MaxTimeoutSeconds);
        if (errors.Count > 0) definition = null;
        return errors;
    }

    /// <summary>
    /// Publish (chỉ Human, ADR-007 D5). <paramref name="existingId"/> null: tạo workflow + v1; có giá trị: thêm vN+1 và
    /// metadata.id phải khớp.
    /// </summary>
    public WorkflowOutcome Publish(Principal principal, string json, string? existingId = null)
    {
        if (!principal.IsHuman) return new WorkflowOutcome(403, "only a Human principal can publish workflows.");
        var errors = Validate(json, out var def);
        if (def is null) return new WorkflowOutcome(400, "workflow definition is invalid.", errors);
        var id = def.Metadata!.Id!;
        if (existingId is not null && existingId != id)
            return new WorkflowOutcome(400, "metadata.id does not match the workflow in the URL.",
                new[] { new WorkflowError("metadata.id", "metadata_mismatch", $"expected \"{existingId}\"") });

        var canonical = WorkflowJson.Canonical(def);
        if (existingId is null)
        {
            var created = _workflows.Create(id, def.Metadata.Name ?? id, canonical, principal.Name);
            return created is null
                ? new WorkflowOutcome(409, $"workflow \"{id}\" already exists; publish a new version instead.")
                : new WorkflowOutcome(201, null, Version: created);
        }
        var added = _workflows.AddVersion(id, canonical, principal.Name);
        return added is null ? new WorkflowOutcome(404, "workflow not found.") : new WorkflowOutcome(201, null, Version: added);
    }

    public WorkflowDefinition? Definition(string workflowId, int version)
    {
        if (_defs.TryGetValue((workflowId, version), out var cached)) return cached;
        var v = _workflows.GetVersion(workflowId, version);
        if (v is null) return null;
        var def = WorkflowJson.TryParse(v.DefinitionJson, out _)
                  ?? throw new InvalidOperationException($"stored workflow {workflowId} v{version} does not parse.");
        return _defs.GetOrAdd((workflowId, version), def);
    }

    // ------------------------------------------------------------------ runs

    public WorkflowOutcome StartRun(Principal principal, StartRunRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.WorkflowId)) return new WorkflowOutcome(400, "workflowId is required.");
        if (r.IdempotencyKey is { Length: > 128 }) return new WorkflowOutcome(400, "idempotencyKey must be at most 128 characters.");
        if (r.IdempotencyKey is not null && _runs.FindByIdempotency(principal.Name, r.IdempotencyKey) is { } existing)
            return new WorkflowOutcome(200, null, Run: existing);

        var wf = _workflows.Get(r.WorkflowId);
        if (wf is null) return new WorkflowOutcome(404, "workflow not found.");
        var version = r.Version ?? wf.LatestVersion;
        var def = Definition(wf.Id, version);
        if (def is null) return new WorkflowOutcome(404, $"workflow {wf.Id} has no version {version}.");

        var resolved = WorkflowValidator.Resolve(def, _catalog, r.Inputs, out var errors);
        if (resolved is null) return new WorkflowOutcome(400, "run inputs are invalid.", errors);

        var inputsJson = ParamValidator.CanonicalJson(resolved.Inputs);
        var (run, created) = _runs.CreateRun(
            new NewRun(wf.Id, version, inputsJson, principal.Name, principal.Kind.ToString(), r.IdempotencyKey),
            def.Spec!.Steps!.Select(s => s.Id!).ToList());
        if (created)
            _log.LogInformation("RunId={RunId} started {Workflow} v{Version} by {Principal}", run.Id, wf.Id, version, principal.Name);
        return new WorkflowOutcome(created ? 202 : 200, null, Run: run);
    }

    /// <summary>Human huỷ được mọi run; Agent chỉ huỷ run do chính nó khởi chạy. Việc huỷ từng execution do tick làm.</summary>
    public WorkflowOutcome CancelRun(Principal principal, string runId)
    {
        var run = _runs.GetRun(runId);
        if (run is null) return new WorkflowOutcome(404, "run not found.");
        if (principal.IsAgent && run.RequestedBy != principal.Name)
            return new WorkflowOutcome(403, "an agent can only cancel runs it started.", Run: run);
        if (run.State == RunState.Cancelling) return new WorkflowOutcome(202, null, Run: run);
        if (RunStateMachine.IsTerminal(run.State))
            return new WorkflowOutcome(409, $"run is already {run.State}.", Run: run);
        if (!_runs.TryTransitionRun(runId, new[] { RunState.Pending, RunState.Running }, RunState.Cancelling,
                $"cancel requested by {principal.Name}", principal.Name, cancelRequestedBy: principal.Name))
            return new WorkflowOutcome(409, "run changed state concurrently; retry.", Run: _runs.GetRun(runId));
        return new WorkflowOutcome(202, null, Run: _runs.GetRun(runId));
    }

    // ------------------------------------------------------------------ tick

    /// <summary>Một tick (gọi sau tick execution, cùng vòng 500 ms). Mỗi run lỗi không chặn run khác.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        foreach (var run in _runs.ListActive())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await TickRunAsync(run, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "RunId={RunId} tick failed", run.Id);
            }
        }
    }

    internal async Task TickRunAsync(RunRecord run, CancellationToken ct)
    {
        var def = Definition(run.WorkflowId, run.WorkflowVersion)
                  ?? throw new InvalidOperationException($"run {run.Id} references a missing workflow version.");
        var stepDefs = def.Spec!.Steps!.ToDictionary(s => s.Id!, StringComparer.Ordinal);
        var principal = new Principal(run.RequestedBy, Enum.Parse<PrincipalKind>(run.PrincipalKind));

        if (run.State == RunState.Pending &&
            _runs.TryTransitionRun(run.Id, new[] { RunState.Pending }, RunState.Running, "started", SystemPrincipal))
            run = _runs.GetRun(run.Id)!;
        var cancelling = run.State == RunState.Cancelling;
        var cancelBy = new Principal(run.CancelRequestedBy ?? SystemPrincipal, PrincipalKind.Human);

        // 1. Bước đã có execution: đọc kết quả thật.
        foreach (var step in _runs.ListSteps(run.Id).Where(s => s.State == StepState.Submitted))
        {
            var exec = CurrentExecution(run, step);
            if (exec is null) continue;
            var sdef = stepDefs[step.StepId];
            switch (StepOutcome.From(exec.State))
            {
                case StepOutcomeKind.Succeeded:
                    MoveStep(run, step, StepState.Succeeded, $"execution {exec.Id} Succeeded" + Exit(exec));
                    break;
                case StepOutcomeKind.Failed:
                    MoveStep(run, step, StepState.Failed, $"execution {exec.Id} {exec.State}" + Exit(exec) + Because(exec));
                    break;
                case StepOutcomeKind.Cancelled:
                    MoveStep(run, step, StepState.Cancelled, $"execution {exec.Id} Cancelled");
                    break;
                case StepOutcomeKind.NeedsAttention:
                    MoveStep(run, step, StepState.NeedsAttention,
                        $"execution {exec.Id} needs manual review; it is not retried because the process may have run");
                    break;
                case StepOutcomeKind.NotRun when !cancelling && step.Attempt < sdef.MaxAttempts():
                    MoveStep(run, step, StepState.Scheduling, $"retry {step.Attempt + 1}/{sdef.MaxAttempts()}: execution {exec.Id} {exec.State}" + Because(exec),
                        new StepFields { Attempt = step.Attempt + 1, SchedulingSince = Now });
                    break;
                case StepOutcomeKind.NotRun:
                    MoveStep(run, step, StepState.Failed, $"execution {exec.Id} {exec.State}" + Because(exec));
                    break;
                case StepOutcomeKind.StillRunning when cancelling && Array.IndexOf(Cancellable, exec.State) >= 0:
                    var o = await _executionCoordinator.CancelAsync(cancelBy, exec.Id, ct);
                    if (o.Status >= 400) _log.LogInformation("RunId={RunId} cancel {ExecutionId}: {Error}", run.Id, exec.Id, o.Error);
                    break;
            }
        }

        // 2. Đang huỷ: bước chưa có execution thì huỷ luôn.
        if (cancelling)
            foreach (var step in _runs.ListSteps(run.Id).Where(s => s.State is StepState.Waiting or StepState.Scheduling))
                MoveStep(run, step, StepState.Cancelled, $"run cancelled by {cancelBy.Name}");

        // 3. Lan trạng thái theo phụ thuộc cho tới khi ổn định.
        for (var changed = true; changed;)
        {
            changed = false;
            var byId = _runs.ListSteps(run.Id).ToDictionary(s => s.StepId, StringComparer.Ordinal);
            foreach (var step in byId.Values.Where(s => s.State == StepState.Waiting))
            {
                var deps = stepDefs[step.StepId].Deps();
                var blocker = deps.Select(d => byId[d]).FirstOrDefault(d =>
                    d.State is StepState.Failed or StepState.Skipped or StepState.Cancelled or StepState.NeedsAttention);
                if (blocker is not null)
                    changed |= MoveStep(run, step, StepState.Skipped, $"skipped: {blocker.StepId} is {blocker.State}");
                else if (!cancelling && deps.All(d => byId[d].State == StepState.Succeeded))
                    changed |= MoveStep(run, step, StepState.Scheduling,
                        deps.Count == 0 ? "ready: no dependencies" : $"ready: {string.Join(", ", deps)} succeeded",
                        new StepFields { Attempt = 1, SchedulingSince = Now });
            }
        }

        // 4. Chọn Worker và submit, trong giới hạn maxParallel.
        if (!cancelling)
        {
            var steps = _runs.ListSteps(run.Id);
            var slots = def.MaxParallel() - steps.Count(s => s.State == StepState.Submitted);
            var order = WorkflowValidator.TopoOrder(def);
            foreach (var step in steps.Where(s => s.State == StepState.Scheduling).OrderBy(s => IndexOf(order, s.StepId)))
            {
                if (slots <= 0) break;
                if (Schedule(run, principal, def, stepDefs[step.StepId], step)) slots--;
            }
        }

        // 5. Tổng hợp trạng thái run khi mọi bước đã kết thúc.
        var final = _runs.ListSteps(run.Id);
        if (final.All(s => StepStateMachine.IsTerminal(s.State)))
        {
            var (to, reason) =
                final.Any(s => s.State == StepState.NeedsAttention) ? (RunState.NeedsAttention, "needs attention: " + Names(final, StepState.NeedsAttention))
                : cancelling ? (RunState.Cancelled, $"cancelled by {cancelBy.Name}")
                : final.All(s => s.State == StepState.Succeeded) ? (RunState.Succeeded, "all steps succeeded")
                : (RunState.Failed, "failed: " + Names(final, StepState.Failed, StepState.Cancelled) +
                                    (final.Any(s => s.State == StepState.Skipped) ? "; skipped: " + Names(final, StepState.Skipped) : ""));
            if (_runs.TryTransitionRun(run.Id, new[] { RunState.Running, RunState.Cancelling }, to, reason, SystemPrincipal))
                _log.LogInformation("RunId={RunId} finished {State}", run.Id, to);
        }
    }

    /// <summary>Một bước Scheduling: phục hồi sau crash, chọn Worker, submit. True khi bước đã có execution (chiếm một slot).</summary>
    private bool Schedule(RunRecord run, Principal principal, WorkflowDefinition def, WorkflowStep sdef, StepRecord step)
    {
        var key = RunStore.IdempotencyKey(run.Id, step.StepId, step.Attempt);

        // Crash giữa lúc tạo execution và lúc gắn vào bước: execution đã có với đúng khoá, gắn lại thay vì submit lần nữa (D9).
        if (_executions.FindByIdempotency(run.RequestedBy, key) is { } existing)
        {
            if (_runs.GetAttempt(run.Id, step.StepId, step.Attempt) is null)
                _runs.UpsertAttempt(run.Id, step.StepId, step.Attempt, "{\"recovered\":true}");
            _runs.LinkExecution(run.Id, step.StepId, step.Attempt, existing.Id, existing.WorkerId);
            return MoveStep(run, step, StepState.Submitted, $"recovered execution {existing.Id} on {existing.WorkerId}",
                new StepFields { StartedAt = existing.CreatedAt });
        }

        var action = _catalog.Find(sdef.Action!, sdef.ActionVersion!.Value)!;
        var selection = _selector.Select(action, sdef.Worker);
        _runs.UpsertAttempt(run.Id, step.StepId, step.Attempt, selection.ToJson());

        if (selection.WorkerId is null)
        {
            var waited = Now - (step.SchedulingSince ?? Now);
            if (waited < sdef.ScheduleTimeout() * 1000L) return false;
            if (step.Attempt < sdef.MaxAttempts())
                MoveStep(run, step, StepState.Scheduling, $"retry {step.Attempt + 1}/{sdef.MaxAttempts()}: no eligible worker",
                    new StepFields { Attempt = step.Attempt + 1, SchedulingSince = Now });
            else
                MoveStep(run, step, StepState.Failed, "NoEligibleWorker: " + selection.Summary());
            return false;
        }

        var resolved = WorkflowValidator.Resolve(def, _catalog, ParseInputs(run.InputsJson), out var errors)
                       ?? throw new InvalidOperationException($"run {run.Id} inputs no longer resolve: {errors[0].Message}");
        var outcome = _executionCoordinator.Submit(principal, new SubmitRequest(
            selection.WorkerId, action.ActionId, action.Version, resolved.StepParams[step.StepId].ToDictionary(k => k.Key, k => k.Value),
            key, sdef.TimeoutSeconds, null));

        if (outcome.Execution is { } e)
        {
            _runs.LinkExecution(run.Id, step.StepId, step.Attempt, e.Id, e.WorkerId);
            return MoveStep(run, step, StepState.Submitted, $"execution {e.Id} on {e.WorkerId}", new StepFields { StartedAt = Now });
        }
        if (outcome.Status is 404 or 409)
        {
            // Worker vừa bị revoke hoặc đổi capability giữa lúc chọn và lúc submit: chọn lại ở tick sau.
            _log.LogInformation("RunId={RunId} Step={Step} submit refused ({Error}); will reselect", run.Id, step.StepId, outcome.Error);
            return false;
        }
        MoveStep(run, step, StepState.Failed, "submit rejected: " + outcome.Error);
        return false;
    }

    private ExecutionRecord? CurrentExecution(RunRecord run, StepRecord step) =>
        _runs.GetAttempt(run.Id, step.StepId, step.Attempt)?.ExecutionId is { } id ? _executions.Get(id) : null;

    private bool MoveStep(RunRecord run, StepRecord step, StepState to, string reason, StepFields? fields = null) =>
        _runs.TryTransitionStep(run.Id, step.StepId, new[] { step.State }, to, reason, SystemPrincipal, fields);

    private static Dictionary<string, string> ParseInputs(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();

    private static string Exit(ExecutionRecord e) => e.ExitCode is { } c ? $" (exit {c})" : "";
    private static string Because(ExecutionRecord e) => string.IsNullOrEmpty(e.StateReason) ? "" : $": {e.StateReason}";
    private static int IndexOf(IReadOnlyList<string> order, string id) => order is List<string> l ? l.IndexOf(id) : order.ToList().IndexOf(id);
    private static string Names(IEnumerable<StepRecord> steps, params StepState[] states) =>
        string.Join(", ", steps.Where(s => states.Contains(s.State)).Select(s => s.StepId));
}
