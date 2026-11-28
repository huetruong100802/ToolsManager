using System.Text.Json;
using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Workflows;

/// <summary>Một Worker được xét cho một bước và lý do được hoặc không được chọn.</summary>
public sealed record WorkerCandidate(string WorkerId, string? Context, bool Eligible, string Reason, int InFlight);

public sealed record WorkerSelection(string? WorkerId, IReadOnlyList<WorkerCandidate> Candidates)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(new { picked = WorkerId, candidates = Candidates }, Json);

    /// <summary>Tóm tắt một dòng cho state_reason khi không có Worker nào đủ điều kiện.</summary>
    public string Summary() => Candidates.Count == 0
        ? "no workers are enrolled"
        : string.Join("; ", Candidates.Select(c => $"{c.WorkerId}: {c.Reason}"));
}

/// <summary>
/// Chọn Worker theo luật tất định (ADR-007 D7). Chỉ đọc: không gửi gì tới Worker.
/// Lọc: Active, đang online, có action@version, khớp workerId hoặc context nếu bước khai báo.
/// Xếp hạng: ít execution đang chạy (Queued..ReconciliationRequired) nhất, rồi workerId theo ordinal.
/// </summary>
public sealed class WorkerSelector
{
    private static readonly ExecutionState[] Busy =
    {
        ExecutionState.Queued, ExecutionState.Dispatched, ExecutionState.DispatchUncertain, ExecutionState.Accepted,
        ExecutionState.Running, ExecutionState.CancelRequested, ExecutionState.ReconciliationRequired,
    };

    private readonly WorkerStore _workers;
    private readonly WorkerSessions _sessions;
    private readonly ExecutionStore _executions;

    public WorkerSelector(WorkerStore workers, WorkerSessions sessions, ExecutionStore executions)
    {
        _workers = workers;
        _sessions = sessions;
        _executions = executions;
    }

    public WorkerSelection Select(CatalogAction action, StepWorker? constraint)
    {
        var pinned = string.IsNullOrWhiteSpace(constraint?.WorkerId) ? null : constraint!.WorkerId;
        var context = string.IsNullOrWhiteSpace(constraint?.Context) ? null : constraint!.Context;

        var all = _workers.List(200).OrderBy(w => w.Id, StringComparer.Ordinal).ToList();
        var candidates = new List<WorkerCandidate>();
        foreach (var w in all)
        {
            var inFlight = w.Status == WorkerStatus.Active ? _executions.ListByStates(w.Id, Busy).Count : 0;
            string? reject =
                pinned is not null && w.Id != pinned ? "not the pinned worker"
                : w.Status != WorkerStatus.Active ? "revoked"
                : context is not null && !w.Context.Equals(context, StringComparison.OrdinalIgnoreCase) ? $"context is {w.Context.ToLowerInvariant()}"
                : !WorkerStore.Provides(w.CapabilitiesJson, action.ActionId, action.Version) ? $"does not provide {action.Key}"
                : !_sessions.IsOnline(w.Id) ? "offline"
                : null;
            candidates.Add(new WorkerCandidate(w.Id, w.Context, reject is null, reject ?? "eligible", inFlight));
        }
        if (pinned is not null && all.All(w => w.Id != pinned))
            candidates.Insert(0, new WorkerCandidate(pinned, null, false, "pinned worker not found", 0));
        // Worker không liên quan tới ghim thì không cần hiện, để lý do dễ đọc.
        if (pinned is not null) candidates.RemoveAll(c => c.Reason == "not the pinned worker");

        var pick = candidates.Where(c => c.Eligible)
            .OrderBy(c => c.InFlight).ThenBy(c => c.WorkerId, StringComparer.Ordinal)
            .FirstOrDefault();
        if (pick is not null)
        {
            var i = candidates.IndexOf(pick);
            candidates[i] = pick with { Reason = $"picked: online, provides {action.Key}" +
                                                 (context is not null ? ", context matches" : "") +
                                                 (pinned is not null ? ", pinned" : $", {pick.InFlight} job(s) in flight") };
        }
        return new WorkerSelection(pick?.WorkerId, candidates);
    }
}
