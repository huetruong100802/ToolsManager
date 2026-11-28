using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Workflows;

namespace ToolBox.ControlPlane.Tests;

public static class Wf
{
    public const string Diamond = """
    {
      "apiVersion": "toolbox.io/workflow/v1", "kind": "Workflow",
      "metadata": { "id": "diamond-demo", "name": "Diamond demo" },
      "spec": {
        "inputs": { "code": { "type": "int" } },
        "steps": [
          { "id": "a", "action": "probe.identity", "actionVersion": 1 },
          { "id": "b", "action": "probe.sleep", "actionVersion": 1, "dependsOn": ["a"], "inputs": { "seconds": "1" },
            "worker": { "context": "background" } },
          { "id": "c", "action": "probe.sleep", "actionVersion": 1, "dependsOn": ["a"], "inputs": { "seconds": "1" },
            "worker": { "context": "interactive" } },
          { "id": "d", "action": "probe.exit", "actionVersion": 1, "dependsOn": ["b", "c"], "inputs": { "code": "${inputs.code}" } }
        ]
      }
    }
    """;

    /// <summary>Định nghĩa tối giản với các bước cho trước (JSON của mảng steps).</summary>
    public static string WithSteps(string stepsJson, string inputs = "{}", string id = "t") => $$"""
    { "apiVersion": "toolbox.io/workflow/v1", "kind": "Workflow", "metadata": { "id": "{{id}}" },
      "spec": { "inputs": {{inputs}}, "steps": {{stepsJson}} } }
    """;

    public static WorkflowDefinition Parse(string json)
    {
        var d = WorkflowJson.TryParse(json, out var err);
        Assert.True(d is not null, err);
        return d!;
    }
}

public class WorkflowValidatorTests
{
    private static readonly ActionCatalog Catalog = TestCatalog.Load();

    private static IReadOnlyList<WorkflowError> Check(string json) => WorkflowValidator.Validate(Wf.Parse(json), Catalog, 600);

    private static void HasCode(IReadOnlyList<WorkflowError> errors, string code) =>
        Assert.True(errors.Any(e => e.Code == code), $"expected {code}, got: {string.Join("; ", errors.Select(e => $"{e.Code} {e.Path}"))}");

    [Fact]
    public void Diamond_is_valid_and_topo_order_respects_dependencies()
    {
        var d = Wf.Parse(Wf.Diamond);
        Assert.Empty(WorkflowValidator.Validate(d, Catalog, 600));
        Assert.Equal(new[] { "a", "b", "c", "d" }, WorkflowValidator.TopoOrder(d));
    }

    [Fact]
    public void Topo_order_puts_dependencies_first_even_when_file_order_is_reversed()
    {
        var d = Wf.Parse(Wf.WithSteps("""
          [ { "id": "z", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["y"] },
            { "id": "y", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["x"] },
            { "id": "x", "action": "probe.identity", "actionVersion": 1 } ]
        """));
        Assert.Empty(WorkflowValidator.Validate(d, Catalog, 600));
        Assert.Equal(new[] { "x", "y", "z" }, WorkflowValidator.TopoOrder(d));
    }

    [Fact]
    public void Unknown_field_is_a_parse_error()
    {
        Assert.Null(WorkflowJson.TryParse("""{ "apiVersion": "toolbox.io/workflow/v1", "bogus": 1 }""", out var err));
        Assert.Contains("bogus", err);
        Assert.Null(WorkflowJson.TryParse("{ not json", out _));
    }

    [Fact]
    public void Header_errors()
    {
        var e = WorkflowValidator.Validate(Wf.Parse("""{ "apiVersion": "v0", "kind": "Job", "metadata": { "id": "Bad_Id" } }"""), Catalog, 600);
        HasCode(e, "api_version");
        HasCode(e, "kind");
        HasCode(e, "id");
        HasCode(e, "spec");
    }

    [Fact]
    public void Duplicate_missing_and_self_dependencies_are_all_reported()
    {
        var e = Check(Wf.WithSteps("""
          [ { "id": "a", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["a"] },
            { "id": "a", "action": "probe.identity", "actionVersion": 1 },
            { "id": "b", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["z"] } ]
        """));
        HasCode(e, "self_dependency");
        HasCode(e, "duplicate_step");
        HasCode(e, "unknown_dependency");
        Assert.Contains(e, x => x.Path == "spec.steps[2].dependsOn[0]");
    }

    [Fact]
    public void Two_node_cycle_lists_both_nodes()
    {
        var e = Check(Wf.WithSteps("""
          [ { "id": "a", "action": "probe.identity", "actionVersion": 1 },
            { "id": "c", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["a", "d"] },
            { "id": "d", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["c"] } ]
        """));
        var cycle = Assert.Single(e, x => x.Code == "cycle");
        Assert.Contains("c", cycle.Message);
        Assert.Contains("d", cycle.Message);
        Assert.DoesNotContain(" a ", cycle.Message);
    }

    [Fact]
    public void Three_node_cycle_is_found()
    {
        var steps = WorkflowJson.TryParse(Wf.WithSteps("""
          [ { "id": "p", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["r"] },
            { "id": "q", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["p"] },
            { "id": "r", "action": "probe.identity", "actionVersion": 1, "dependsOn": ["q"] } ]
        """), out _)!.Spec!.Steps!;
        var cycle = WorkflowValidator.FindCycle(steps)!;
        Assert.Equal(4, cycle.Count);
        Assert.Equal(cycle[0], cycle[^1]);
        Assert.Equal(new[] { "p", "q", "r" }, cycle.Take(3).OrderBy(x => x));
    }

    [Fact]
    public void Action_and_param_errors()
    {
        var e = Check(Wf.WithSteps("""
          [ { "id": "a", "action": "probe.nope", "actionVersion": 1 },
            { "id": "b", "action": "probe.exit", "actionVersion": 1 },
            { "id": "c", "action": "probe.exit", "actionVersion": 1, "inputs": { "code": "three", "extra": "1" } },
            { "id": "d", "action": "probe.identity" } ]
        """));
        HasCode(e, "unknown_action");
        HasCode(e, "missing_param");
        HasCode(e, "param_value");
        HasCode(e, "unknown_param");
        HasCode(e, "action");
    }

    [Theory]
    [InlineData("prefix-${inputs.code}")]
    [InlineData("${inputs.code}${inputs.code}")]
    [InlineData("${env.PATH}")]
    [InlineData("${ inputs.code }")]
    public void Only_whole_value_references_are_allowed(string value)
    {
        var e = Check(Wf.WithSteps($$"""
          [ { "id": "a", "action": "probe.exit", "actionVersion": 1, "inputs": { "code": "{{value}}" } } ]
        """, """{ "code": { "type": "int" } }"""));
        HasCode(e, "bad_reference");
    }

    [Fact]
    public void Reference_to_undeclared_input_or_wrong_kind_is_rejected()
    {
        HasCode(Check(Wf.WithSteps("""
          [ { "id": "a", "action": "probe.exit", "actionVersion": 1, "inputs": { "code": "${inputs.missing}" } } ]
        """)), "unknown_input");
        HasCode(Check(Wf.WithSteps("""
          [ { "id": "a", "action": "probe.exit", "actionVersion": 1, "inputs": { "code": "${inputs.flag}" } } ]
        """, """{ "flag": { "type": "bool" } }""")), "input_kind");
    }

    [Fact]
    public void Limits_and_worker_rules()
    {
        var e = Check($$"""
        { "apiVersion": "toolbox.io/workflow/v1", "kind": "Workflow", "metadata": { "id": "t" },
          "spec": { "maxParallel": 0, "inputs": { "x": { "type": "float" } }, "steps": [
            { "id": "a", "action": "probe.identity", "actionVersion": 1, "worker": { "workerId": "w1", "context": "interactive" },
              "timeoutSeconds": 9999, "retry": { "maxAttempts": 4 }, "scheduleTimeoutSeconds": 0 },
            { "id": "b", "action": "probe.identity", "actionVersion": 1, "worker": { "context": "server" } },
            { "id": "c", "action": "probe.identity", "actionVersion": 1, "worker": {} } ] } }
        """);
        HasCode(e, "max_parallel");
        HasCode(e, "input_type");
        HasCode(e, "worker");
        HasCode(e, "timeout");
        HasCode(e, "retry");
        HasCode(e, "schedule_timeout");
        Assert.Equal(3, e.Count(x => x.Code == "worker"));
    }

    [Fact]
    public void Too_many_steps_is_rejected()
    {
        var steps = string.Join(",", Enumerable.Range(0, 101).Select(i => $$"""{ "id": "s{{i}}", "action": "probe.identity", "actionVersion": 1 }"""));
        HasCode(Check(Wf.WithSteps($"[{steps}]")), "steps_count");
        HasCode(Check(Wf.WithSteps("[]")), "steps_count");
    }

    [Fact]
    public void Resolve_substitutes_inputs_and_applies_defaults()
    {
        var d = Wf.Parse(Wf.WithSteps("""
          [ { "id": "a", "action": "probe.exit", "actionVersion": 1, "inputs": { "code": "${inputs.code}" } },
            { "id": "b", "action": "probe.sleep", "actionVersion": 1, "inputs": { "seconds": "${inputs.secs}" } } ]
        """, """{ "code": { "type": "int" }, "secs": { "type": "int", "default": "2" } }"""));
        Assert.Empty(WorkflowValidator.Validate(d, Catalog, 600));
        var r = WorkflowValidator.Resolve(d, Catalog, new Dictionary<string, string> { ["code"] = "3" }, out var errors);
        Assert.Empty(errors);
        Assert.Equal("3", r!.StepParams["a"]["code"]);
        Assert.Equal("2", r.StepParams["b"]["seconds"]);
        Assert.Equal("2", r.Inputs["secs"]);
    }

    [Fact]
    public void Resolve_reports_missing_unknown_and_mistyped_inputs()
    {
        var d = Wf.Parse(Wf.Diamond);
        WorkflowValidator.Resolve(d, Catalog, null, out var missing);
        Assert.Contains(missing, e => e.Code == "missing_input");
        WorkflowValidator.Resolve(d, Catalog, new Dictionary<string, string> { ["code"] = "x", ["other"] = "1" }, out var bad);
        Assert.Contains(bad, e => e.Code == "input_type");
        Assert.Contains(bad, e => e.Code == "unknown_input");
    }

    [Fact]
    public void Canonical_json_is_stable_regardless_of_key_order_and_whitespace()
    {
        var a = Wf.Parse("""
          { "kind": "Workflow", "apiVersion": "toolbox.io/workflow/v1", "metadata": { "id": "t" },
            "spec": { "inputs": { "b": { "type": "int" }, "a": { "type": "int" } },
              "steps": [ { "id": "s", "action": "probe.exit", "actionVersion": 1, "inputs": { "code": "1" } } ] } }
        """);
        var b = Wf.Parse("""{"apiVersion":"toolbox.io/workflow/v1","kind":"Workflow","metadata":{"id":"t"},"spec":{"inputs":{"a":{"type":"int"},"b":{"type":"int"}},"steps":[{"inputs":{"code":"1"},"actionVersion":1,"action":"probe.exit","id":"s"}]}}""");
        Assert.Equal(WorkflowJson.Canonical(a), WorkflowJson.Canonical(b));
        Assert.Equal(WorkflowJson.Sha256(WorkflowJson.Canonical(a)), WorkflowJson.Sha256(WorkflowJson.Canonical(b)));
        // Canonical JSON parse lại được và giữ nguyên nghĩa.
        Assert.Equal(WorkflowJson.Canonical(a), WorkflowJson.Canonical(Wf.Parse(WorkflowJson.Canonical(a))));
    }
}
