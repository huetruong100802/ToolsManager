using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using ToolBox.Contracts.Worker.V1;

namespace ToolBox.ControlPlane.Tests.Integration;

/// <summary>
/// Worker giả tự trả lời: Accept → Started → (chờ) → Result. probe.exit trả exit = param code; action trong
/// <see cref="Hold"/> chạy mãi tới khi bị cancel hoặc <see cref="ReleaseAsync"/>; action trong <see cref="RejectOnce"/>
/// bị JobRejected ở lần đầu.
/// </summary>
public sealed class AutoWorker : IAsyncDisposable
{
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private uint _pid = 5000;

    public string Id { get; }
    public FakeWorker Worker { get; }
    public ConcurrentQueue<JobDispatch> Dispatches { get; } = new();
    public ConcurrentDictionary<string, bool> Running { get; } = new();
    public HashSet<string> Hold { get; } = new();
    public HashSet<string> RejectOnce { get; } = new();
    public int DelayMs { get; set; } = 250;

    private AutoWorker(string id, FakeWorker worker)
    {
        Id = id;
        Worker = worker;
        _loop = Task.Run(LoopAsync);
    }

    public static async Task<AutoWorker> StartAsync(CpHost host, string id, string credential, Action<AutoWorker>? configure = null)
    {
        var fw = await FakeWorker.ConnectAsync(host, credential);
        await host.WaitWorkerAsync(id, online: true, withCapabilities: true);
        var w = new AutoWorker(id, fw);
        configure?.Invoke(w);
        return w;
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            ControlMessage m;
            try { m = await Worker.ExpectAsync(x => x.Dispatch is not null || x.Cancel is not null, timeoutMs: 60_000); }
            catch (TimeoutException) { if (_stop.IsCancellationRequested) return; continue; }
            catch (Exception) { return; }
            try
            {
                if (m.Dispatch is { } d) await HandleDispatchAsync(d);
                else if (m.Cancel is { } c && Running.TryRemove(c.JobId, out _))
                {
                    await Send(new WorkerMessage { CancelAck = new CancelAck { JobId = c.JobId, Outcome = CancelOutcome.Terminated } });
                    await Send(Result(c.JobId, JobState.Cancelled, null));
                }
            }
            catch (Exception) { return; } // kết nối đã đóng (Kill)
        }
    }

    private async Task HandleDispatchAsync(JobDispatch d)
    {
        Dispatches.Enqueue(d);
        lock (RejectOnce)
            if (RejectOnce.Remove(d.ActionId))
            {
                _ = Send(new WorkerMessage { JobRejected = new JobRejected { JobId = d.JobId, Reason = RejectReason.Capacity, Detail = "busy" } });
                return;
            }
        await Send(new WorkerMessage { JobAccepted = new JobAccepted { JobId = d.JobId, CurrentState = JobState.Accepted } });
        await Send(new WorkerMessage
        {
            Event = new ExecutionEvent { JobId = d.JobId, Seq = 1, Kind = EventKind.Started, AtUnixMs = Now(), Pid = Interlocked.Increment(ref _pid) },
        });
        Running[d.JobId] = true;
        if (Hold.Contains(d.ActionId)) return;
        await Task.Delay(DelayMs);
        if (!Running.TryRemove(d.JobId, out _)) return;
        var code = d.ActionId == "probe.exit" ? int.Parse(d.Params.First(p => p.Name == "code").Value) : 0;
        await Send(Result(d.JobId, code == 0 ? JobState.Succeeded : JobState.Failed, code));
    }

    /// <summary>Kết thúc một job đang Hold.</summary>
    public async Task ReleaseAsync(string jobId, int exit = 0)
    {
        if (Running.TryRemove(jobId, out _))
            await Send(Result(jobId, exit == 0 ? JobState.Succeeded : JobState.Failed, exit));
    }

    private static WorkerMessage Result(string jobId, JobState state, int? exit)
    {
        var r = new JobResult { JobId = jobId, State = state, StartedAtUnixMs = Now() - 5, EndedAtUnixMs = Now(), LastSeq = 1 };
        if (exit is { } e) r.ExitCode = e;
        return new WorkerMessage { Result = r };
    }

    private async Task Send(WorkerMessage m)
    {
        await _send.WaitAsync();
        try { await Worker.SendAsync(m); }
        finally { _send.Release(); }
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void Kill()
    {
        _stop.Cancel();
        Worker.Kill();
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await Worker.DisposeAsync();
        await Task.WhenAny(_loop, Task.Delay(1000));
    }
}

/// <summary>Integration G3: Control Plane thật + 2 Worker giả (interactive, background) qua gRPC.</summary>
public class WorkflowFlowTests
{
    private sealed record Rig(CpHost Host, AutoWorker Int, AutoWorker Bg, string IntCred, string BgCred) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Int.DisposeAsync();
            await Bg.DisposeAsync();
            Host.Dispose();
        }
    }

    private static async Task<Rig> StartAsync(CpHost? host = null, Action<AutoWorker>? configureInt = null, Action<AutoWorker>? configureBg = null)
    {
        host ??= new CpHost();
        var (intId, intCred) = await host.EnrollWorkerAsync("host-1", WorkerContext.Interactive);
        var (bgId, bgCred) = await host.EnrollWorkerAsync("host-1", WorkerContext.Background);
        var i = await AutoWorker.StartAsync(host, intId, intCred, configureInt);
        var b = await AutoWorker.StartAsync(host, bgId, bgCred, configureBg);
        return new Rig(host, i, b, intCred, bgCred);
    }

    private static async Task<(int Status, JsonObject Body)> PostRaw(HttpClient client, string url, string json)
    {
        var resp = await client.PostAsync(url, new StringContent(json, Encoding.UTF8, new MediaTypeHeaderValue("application/json")));
        var text = await resp.Content.ReadAsStringAsync();
        return ((int)resp.StatusCode, JsonNode.Parse(text) as JsonObject ?? new JsonObject());
    }

    private static async Task PublishAsync(CpHost host, string json)
    {
        var (status, body) = await PostRaw(host.Human, "/api/v1/workflows", json);
        Assert.True(status == 201, body.ToJsonString());
    }

    private static async Task<string> StartRunAsync(CpHost host, string workflowId, object? inputs = null, HttpClient? as_ = null,
        string? key = null)
    {
        var (status, body) = await host.PostAsync(as_ ?? host.Human, "/api/v1/runs", new { workflowId, inputs, idempotencyKey = key });
        Assert.True(status is 202 or 200, body.ToJsonString());
        return body["id"]!.GetValue<string>();
    }

    private static Task<JsonObject> RunAsync(CpHost host, string runId) => host.GetJsonAsync(host.Human, $"/api/v1/runs/{runId}");

    private static async Task<JsonObject> WaitRunAsync(CpHost host, string runId, string state, int timeoutMs = 15000)
    {
        JsonObject last = new();
        await CpHost.Eventually(async () => (last = await RunAsync(host, runId))["state"]!.GetValue<string>() == state,
            timeoutMs, $"run {runId} to reach {state}");
        return last;
    }

    private static async Task<JsonObject> WaitStepAsync(CpHost host, string runId, string step, Func<JsonObject, bool> cond, string what,
        int timeoutMs = 15000)
    {
        JsonObject s = new();
        await CpHost.Eventually(async () => cond(s = Step(await RunAsync(host, runId), step)), timeoutMs, $"step {step} {what}");
        return s;
    }

    private static JsonObject Step(JsonObject run, string id) =>
        run["steps"]!.AsArray().Select(x => x!.AsObject()).Single(x => x["id"]!.GetValue<string>() == id);

    private static string S(JsonObject o, string key) => o[key]!.GetValue<string>();
    private static string? ExecState(JsonObject step) => step["execution"] is JsonObject e ? S(e, "state") : null;
    private static string? ExecId(JsonObject step) => step["execution"] is JsonObject e ? S(e, "id") : null;

    // ------------------------------------------------------------------ happy path

    [Fact]
    public async Task Diamond_runs_across_two_workers_in_dependency_order_with_parallel_middle()
    {
        await using var rig = await StartAsync(configureInt: w => w.DelayMs = 600, configureBg: w => w.DelayMs = 600);
        await PublishAsync(rig.Host, Wf.Diamond);
        var runId = await StartRunAsync(rig.Host, "diamond-demo", new { code = "0" });
        var run = await WaitRunAsync(rig.Host, runId, "Succeeded");

        var a = Step(run, "a"); var b = Step(run, "b"); var c = Step(run, "c"); var d = Step(run, "d");
        Assert.All(new[] { a, b, c, d }, s => Assert.Equal("Succeeded", S(s, "state")));
        Assert.Equal(rig.Bg.Id, S(b["execution"]!.AsObject(), "workerId"));
        Assert.Equal(rig.Int.Id, S(c["execution"]!.AsObject(), "workerId"));

        long T(JsonObject s, string k) => s[k]!.GetValue<long>();
        Assert.True(T(b, "startedAt") >= T(a, "endedAt") && T(c, "startedAt") >= T(a, "endedAt"), "b, c start after a ends");
        Assert.True(T(d, "startedAt") >= Math.Max(T(b, "endedAt"), T(c, "endedAt")), "d starts after both b and c end");
        Assert.True(T(b, "startedAt") < T(c, "endedAt") && T(c, "startedAt") < T(b, "endedAt"), "b and c overlap in time");

        // Lý do chọn Worker được lưu cho từng lần thử.
        var sel = b["attempts"]!.AsArray().Single()!["selection"]!.AsObject();
        Assert.Equal(rig.Bg.Id, S(sel, "picked"));
        Assert.Contains(sel["candidates"]!.AsArray(), x => S(x!.AsObject(), "workerId") == rig.Int.Id && S(x!.AsObject(), "reason") == "context is interactive");

        // Mỗi bước đúng một execution; input code=0 đã thay vào param của d.
        Assert.Equal(4, rig.Int.Dispatches.Count + rig.Bg.Dispatches.Count);
        var dd = rig.Int.Dispatches.Concat(rig.Bg.Dispatches).Single(x => x.ActionId == "probe.exit");
        Assert.Equal("0", dd.Params.Single(p => p.Name == "code").Value);
    }

    [Fact]
    public async Task Failed_step_skips_dependents_but_independent_branch_finishes()
    {
        await using var rig = await StartAsync();
        await PublishAsync(rig.Host, Wf.WithSteps("""
          [ { "id": "fail", "action": "probe.exit", "actionVersion": 1, "inputs": { "code": "3" } },
            { "id": "after", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["fail"] },
            { "id": "after2", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["after"] },
            { "id": "other", "action": "probe.sleep", "actionVersion": 1, "inputs": { "seconds": "1" } } ]
        """, id: "branchy"));
        var runId = await StartRunAsync(rig.Host, "branchy");
        var run = await WaitRunAsync(rig.Host, runId, "Failed");

        var fail = Step(run, "fail");
        Assert.Equal("Failed", S(fail, "state"));
        Assert.Equal(3, fail["execution"]!["exitCode"]!.GetValue<int>());
        Assert.Equal("Skipped", S(Step(run, "after"), "state"));
        Assert.Equal("Skipped", S(Step(run, "after2"), "state"));
        Assert.Equal("Succeeded", S(Step(run, "other"), "state"));
        Assert.Contains("fail", S(run, "stateReason"));
        Assert.Equal(1, rig.Int.Dispatches.Count(x => x.ActionId == "probe.exit") + rig.Bg.Dispatches.Count(x => x.ActionId == "probe.exit"));
    }

    // ------------------------------------------------------------------ policy and approval

    [Fact]
    public async Task Step_needing_approval_waits_for_a_human_and_agent_cannot_approve()
    {
        await using var rig = await StartAsync();
        await PublishAsync(rig.Host, Wf.WithSteps("""
          [ { "id": "mark", "action": "probe.mark", "actionVersion": 1, "inputs": { "dir": "C:\\tmp" } },
            { "id": "next", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["mark"] } ]
        """, id: "needs-approval"));
        var runId = await StartRunAsync(rig.Host, "needs-approval");
        var mark = await WaitStepAsync(rig.Host, runId, "mark", s => ExecState(s) == "AwaitingApproval", "awaiting approval");
        var execId = ExecId(mark)!;

        await Task.Delay(1200);
        Assert.Equal("Running", S(await RunAsync(rig.Host, runId), "state"));
        Assert.Equal("Waiting", S(Step(await RunAsync(rig.Host, runId), "next"), "state"));
        Assert.Empty(rig.Int.Dispatches.Concat(rig.Bg.Dispatches));

        var (agentStatus, _) = await rig.Host.PostAsync(rig.Host.Agent, $"/api/v1/executions/{execId}/approve");
        Assert.Equal(403, agentStatus);
        var (humanStatus, _) = await rig.Host.PostAsync(rig.Host.Human, $"/api/v1/executions/{execId}/approve");
        Assert.Equal(200, humanStatus);

        await WaitRunAsync(rig.Host, runId, "Succeeded");
        var approved = await rig.Host.GetJsonAsync(rig.Host.Human, $"/api/v1/executions/{execId}");
        Assert.Equal("local-user", S(approved, "approvedBy"));
    }

    [Fact]
    public async Task Agent_run_goes_through_policy_per_step_and_agent_cannot_publish()
    {
        await using var rig = await StartAsync();
        var (pubStatus, _) = await PostRaw(rig.Host.Agent, "/api/v1/workflows", Wf.Diamond);
        Assert.Equal(403, pubStatus);
        var (valStatus, val) = await PostRaw(rig.Host.Agent, "/api/v1/workflows/validate", Wf.Diamond);
        Assert.Equal(200, valStatus);
        Assert.True(val["ok"]!.GetValue<bool>());

        await PublishAsync(rig.Host, Wf.WithSteps("""
          [ { "id": "read", "action": "probe.identity", "actionVersion": 1 },
            { "id": "modify", "action": "probe.mark", "actionVersion": 1, "dependsOn": ["read"], "inputs": { "dir": "C:\\tmp" } } ]
        """, id: "agent-modify"));
        var runId = await StartRunAsync(rig.Host, "agent-modify", as_: rig.Host.Agent);
        var run = await WaitRunAsync(rig.Host, runId, "Failed");
        Assert.Equal("Succeeded", S(Step(run, "read"), "state"));
        var modify = Step(run, "modify");
        Assert.Equal("Failed", S(modify, "state"));
        Assert.Equal("Denied", ExecState(modify));
        Assert.Equal("local-agent", S(run, "requestedBy"));
    }

    // ------------------------------------------------------------------ cancel

    [Fact]
    public async Task Cancel_run_cancels_running_step_and_pending_steps()
    {
        await using var rig = await StartAsync(configureBg: w => w.Hold.Add("probe.sleep"), configureInt: w => w.Hold.Add("probe.sleep"));
        await PublishAsync(rig.Host, Wf.Diamond);
        var runId = await StartRunAsync(rig.Host, "diamond-demo", new { code = "0" });
        await WaitStepAsync(rig.Host, runId, "b", s => ExecState(s) == "Running", "running");

        var (status, _) = await rig.Host.PostAsync(rig.Host.Human, $"/api/v1/runs/{runId}/cancel");
        Assert.Equal(202, status);
        var run = await WaitRunAsync(rig.Host, runId, "Cancelled");
        Assert.Equal("Succeeded", S(Step(run, "a"), "state"));
        Assert.Equal("Cancelled", S(Step(run, "b"), "state"));
        Assert.Equal("Cancelled", ExecState(Step(run, "b")));
        Assert.Equal("Cancelled", S(Step(run, "d"), "state"));
        Assert.Null(Step(run, "d")["execution"]);
        Assert.Equal("local-user", S(run, "cancelRequestedBy"));

        var (again, _) = await rig.Host.PostAsync(rig.Host.Human, $"/api/v1/runs/{runId}/cancel");
        Assert.Equal(409, again);
    }

    [Fact]
    public async Task Agent_cannot_cancel_a_run_it_did_not_start()
    {
        await using var rig = await StartAsync(configureBg: w => w.Hold.Add("probe.sleep"), configureInt: w => w.Hold.Add("probe.sleep"));
        await PublishAsync(rig.Host, Wf.Diamond);
        var runId = await StartRunAsync(rig.Host, "diamond-demo", new { code = "0" });
        var (status, _) = await rig.Host.PostAsync(rig.Host.Agent, $"/api/v1/runs/{runId}/cancel");
        Assert.Equal(403, status);
    }

    // ------------------------------------------------------------------ uncertainty and recovery

    [Fact]
    public async Task Worker_lost_with_unknown_job_marks_step_needs_attention_and_never_reruns_it()
    {
        await using var rig = await StartAsync(configureBg: w => w.Hold.Add("probe.sleep"));
        await PublishAsync(rig.Host, Wf.Diamond);
        var runId = await StartRunAsync(rig.Host, "diamond-demo", new { code = "0" });
        var b = await WaitStepAsync(rig.Host, runId, "b", s => ExecState(s) == "Running", "running");
        var execId = ExecId(b)!;

        rig.Bg.Kill();
        await rig.Host.WaitStateAsync(execId, "ReconciliationRequired");
        await using var again = await FakeWorker.ConnectAsync(rig.Host, rig.BgCred);
        await again.ExpectReconcileAsync(r => r.Jobs.Any(j => j.JobId == execId));
        await again.ReconcileAsync((execId, false, JobState.Unspecified));

        var run = await WaitRunAsync(rig.Host, runId, "NeedsAttention");
        Assert.Equal("NeedsAttention", S(Step(run, "b"), "state"));
        Assert.Equal("Succeeded", S(Step(run, "c"), "state"));
        Assert.Equal("Skipped", S(Step(run, "d"), "state"));
        Assert.Single(Step(run, "b")["attempts"]!.AsArray());
        await Assert.ThrowsAsync<TimeoutException>(() => again.ExpectDispatchAsync(timeoutMs: 1200));
    }

    [Fact]
    public async Task Control_plane_restart_mid_run_resumes_without_duplicate_executions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tb-wf-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            string runId, bExec, bgCred, intId, intCred;
            {
                var host1 = new CpHost(dir);
                var rig1 = await StartAsync(host1, configureBg: w => w.Hold.Add("probe.sleep"));
                (bgCred, intId, intCred) = (rig1.BgCred, rig1.Int.Id, rig1.IntCred);
                await PublishAsync(host1, Wf.Diamond);
                runId = await StartRunAsync(host1, "diamond-demo", new { code = "0" });
                bExec = ExecId(await WaitStepAsync(host1, runId, "b", s => ExecState(s) == "Running", "running"))!;
                await WaitStepAsync(host1, runId, "c", s => S(s, "state") == "Succeeded", "succeeded");
                await rig1.DisposeAsync();
            }
            SqliteConnection.ClearAllPools();

            using var host2 = new CpHost(dir);
            await using var bg = await FakeWorker.ConnectAsync(host2, bgCred);
            await bg.ExpectReconcileAsync(r => r.Jobs.Any(j => j.JobId == bExec));
            await bg.ReconcileAsync((bExec, true, JobState.Running));
            await host2.WaitStateAsync(bExec, "Running");
            await bg.ResultAsync(bExec, JobState.Succeeded, 0, lastSeq: 1);

            await using var intW = await AutoWorker.StartAsync(host2, intId, intCred);
            var run = await WaitRunAsync(host2, runId, "Succeeded");
            Assert.Equal(bExec, ExecId(Step(run, "b")));
            foreach (var s in new[] { "a", "b", "c", "d" })
                Assert.Single(Step(run, s)["attempts"]!.AsArray());

            using var env = new TestEnv(dir);
            env.KeepDir();
            using var c = env.Db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM executions WHERE idempotency_key LIKE @p";
            cmd.Parameters.AddWithValue("@p", $"wf:{runId}:%");
            Assert.Equal(4L, Convert.ToInt64(cmd.ExecuteScalar()));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task Rejected_attempt_is_retried_when_allowed_and_each_attempt_is_recorded()
    {
        await using var rig = await StartAsync(configureInt: w => w.RejectOnce.Add("probe.identity"), configureBg: w => w.RejectOnce.Add("probe.identity"));
        await PublishAsync(rig.Host, Wf.WithSteps("""
          [ { "id": "a", "action": "probe.identity", "actionVersion": 1, "worker": { "context": "interactive" }, "retry": { "maxAttempts": 2 } } ]
        """, id: "retry-me"));
        var runId = await StartRunAsync(rig.Host, "retry-me");
        var run = await WaitRunAsync(rig.Host, runId, "Succeeded");
        var a = Step(run, "a");
        Assert.Equal(2, a["attempt"]!.GetValue<int>());
        var attempts = a["attempts"]!.AsArray();
        Assert.Equal(2, attempts.Count);
        Assert.NotEqual(S(attempts[0]!.AsObject(), "executionId"), S(attempts[1]!.AsObject(), "executionId"));
        Assert.Equal("Rejected", await rig.Host.StateAsync(S(attempts[0]!.AsObject(), "executionId")));
    }

    [Fact]
    public async Task Failed_step_is_not_retried_even_with_attempts_left()
    {
        await using var rig = await StartAsync();
        await PublishAsync(rig.Host, Wf.WithSteps("""
          [ { "id": "x", "action": "probe.exit", "actionVersion": 1, "inputs": { "code": "1" }, "retry": { "maxAttempts": 3 } } ]
        """, id: "no-retry"));
        var run = await WaitRunAsync(rig.Host, await StartRunAsync(rig.Host, "no-retry"), "Failed");
        Assert.Single(Step(run, "x")["attempts"]!.AsArray());
    }

    [Fact]
    public async Task No_eligible_worker_fails_with_reasons_after_schedule_timeout()
    {
        await using var rig = await StartAsync();
        await PublishAsync(rig.Host, Wf.WithSteps("""
          [ { "id": "p", "action": "probe.identity", "actionVersion": 1, "worker": { "workerId": "w-missing" }, "scheduleTimeoutSeconds": 1 } ]
        """, id: "pinned"));
        var run = await WaitRunAsync(rig.Host, await StartRunAsync(rig.Host, "pinned"), "Failed");
        var p = Step(run, "p");
        Assert.StartsWith("NoEligibleWorker", S(p, "stateReason"));
        var cand = p["attempts"]!.AsArray().Single()!["selection"]!["candidates"]!.AsArray().Single()!.AsObject();
        Assert.Equal("pinned worker not found", S(cand, "reason"));
        Assert.Empty(rig.Int.Dispatches.Concat(rig.Bg.Dispatches));
    }

    // ------------------------------------------------------------------ API

    [Fact]
    public async Task Invalid_definition_is_400_with_every_error_and_nothing_is_stored()
    {
        using var host = new CpHost();
        var (status, body) = await PostRaw(host.Human, "/api/v1/workflows", Wf.WithSteps("""
          [ { "id": "a", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["z"] },
            { "id": "c", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["d"] },
            { "id": "d", "action": "probe.nope", "actionVersion": 1, "dependsOn": ["c"] } ]
        """, id: "broken"));
        Assert.Equal(400, status);
        var codes = body["errors"]!.AsArray().Select(e => S(e!.AsObject(), "code")).ToList();
        Assert.Contains("unknown_dependency", codes);
        Assert.Contains("unknown_action", codes);
        var resp = await host.Human.GetAsync("/api/v1/workflows/broken");
        Assert.Equal(404, (int)resp.StatusCode);

        var (cycleStatus, cycle) = await PostRaw(host.Human, "/api/v1/workflows/validate", Wf.WithSteps("""
          [ { "id": "c", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["d"] },
            { "id": "d", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["c"] } ]
        """));
        Assert.Equal(200, cycleStatus);
        Assert.False(cycle["ok"]!.GetValue<bool>());
        Assert.Equal("cycle", S(cycle["errors"]!.AsArray().Single()!.AsObject(), "code"));

        var (parseStatus, parse) = await PostRaw(host.Human, "/api/v1/workflows", "{ nope");
        Assert.Equal(400, parseStatus);
        Assert.Equal("parse", S(parse["errors"]!.AsArray().Single()!.AsObject(), "code"));
    }

    [Fact]
    public async Task Versions_are_immutable_and_runs_pin_the_version_they_started_with()
    {
        using var host = new CpHost();
        await PublishAsync(host, Wf.Diamond);
        var (dup, _) = await PostRaw(host.Human, "/api/v1/workflows", Wf.Diamond);
        Assert.Equal(409, dup);
        var runV1 = await StartRunAsync(host, "diamond-demo", new { code = "0" });

        var (v2Status, v2) = await PostRaw(host.Human, "/api/v1/workflows/diamond-demo/versions", Wf.Diamond.Replace("\"1\"", "\"2\""));
        Assert.Equal(201, v2Status);
        Assert.Equal(2, v2["version"]!.GetValue<int>());
        var (mismatch, _) = await PostRaw(host.Human, "/api/v1/workflows/other/versions", Wf.Diamond);
        Assert.Equal(400, mismatch);

        var runV2 = await StartRunAsync(host, "diamond-demo", new { code = "0" });
        Assert.Equal(1, (await RunAsync(host, runV1))["workflowVersion"]!.GetValue<int>());
        Assert.Equal(2, (await RunAsync(host, runV2))["workflowVersion"]!.GetValue<int>());
        var v1 = await host.GetJsonAsync(host.Human, "/api/v1/workflows/diamond-demo/versions/1");
        Assert.Equal("1", v1["definition"]!["spec"]!["steps"]![1]!["inputs"]!["seconds"]!.GetValue<string>());
        var list = await host.GetJsonAsync(host.Human, "/api/v1/workflows/diamond-demo");
        Assert.Equal(2, list["latestVersion"]!.GetValue<int>());
    }

    [Fact]
    public async Task Run_inputs_are_checked_and_idempotency_key_returns_same_run()
    {
        using var host = new CpHost();
        await PublishAsync(host, Wf.Diamond);
        var (missing, body) = await host.PostAsync(host.Human, "/api/v1/runs", new { workflowId = "diamond-demo" });
        Assert.Equal(400, missing);
        Assert.Equal("missing_input", S(body["errors"]!.AsArray().Single()!.AsObject(), "code"));
        var (unknownWf, _) = await host.PostAsync(host.Human, "/api/v1/runs", new { workflowId = "nope" });
        Assert.Equal(404, unknownWf);

        var r1 = await StartRunAsync(host, "diamond-demo", new { code = "0" }, key: "k-1");
        var r2 = await StartRunAsync(host, "diamond-demo", new { code = "0" }, key: "k-1");
        Assert.Equal(r1, r2);
    }

    [Fact]
    public void Workflow_module_never_talks_to_workers_directly()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "ToolBox.ControlPlane", "Workflows")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        foreach (var file in Directory.GetFiles(Path.Combine(dir!.FullName, "src", "ToolBox.ControlPlane", "Workflows"), "*.cs"))
        {
            var src = File.ReadAllText(file);
            Assert.DoesNotContain("ControlMessage", src);
            Assert.DoesNotContain("JobDispatch", src);
            Assert.DoesNotContain(".SendAsync(", src);
            Assert.DoesNotContain("Contracts.Worker", src);
        }
    }
}
