using System.Text;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Persistence;
using S = ToolBox.ControlPlane.Execution.ExecutionState;

namespace ToolBox.ControlPlane.Tests;

public class ExecutionStoreTests : IDisposable
{
    private readonly TestEnv _env = new();
    private ExecutionStore X => _env.Executions;
    public void Dispose() => _env.Dispose();

    [Fact]
    public void Create_stores_requested_then_moves_to_decided_state_via_transition()
    {
        var (e, created) = X.Create(TestEnv.NewExec(), S.Queued, "allowed");
        Assert.True(created);
        Assert.Equal(S.Queued, e.State);
        Assert.Equal("allowed", e.StateReason);
        Assert.Equal("g1-1", e.PolicyVersion);
        var audit = _env.Audit.List();
        Assert.Contains(audit, a => a.Action == "create" && a.Target == e.Id);
        Assert.Contains(audit, a => a.Action == "transition" && a.Target == e.Id);
    }

    [Fact]
    public void Create_with_a_state_unreachable_from_Requested_throws()
    {
        Assert.Throws<InvalidOperationException>(() => X.Create(TestEnv.NewExec(), S.Succeeded, "x"));
    }

    [Fact]
    public void Denied_execution_is_stored_as_terminal()
    {
        var (e, _) = X.Create(TestEnv.NewExec(), S.Denied, "agent may not request Modify");
        Assert.Equal(S.Denied, e.State);
        Assert.NotNull(e.EndedAt);
        Assert.False(X.TryTransition(e.Id, new[] { S.Denied }, S.Queued, "retry", "x"));
    }

    // ---- idempotency ----

    [Fact]
    public void Same_principal_and_idempotency_key_returns_existing_execution()
    {
        var a = X.Create(TestEnv.NewExec(key: "k1"), S.Queued, "ok");
        var b = X.Create(TestEnv.NewExec(key: "k1"), S.Queued, "ok");
        Assert.True(a.Created);
        Assert.False(b.Created);
        Assert.Equal(a.Execution.Id, b.Execution.Id);
        Assert.Single(X.List());
    }

    [Fact]
    public void Idempotency_key_is_scoped_per_principal_and_null_keys_never_collide()
    {
        var a = X.Create(TestEnv.NewExec(by: "local-user", key: "k1"), S.Queued, "ok");
        var b = X.Create(TestEnv.NewExec(by: "local-agent", key: "k1"), S.Queued, "ok");
        var c = X.Create(TestEnv.NewExec(), S.Queued, "ok");
        var d = X.Create(TestEnv.NewExec(), S.Queued, "ok");
        Assert.NotEqual(a.Execution.Id, b.Execution.Id);
        Assert.NotEqual(c.Execution.Id, d.Execution.Id);
        Assert.True(b.Created && c.Created && d.Created);
    }

    [Fact]
    public void Parallel_creates_with_same_key_yield_one_execution()
    {
        var ids = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 8, _ => ids.Add(X.Create(TestEnv.NewExec(key: "race"), S.Queued, "ok").Execution.Id));
        Assert.Single(ids.Distinct());
        Assert.Single(X.List());
    }

    // ---- TryTransition ----

    [Fact]
    public void Valid_transition_updates_state_and_audits()
    {
        var e = _env.Queued();
        Assert.True(X.TryTransition(e.Id, new[] { S.Queued }, S.Dispatched, "dispatch", "dispatcher"));
        var got = X.Get(e.Id)!;
        Assert.Equal(S.Dispatched, got.State);
        Assert.Equal("dispatch", got.StateReason);
        Assert.Equal(_env.Clock.UnixMs, got.DispatchedAt);
        Assert.Contains(_env.Audit.List(), a => a.Action == "transition" && a.Principal == "dispatcher" && a.Target == e.Id);
    }

    [Fact]
    public void Wrong_expected_state_changes_nothing_and_audits_invalid_transition()
    {
        var e = _env.Queued();
        Assert.False(X.TryTransition(e.Id, new[] { S.Running }, S.Succeeded, "x", "bad-actor"));
        Assert.Equal(S.Queued, X.Get(e.Id)!.State);
        Assert.Contains(_env.Audit.List(), a => a.Action == "invalid_transition" && a.Target == e.Id && a.Principal == "bad-actor");
    }

    [Fact]
    public void Transition_not_in_the_table_is_rejected_even_if_state_matches()
    {
        var e = _env.Queued();
        Assert.False(X.TryTransition(e.Id, new[] { S.Queued }, S.Succeeded, "skip", "x"));
        Assert.Equal(S.Queued, X.Get(e.Id)!.State);
    }

    [Fact]
    public void Unknown_execution_id_returns_false()
    {
        Assert.False(X.TryTransition("nope", new[] { S.Queued }, S.Dispatched, "x", "x"));
    }

    [Fact]
    public void Mixed_from_list_only_matches_states_valid_for_the_target()
    {
        var e = _env.Queued();
        _env.Advance(e.Id, S.Dispatched);
        // Dispatched -> Accepted hợp lệ; Queued -> Accepted không hợp lệ nên bị lọc khỏi WHERE.
        Assert.True(X.TryTransition(e.Id, new[] { S.Queued, S.Dispatched }, S.Accepted, "ack", "w"));
        Assert.Equal(S.Accepted, X.Get(e.Id)!.State);
    }

    [Fact]
    public void Terminal_execution_never_moves_again()
    {
        var e = _env.Queued();
        _env.Advance(e.Id, S.Dispatched, S.Running, S.Succeeded);
        foreach (var to in Enum.GetValues<S>())
            Assert.False(X.TryTransition(e.Id, Enum.GetValues<S>(), to, "x", "x"), $"Succeeded -> {to}");
        Assert.Equal(S.Succeeded, X.Get(e.Id)!.State);
    }

    [Fact]
    public void Parallel_competing_transitions_have_exactly_one_winner()
    {
        var e = _env.Queued();
        var wins = 0;
        Parallel.For(0, 24, _ =>
        {
            if (X.TryTransition(e.Id, new[] { S.Queued }, S.Dispatched, "race", "p")) Interlocked.Increment(ref wins);
        });
        Assert.Equal(1, wins);
        Assert.Equal(S.Dispatched, X.Get(e.Id)!.State);
        Assert.Equal(23, _env.Audit.List(200).Count(a => a.Action == "invalid_transition" && a.Target == e.Id));
    }

    [Fact]
    public void Cancel_versus_dispatch_race_final_state_matches_the_single_winner()
    {
        for (var round = 0; round < 10; round++)
        {
            var e = _env.Queued();
            bool dispatched = false, cancelled = false;
            Parallel.Invoke(
                () => dispatched = X.TryTransition(e.Id, new[] { S.Queued }, S.Dispatched, "d", "dispatcher"),
                () => cancelled = X.TryTransition(e.Id, new[] { S.Queued, S.AwaitingApproval }, S.Cancelled, "c", "user"));
            Assert.True(dispatched ^ cancelled);
            Assert.Equal(dispatched ? S.Dispatched : S.Cancelled, X.Get(e.Id)!.State);
        }
    }

    [Fact]
    public void Transition_writes_side_fields_and_terminal_sets_ended_at()
    {
        var e = _env.Queued();
        _env.Advance(e.Id, S.Dispatched);
        Assert.True(X.TryTransition(e.Id, new[] { S.Dispatched }, S.Running, "started", "w",
            new TransitionFields { Pid = 4242, StartedAt = 1000 }));
        _env.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(X.TryTransition(e.Id, new[] { S.Running }, S.Succeeded, "done", "w",
            new TransitionFields { ExitCode = 0, StdoutBytes = 10, StderrBytes = 2, Truncated = true, OutputIncomplete = false, LastSeq = 9 }));
        var got = X.Get(e.Id)!;
        Assert.Equal(4242, got.Pid);
        Assert.Equal(1000, got.StartedAt);
        Assert.Equal(0, got.ExitCode);
        Assert.Equal(10, got.StdoutBytes);
        Assert.Equal(2, got.StderrBytes);
        Assert.True(got.Truncated);
        Assert.False(got.OutputIncomplete);
        Assert.Equal(9, got.LastSeq);
        Assert.Equal(_env.Clock.UnixMs, got.EndedAt);
    }

    [Fact]
    public void Approval_records_approver()
    {
        var (e, _) = X.Create(TestEnv.NewExec(), S.AwaitingApproval, "requires approval");
        Assert.True(X.TryTransition(e.Id, new[] { S.AwaitingApproval }, S.Queued, "approved", "local-user",
            new TransitionFields { ApprovedBy = "local-user" }));
        Assert.Equal("local-user", X.Get(e.Id)!.ApprovedBy);
    }

    // ---- reconcile / Queued* trong store ----

    [Fact]
    public void Entering_ReconciliationRequired_records_previous_state()
    {
        var e = _env.Queued();
        _env.Advance(e.Id, S.Dispatched, S.Running, S.ReconciliationRequired);
        var got = X.Get(e.Id)!;
        Assert.Equal(S.ReconciliationRequired, got.State);
        Assert.Equal(S.Running, got.ReconcileFrom);
    }

    [Fact]
    public void Queued_star_from_ReconciliationRequired_allowed_only_when_it_came_from_Dispatched()
    {
        var ok = _env.Queued();
        _env.Advance(ok.Id, S.Dispatched, S.ReconciliationRequired);
        Assert.True(X.TryTransition(ok.Id, new[] { S.ReconciliationRequired }, S.Queued, "never ran", "reconciler"));
        Assert.Equal(S.Queued, X.Get(ok.Id)!.State);

        var bad = _env.Queued();
        _env.Advance(bad.Id, S.Dispatched, S.Running, S.ReconciliationRequired);
        Assert.False(X.TryTransition(bad.Id, new[] { S.ReconciliationRequired }, S.Queued, "rerun?", "reconciler"));
        Assert.Equal(S.ReconciliationRequired, X.Get(bad.Id)!.State);
        Assert.Contains(_env.Audit.List(), a => a.Action == "invalid_transition" && a.Target == bad.Id);
    }

    [Fact]
    public void Queued_star_from_DispatchUncertain_is_allowed()
    {
        var e = _env.Queued();
        _env.Advance(e.Id, S.Dispatched, S.DispatchUncertain);
        Assert.True(X.TryTransition(e.Id, new[] { S.DispatchUncertain }, S.Queued, "known=false", "reconciler"));
    }

    [Fact]
    public void Queued_star_after_uncertain_then_reconciliation_still_allowed()
    {
        var e = _env.Queued();
        _env.Advance(e.Id, S.Dispatched, S.DispatchUncertain, S.ReconciliationRequired);
        Assert.Equal(S.DispatchUncertain, X.Get(e.Id)!.ReconcileFrom);
        Assert.True(X.TryTransition(e.Id, new[] { S.ReconciliationRequired }, S.Queued, "known=false", "reconciler"));
    }

    [Fact]
    public void ResolveUnknown_requeues_dispatched_jobs_but_sends_started_jobs_to_manual_review()
    {
        var dispatched = _env.Queued();
        _env.Advance(dispatched.Id, S.Dispatched, S.DispatchUncertain);
        Assert.Equal(S.Queued, X.ResolveUnknown(dispatched.Id, "reconciler"));
        Assert.Equal(S.Queued, X.Get(dispatched.Id)!.State);

        var viaRecon = _env.Queued();
        _env.Advance(viaRecon.Id, S.Dispatched, S.ReconciliationRequired);
        Assert.Equal(S.Queued, X.ResolveUnknown(viaRecon.Id, "reconciler"));

        var directDispatched = _env.Queued();
        _env.Advance(directDispatched.Id, S.Dispatched);
        Assert.Equal(S.Queued, X.ResolveUnknown(directDispatched.Id, "reconciler"));

        var running = _env.Queued();
        _env.Advance(running.Id, S.Dispatched, S.Running, S.ReconciliationRequired);
        Assert.Equal(S.ManualReview, X.ResolveUnknown(running.Id, "reconciler"));
        Assert.Equal(S.ManualReview, X.Get(running.Id)!.State);

        var runningDirect = _env.Queued();
        _env.Advance(runningDirect.Id, S.Dispatched, S.Accepted, S.Running);
        Assert.Equal(S.ManualReview, X.ResolveUnknown(runningDirect.Id, "reconciler"));
    }

    [Fact]
    public void ResolveUnknown_ignores_terminal_and_queued_executions()
    {
        var done = _env.Queued();
        _env.Advance(done.Id, S.Dispatched, S.Running, S.Succeeded);
        Assert.Null(X.ResolveUnknown(done.Id, "r"));
        Assert.Null(X.ResolveUnknown(_env.Queued().Id, "r"));
        Assert.Null(X.ResolveUnknown("missing", "r"));
    }

    [Fact]
    public void MarkInFlight_for_one_worker_only_touches_that_workers_in_flight_jobs()
    {
        var a1 = _env.Queued("w1"); _env.Advance(a1.Id, S.Dispatched, S.Running);
        var a2 = _env.Queued("w1"); _env.Advance(a2.Id, S.Dispatched, S.Accepted, S.CancelRequested);
        var a3 = _env.Queued("w1"); // vẫn Queued
        var a4 = _env.Queued("w1"); _env.Advance(a4.Id, S.Dispatched, S.Running, S.Succeeded);
        var b1 = _env.Queued("w2"); _env.Advance(b1.Id, S.Dispatched, S.Running);

        var moved = X.MarkInFlightForReconciliation("w1", "session lost", "control-plane");

        Assert.Equal(2, moved);
        Assert.Equal(S.ReconciliationRequired, X.Get(a1.Id)!.State);
        Assert.Equal(S.Running, X.Get(a1.Id)!.ReconcileFrom);
        Assert.Equal(S.CancelRequested, X.Get(a2.Id)!.ReconcileFrom);
        Assert.Equal(S.Queued, X.Get(a3.Id)!.State);
        Assert.Equal(S.Succeeded, X.Get(a4.Id)!.State);
        Assert.Equal(S.Running, X.Get(b1.Id)!.State);
    }

    [Fact]
    public void MarkInFlight_for_all_workers_models_control_plane_restart()
    {
        var a = _env.Queued("w1"); _env.Advance(a.Id, S.Dispatched);
        var b = _env.Queued("w2"); _env.Advance(b.Id, S.Dispatched, S.DispatchUncertain);
        var c = _env.Queued("w2"); _env.Advance(c.Id, S.Dispatched, S.Running);
        var q = _env.Queued("w2");

        Assert.Equal(3, X.MarkInFlightForReconciliation(null, "control plane restarted", "control-plane"));
        foreach (var id in new[] { a.Id, b.Id, c.Id })
        {
            Assert.Equal(S.ReconciliationRequired, X.Get(id)!.State);
            Assert.Equal("control plane restarted", X.Get(id)!.StateReason);
        }
        Assert.Equal(S.Queued, X.Get(q.Id)!.State);
        // Chạy lại lần hai không còn gì để chuyển (ReconciliationRequired không tự đổi).
        Assert.Equal(0, X.MarkInFlightForReconciliation(null, "again", "control-plane"));
    }

    // ---- list ----

    [Fact]
    public void List_filters_by_worker_and_state_and_returns_newest_first()
    {
        var e1 = _env.Queued("w1");
        _env.Clock.Advance(TimeSpan.FromSeconds(1));
        var e2 = _env.Queued("w1");
        _env.Clock.Advance(TimeSpan.FromSeconds(1));
        var e3 = _env.Queued("w2");
        _env.Advance(e3.Id, S.Dispatched);

        Assert.Equal(new[] { e3.Id, e2.Id, e1.Id }, X.List().Select(e => e.Id).ToArray());
        Assert.Equal(new[] { e2.Id, e1.Id }, X.List(workerId: "w1").Select(e => e.Id).ToArray());
        Assert.Equal(new[] { e3.Id }, X.List(state: S.Dispatched).Select(e => e.Id).ToArray());
        Assert.Single(X.List(limit: 1));
    }

    [Fact]
    public void Limit_is_clamped_to_200_and_zero_falls_back()
    {
        Assert.Equal(200, SqliteDatabase.ClampLimit(100000));
        Assert.Equal(50, SqliteDatabase.ClampLimit(0));
        Assert.Equal(50, SqliteDatabase.ClampLimit(-5));
        Assert.Equal(7, SqliteDatabase.ClampLimit(7));
    }

    [Fact]
    public void Sql_injection_in_filter_is_treated_as_data()
    {
        _env.Queued("w1");
        Assert.Empty(X.List(workerId: "w1' OR '1'='1"));
        Assert.Single(X.List());
    }

    // ---- events ----

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void Duplicate_event_seq_is_dropped_and_not_double_counted()
    {
        var e = _env.Queued();
        Assert.True(X.AppendEvent(e.Id, 1, "STDOUT", 10, B("hello")));
        Assert.False(X.AppendEvent(e.Id, 1, "STDOUT", 10, B("hello")));
        Assert.True(X.AppendEvent(e.Id, 2, "STDERR", 11, B("oops")));
        var got = X.Get(e.Id)!;
        Assert.Equal(5, got.StdoutBytes);
        Assert.Equal(4, got.StderrBytes);
        Assert.Equal(2, got.LastSeq);
        Assert.Equal(2, X.ListEvents(e.Id).Count);
    }

    [Fact]
    public void Last_seq_is_the_maximum_even_when_events_arrive_out_of_order()
    {
        var e = _env.Queued();
        X.AppendEvent(e.Id, 3, "STDOUT", 1, B("c"));
        X.AppendEvent(e.Id, 1, "STDOUT", 1, B("a"));
        Assert.Equal(3, X.Get(e.Id)!.LastSeq);
        Assert.Equal(new long[] { 1, 3 }, X.ListEvents(e.Id).Select(v => v.Seq).ToArray());
    }

    [Fact]
    public void ListEvents_honours_afterSeq_and_limit()
    {
        var e = _env.Queued();
        for (var i = 1; i <= 10; i++) X.AppendEvent(e.Id, i, "STDOUT", i, B("x"));
        Assert.Equal(new long[] { 6, 7, 8, 9, 10 }, X.ListEvents(e.Id, afterSeq: 5).Select(v => v.Seq).ToArray());
        Assert.Equal(3, X.ListEvents(e.Id, afterSeq: 0, limit: 3).Count);
    }

    [Fact]
    public void Tail_returns_last_bytes_of_the_requested_channel_only()
    {
        var e = _env.Queued();
        X.AppendEvent(e.Id, 1, "STDOUT", 1, B("hello "));
        X.AppendEvent(e.Id, 2, "STDOUT", 2, B("world"));
        X.AppendEvent(e.Id, 3, "STDERR", 3, B("err"));
        Assert.Equal("hello world", X.Tail(e.Id, "STDOUT"));
        Assert.Equal("world", X.Tail(e.Id, "STDOUT", 5));
        Assert.Equal("err", X.Tail(e.Id, "STDERR"));
        Assert.Equal("", X.Tail(e.Id, "WARNING"));
    }

    [Fact]
    public void Tail_is_capped_at_16KB_and_survives_invalid_utf8()
    {
        var e = _env.Queued();
        for (var i = 1; i <= 40; i++) X.AppendEvent(e.Id, i, "STDOUT", i, new string('a', 1000).Select(c => (byte)c).ToArray());
        X.AppendEvent(e.Id, 41, "STDOUT", 41, new byte[] { 0xff, 0xfe, (byte)'z' });
        var tail = X.Tail(e.Id, "STDOUT", 1_000_000);
        Assert.True(Encoding.UTF8.GetByteCount(tail) <= ExecutionStore.TailMaxBytes + 8);
        Assert.EndsWith("z", tail);
    }

    [Fact]
    public void KindName_matches_stored_kinds()
    {
        Assert.Equal("STDOUT", ExecutionStore.KindName(ToolBox.Contracts.Worker.V1.EventKind.Stdout));
        Assert.Equal("STARTED", ExecutionStore.KindName(ToolBox.Contracts.Worker.V1.EventKind.Started));
    }

    // ---- persistence ----

    [Fact]
    public void History_survives_reopening_the_same_data_dir()
    {
        var e = _env.Queued();
        _env.Advance(e.Id, S.Dispatched, S.Running);
        _env.Executions.AppendEvent(e.Id, 1, "STDOUT", 1, B("tick 1"));

        var db2 = new SqliteDatabase(_env.Options);
        var store2 = new ExecutionStore(db2, new AuditStore(db2, _env.Clock), _env.Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ExecutionStore>.Instance);
        var got = store2.Get(e.Id)!;
        Assert.Equal(S.Running, got.State);
        Assert.Single(store2.ListEvents(e.Id));
        Assert.Equal(1, store2.MarkInFlightForReconciliation(null, "control plane restarted", "control-plane"));
        Assert.Equal(S.ReconciliationRequired, store2.Get(e.Id)!.State);
    }
}
