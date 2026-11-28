using System.Text.Json;
using System.Text.Json.Serialization;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Workflows;

// Định nghĩa workflow (ADR-007 D1): JSON theo WORKFLOW_MODEL.md §2. Trường lạ bị từ chối khi parse.

public sealed class WorkflowDefinition
{
    public const string ApiVersionV1 = "toolbox.io/workflow/v1";
    public const string KindWorkflow = "Workflow";

    public string? ApiVersion { get; set; }
    public string? Kind { get; set; }
    public WorkflowMetadata? Metadata { get; set; }
    public WorkflowSpec? Spec { get; set; }
}

public sealed class WorkflowMetadata
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
}

public sealed class WorkflowSpec
{
    public int? MaxParallel { get; set; }
    public Dictionary<string, WorkflowInput>? Inputs { get; set; }
    public List<WorkflowStep>? Steps { get; set; }
}

public sealed class WorkflowInput
{
    /// <summary>Cùng kind với param của action: int, bool, path, string.</summary>
    public string? Type { get; set; }
    /// <summary>Mặc định true khi không có <see cref="Default"/>.</summary>
    public bool? Required { get; set; }
    public string? Default { get; set; }
}

public sealed class WorkflowStep
{
    public string? Id { get; set; }
    public string? Action { get; set; }
    public int? ActionVersion { get; set; }
    public List<string>? DependsOn { get; set; }
    /// <summary>Param của action. Giá trị là literal hoặc nguyên chuỗi "${inputs.tên}" (ADR-007 D2).</summary>
    public Dictionary<string, string>? Inputs { get; set; }
    public StepWorker? Worker { get; set; }
    public int? TimeoutSeconds { get; set; }
    public int? ScheduleTimeoutSeconds { get; set; }
    public StepRetry? Retry { get; set; }
}

public sealed class StepWorker
{
    public string? WorkerId { get; set; }
    /// <summary>interactive hoặc background (so khớp không phân biệt hoa thường với workers.context).</summary>
    public string? Context { get; set; }
}

public sealed class StepRetry
{
    public int? MaxAttempts { get; set; }
}

public static class WorkflowJson
{
    public const int DefaultMaxParallel = 4;
    public const int MaxMaxParallel = 16;
    public const int MaxSteps = 100;
    public const int MaxAttemptsLimit = 3;
    public const int DefaultScheduleTimeoutSeconds = 30;
    public const int MaxScheduleTimeoutSeconds = 3600;

    public static readonly JsonSerializerOptions ParseOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions CanonicalOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    /// <summary>Parse; lỗi cú pháp hoặc trường lạ trả về thông báo (không throw).</summary>
    public static WorkflowDefinition? TryParse(string json, out string? error)
    {
        try
        {
            var def = JsonSerializer.Deserialize<WorkflowDefinition>(json, ParseOptions);
            error = def is null ? "definition is empty" : null;
            return def;
        }
        catch (JsonException ex)
        {
            error = ex.Path is { Length: > 0 } p ? $"{p}: {FirstLine(ex.Message)}" : FirstLine(ex.Message);
            return null;
        }
    }

    public static WorkflowDefinition? TryParse(JsonElement element, out string? error) => TryParse(element.GetRawText(), out error);

    /// <summary>JSON chuẩn hoá: bỏ null, khoá dictionary sắp xếp theo ordinal. Dùng để lưu và tính SHA-256.</summary>
    public static string Canonical(WorkflowDefinition d)
    {
        var copy = new WorkflowDefinition
        {
            ApiVersion = d.ApiVersion,
            Kind = d.Kind,
            Metadata = d.Metadata,
            Spec = d.Spec is null ? null : new WorkflowSpec
            {
                MaxParallel = d.Spec.MaxParallel,
                Inputs = Sorted(d.Spec.Inputs),
                Steps = d.Spec.Steps?.Select(s => new WorkflowStep
                {
                    Id = s.Id, Action = s.Action, ActionVersion = s.ActionVersion, DependsOn = s.DependsOn,
                    Inputs = Sorted(s.Inputs), Worker = s.Worker, TimeoutSeconds = s.TimeoutSeconds,
                    ScheduleTimeoutSeconds = s.ScheduleTimeoutSeconds, Retry = s.Retry,
                }).ToList(),
            },
        };
        return JsonSerializer.Serialize(copy, CanonicalOptions);
    }

    public static string Sha256(string canonicalJson) => Hashing.Sha256Hex(canonicalJson);

    public static int MaxParallel(this WorkflowDefinition d) => d.Spec?.MaxParallel ?? DefaultMaxParallel;
    public static int MaxAttempts(this WorkflowStep s) => s.Retry?.MaxAttempts ?? 1;
    public static int ScheduleTimeout(this WorkflowStep s) => s.ScheduleTimeoutSeconds ?? DefaultScheduleTimeoutSeconds;
    public static IReadOnlyList<string> Deps(this WorkflowStep s) => (IReadOnlyList<string>?)s.DependsOn ?? Array.Empty<string>();

    private static Dictionary<string, T>? Sorted<T>(Dictionary<string, T>? d) =>
        d?.OrderBy(k => k.Key, StringComparer.Ordinal).ToDictionary(k => k.Key, k => k.Value, StringComparer.Ordinal);

    private static string FirstLine(string s)
    {
        var i = s.IndexOf('\n');
        return (i < 0 ? s : s[..i]).Trim();
    }
}
