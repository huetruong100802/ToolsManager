using Google.Protobuf;
using ToolBox.Contracts.Worker.V1;

namespace ToolBox.Contracts.Tests;

public class FixtureTests
{
    public static TheoryData<string> All()
    {
        var d = new TheoryData<string>();
        foreach (var n in FixtureData.Names) d.Add(n);
        return d;
    }

    private static string PathOf(string name) => Path.Combine(FixtureData.FixturesDir(), name + ".binpb");

    // Regenerate chỉ qua test này: TOOLBOX_REGEN_FIXTURES=1 dotnet test ...
    [Fact]
    public void RegenerateFixtures_WhenRequested()
    {
        if (Environment.GetEnvironmentVariable("TOOLBOX_REGEN_FIXTURES") != "1") return;
        foreach (var n in FixtureData.Names)
            File.WriteAllBytes(PathOf(n), FixtureData.Build(n).ToByteArray());
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Encode_MatchesFixtureBytes(string name)
    {
        var expected = File.ReadAllBytes(PathOf(name));
        var actual = FixtureData.Build(name).ToByteArray();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Decode_ThenReencode_MatchesFixtureBytes(string name)
    {
        var bytes = File.ReadAllBytes(PathOf(name));
        IMessage decoded = FixtureData.IsControl(name)
            ? ControlMessage.Parser.ParseFrom(bytes)
            : WorkerMessage.Parser.ParseFrom(bytes);
        Assert.Equal(bytes, decoded.ToByteArray());
        Assert.Equal(FixtureData.Build(name), decoded);
    }

    [Fact]
    public void Hello_Fields()
    {
        var m = WorkerMessage.Parser.ParseFrom(File.ReadAllBytes(PathOf("hello")));
        Assert.Equal(1u, m.ProtocolMajor);
        Assert.Equal("fx-hello-0001", m.MessageId);
        Assert.Equal(1UL, m.Sequence);
        Assert.Equal(FixtureData.SentAtUnixMs, m.SentAtUnixMs);
        Assert.Equal(WorkerMessage.PayloadOneofCase.Hello, m.PayloadCase);
        Assert.Equal(new uint[] { 1 }, m.Hello.SupportedMajors);
        Assert.Equal("0.1.0", m.Hello.WorkerVersion);
        Assert.Equal(WorkerContext.Interactive, m.Hello.Context);
        Assert.Equal("TBX-HOST-01", m.Hello.Hostname);
        Assert.Equal("windows", m.Hello.Os);
        Assert.Equal("x86_64", m.Hello.Arch);
        Assert.Equal(4242u, m.Hello.Pid);
    }

    [Fact]
    public void JobDispatch_Fields()
    {
        var m = ControlMessage.Parser.ParseFrom(File.ReadAllBytes(PathOf("job_dispatch")));
        Assert.Equal(1u, m.ProtocolMajor);
        Assert.Equal("fx-dispatch-0001", m.MessageId);
        Assert.Equal(2UL, m.Sequence);
        Assert.Equal(FixtureData.SentAtUnixMs, m.SentAtUnixMs);
        Assert.Equal(ControlMessage.PayloadOneofCase.Dispatch, m.PayloadCase);
        var d = m.Dispatch;
        Assert.Equal("job-0001", d.JobId);
        Assert.Equal("idem-0001", d.IdempotencyKey);
        Assert.Equal("probe.echo", d.ActionId);
        Assert.Equal(1u, d.ActionVersion);
        Assert.Equal(2, d.Params.Count);
        Assert.Equal("text", d.Params[0].Name);
        Assert.Equal(FixtureData.UnicodeText, d.Params[0].Value);
        Assert.Equal("count", d.Params[1].Name);
        Assert.Equal("3", d.Params[1].Value);
        Assert.Equal(30u, d.TimeoutSeconds);
        Assert.Equal(1764201900000, d.ExpiresAtUnixMs);
        Assert.Equal(1048576UL, d.MaxOutputBytes);
        Assert.Equal("pd-0001", d.PolicyDecisionId);
        Assert.Equal("corr-0001", d.CorrelationId);
    }

    [Fact]
    public void ExecutionEvent_Fields_NonUtf8DataPreserved()
    {
        var m = WorkerMessage.Parser.ParseFrom(File.ReadAllBytes(PathOf("execution_event")));
        Assert.Equal("fx-event-0001", m.MessageId);
        Assert.Equal(3UL, m.Sequence);
        Assert.Equal(WorkerMessage.PayloadOneofCase.Event, m.PayloadCase);
        var e = m.Event;
        Assert.Equal("job-0001", e.JobId);
        Assert.Equal(1UL, e.Seq);
        Assert.Equal(EventKind.Stdout, e.Kind);
        Assert.Equal(1764201600123, e.AtUnixMs);
        Assert.Equal(new byte[] { 0xFF, 0x00, 0x80 }, e.Data.ToByteArray());
        Assert.Equal(5150u, e.Pid);
    }

    [Fact]
    public void JobResult_Fields_ExitCodeMinusOne()
    {
        var m = WorkerMessage.Parser.ParseFrom(File.ReadAllBytes(PathOf("job_result")));
        Assert.Equal("fx-result-0001", m.MessageId);
        Assert.Equal(4UL, m.Sequence);
        Assert.Equal(WorkerMessage.PayloadOneofCase.Result, m.PayloadCase);
        var r = m.Result;
        Assert.Equal("job-0001", r.JobId);
        Assert.Equal(JobState.Failed, r.State);
        Assert.True(r.HasExitCode);
        Assert.Equal(-1, r.ExitCode);
        Assert.Equal(1764201600100, r.StartedAtUnixMs);
        Assert.Equal(1764201601100, r.EndedAtUnixMs);
        Assert.Equal(7UL, r.LastSeq);
        Assert.Equal(128UL, r.StdoutBytes);
        Assert.Equal(64UL, r.StderrBytes);
        Assert.True(r.Truncated);
        Assert.False(r.OutputIncomplete);
        Assert.Equal("exit -1", r.Detail);
    }

    [Fact]
    public void JobResult_ExitCodeAbsent_IsDistinctFromZero()
    {
        var none = new JobResult { JobId = "j" };
        var zero = new JobResult { JobId = "j", ExitCode = 0 };
        Assert.False(JobResult.Parser.ParseFrom(none.ToByteArray()).HasExitCode);
        Assert.True(JobResult.Parser.ParseFrom(zero.ToByteArray()).HasExitCode);
    }

    [Fact]
    public void ReconcileResponse_Fields()
    {
        var m = WorkerMessage.Parser.ParseFrom(File.ReadAllBytes(PathOf("reconcile_response")));
        Assert.Equal("fx-reconcile-0001", m.MessageId);
        Assert.Equal(5UL, m.Sequence);
        Assert.Equal(WorkerMessage.PayloadOneofCase.Reconcile, m.PayloadCase);
        Assert.Equal(2, m.Reconcile.Jobs.Count);
        var a = m.Reconcile.Jobs[0];
        Assert.Equal("job-0001", a.JobId);
        Assert.True(a.Known);
        Assert.Equal(JobState.Succeeded, a.State);
        Assert.Equal(9UL, a.LastSeq);
        var b = m.Reconcile.Jobs[1];
        Assert.Equal("job-0002", b.JobId);
        Assert.False(b.Known);
        Assert.Equal(JobState.Unspecified, b.State);
        Assert.Equal(0UL, b.LastSeq);
    }
}
