using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Grpc.Core;
using Microsoft.Data.Sqlite;
using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Execution;

namespace ToolBox.ControlPlane.Tests.Integration;

/// <summary>Integration P5 (plan §8): Control Plane thật + Worker giả qua gRPC.</summary>
public class ExecutionFlowTests
{
    private static async Task<(CpHost Host, string WorkerId, string Credential, FakeWorker Worker)> StartAsync(bool devTools = true)
    {
        var host = new CpHost(devTools: devTools);
        var (id, cred) = await host.EnrollWorkerAsync();
        var worker = await FakeWorker.ConnectAsync(host, cred);
        await host.WaitWorkerAsync(id, online: true, withCapabilities: true);
        return (host, id, cred, worker);
    }

    private static string IdOf(JsonObject body) => body["id"]!.GetValue<string>();

    // ---- enrollment / gateway ----

    [Fact]
    public async Task Enrollment_claim_returns_credential_once()
    {
        using var host = new CpHost();
        var tokenResp = await host.Human.PostAsJsonAsync("/api/v1/enrollment-tokens", new { ttlMinutes = 5, maxUses = 1 });
        var token = (await tokenResp.Content.ReadFromJsonAsync<JsonObject>())!["token"]!.GetValue<string>();
        var grpc = host.GrpcClient();
        var enroll = await grpc.EnrollAsync(new EnrollRequest
        {
            EnrollmentToken = token, HostId = "h", Hostname = "H", Context = WorkerContext.Background,
        });
        var poll = new PollEnrollmentRequest { EnrollmentId = enroll.EnrollmentId, PollSecret = enroll.PollSecret };
        Assert.Equal(EnrollmentStatus.Pending, (await grpc.PollEnrollmentAsync(poll)).Status);

        await host.PostAsync(host.Human, $"/api/v1/enrollments/{enroll.EnrollmentId}/approve");
        var first = await grpc.PollEnrollmentAsync(poll);
        Assert.Equal(EnrollmentStatus.Approved, first.Status);
        Assert.False(string.IsNullOrEmpty(first.Credential));
        var second = await grpc.PollEnrollmentAsync(poll);
        Assert.Equal(EnrollmentStatus.Claimed, second.Status);
        Assert.True(string.IsNullOrEmpty(second.Credential));

        // Token maxUses=1 đã dùng hết: enroll lần hai bị chặn.
        var ex = await Assert.ThrowsAsync<RpcException>(async () => await grpc.EnrollAsync(new EnrollRequest
        {
            EnrollmentToken = token, HostId = "h2", Hostname = "H2", Context = WorkerContext.Background,
        }));
        Assert.Equal(StatusCode.PermissionDenied, ex.StatusCode);
    }

    [Fact]
    public async Task Connect_without_or_with_wrong_credential_is_unauthenticated()
    {
        using var host = new CpHost();
        var ex = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var w = await FakeWorker.ConnectAsync(host, "not-a-credential");
        });
        Assert.True(ex is RpcException { StatusCode: StatusCode.Unauthenticated } || ex is TimeoutException, ex.ToString());
    }

    [Fact]
    public async Task Hello_with_wrong_major_is_refused()
    {
        using var host = new CpHost();
        var (_, cred) = await host.EnrollWorkerAsync();
        await using var w = await FakeWorker.ConnectAsync(host, cred, sendCapabilities: false, major: 99);
        Assert.False(w.HelloAck.HelloAck.Accepted);
    }

    [Fact]
    public async Task Capabilities_are_saved_and_missing_action_is_409()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        await using var _w = worker;

        var (status, body) = await host.SubmitAsync(host.Human, id, "probe.identity", version: 2);
        Assert.Equal(409, status);
        Assert.Contains("not provided", body["detail"]!.GetValue<string>());
        // 409 không lưu execution (chỉ audit).
        var list = await host.Human.GetFromJsonAsync<JsonArray>("/api/v1/executions");
        Assert.Empty(list!);
    }

    // ---- happy path ----

    [Fact]
    public async Task Request_dispatch_events_and_result_reach_Succeeded_and_duplicate_events_are_dropped()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        await using var _w = worker;

        var (status, body) = await host.SubmitAsync(host.Human, id, "probe.identity");
        Assert.Equal(202, status);
        var execId = IdOf(body);

        var dispatch = await worker.ExpectDispatchAsync(execId);
        Assert.Equal("probe.identity", dispatch.Dispatch.ActionId);
        Assert.Equal(execId, dispatch.Dispatch.CorrelationId);
        await host.WaitStateAsync(execId, "Dispatched");

        await worker.AcceptAsync(execId);
        await host.WaitStateAsync(execId, "Accepted");
        await worker.StartedAsync(execId, 1, pid: 777);
        await host.WaitStateAsync(execId, "Running");
        await worker.StdoutAsync(execId, 2, "hello\n");
        await worker.StdoutAsync(execId, 2, "hello\n"); // trùng seq: bị bỏ
        await worker.ResultAsync(execId, JobState.Succeeded, 0, lastSeq: 2);
        await host.WaitStateAsync(execId, "Succeeded");

        var e = await host.GetJsonAsync(host.Human, $"/api/v1/executions/{execId}");
        Assert.Equal(0, e["exitCode"]!.GetValue<int>());
        Assert.Equal(777, e["pid"]!.GetValue<int>());
        Assert.Equal("hello\n", e["stdoutTail"]!.GetValue<string>());
        var events = await host.Human.GetFromJsonAsync<JsonArray>($"/api/v1/executions/{execId}/events");
        Assert.Equal(2, events!.Count); // STARTED seq1 + STDOUT seq2 (một lần)
    }

    [Fact]
    public async Task Idempotency_key_returns_existing_execution_with_200()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        await using var _w = worker;

        var (s1, b1) = await host.SubmitAsync(host.Human, id, "probe.identity", idempotencyKey: "k-1");
        var (s2, b2) = await host.SubmitAsync(host.Human, id, "probe.identity", idempotencyKey: "k-1");
        Assert.Equal(202, s1);
        Assert.Equal(200, s2);
        Assert.Equal(IdOf(b1), IdOf(b2));
    }

    // ---- expiry / dispatch uncertain / reconcile ----

    [Fact]
    public async Task Queued_execution_expires_when_worker_is_offline()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        worker.Kill();
        await host.WaitWorkerAsync(id, online: false);

        var (status, body) = await host.SubmitAsync(host.Human, id, "probe.identity", expiresInSeconds: 1);
        Assert.Equal(202, status);
        await host.WaitStateAsync(IdOf(body), "Expired", timeoutMs: 6000);
    }

    [Fact]
    public async Task Dispatch_uncertain_then_unknown_at_worker_requeues_and_redispatches()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        await using var _w = worker;

        var (_, body) = await host.SubmitAsync(host.Human, id, "probe.identity");
        var execId = IdOf(body);
        await worker.ExpectDispatchAsync(execId);           // Worker "không nhận được" gì thêm: không accept/reject
        await host.WaitStateAsync(execId, "DispatchUncertain", timeoutMs: 6000);

        var reconcile = await worker.ExpectReconcileAsync(r => r.Jobs.Any(j => j.JobId == execId));
        Assert.Contains(reconcile.Reconcile.Jobs, j => j.JobId == execId);
        await worker.ReconcileAsync((execId, false, JobState.Unspecified)); // chưa từng thấy job → chắc chắn chưa chạy

        await worker.ExpectDispatchAsync(execId);           // Queued → Dispatched lần hai
    }

    [Fact]
    public async Task Session_lost_while_running_reconciles_known_job_to_Succeeded()
    {
        var (host, id, cred, worker) = await StartAsync();
        using var _h = host;

        var (_, body) = await host.SubmitAsync(host.Human, id, "probe.sleep", values: new() { ["seconds"] = "5" });
        var execId = IdOf(body);
        await worker.ExpectDispatchAsync(execId);
        await worker.AcceptAsync(execId);
        await worker.StartedAsync(execId, 1);
        await host.WaitStateAsync(execId, "Running");

        worker.Kill();
        await host.WaitStateAsync(execId, "ReconciliationRequired");

        await using var again = await FakeWorker.ConnectAsync(host, cred);
        var req = await again.ExpectReconcileAsync(r => r.Jobs.Any(j => j.JobId == execId));
        Assert.Equal(1UL, req.Reconcile.Jobs.Single(j => j.JobId == execId).LastSeq); // cursor = last_seq

        await again.ReconcileAsync((execId, true, JobState.Running));
        await host.WaitStateAsync(execId, "Running");
        await again.StdoutAsync(execId, 2, "tick 1\n");
        await again.ResultAsync(execId, JobState.Succeeded, 0, lastSeq: 2);
        await host.WaitStateAsync(execId, "Succeeded");
    }

    [Fact]
    public async Task Unknown_job_after_it_was_running_goes_to_ManualReview_and_is_not_requeued()
    {
        var (host, id, cred, worker) = await StartAsync();
        using var _h = host;

        var (_, body) = await host.SubmitAsync(host.Human, id, "probe.sleep", values: new() { ["seconds"] = "5" });
        var execId = IdOf(body);
        await worker.ExpectDispatchAsync(execId);
        await worker.AcceptAsync(execId);
        await worker.StartedAsync(execId, 1);
        await host.WaitStateAsync(execId, "Running");
        worker.Kill();
        await host.WaitStateAsync(execId, "ReconciliationRequired");

        await using var again = await FakeWorker.ConnectAsync(host, cred);
        await again.ExpectReconcileAsync(r => r.Jobs.Any(j => j.JobId == execId));
        await again.ReconcileAsync((execId, false, JobState.Unspecified));
        await host.WaitStateAsync(execId, "ManualReview");

        await Task.Delay(1200); // dispatcher tick vài lần: không được chạy lại
        Assert.Equal("ManualReview", await host.StateAsync(execId));
        await Assert.ThrowsAsync<TimeoutException>(() => again.ExpectDispatchAsync(execId, timeoutMs: 500));
    }

    [Fact]
    public async Task Restart_keeps_history_and_marks_in_flight_for_reconciliation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tb-cp-restart-" + Guid.NewGuid().ToString("N"));
        string workerId, runningId, doneId;
        try
        {
            // Phiên 1: tạo DataDir + Worker rồi tắt sạch.
            using (var host1 = new CpHost(dir))
                (workerId, _) = await host1.EnrollWorkerAsync();
            SqliteConnection.ClearAllPools();

            // Giả lập crash: execution đang Running và một execution đã Succeeded nằm sẵn trong DB (không có handler disconnect nào chạy).
            using (var env = new TestEnv(dir))
            {
                runningId = env.Queued(workerId).Id;
                env.Advance(runningId, ExecutionState.Dispatched, ExecutionState.Accepted, ExecutionState.Running);
                doneId = env.Queued(workerId).Id;
                env.Advance(doneId, ExecutionState.Dispatched, ExecutionState.Accepted, ExecutionState.Running, ExecutionState.Succeeded);
                SqliteConnection.ClearAllPools();
                env.KeepDir();
            }

            using var host2 = new CpHost(dir);
            await host2.WaitStateAsync(runningId, "ReconciliationRequired");
            var e = await host2.GetJsonAsync(host2.Human, $"/api/v1/executions/{runningId}");
            Assert.Equal("control plane restarted", e["stateReason"]!.GetValue<string>());
            Assert.Equal("Running", e["reconcileFrom"]!.GetValue<string>());
            Assert.Equal("Succeeded", await host2.StateAsync(doneId));          // history còn, terminal không bị đụng
            var list = await host2.Human.GetFromJsonAsync<JsonArray>("/api/v1/executions");
            Assert.Equal(2, list!.Count);
            var w = await host2.GetJsonAsync(host2.Human, $"/api/v1/workers/{workerId}");
            Assert.False(w["online"]!.GetValue<bool>());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---- cancel ----

    [Fact]
    public async Task Cancel_running_sends_CancelJob_and_result_Cancelled_is_terminal()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        await using var _w = worker;

        var (_, body) = await host.SubmitAsync(host.Human, id, "probe.sleep", values: new() { ["seconds"] = "30" });
        var execId = IdOf(body);
        await worker.ExpectDispatchAsync(execId);
        await worker.AcceptAsync(execId);
        await worker.StartedAsync(execId, 1);
        await host.WaitStateAsync(execId, "Running");

        var (status, _) = await host.PostAsync(host.Human, $"/api/v1/executions/{execId}/cancel");
        Assert.Equal(202, status);
        await worker.ExpectAsync(m => m.Cancel is not null && m.Cancel.JobId == execId);
        await host.WaitStateAsync(execId, "CancelRequested");

        await worker.SendAsync(new WorkerMessage { CancelAck = new CancelAck { JobId = execId, Outcome = CancelOutcome.Terminated } });
        await worker.ResultAsync(execId, JobState.Cancelled, null, lastSeq: 1);
        await host.WaitStateAsync(execId, "Cancelled");
    }

    [Fact]
    public async Task Cancel_queued_without_worker_session_is_immediate()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        worker.Kill();
        await host.WaitWorkerAsync(id, online: false);

        var (_, body) = await host.SubmitAsync(host.Human, id, "probe.identity");
        var execId = IdOf(body);
        var (status, _) = await host.PostAsync(host.Human, $"/api/v1/executions/{execId}/cancel");
        Assert.Equal(200, status);
        Assert.Equal("Cancelled", await host.StateAsync(execId));
    }

    // ---- authorization / policy ----

    [Fact]
    public async Task Missing_key_is_401_and_agent_cannot_approve_and_modify_is_denied()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        await using var _w = worker;

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Anonymous.GetAsync("/api/v1/executions")).StatusCode);

        // Agent + risk Modify → Denied (403 kèm executionId), có lưu execution.
        var (denied, deniedBody) = await host.SubmitAsync(host.Agent, id, "probe.mark", values: new() { ["dir"] = "C:\\x" });
        Assert.Equal(403, denied);
        Assert.False(string.IsNullOrEmpty(deniedBody["executionId"]!.GetValue<string>()));
        Assert.Equal("Denied", await host.StateAsync(deniedBody["executionId"]!.GetValue<string>()));

        // Agent + risk BuildTest → AwaitingApproval; Agent không approve được (kể cả request của chính mình).
        var (awaiting, awaitingBody) = await host.SubmitAsync(host.Agent, id, "probe.exit", values: new() { ["code"] = "3" });
        Assert.Equal(202, awaiting);
        var execId = IdOf(awaitingBody);
        Assert.Equal("AwaitingApproval", await host.StateAsync(execId));
        var (forbidden, _) = await host.PostAsync(host.Agent, $"/api/v1/executions/{execId}/approve");
        Assert.Equal(403, forbidden);
        Assert.Equal("AwaitingApproval", await host.StateAsync(execId));

        // Human approve → Queued → Dispatched.
        var (ok, _) = await host.PostAsync(host.Human, $"/api/v1/executions/{execId}/approve");
        Assert.Equal(200, ok);
        await worker.ExpectDispatchAsync(execId);
    }

    [Fact]
    public async Task Invalid_params_are_400_and_unknown_worker_is_404()
    {
        var (host, id, _, worker) = await StartAsync();
        using var _h = host;
        await using var _w = worker;

        Assert.Equal(400, (await host.SubmitAsync(host.Human, id, "probe.exit")).Status);                          // thiếu code
        Assert.Equal(400, (await host.SubmitAsync(host.Human, id, "probe.exit", values: new() { ["code"] = "x" })).Status);
        Assert.Equal(400, (await host.SubmitAsync(host.Human, id, "nope.action")).Status);
        Assert.Equal(404, (await host.SubmitAsync(host.Human, "missing-worker", "probe.identity")).Status);
    }

    [Fact]
    public async Task Revoke_closes_session_and_reconnect_is_refused()
    {
        var (host, id, cred, worker) = await StartAsync();
        using var _h = host;
        await using var _w = worker;

        var (status, _) = await host.PostAsync(host.Human, $"/api/v1/workers/{id}/revoke");
        Assert.Equal(200, status);
        await host.WaitWorkerAsync(id, online: false);

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var again = await FakeWorker.ConnectAsync(host, cred);
        });
        Assert.True(ex is RpcException or TimeoutException, ex.ToString());
    }

    [Fact]
    public async Task DevTools_redispatch_resends_original_job_and_is_404_when_disabled()
    {
        var (host, id, _, worker) = await StartAsync(devTools: true);
        using var _h = host;
        await using var _w = worker;

        var (_, body) = await host.SubmitAsync(host.Human, id, "probe.identity");
        var execId = IdOf(body);
        var first = await worker.ExpectDispatchAsync(execId);
        var (agentStatus, _) = await host.PostAsync(host.Agent, $"/api/v1/dev/executions/{execId}/redispatch");
        Assert.Equal(403, agentStatus);
        var (status, _) = await host.PostAsync(host.Human, $"/api/v1/dev/executions/{execId}/redispatch");
        Assert.Equal(202, status);
        var second = await worker.ExpectDispatchAsync(execId);
        Assert.Equal(first.Dispatch.IdempotencyKey, second.Dispatch.IdempotencyKey);
        Assert.Equal(first.Dispatch.JobId, second.Dispatch.JobId);

        var (off, offWorker, _, offW) = await StartAsync(devTools: false);
        using var _o = off;
        await using var _ow = offW;
        var (s404, _) = await off.PostAsync(off.Human, "/api/v1/dev/executions/anything/redispatch");
        Assert.Equal(404, s404);
        _ = offWorker;
    }
}
