using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Security;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Tests;

public class PolicyAndCatalogTests
{
    private static readonly ActionCatalog Catalog = TestCatalog.Load();
    private static readonly PolicyEngine Policy = new();
    private static readonly Principal Human = new("local-user", PrincipalKind.Human);
    private static readonly Principal Agent = new("local-agent", PrincipalKind.Agent);

    private static CatalogAction A(string id, int v = 1) => Catalog.Find(id, v)!;

    // ---- catalog ----

    [Fact]
    public void Catalog_has_the_eight_actions_from_the_plan()
    {
        Assert.Equal(8, Catalog.All.Count);
        Assert.Equal(
            new[] { "dotnet.version@1", "probe.exit@1", "probe.identity@1", "probe.identity@2", "probe.mark@1", "probe.sleep@1", "probe.spam@1", "system.hostname@1" },
            Catalog.All.Select(a => a.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData("probe.identity", 1, RiskClass.Read, false)]
    [InlineData("system.hostname", 1, RiskClass.Read, false)]
    [InlineData("dotnet.version", 1, RiskClass.Read, false)]
    [InlineData("probe.exit", 1, RiskClass.BuildTest, false)]
    [InlineData("probe.spam", 1, RiskClass.BuildTest, false)]
    [InlineData("probe.sleep", 1, RiskClass.ProcessControl, false)]
    [InlineData("probe.mark", 1, RiskClass.Modify, true)]
    [InlineData("probe.identity", 2, RiskClass.Read, false)]
    public void Catalog_risk_and_approval(string id, int v, RiskClass risk, bool approval)
    {
        var a = A(id, v);
        Assert.Equal(risk, a.Risk);
        Assert.Equal(approval, a.RequiresApproval);
    }

    [Fact]
    public void Catalog_lookup_misses_return_null()
    {
        Assert.Null(Catalog.Find("probe.identity", 3));
        Assert.Null(Catalog.Find("rm.rf", 1));
        Assert.Null(Catalog.Find("", 0));
    }

    [Fact]
    public void Catalog_param_definitions()
    {
        Assert.Equal(new[] { ("seconds", "int", true), ("child", "bool", false) },
            A("probe.sleep").Params.Select(p => (p.Name, p.Kind, p.Required)).ToArray());
        Assert.Equal(("dir", "path", true), (A("probe.mark").Params[0].Name, A("probe.mark").Params[0].Kind, A("probe.mark").Params[0].Required));
        Assert.Empty(A("probe.identity").Params);
    }

    [Fact]
    public void Catalog_rejects_an_action_without_a_valid_risk()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ActionCatalog.FromJson("{\"actions\":[{\"actionId\":\"x\",\"version\":1,\"risk\":\"Unspecified\",\"requiresApproval\":false,\"params\":[]}]}"));
    }

    // ---- param validation (policy bước 1) ----

    private static IReadOnlyDictionary<string, string> P(params (string, string)[] kv) =>
        kv.ToDictionary(x => x.Item1, x => x.Item2);

    [Fact]
    public void Valid_params_pass()
    {
        Assert.True(ParamValidator.Validate(A("probe.identity"), P()).Ok);
        Assert.True(ParamValidator.Validate(A("probe.exit"), P(("code", "3"))).Ok);
        Assert.True(ParamValidator.Validate(A("probe.exit"), P(("code", "-1"))).Ok);
        Assert.True(ParamValidator.Validate(A("probe.sleep"), P(("seconds", "60"))).Ok);
        Assert.True(ParamValidator.Validate(A("probe.sleep"), P(("seconds", "60"), ("child", "true"))).Ok);
        Assert.True(ParamValidator.Validate(A("probe.mark"), P(("dir", @"C:\work\x"))).Ok);
    }

    [Theory]
    [InlineData("probe.exit", "", "")]            // thiếu bắt buộc
    [InlineData("probe.exit", "code", "abc")]     // sai kiểu int
    [InlineData("probe.exit", "code", "1.5")]
    [InlineData("probe.exit", "code", "")]
    [InlineData("probe.exit", "other", "1")]      // tên lạ (và thiếu code)
    [InlineData("probe.sleep", "seconds", "x")]
    [InlineData("probe.spam", "bytes", "ten")]
    [InlineData("probe.mark", "dir", "")]         // path rỗng
    [InlineData("probe.identity", "x", "y")]      // action không có tham số mà truyền thừa
    public void Invalid_params_fail(string action, string name, string value)
    {
        var values = name == "" ? P() : P((name, value));
        var r = ParamValidator.Validate(A(action), values);
        Assert.False(r.Ok);
        Assert.False(string.IsNullOrEmpty(r.Error));
    }

    [Fact]
    public void Bool_param_must_be_true_or_false_and_extra_params_are_rejected()
    {
        Assert.False(ParamValidator.Validate(A("probe.sleep"), P(("seconds", "1"), ("child", "yes"))).Ok);
        Assert.False(ParamValidator.Validate(A("probe.sleep"), P(("seconds", "1"), ("extra", "1"))).Ok);
        Assert.False(ParamValidator.Validate(A("probe.mark"), P(("dir", "a\0b"))).Ok);
    }

    [Fact]
    public void Fingerprint_and_canonical_json_are_order_independent_and_sensitive_to_values()
    {
        var a = P(("seconds", "1"), ("child", "true"));
        var b = P(("child", "true"), ("seconds", "1"));
        Assert.Equal(ParamValidator.CanonicalJson(a), ParamValidator.CanonicalJson(b));
        Assert.Equal(ParamValidator.Fingerprint("probe.sleep", 1, a), ParamValidator.Fingerprint("probe.sleep", 1, b));
        Assert.NotEqual(ParamValidator.Fingerprint("probe.sleep", 1, a), ParamValidator.Fingerprint("probe.sleep", 1, P(("seconds", "2"), ("child", "true"))));
        Assert.NotEqual(ParamValidator.Fingerprint("probe.sleep", 1, a), ParamValidator.Fingerprint("probe.sleep", 2, a));
        Assert.StartsWith("{\"child\"", ParamValidator.CanonicalJson(a));
    }

    // ---- policy bước 3–5 ----

    [Theory]
    [InlineData("probe.identity", 1, PolicyOutcome.Allow)]
    [InlineData("probe.exit", 1, PolicyOutcome.Allow)]
    [InlineData("probe.sleep", 1, PolicyOutcome.Allow)]
    [InlineData("probe.mark", 1, PolicyOutcome.RequireApproval)]   // requiresApproval
    public void Human_decisions(string id, int v, PolicyOutcome expected)
    {
        var d = Policy.Decide(Human, A(id, v));
        Assert.Equal(expected, d.Outcome);
        Assert.Equal("g1-1", d.Version);
    }

    [Theory]
    [InlineData("probe.identity", 1, PolicyOutcome.Allow)]          // Read
    [InlineData("system.hostname", 1, PolicyOutcome.Allow)]
    [InlineData("probe.exit", 1, PolicyOutcome.RequireApproval)]    // agent, risk > Read
    [InlineData("probe.spam", 1, PolicyOutcome.RequireApproval)]
    [InlineData("probe.sleep", 1, PolicyOutcome.RequireApproval)]
    [InlineData("probe.mark", 1, PolicyOutcome.Deny)]               // agent, risk >= Modify
    public void Agent_decisions(string id, int v, PolicyOutcome expected)
    {
        var d = Policy.Decide(Agent, A(id, v));
        Assert.Equal(expected, d.Outcome);
        Assert.False(string.IsNullOrEmpty(d.Reason));
    }

    [Theory]
    [InlineData(RiskClass.Modify)]
    [InlineData(RiskClass.DeviceControl)]
    [InlineData(RiskClass.Admin)]
    public void Agent_is_denied_for_every_risk_at_or_above_Modify_even_without_approval_flag(RiskClass risk)
    {
        var action = new CatalogAction("x.y", 1, risk, false, Array.Empty<ParamDef>());
        Assert.Equal(PolicyOutcome.Deny, Policy.Decide(Agent, action).Outcome);
        Assert.Equal(PolicyOutcome.Deny, Policy.Decide(Agent, action with { RequiresApproval = true }).Outcome);
    }

    [Fact]
    public void Human_with_requiresApproval_is_RequireApproval_for_any_risk()
    {
        var action = new CatalogAction("x.y", 1, RiskClass.Read, true, Array.Empty<ParamDef>());
        Assert.Equal(PolicyOutcome.RequireApproval, Policy.Decide(Human, action).Outcome);
    }

    [Fact]
    public void Only_human_can_decide_approvals()
    {
        Assert.True(PolicyEngine.CanDecideApproval(Human));
        Assert.False(PolicyEngine.CanDecideApproval(Agent));
        Assert.False(PolicyEngine.CanDecideApproval(new Principal("local-user", PrincipalKind.Agent)));
    }

    // ---- policy bước 2 ----

    [Fact]
    public void CheckWorker_covers_missing_revoked_not_provided_and_ok()
    {
        using var env = new TestEnv();
        var identity1 = A("probe.identity");
        var identity2 = A("probe.identity", 2);

        Assert.Equal(WorkerCheckResult.NotFound, Policy.CheckWorker(null, identity1));

        var noCaps = env.RegisterWorker("w0", "c0", withCapabilities: false);
        Assert.Equal(WorkerCheckResult.ActionNotProvided, Policy.CheckWorker(noCaps, identity1));

        var w = env.RegisterWorker("w1", "c1");
        Assert.Equal(WorkerCheckResult.Ok, Policy.CheckWorker(w, identity1));
        // identity@2 có trong catalog nhưng không Worker nào cung cấp: 409.
        Assert.Equal(WorkerCheckResult.ActionNotProvided, Policy.CheckWorker(w, identity2));
        // Worker cung cấp nhưng catalog không có thì bước 1 đã chặn; ở đây chỉ kiểm snapshot phản ánh đúng.
        Assert.Equal(WorkerCheckResult.ActionNotProvided, Policy.CheckWorker(w, A("probe.exit")));

        Assert.True(env.Workers.Revoke("w1"));
        Assert.Equal(WorkerCheckResult.Revoked, Policy.CheckWorker(env.Workers.Get("w1"), identity1));
    }
}
