namespace ToolBox.ControlPlane.Execution;

/// <summary>17 trạng thái của execution (plan §5.6).</summary>
public enum ExecutionState
{
    Requested, Denied, AwaitingApproval, Queued, Expired, Dispatched, DispatchUncertain, Rejected,
    Accepted, Running, CancelRequested, Succeeded, Failed, TimedOut, Cancelled, ReconciliationRequired, ManualReview,
}

public static class ExecutionStateMachine
{
    private static readonly HashSet<ExecutionState> Terminal = new()
    {
        ExecutionState.Denied, ExecutionState.Expired, ExecutionState.Rejected, ExecutionState.Succeeded,
        ExecutionState.Failed, ExecutionState.TimedOut, ExecutionState.Cancelled, ExecutionState.ManualReview,
    };

    private static readonly Dictionary<ExecutionState, ExecutionState[]> Allowed = new()
    {
        [ExecutionState.Requested] = new[] { ExecutionState.Denied, ExecutionState.AwaitingApproval, ExecutionState.Queued },
        [ExecutionState.AwaitingApproval] = new[] { ExecutionState.Queued, ExecutionState.Denied, ExecutionState.Expired, ExecutionState.Cancelled },
        [ExecutionState.Queued] = new[] { ExecutionState.Dispatched, ExecutionState.Expired, ExecutionState.Cancelled },
        [ExecutionState.Dispatched] = new[]
        {
            ExecutionState.Accepted, ExecutionState.Rejected, ExecutionState.Running, ExecutionState.DispatchUncertain,
            ExecutionState.ReconciliationRequired, ExecutionState.Failed,
        },
        [ExecutionState.DispatchUncertain] = new[]
        {
            ExecutionState.Queued, ExecutionState.Accepted, ExecutionState.Running, ExecutionState.ReconciliationRequired,
            ExecutionState.Succeeded, ExecutionState.Failed, ExecutionState.TimedOut, ExecutionState.Cancelled, ExecutionState.ManualReview,
        },
        [ExecutionState.Accepted] = new[]
        {
            ExecutionState.Running, ExecutionState.Failed, ExecutionState.CancelRequested, ExecutionState.ReconciliationRequired,
        },
        [ExecutionState.Running] = new[]
        {
            ExecutionState.Succeeded, ExecutionState.Failed, ExecutionState.TimedOut, ExecutionState.CancelRequested,
            ExecutionState.ReconciliationRequired,
        },
        [ExecutionState.CancelRequested] = new[]
        {
            ExecutionState.Cancelled, ExecutionState.Succeeded, ExecutionState.Failed, ExecutionState.TimedOut,
            ExecutionState.ReconciliationRequired,
        },
        [ExecutionState.ReconciliationRequired] = new[]
        {
            ExecutionState.Queued, ExecutionState.Accepted, ExecutionState.Running, ExecutionState.CancelRequested,
            ExecutionState.Succeeded, ExecutionState.Failed, ExecutionState.TimedOut, ExecutionState.Cancelled, ExecutionState.ManualReview,
        },
    };

    public static bool IsTerminal(ExecutionState s) => Terminal.Contains(s);

    /// <summary>Kiểm tra theo bảng. Chưa áp dụng quy tắc Queued* (xem <see cref="CanReturnToQueued"/>).</summary>
    public static bool CanTransition(ExecutionState from, ExecutionState to) =>
        Allowed.TryGetValue(from, out var set) && Array.IndexOf(set, to) >= 0;

    public static IReadOnlyList<ExecutionState> NextStates(ExecutionState from) =>
        Allowed.TryGetValue(from, out var set) ? set : Array.Empty<ExecutionState>();

    /// <summary>Execution non-terminal đã giao cho Worker (từ Dispatched trở đi).</summary>
    public static bool IsInFlight(ExecutionState s) => s is
        ExecutionState.Dispatched or ExecutionState.DispatchUncertain or ExecutionState.Accepted
        or ExecutionState.Running or ExecutionState.CancelRequested or ExecutionState.ReconciliationRequired;

    /// <summary>
    /// Quy tắc Queued*: chỉ được quay về Queued khi Worker trả known=false và trạng thái trước đó
    /// (reconcile_from, hoặc chính trạng thái hiện tại) thuộc {Dispatched, DispatchUncertain}.
    /// </summary>
    public static bool CanReturnToQueued(ExecutionState current, ExecutionState? reconcileFrom)
    {
        var previous = current == ExecutionState.ReconciliationRequired ? reconcileFrom : current;
        return previous is ExecutionState.Dispatched or ExecutionState.DispatchUncertain;
    }

    /// <summary>
    /// Kết quả khi Worker trả known=false: Queued nếu job chắc chắn chưa chạy, ngược lại ManualReview
    /// (journal mất). Không bao giờ chạy lại job đã có khả năng đã chạy.
    /// </summary>
    public static ExecutionState ResolveUnknownJob(ExecutionState current, ExecutionState? reconcileFrom) =>
        CanReturnToQueued(current, reconcileFrom) ? ExecutionState.Queued : ExecutionState.ManualReview;
}
