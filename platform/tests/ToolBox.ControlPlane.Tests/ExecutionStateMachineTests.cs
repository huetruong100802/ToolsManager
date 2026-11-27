using ToolBox.ControlPlane.Execution;
using S = ToolBox.ControlPlane.Execution.ExecutionState;

namespace ToolBox.ControlPlane.Tests;

public class ExecutionStateMachineTests
{
    // Bản sao độc lập của bảng plan §5.6 (không dùng lại bảng trong code).
    private static readonly Dictionary<S, S[]> Expected = new()
    {
        [S.Requested] = new[] { S.Denied, S.AwaitingApproval, S.Queued },
        [S.AwaitingApproval] = new[] { S.Queued, S.Denied, S.Expired, S.Cancelled },
        [S.Queued] = new[] { S.Dispatched, S.Expired, S.Cancelled },
        [S.Dispatched] = new[] { S.Accepted, S.Rejected, S.Running, S.DispatchUncertain, S.ReconciliationRequired, S.Failed },
        [S.DispatchUncertain] = new[] { S.Queued, S.Accepted, S.Running, S.ReconciliationRequired, S.Succeeded, S.Failed, S.TimedOut, S.Cancelled, S.ManualReview },
        [S.Accepted] = new[] { S.Running, S.Failed, S.CancelRequested, S.ReconciliationRequired },
        [S.Running] = new[] { S.Succeeded, S.Failed, S.TimedOut, S.CancelRequested, S.ReconciliationRequired },
        [S.CancelRequested] = new[] { S.Cancelled, S.Succeeded, S.Failed, S.TimedOut, S.ReconciliationRequired },
        [S.ReconciliationRequired] = new[] { S.Queued, S.Accepted, S.Running, S.CancelRequested, S.Succeeded, S.Failed, S.TimedOut, S.Cancelled, S.ManualReview },
    };

    private static readonly S[] TerminalStates =
        { S.Denied, S.Expired, S.Rejected, S.Succeeded, S.Failed, S.TimedOut, S.Cancelled, S.ManualReview };

    [Fact]
    public void Enum_has_17_states()
    {
        Assert.Equal(17, Enum.GetValues<S>().Length);
    }

    [Fact]
    public void Every_pair_matches_the_plan_table()
    {
        foreach (var from in Enum.GetValues<S>())
            foreach (var to in Enum.GetValues<S>())
            {
                var expected = Expected.TryGetValue(from, out var set) && set.Contains(to);
                Assert.True(expected == ExecutionStateMachine.CanTransition(from, to), $"{from} -> {to}: expected {expected}");
            }
    }

    [Fact]
    public void Every_valid_pair_is_allowed()
    {
        var count = 0;
        foreach (var (from, tos) in Expected)
            foreach (var to in tos) { Assert.True(ExecutionStateMachine.CanTransition(from, to)); count++; }
        Assert.True(count > 40);
    }

    [Theory]
    [InlineData(S.Requested, S.Running)]
    [InlineData(S.Requested, S.Succeeded)]
    [InlineData(S.Queued, S.Running)]
    [InlineData(S.Queued, S.Succeeded)]
    [InlineData(S.Queued, S.Accepted)]
    [InlineData(S.AwaitingApproval, S.Dispatched)]
    [InlineData(S.Dispatched, S.Queued)]
    [InlineData(S.Dispatched, S.Succeeded)]
    [InlineData(S.Dispatched, S.Cancelled)]
    [InlineData(S.Accepted, S.Succeeded)]
    [InlineData(S.Accepted, S.Queued)]
    [InlineData(S.Running, S.Queued)]
    [InlineData(S.Running, S.Cancelled)]
    [InlineData(S.Running, S.Accepted)]
    [InlineData(S.Running, S.ManualReview)]
    [InlineData(S.CancelRequested, S.Running)]
    [InlineData(S.CancelRequested, S.Queued)]
    [InlineData(S.DispatchUncertain, S.Dispatched)]
    [InlineData(S.ReconciliationRequired, S.Dispatched)]
    [InlineData(S.ReconciliationRequired, S.DispatchUncertain)]
    public void Invalid_pairs_are_blocked(S from, S to)
    {
        Assert.False(ExecutionStateMachine.CanTransition(from, to));
    }

    [Fact]
    public void Terminal_states_are_exactly_the_eight_and_have_no_exit()
    {
        foreach (var s in Enum.GetValues<S>())
            Assert.Equal(TerminalStates.Contains(s), ExecutionStateMachine.IsTerminal(s));
        foreach (var t in TerminalStates)
        {
            Assert.Empty(ExecutionStateMachine.NextStates(t));
            foreach (var to in Enum.GetValues<S>())
                Assert.False(ExecutionStateMachine.CanTransition(t, to), $"{t} -> {to}");
        }
    }

    [Theory]
    [InlineData(S.Dispatched, true)]
    [InlineData(S.DispatchUncertain, true)]
    [InlineData(S.Accepted, true)]
    [InlineData(S.Running, true)]
    [InlineData(S.CancelRequested, true)]
    [InlineData(S.ReconciliationRequired, true)]
    [InlineData(S.Queued, false)]
    [InlineData(S.AwaitingApproval, false)]
    [InlineData(S.Succeeded, false)]
    public void InFlight_covers_dispatched_onwards_non_terminal(S s, bool expected)
    {
        Assert.Equal(expected, ExecutionStateMachine.IsInFlight(s));
    }

    // ---- Queued* ----

    [Theory]
    [InlineData(S.DispatchUncertain, null, true)]
    [InlineData(S.Dispatched, null, true)]
    [InlineData(S.ReconciliationRequired, S.Dispatched, true)]
    [InlineData(S.ReconciliationRequired, S.DispatchUncertain, true)]
    [InlineData(S.ReconciliationRequired, S.Accepted, false)]
    [InlineData(S.ReconciliationRequired, S.Running, false)]
    [InlineData(S.ReconciliationRequired, S.CancelRequested, false)]
    [InlineData(S.ReconciliationRequired, null, false)]
    [InlineData(S.Running, S.Dispatched, false)]
    [InlineData(S.Accepted, null, false)]
    public void Queued_star_rule(S current, S? reconcileFrom, bool expected)
    {
        Assert.Equal(expected, ExecutionStateMachine.CanReturnToQueued(current, reconcileFrom));
    }

    [Theory]
    [InlineData(S.DispatchUncertain, null, S.Queued)]
    [InlineData(S.ReconciliationRequired, S.Dispatched, S.Queued)]
    [InlineData(S.ReconciliationRequired, S.Running, S.ManualReview)]
    [InlineData(S.ReconciliationRequired, S.Accepted, S.ManualReview)]
    [InlineData(S.Running, null, S.ManualReview)]
    public void Unknown_job_resolution_never_requeues_a_job_that_may_have_run(S current, S? from, S expected)
    {
        Assert.Equal(expected, ExecutionStateMachine.ResolveUnknownJob(current, from));
    }
}
