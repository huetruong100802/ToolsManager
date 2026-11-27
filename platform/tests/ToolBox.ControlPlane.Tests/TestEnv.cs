using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane;
using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Tests;

public sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
    public long UnixMs => _now.ToUnixTimeMilliseconds();
}

/// <summary>DataDir tạm + toàn bộ store dùng chung một SQLite thật.</summary>
public sealed class TestEnv : IDisposable
{
    public string Dir { get; }
    public ControlPlaneOptions Options { get; }
    public ManualClock Clock { get; } = new();
    public SqliteDatabase Db { get; }
    public AuditStore Audit { get; }
    public WorkerStore Workers { get; }
    public EnrollmentStore Enrollments { get; }
    public ExecutionStore Executions { get; }

    public TestEnv(string? dir = null)
    {
        Dir = dir ?? Path.Combine(Path.GetTempPath(), "tbx-cp-tests-" + Guid.NewGuid().ToString("N"));
        Options = new ControlPlaneOptions { DataDir = Dir };
        Db = new SqliteDatabase(Options);
        Audit = new AuditStore(Db, Clock);
        Workers = new WorkerStore(Db, Clock);
        Enrollments = new EnrollmentStore(Db, Clock);
        Executions = new ExecutionStore(Db, Audit, Clock, NullLogger<ExecutionStore>.Instance);
    }

    private bool _keep;

    /// <summary>Giữ thư mục khi Dispose (test cần dùng lại DataDir với host khác).</summary>
    public void KeepDir() => _keep = true;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (_keep) return;
        try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static NewExecution NewExec(string workerId = "w1", string by = "local-user", string? key = null,
        string action = "probe.identity", int version = 1, long expiresAt = 0) =>
        new(by, "Human", workerId, action, version, "{}", "fp", key, "Allow", PolicyEngine.PolicyVersion, 60, 1048576,
            expiresAt == 0 ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 300_000 : expiresAt);

    public ExecutionRecord Queued(string workerId = "w1", string? key = null, string by = "local-user") =>
        Executions.Create(NewExec(workerId, by, key), ExecutionState.Queued, "allowed").Execution;

    /// <summary>Đi tuần tự qua đường state, mỗi bước phải thành công.</summary>
    public ExecutionRecord Advance(string id, params ExecutionState[] path)
    {
        foreach (var next in path)
        {
            var cur = Executions.Get(id)!.State;
            Assert.True(Executions.TryTransition(id, new[] { cur }, next, "test", "tester"), $"{cur} -> {next} should succeed");
        }
        return Executions.Get(id)!;
    }

    public WorkerRecord RegisterWorker(string id = "w1", string credential = "cred-" + "plain", bool withCapabilities = true,
        string context = "Interactive")
    {
        var e = new EnrollmentRecord("e-" + id, "host-1", "HOST", context, "windows", "x86_64", "0.1.0", "approved", null, 0, 0, null, null);
        var w = Workers.Register(id, e, ToolBox.ControlPlane.Security.Hashing.Sha256Hex(credential), "local-user");
        if (withCapabilities)
        {
            var snap = new CapabilitySnapshot();
            snap.Actions.Add(new ActionCapability { ActionId = "probe.identity", Version = 1, Risk = RiskClass.Read });
            snap.Actions.Add(new ActionCapability { ActionId = "probe.mark", Version = 1, Risk = RiskClass.Modify });
            Workers.SaveCapabilities(id, WorkerStore.CapabilitiesToJson(snap));
            w = Workers.Get(id)!;
        }
        return w;
    }
}

public static class TestCatalog
{
    public static ActionCatalog Load()
    {
        var p = Path.Combine(AppContext.BaseDirectory, "Catalog", "actions.json");
        if (File.Exists(p)) return new ActionCatalog(p);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var cand = Path.Combine(dir.FullName, "src", "ToolBox.ControlPlane", "Catalog", "actions.json");
            if (File.Exists(cand)) return new ActionCatalog(cand);
            dir = dir.Parent;
        }
        throw new FileNotFoundException("actions.json not found");
    }
}
