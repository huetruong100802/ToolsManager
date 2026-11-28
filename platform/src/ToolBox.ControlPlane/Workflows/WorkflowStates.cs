using ToolBox.ControlPlane.Execution;

namespace ToolBox.ControlPlane.Workflows;

/// <summary>Trạng thái run (plan G3 §3.3). Suy ra từ trạng thái các bước, không bao giờ tự đặt Succeeded.</summary>
public enum RunState { Pending, Running, Cancelling, Succeeded, Failed, Cancelled, NeedsAttention }

/// <summary>Trạng thái bước. Chi tiết khi đang chạy (Queued, AwaitingApproval, Running…) đọc từ execution của bước.</summary>
public enum StepState { Waiting, Scheduling, Submitted, Succeeded, Failed, Skipped, Cancelled, NeedsAttention }

public static class RunStateMachine
{
    private static readonly Dictionary<RunState, RunState[]> Allowed = new()
    {
        [RunState.Pending] = new[] { RunState.Running, RunState.Cancelling, RunState.Failed },
        [RunState.Running] = new[] { RunState.Succeeded, RunState.Failed, RunState.NeedsAttention, RunState.Cancelling },
        [RunState.Cancelling] = new[] { RunState.Cancelled, RunState.NeedsAttention },
    };

    public static bool IsTerminal(RunState s) => s is RunState.Succeeded or RunState.Failed or RunState.Cancelled or RunState.NeedsAttention;

    public static bool CanTransition(RunState from, RunState to) =>
        Allowed.TryGetValue(from, out var set) && Array.IndexOf(set, to) >= 0;
}

public static class StepStateMachine
{
    private static readonly Dictionary<StepState, StepState[]> Allowed = new()
    {
        [StepState.Waiting] = new[] { StepState.Scheduling, StepState.Skipped, StepState.Cancelled },
        [StepState.Scheduling] = new[] { StepState.Scheduling, StepState.Submitted, StepState.Failed, StepState.Cancelled },
        // Submitted -> Scheduling: retry với attempt mới (chỉ khi process chắc chắn chưa chạy, ADR-007 D4).
        [StepState.Submitted] = new[]
        {
            StepState.Succeeded, StepState.Failed, StepState.Cancelled, StepState.NeedsAttention, StepState.Scheduling,
        },
    };

    public static bool IsTerminal(StepState s) =>
        s is StepState.Succeeded or StepState.Failed or StepState.Skipped or StepState.Cancelled or StepState.NeedsAttention;

    public static bool CanTransition(StepState from, StepState to) =>
        Allowed.TryGetValue(from, out var set) && Array.IndexOf(set, to) >= 0;
}

/// <summary>Kết luận về một bước từ trạng thái execution thật của nó (plan G3 §3.3, ADR-007 D4/D10).</summary>
public enum StepOutcomeKind { StillRunning, Succeeded, Failed, Cancelled, NeedsAttention, NotRun }

public static class StepOutcome
{
    /// <summary>
    /// NotRun = process chắc chắn chưa chạy (Rejected, Expired) nên được phép retry nếu còn lượt.
    /// Failed/TimedOut/Denied là kết quả thật, không retry. ManualReview = không biết process đã chạy chưa.
    /// </summary>
    public static StepOutcomeKind From(ExecutionState s) => s switch
    {
        ExecutionState.Succeeded => StepOutcomeKind.Succeeded,
        ExecutionState.Failed or ExecutionState.TimedOut or ExecutionState.Denied => StepOutcomeKind.Failed,
        ExecutionState.Rejected or ExecutionState.Expired => StepOutcomeKind.NotRun,
        ExecutionState.Cancelled => StepOutcomeKind.Cancelled,
        ExecutionState.ManualReview => StepOutcomeKind.NeedsAttention,
        _ => StepOutcomeKind.StillRunning,
    };
}
