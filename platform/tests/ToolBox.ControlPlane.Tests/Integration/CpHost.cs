using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ToolBox.Contracts.Worker.V1;

namespace ToolBox.ControlPlane.Tests.Integration;

/// <summary>Control Plane thật chạy trong TestServer với DataDir tạm (gRPC bidi qua TestServer, không cần cổng).</summary>
public sealed class CpHost : WebApplicationFactory<Program>
{
    public string DataDir { get; }
    private readonly bool _devTools;
    private readonly bool _ownsDir;
    private HttpClient? _human, _agent, _anon;

    public CpHost(string? dataDir = null, bool devTools = true)
    {
        _ownsDir = dataDir is null;
        DataDir = dataDir ?? Path.Combine(Path.GetTempPath(), "tb-cp-" + Guid.NewGuid().ToString("N"));
        _devTools = devTools;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ControlPlane:DataDir", DataDir);
        builder.UseSetting("ControlPlane:DevTools", _devTools ? "true" : "false");
        builder.UseSetting("ControlPlane:AcceptTimeoutSeconds", "1");
        builder.UseSetting("ControlPlane:HeartbeatTimeoutSeconds", "60");
    }

    private string Key(string name) =>
        File.ReadAllLines(Path.Combine(DataDir, "dev-keys.txt")).First(l => l.StartsWith(name + "=")).Split('=', 2)[1];

    private HttpClient Client(string? principal)
    {
        var c = CreateClient();
        if (principal is not null) c.DefaultRequestHeaders.Add("X-Api-Key", Key(principal));
        return c;
    }

    public HttpClient Human => _human ??= Client("local-user");
    public HttpClient Agent => _agent ??= Client("local-agent");
    public HttpClient Anonymous => _anon ??= Client(null);

    public WorkerGateway.WorkerGatewayClient GrpcClient()
    {
        var http = CreateDefaultClient(new ResponseVersionHandler());
        var channel = GrpcChannel.ForAddress(http.BaseAddress!, new GrpcChannelOptions { HttpClient = http });
        return new WorkerGateway.WorkerGatewayClient(channel);
    }

    /// <summary>Token → Enroll → approve (Human) → poll lấy credential. Trả (workerId, credential).</summary>
    public async Task<(string WorkerId, string Credential)> EnrollWorkerAsync(string hostId = "host-1",
        WorkerContext context = WorkerContext.Interactive)
    {
        var tokenResp = await Human.PostAsJsonAsync("/api/v1/enrollment-tokens", new { ttlMinutes = 5, maxUses = 3 });
        tokenResp.EnsureSuccessStatusCode();
        var token = (await tokenResp.Content.ReadFromJsonAsync<JsonObject>())!["token"]!.GetValue<string>();

        var grpc = GrpcClient();
        var enroll = await grpc.EnrollAsync(new EnrollRequest
        {
            EnrollmentToken = token, HostId = hostId, Hostname = "TESTHOST", Context = context,
            WorkerVersion = "test", Os = "windows", Arch = "x64",
        });
        var approve = await Human.PostAsync($"/api/v1/enrollments/{enroll.EnrollmentId}/approve", null);
        approve.EnsureSuccessStatusCode();
        var poll = await grpc.PollEnrollmentAsync(new PollEnrollmentRequest
        {
            EnrollmentId = enroll.EnrollmentId, PollSecret = enroll.PollSecret,
        });
        Assert.Equal(EnrollmentStatus.Approved, poll.Status);
        return (poll.WorkerId, poll.Credential);
    }

    // ---- HTTP helpers ----

    public async Task<JsonObject> GetJsonAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<JsonObject>(url))!;

    public async Task<(int Status, JsonObject Body)> PostAsync(HttpClient client, string url, object? body = null)
    {
        var resp = body is null ? await client.PostAsync(url, null) : await client.PostAsJsonAsync(url, body);
        var text = await resp.Content.ReadAsStringAsync();
        return ((int)resp.StatusCode, string.IsNullOrWhiteSpace(text) ? new JsonObject() : (JsonNode.Parse(text) as JsonObject ?? new JsonObject()));
    }

    public Task<(int Status, JsonObject Body)> SubmitAsync(HttpClient client, string workerId, string actionId, int version = 1,
        Dictionary<string, string>? values = null, string? idempotencyKey = null, int? timeoutSeconds = null, int? expiresInSeconds = null) =>
        PostAsync(client, "/api/v1/executions", new
        {
            workerId, actionId, actionVersion = version, @params = values ?? new Dictionary<string, string>(),
            idempotencyKey, timeoutSeconds, expiresInSeconds,
        });

    public async Task<string> StateAsync(string executionId) =>
        (await GetJsonAsync(Human, $"/api/v1/executions/{executionId}"))["state"]!.GetValue<string>();

    public async Task WaitStateAsync(string executionId, string state, int timeoutMs = 8000)
    {
        var last = "";
        await Eventually(async () => (last = await StateAsync(executionId)) == state, timeoutMs, $"execution {executionId} to reach {state} (last: {last})");
    }

    public async Task WaitWorkerAsync(string workerId, bool online, bool withCapabilities = false, int timeoutMs = 8000) =>
        await Eventually(async () =>
        {
            var w = await GetJsonAsync(Human, $"/api/v1/workers/{workerId}");
            return w["online"]!.GetValue<bool>() == online
                   && (!withCapabilities || w["capabilities"]!.AsArray().Count > 0);
        }, timeoutMs, $"worker {workerId} online={online} caps={withCapabilities}");

    public static async Task Eventually(Func<Task<bool>> condition, int timeoutMs, string what)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"Timed out waiting for {what}");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _ownsDir)
        {
            try { Directory.Delete(DataDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class ResponseVersionHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            response.Version = request.Version;
            return response;
        }
    }
}

/// <summary>Worker giả: nói protocol thật với Control Plane qua gRPC bidi.</summary>
public sealed class FakeWorker : IAsyncDisposable
{
    private readonly AsyncDuplexStreamingCall<WorkerMessage, ControlMessage> _call;
    private readonly Channel<ControlMessage> _inbox = Channel.CreateUnbounded<ControlMessage>();
    private readonly Task _reader;
    private long _seq;

    public ControlMessage HelloAck { get; private set; } = new();

    private FakeWorker(AsyncDuplexStreamingCall<WorkerMessage, ControlMessage> call)
    {
        _call = call;
        _reader = Task.Run(async () =>
        {
            try
            {
                await foreach (var m in _call.ResponseStream.ReadAllAsync())
                    _inbox.Writer.TryWrite(m);
            }
            catch (Exception ex) when (ex is RpcException or OperationCanceledException or IOException) { }
            finally { _inbox.Writer.TryComplete(); }
        });
    }

    public static CapabilitySnapshot Capabilities()
    {
        var s = new CapabilitySnapshot();
        void Add(string id, RiskClass risk, params (string Name, string Kind, bool Required)[] ps)
        {
            var c = new ActionCapability { ActionId = id, Version = 1, Risk = risk };
            foreach (var p in ps) c.Params.Add(new ParamSpec { Name = p.Name, Kind = p.Kind, Required = p.Required });
            s.Actions.Add(c);
        }
        Add("probe.identity", RiskClass.Read);
        Add("system.hostname", RiskClass.Read);
        Add("probe.exit", RiskClass.BuildTest, ("code", "int", true));
        Add("probe.sleep", RiskClass.ProcessControl, ("seconds", "int", true), ("child", "bool", false));
        Add("probe.mark", RiskClass.Modify, ("dir", "path", true));
        return s;
    }

    /// <summary>Kết nối, gửi Hello (và Capabilities nếu muốn), đọc HelloAck.</summary>
    public static async Task<FakeWorker> ConnectAsync(CpHost host, string credential, bool sendCapabilities = true,
        uint major = 1, int pid = 4242)
    {
        var call = host.GrpcClient().Connect(new Metadata { { "authorization", $"Bearer {credential}" } });
        var w = new FakeWorker(call);
        var hello = new Hello { WorkerVersion = "test", Context = WorkerContext.Interactive, Hostname = "TESTHOST", Os = "windows", Arch = "x64", Pid = (uint)pid };
        hello.SupportedMajors.Add(major);
        await w.SendAsync(new WorkerMessage { ProtocolMajor = major, Hello = hello });
        w.HelloAck = await w.ExpectAsync(m => m.HelloAck is not null);
        if (sendCapabilities && w.HelloAck.HelloAck.Accepted)
            await w.SendAsync(new WorkerMessage { Capabilities = Capabilities() });
        return w;
    }

    public async Task SendAsync(WorkerMessage m)
    {
        if (m.ProtocolMajor == 0) m.ProtocolMajor = 1;
        m.MessageId = Guid.NewGuid().ToString("N");
        m.Sequence = (ulong)Interlocked.Increment(ref _seq);
        m.SentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await _call.RequestStream.WriteAsync(m);
    }

    public async Task<ControlMessage> ExpectAsync(Func<ControlMessage, bool> predicate, int timeoutMs = 8000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            while (await _inbox.Reader.WaitToReadAsync(cts.Token))
                while (_inbox.Reader.TryRead(out var m))
                    if (predicate(m)) return m;
        }
        catch (OperationCanceledException) { }
        throw new TimeoutException("expected control message was not received");
    }

    public Task<ControlMessage> ExpectDispatchAsync(string? jobId = null, int timeoutMs = 8000) =>
        ExpectAsync(m => m.Dispatch is not null && (jobId is null || m.Dispatch.JobId == jobId), timeoutMs);

    public Task<ControlMessage> ExpectReconcileAsync(Func<ReconcileRequest, bool>? where = null, int timeoutMs = 8000) =>
        ExpectAsync(m => m.Reconcile is not null && (where is null || where(m.Reconcile)), timeoutMs);

    public Task AcceptAsync(string jobId, bool duplicate = false) =>
        SendAsync(new WorkerMessage { JobAccepted = new JobAccepted { JobId = jobId, Duplicate = duplicate, CurrentState = JobState.Accepted } });

    public Task StartedAsync(string jobId, ulong seq = 1, uint pid = 777) =>
        SendAsync(new WorkerMessage
        {
            Event = new ExecutionEvent { JobId = jobId, Seq = seq, Kind = EventKind.Started, AtUnixMs = Now(), Pid = pid },
        });

    public Task StdoutAsync(string jobId, ulong seq, string text) =>
        SendAsync(new WorkerMessage
        {
            Event = new ExecutionEvent { JobId = jobId, Seq = seq, Kind = EventKind.Stdout, AtUnixMs = Now(), Data = ByteString.CopyFromUtf8(text) },
        });

    public Task ResultAsync(string jobId, JobState state, int? exitCode = 0, ulong lastSeq = 2, string detail = "")
    {
        var result = new JobResult
        {
            JobId = jobId, State = state, StartedAtUnixMs = Now() - 10, EndedAtUnixMs = Now(), LastSeq = lastSeq, Detail = detail,
        };
        if (exitCode is { } code) result.ExitCode = code; // optional: không set thì HasExitCode=false
        return SendAsync(new WorkerMessage { Result = result });
    }

    public Task ReconcileAsync(params (string JobId, bool Known, JobState State)[] jobs)
    {
        var r = new ReconcileResponse();
        foreach (var j in jobs) r.Jobs.Add(new JobStatus { JobId = j.JobId, Known = j.Known, State = j.State });
        return SendAsync(new WorkerMessage { Reconcile = r });
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Ngắt kết nối đột ngột (như Worker bị kill).</summary>
    public void Kill() => _call.Dispose();

    public async ValueTask DisposeAsync()
    {
        _call.Dispose();
        await Task.WhenAny(_reader, Task.Delay(1000));
    }
}
