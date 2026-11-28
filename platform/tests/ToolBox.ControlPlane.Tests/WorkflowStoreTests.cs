using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Workflows;

namespace ToolBox.ControlPlane.Tests;

public class WorkflowStoreTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly WorkflowStore _wf;
    private readonly RunStore _runs;

    public WorkflowStoreTests()
    {
        _wf = new WorkflowStore(_env.Db, _env.Audit, _env.Clock);
        _runs = new RunStore(_env.Db, _env.Audit, _env.Clock, NullLogger<RunStore>.Instance);
    }

    public void Dispose() => _env.Dispose();

    private static string Canon(string json) => WorkflowJson.Canonical(Wf.Parse(json));

    [Fact]
    public void Create_then_versions_are_numbered_and_immutable()
    {
        var v1 = _wf.Create("diamond-demo", "Diamond", Canon(Wf.Diamond), "local-user")!;
        Assert.Equal(1, v1.Version);
        Assert.Null(_wf.Create("diamond-demo", "again", Canon(Wf.Diamond), "local-user"));

        var v2 = _wf.AddVersion("diamond-demo", Canon(Wf.Diamond.Replace("\"1\"", "\"2\"")), "local-user")!;
        Assert.Equal(2, v2.Version);
        Assert.NotEqual(v1.DefinitionSha256, v2.DefinitionSha256);
        Assert.Equal(v1.DefinitionJson, _wf.GetVersion("diamond-demo", 1)!.DefinitionJson);
        Assert.Equal(2, _wf.Get("diamond-demo")!.LatestVersion);
        Assert.Equal(new[] { 2, 1 }, _wf.ListVersions("diamond-demo").Select(v => v.Version));
        Assert.Null(_wf.AddVersion("missing", Canon(Wf.Diamond), "local-user"));
    }

    [Fact]
    public void Parallel_publishes_get_distinct_versions()
    {
        _wf.Create("t", "t", Canon(Wf.Diamond), "local-user");
        var versions = Enumerable.Range(0, 8).AsParallel().Select(_ => _wf.AddVersion("t", Canon(Wf.Diamond), "local-user")!.Version).ToList();
        Assert.Equal(Enumerable.Range(2, 8), versions.OrderBy(x => x));
    }

    [Fact]
    public void Workflow_store_has_no_update_or_delete_of_versions()
    {
        var methods = typeof(WorkflowStore).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => m.Name);
        Assert.DoesNotContain(methods, m => m.StartsWith("Update") || m.StartsWith("Delete") || m.StartsWith("Remove"));
        var src = typeof(WorkflowStore).Assembly.GetManifestResourceNames();
        Assert.Contains("ToolBox.ControlPlane.Migrations.002_workflows.sql", src);
    }

    [Fact]
    public void Run_creation_is_idempotent_and_creates_waiting_steps_in_order()
    {
        var n = new NewRun("diamond-demo", 1, "{}", "local-user", "Human", "k1");
        var (run, created) = _runs.CreateRun(n, new[] { "a", "b", "c", "d" });
        Assert.True(created);
        Assert.Equal(RunState.Pending, run.State);
        var (again, created2) = _runs.CreateRun(n, new[] { "a", "b", "c", "d" });
        Assert.False(created2);
        Assert.Equal(run.Id, again.Id);
        var steps = _runs.ListSteps(run.Id);
        Assert.Equal(new[] { "a", "b", "c", "d" }, steps.Select(s => s.StepId));
        Assert.All(steps, s => Assert.Equal(StepState.Waiting, s.State));
    }

    [Fact]
    public void Transitions_follow_the_tables_and_are_atomic()
    {
        var run = _runs.CreateRun(new NewRun("w", 1, "{}", "u", "Human", null), new[] { "a" }).Run;
        Assert.False(_runs.TryTransitionRun(run.Id, new[] { RunState.Pending }, RunState.Succeeded, "skip ahead", "t"));
        Assert.True(_runs.TryTransitionRun(run.Id, new[] { RunState.Pending }, RunState.Running, "go", "t"));

        Assert.False(_runs.TryTransitionStep(run.Id, "a", new[] { StepState.Waiting }, StepState.Succeeded, "no", "t"));
        var wins = Enumerable.Range(0, 8).AsParallel()
            .Count(_ => _runs.TryTransitionStep(run.Id, "a", new[] { StepState.Waiting }, StepState.Scheduling, "ready", "t",
                new StepFields { Attempt = 1, SchedulingSince = 5 }));
        Assert.Equal(1, wins);
        var a = _runs.GetStep(run.Id, "a")!;
        Assert.Equal((StepState.Scheduling, 1, 5L), (a.State, a.Attempt, a.SchedulingSince!.Value));

        Assert.True(_runs.TryTransitionStep(run.Id, "a", new[] { StepState.Scheduling }, StepState.Submitted, "sent", "t",
            new StepFields { StartedAt = 10 }));
        Assert.True(_runs.TryTransitionStep(run.Id, "a", new[] { StepState.Submitted }, StepState.Succeeded, "done", "t"));
        a = _runs.GetStep(run.Id, "a")!;
        Assert.Equal(10, a.StartedAt);
        Assert.NotNull(a.EndedAt);

        Assert.True(_runs.TryTransitionRun(run.Id, new[] { RunState.Running }, RunState.Succeeded, "all done", "t"));
        Assert.NotNull(_runs.GetRun(run.Id)!.EndedAt);
        Assert.Empty(_runs.ListActive());
    }

    [Fact]
    public void Attempt_links_execution_once_and_selection_is_frozen_after_link()
    {
        var run = _runs.CreateRun(new NewRun("w", 1, "{}", "u", "Human", null), new[] { "a" }).Run;
        _runs.UpsertAttempt(run.Id, "a", 1, "{\"try\":1}");
        _runs.UpsertAttempt(run.Id, "a", 1, "{\"try\":2}");
        Assert.Equal("{\"try\":2}", _runs.GetAttempt(run.Id, "a", 1)!.SelectionJson);
        Assert.True(_runs.LinkExecution(run.Id, "a", 1, "ex1", "w1"));
        Assert.False(_runs.LinkExecution(run.Id, "a", 1, "ex2", "w2"));
        _runs.UpsertAttempt(run.Id, "a", 1, "{\"try\":3}");
        var at = _runs.GetAttempt(run.Id, "a", 1)!;
        Assert.Equal(("ex1", "w1", "{\"try\":2}"), (at.ExecutionId, at.WorkerId, at.SelectionJson));
        Assert.True(RunStore.IdempotencyKey(run.Id, new string('s', 63), 3).Length <= 128);
    }

    [Fact]
    public void Step_outcome_covers_every_execution_state()
    {
        foreach (var s in Enum.GetValues<ExecutionState>())
        {
            var o = StepOutcome.From(s);
            if (ExecutionStateMachine.IsTerminal(s)) Assert.NotEqual(StepOutcomeKind.StillRunning, o);
            else Assert.Equal(StepOutcomeKind.StillRunning, o);
        }
        Assert.Equal(StepOutcomeKind.NotRun, StepOutcome.From(ExecutionState.Rejected));
        Assert.Equal(StepOutcomeKind.NotRun, StepOutcome.From(ExecutionState.Expired));
        Assert.Equal(StepOutcomeKind.Failed, StepOutcome.From(ExecutionState.TimedOut));
        Assert.Equal(StepOutcomeKind.NeedsAttention, StepOutcome.From(ExecutionState.ManualReview));
        Assert.Equal(StepOutcomeKind.StillRunning, StepOutcome.From(ExecutionState.ReconciliationRequired));
    }

    [Fact]
    public void V1_database_is_migrated_in_place_and_keeps_g1_rows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tbx-mig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "controlplane.db");
        try
        {
            using (var c = new SqliteConnection($"Data Source={path}"))
            {
                c.Open();
                using var s = typeof(SqliteDatabase).Assembly.GetManifestResourceStream("ToolBox.ControlPlane.Schema.sql")!;
                using var cmd = c.CreateCommand();
                cmd.CommandText = new StreamReader(s).ReadToEnd() +
                                  "; INSERT INTO audit(at, principal, kind, action) VALUES(1,'old','x','y');";
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();

            var db = new SqliteDatabase(new ControlPlaneOptions { DataDir = dir });
            using (var c = db.Open())
            {
                using var v = c.CreateCommand();
                v.CommandText = "SELECT version FROM schema_version";
                Assert.Equal(2L, Convert.ToInt64(v.ExecuteScalar()));
                v.CommandText = "SELECT count(*) FROM audit WHERE principal='old'";
                Assert.Equal(1L, Convert.ToInt64(v.ExecuteScalar()));
                v.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name LIKE 'workflow%'";
                Assert.Equal(5L, Convert.ToInt64(v.ExecuteScalar())); // workflows, _versions, _runs, _run_steps, _step_attempts
            }
            // Mở lần hai không chạy lại migration.
            _ = new SqliteDatabase(new ControlPlaneOptions { DataDir = dir });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
