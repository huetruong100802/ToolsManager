using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Workers;
using ToolBox.ControlPlane.Workflows;

namespace ToolBox.ControlPlane.Tests;

public class WorkerSelectorTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly WorkerSessions _sessions = new();
    private readonly WorkerSelector _selector;

    public WorkerSelectorTests() => _selector = new WorkerSelector(_env.Workers, _sessions, _env.Executions);

    public void Dispose() => _env.Dispose();

    private void Online(string id) => _sessions.Register(new WorkerSession(id, 1));

    private static ToolBox.ControlPlane.Catalog.CatalogAction Identity => TestCatalog.Load().Find("probe.identity", 1)!;

    [Fact]
    public void Ties_go_to_the_lowest_id_and_fewer_in_flight_wins()
    {
        _env.RegisterWorker("w-b", "cred-b");
        _env.RegisterWorker("w-a", "cred-a");
        Online("w-a"); Online("w-b");
        Assert.Equal("w-a", _selector.Select(Identity, null).WorkerId);
        Assert.Equal("w-a", _selector.Select(Identity, null).WorkerId); // tất định

        _env.Queued("w-a");
        Assert.Equal("w-b", _selector.Select(Identity, null).WorkerId);
    }

    [Fact]
    public void Every_rejection_has_a_reason()
    {
        _env.RegisterWorker("w-off", "c1");
        _env.RegisterWorker("w-bg", "c2", context: "Background");
        _env.RegisterWorker("w-nocap", "c3", withCapabilities: false);
        _env.RegisterWorker("w-rev", "c4");
        _env.Workers.Revoke("w-rev");
        Online("w-bg"); Online("w-nocap"); Online("w-rev");

        var sel = _selector.Select(Identity, new StepWorker { Context = "interactive" });
        Assert.Null(sel.WorkerId);
        var reasons = sel.Candidates.ToDictionary(c => c.WorkerId, c => c.Reason);
        Assert.Equal("offline", reasons["w-off"]);
        Assert.Equal("context is background", reasons["w-bg"]);
        Assert.Equal("does not provide probe.identity@1", reasons["w-nocap"]);
        Assert.Equal("revoked", reasons["w-rev"]);
        Assert.Contains("w-off: offline", sel.Summary());

        var bg = _selector.Select(Identity, new StepWorker { Context = "BACKGROUND" });
        Assert.Equal("w-bg", bg.WorkerId);
        Assert.StartsWith("picked", bg.Candidates.Single(c => c.WorkerId == "w-bg").Reason);
    }

    [Fact]
    public void Pinned_worker_hides_other_workers_and_reports_missing_pin()
    {
        _env.RegisterWorker("w1", "c1");
        _env.RegisterWorker("w2", "c2");
        Online("w1"); Online("w2");
        var sel = _selector.Select(Identity, new StepWorker { WorkerId = "w2" });
        Assert.Equal("w2", sel.WorkerId);
        Assert.Single(sel.Candidates);

        var missing = _selector.Select(Identity, new StepWorker { WorkerId = "nope" });
        Assert.Null(missing.WorkerId);
        Assert.Equal("pinned worker not found", Assert.Single(missing.Candidates).Reason);
    }
}
