using System.Text.RegularExpressions;
using ToolBox.ControlPlane.Catalog;

namespace ToolBox.ControlPlane.Workflows;

/// <summary>Một lỗi validate: path kiểu JSON (vd "spec.steps[2].dependsOn[0]"), code ổn định để test, message cho người đọc.</summary>
public sealed record WorkflowError(string Path, string Code, string Message);

/// <summary>Kết quả resolve lúc khởi chạy run: giá trị input cuối cùng và param cụ thể của từng bước.</summary>
public sealed record ResolvedRun(
    IReadOnlyDictionary<string, string> Inputs,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> StepParams);

/// <summary>
/// Luật validate của plan G3 §3.2. Trả về toàn bộ lỗi, không dừng ở lỗi đầu tiên.
/// Chỉ đọc; không đụng DB hay Worker.
/// </summary>
public static partial class WorkflowValidator
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}$")]
    private static partial Regex InputNameRegex();

    [GeneratedRegex(@"^\$\{inputs\.([A-Za-z_][A-Za-z0-9_]{0,63})\}$")]
    private static partial Regex ReferenceRegex();

    public static IReadOnlyList<WorkflowError> Validate(WorkflowDefinition d, ActionCatalog catalog, int maxTimeoutSeconds)
    {
        var errors = new List<WorkflowError>();
        void Err(string path, string code, string message) => errors.Add(new WorkflowError(path, code, message));

        if (d.ApiVersion != WorkflowDefinition.ApiVersionV1)
            Err("apiVersion", "api_version", $"apiVersion must be \"{WorkflowDefinition.ApiVersionV1}\"");
        if (d.Kind != WorkflowDefinition.KindWorkflow)
            Err("kind", "kind", "kind must be \"Workflow\"");
        if (d.Metadata?.Id is not { } id || !IdRegex().IsMatch(id))
            Err("metadata.id", "id", "metadata.id must be 1-63 chars of a-z, 0-9 and '-', starting with a letter or digit");
        if (d.Metadata?.Name is { Length: > 200 })
            Err("metadata.name", "name", "metadata.name must be at most 200 characters");

        var spec = d.Spec;
        if (spec is null)
        {
            Err("spec", "spec", "spec is required");
            return errors;
        }
        if (spec.MaxParallel is { } mp && (mp < 1 || mp > WorkflowJson.MaxMaxParallel))
            Err("spec.maxParallel", "max_parallel", $"maxParallel must be 1..{WorkflowJson.MaxMaxParallel}");

        var inputs = spec.Inputs ?? new Dictionary<string, WorkflowInput>();
        foreach (var (name, input) in inputs)
        {
            var p = $"spec.inputs.{name}";
            if (!InputNameRegex().IsMatch(name))
                Err(p, "input_name", "input names must be letters, digits or '_' and not start with a digit");
            if (input?.Type is not { } t || !ParamValidator.Kinds.Contains(t))
            {
                Err($"{p}.type", "input_type", "type must be one of int, bool, path, string");
                continue;
            }
            if (input.Default is { } def && !ParamValidator.ValidateValue(name, t, def).Ok)
                Err($"{p}.default", "input_default", $"default is not a valid {t}");
        }

        var steps = spec.Steps ?? new List<WorkflowStep>();
        if (steps.Count == 0 || steps.Count > WorkflowJson.MaxSteps)
            Err("spec.steps", "steps_count", $"a workflow needs 1..{WorkflowJson.MaxSteps} steps");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (s, i) in steps.Select((s, i) => (s, i)))
        {
            var p = $"spec.steps[{i}]";
            if (s is null) { Err(p, "step", "step must be an object"); continue; }
            if (s.Id is null || !IdRegex().IsMatch(s.Id))
                Err($"{p}.id", "step_id", "step id must be 1-63 chars of a-z, 0-9 and '-'");
            else if (!seen.Add(s.Id))
                Err($"{p}.id", "duplicate_step", $"step id \"{s.Id}\" is used more than once");
        }

        foreach (var (s, i) in steps.Select((s, i) => (s, i)))
        {
            if (s is null) continue;
            var p = $"spec.steps[{i}]";

            foreach (var (dep, j) in s.Deps().Select((x, j) => (x, j)))
            {
                if (dep == s.Id) Err($"{p}.dependsOn[{j}]", "self_dependency", $"step \"{s.Id}\" cannot depend on itself");
                else if (!seen.Contains(dep)) Err($"{p}.dependsOn[{j}]", "unknown_dependency", $"unknown step \"{dep}\"");
            }
            if (s.Deps().Distinct(StringComparer.Ordinal).Count() != s.Deps().Count)
                Err($"{p}.dependsOn", "duplicate_dependency", "dependsOn lists the same step twice");

            CatalogAction? action = null;
            if (string.IsNullOrWhiteSpace(s.Action) || s.ActionVersion is null)
                Err($"{p}.action", "action", "action and actionVersion are required");
            else if ((action = catalog.Find(s.Action, s.ActionVersion.Value)) is null)
                Err($"{p}.action", "unknown_action", $"unknown action {s.Action}@{s.ActionVersion}");

            var values = s.Inputs ?? new Dictionary<string, string>();
            foreach (var (key, value) in values)
            {
                var vp = $"{p}.inputs.{key}";
                var def = action?.Params.FirstOrDefault(x => x.Name == key);
                if (action is not null && def is null) { Err(vp, "unknown_param", $"{action.Key} has no param \"{key}\""); continue; }
                if (value is null) { Err(vp, "param_value", "value must be a string"); continue; }
                if (value.Contains("${", StringComparison.Ordinal))
                {
                    var m = ReferenceRegex().Match(value);
                    if (!m.Success)
                    {
                        Err(vp, "bad_reference", "only a whole value \"${inputs.<name>}\" is allowed");
                        continue;
                    }
                    var name = m.Groups[1].Value;
                    if (!inputs.TryGetValue(name, out var input))
                        Err(vp, "unknown_input", $"input \"{name}\" is not declared in spec.inputs");
                    else if (def is not null && input?.Type is { } t && t != def.Kind && def.Kind != "string")
                        Err(vp, "input_kind", $"input \"{name}\" is {t} but param \"{key}\" needs {def.Kind}");
                }
                else if (def is not null && ParamValidator.ValidateValue(key, def.Kind, value) is { Ok: false } bad)
                    Err(vp, "param_value", bad.Error!);
            }
            if (action is not null)
                foreach (var req in action.Params.Where(x => x.Required && !values.ContainsKey(x.Name)))
                    Err($"{p}.inputs", "missing_param", $"{action.Key} needs param \"{req.Name}\"");

            if (s.Worker is { } w)
            {
                var hasId = !string.IsNullOrWhiteSpace(w.WorkerId);
                var hasCtx = !string.IsNullOrWhiteSpace(w.Context);
                if (hasId == hasCtx)
                    Err($"{p}.worker", "worker", "worker needs exactly one of workerId or context");
                else if (hasCtx && !IsContext(w.Context!))
                    Err($"{p}.worker.context", "worker", "context must be interactive or background");
            }
            if (s.TimeoutSeconds is { } to && (to < 1 || to > maxTimeoutSeconds))
                Err($"{p}.timeoutSeconds", "timeout", $"timeoutSeconds must be 1..{maxTimeoutSeconds}");
            if (s.ScheduleTimeoutSeconds is { } st && (st < 1 || st > WorkflowJson.MaxScheduleTimeoutSeconds))
                Err($"{p}.scheduleTimeoutSeconds", "schedule_timeout", $"scheduleTimeoutSeconds must be 1..{WorkflowJson.MaxScheduleTimeoutSeconds}");
            if (s.Retry?.MaxAttempts is { } ma && (ma < 1 || ma > WorkflowJson.MaxAttemptsLimit))
                Err($"{p}.retry.maxAttempts", "retry", $"retry.maxAttempts must be 1..{WorkflowJson.MaxAttemptsLimit}");
        }

        // Chu trình: chỉ kiểm khi id hợp lệ và mọi dependency tồn tại, để thông báo không bị nhiễu.
        if (!errors.Any(e => e.Code is "step_id" or "duplicate_step" or "unknown_dependency" or "self_dependency" or "step")
            && FindCycle(steps) is { } cycle)
            Err("spec.steps", "cycle", "cycle: " + string.Join(" → ", cycle));

        return errors;
    }

    public static bool IsContext(string c) =>
        c.Equals("interactive", StringComparison.OrdinalIgnoreCase) || c.Equals("background", StringComparison.OrdinalIgnoreCase);

    /// <summary>Thứ tự topo ổn định (Kahn, giữ thứ tự trong file khi có nhiều bước sẵn sàng). Chỉ gọi trên định nghĩa hợp lệ.</summary>
    public static IReadOnlyList<string> TopoOrder(WorkflowDefinition d)
    {
        var steps = d.Spec!.Steps!;
        var order = new List<string>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (order.Count < steps.Count)
        {
            var next = steps.FirstOrDefault(s => !done.Contains(s.Id!) && s.Deps().All(done.Contains))
                       ?? throw new InvalidOperationException("workflow has a cycle");
            done.Add(next.Id!);
            order.Add(next.Id!);
        }
        return order;
    }

    /// <summary>Một chu trình cụ thể (danh sách id, phần tử đầu lặp lại ở cuối), hoặc null.</summary>
    internal static IReadOnlyList<string>? FindCycle(IReadOnlyList<WorkflowStep> steps)
    {
        var byId = steps.Where(s => s?.Id is not null).GroupBy(s => s.Id!).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var color = new Dictionary<string, int>(StringComparer.Ordinal); // 0 trắng, 1 đang thăm, 2 xong
        var stack = new List<string>();

        List<string>? Visit(string id)
        {
            color[id] = 1;
            stack.Add(id);
            foreach (var dep in byId[id].Deps())
            {
                if (!byId.ContainsKey(dep)) continue;
                var c = color.GetValueOrDefault(dep);
                if (c == 1)
                {
                    var start = stack.IndexOf(dep);
                    var cyc = stack.Skip(start).ToList();
                    cyc.Reverse(); // in theo chiều chạy: phụ thuộc trước, bước sau
                    cyc.Add(cyc[0]);
                    return cyc;
                }
                if (c == 0 && Visit(dep) is { } found) return found;
            }
            stack.RemoveAt(stack.Count - 1);
            color[id] = 2;
            return null;
        }

        foreach (var id in byId.Keys)
            if (color.GetValueOrDefault(id) == 0 && Visit(id) is { } cycle)
                return cycle;
        return null;
    }

    /// <summary>
    /// Lúc khởi chạy run: áp default, kiểm kiểu input, thay "${inputs.x}" và kiểm param đầy đủ của từng bước
    /// bằng <see cref="ParamValidator.Validate"/>. Lỗi thì run không được tạo.
    /// </summary>
    public static ResolvedRun? Resolve(WorkflowDefinition d, ActionCatalog catalog, IReadOnlyDictionary<string, string>? given,
        out IReadOnlyList<WorkflowError> errors)
    {
        var list = new List<WorkflowError>();
        var declared = d.Spec?.Inputs ?? new Dictionary<string, WorkflowInput>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        given ??= new Dictionary<string, string>();

        foreach (var key in given.Keys.Where(k => !declared.ContainsKey(k)))
            list.Add(new WorkflowError($"inputs.{key}", "unknown_input", $"workflow has no input \"{key}\""));
        foreach (var (name, input) in declared)
        {
            if (given.TryGetValue(name, out var v))
            {
                if (ParamValidator.ValidateValue(name, input.Type!, v) is { Ok: false })
                    list.Add(new WorkflowError($"inputs.{name}", "input_type", $"input \"{name}\" must be {input.Type}"));
                else values[name] = v;
            }
            else if (input.Default is { } def) values[name] = def;
            else if (input.Required ?? true)
                list.Add(new WorkflowError($"inputs.{name}", "missing_input", $"input \"{name}\" is required"));
        }

        var stepParams = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        if (list.Count == 0)
        {
            foreach (var s in d.Spec!.Steps!)
            {
                var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, value) in s.Inputs ?? new Dictionary<string, string>())
                {
                    var m = ReferenceRegex().Match(value);
                    if (!m.Success) { resolved[key] = value; continue; }
                    // Input optional không có giá trị: bỏ param (action sẽ báo nếu param đó bắt buộc).
                    if (values.TryGetValue(m.Groups[1].Value, out var v)) resolved[key] = v;
                }
                var action = catalog.Find(s.Action!, s.ActionVersion!.Value)!;
                if (ParamValidator.Validate(action, resolved) is { Ok: false } bad)
                    list.Add(new WorkflowError($"steps.{s.Id}", "param_value", bad.Error!));
                stepParams[s.Id!] = resolved;
            }
        }

        errors = list;
        return list.Count == 0 ? new ResolvedRun(values, stepParams) : null;
    }
}
