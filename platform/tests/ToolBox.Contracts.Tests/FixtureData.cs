using Google.Protobuf;
using ToolBox.Contracts.Worker.V1;

namespace ToolBox.Contracts.Tests;

/// <summary>Giá trị chuẩn của 5 fixture. Phải khớp contracts/fixtures/README.md và test Rust.</summary>
public static class FixtureData
{
    public const long SentAtUnixMs = 1764201600000;
    public const string UnicodeText = "xin chào thế giới ✓ 日本語";
    public static readonly byte[] NonUtf8 = { 0xFF, 0x00, 0x80 };

    public static readonly string[] Names =
        { "hello", "job_dispatch", "execution_event", "job_result", "reconcile_response" };

    public static IMessage Build(string name) => name switch
    {
        "hello" => new WorkerMessage
        {
            ProtocolMajor = 1, MessageId = "fx-hello-0001", Sequence = 1, SentAtUnixMs = SentAtUnixMs,
            Hello = new Hello
            {
                SupportedMajors = { 1 }, WorkerVersion = "0.1.0", Context = WorkerContext.Interactive,
                Hostname = "TBX-HOST-01", Os = "windows", Arch = "x86_64", Pid = 4242,
            },
        },
        "job_dispatch" => new ControlMessage
        {
            ProtocolMajor = 1, MessageId = "fx-dispatch-0001", Sequence = 2, SentAtUnixMs = SentAtUnixMs,
            Dispatch = new JobDispatch
            {
                JobId = "job-0001", IdempotencyKey = "idem-0001", ActionId = "probe.echo", ActionVersion = 1,
                Params =
                {
                    new Param { Name = "text", Value = UnicodeText },
                    new Param { Name = "count", Value = "3" },
                },
                TimeoutSeconds = 30, ExpiresAtUnixMs = 1764201900000, MaxOutputBytes = 1048576,
                PolicyDecisionId = "pd-0001", CorrelationId = "corr-0001",
            },
        },
        "execution_event" => new WorkerMessage
        {
            ProtocolMajor = 1, MessageId = "fx-event-0001", Sequence = 3, SentAtUnixMs = SentAtUnixMs,
            Event = new ExecutionEvent
            {
                JobId = "job-0001", Seq = 1, Kind = EventKind.Stdout, AtUnixMs = 1764201600123,
                Data = ByteString.CopyFrom(NonUtf8), Pid = 5150,
            },
        },
        "job_result" => new WorkerMessage
        {
            ProtocolMajor = 1, MessageId = "fx-result-0001", Sequence = 4, SentAtUnixMs = SentAtUnixMs,
            Result = new JobResult
            {
                JobId = "job-0001", State = JobState.Failed, ExitCode = -1,
                StartedAtUnixMs = 1764201600100, EndedAtUnixMs = 1764201601100, LastSeq = 7,
                StdoutBytes = 128, StderrBytes = 64, Truncated = true, OutputIncomplete = false,
                Detail = "exit -1",
            },
        },
        "reconcile_response" => new WorkerMessage
        {
            ProtocolMajor = 1, MessageId = "fx-reconcile-0001", Sequence = 5, SentAtUnixMs = SentAtUnixMs,
            Reconcile = new ReconcileResponse
            {
                Jobs =
                {
                    new JobStatus { JobId = "job-0001", Known = true, State = JobState.Succeeded, LastSeq = 9 },
                    new JobStatus { JobId = "job-0002", Known = false, State = JobState.Unspecified, LastSeq = 0 },
                },
            },
        },
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    public static bool IsControl(string name) => name == "job_dispatch";

    public static string FixturesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "contracts", "fixtures");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("contracts/fixtures not found above " + AppContext.BaseDirectory);
    }
}
