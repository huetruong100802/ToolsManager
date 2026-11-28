using System.Text.Json;
using System.Text.Json.Nodes;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Workflows;

namespace ToolBox.ControlPlane.Api;

/// <summary>API workflow và run (plan G3 §5). Duyệt bước dùng POST /executions/{id}/approve có sẵn.</summary>
public static class WorkflowEndpoints
{
    public const int MaxDefinitionBytes = 256 * 1024;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static void MapWorkflowEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/workflows/validate", async (HttpContext ctx, WorkflowCoordinator wf) =>
        {
            var (json, tooBig) = await ReadBody(ctx);
            if (tooBig is not null) return tooBig;
            var errors = wf.Validate(json, out _);
            return Results.Ok(new { ok = errors.Count == 0, errors });
        });

        api.MapPost("/workflows", async (HttpContext ctx, WorkflowCoordinator wf) =>
        {
            var (json, tooBig) = await ReadBody(ctx);
            return tooBig ?? ToResult(wf.Publish(ctx.Principal(), json));
        });

        api.MapPost("/workflows/{id}/versions", async (HttpContext ctx, string id, WorkflowCoordinator wf) =>
        {
            var (json, tooBig) = await ReadBody(ctx);
            return tooBig ?? ToResult(wf.Publish(ctx.Principal(), json, id));
        });

        api.MapGet("/workflows", (WorkflowStore store, RunStore runs, int? limit) =>
            Results.Ok(store.List(SqliteDatabase.ClampLimit(limit ?? 50)).Select(w => WorkflowDto(w, runs))));

        api.MapGet("/workflows/{id}", (string id, WorkflowStore store, RunStore runs) =>
        {
            var w = store.Get(id);
            if (w is null) return ApiAuth.NotFound("workflow not found");
            var node = JsonSerializer.SerializeToNode(WorkflowDto(w, runs), Web)!.AsObject();
            node["versions"] = JsonSerializer.SerializeToNode(store.ListVersions(id).Select(v => new
            {
                v.Version, sha256 = v.DefinitionSha256, v.PublishedBy, v.PublishedAt,
            }), Web);
            node["definition"] = JsonNode.Parse(store.GetVersion(id, w.LatestVersion)!.DefinitionJson);
            return Results.Json(node);
        });

        api.MapGet("/workflows/{id}/versions/{version:int}", (string id, int version, WorkflowStore store) =>
        {
            var v = store.GetVersion(id, version);
            if (v is null) return ApiAuth.NotFound("workflow version not found");
            return Results.Json(new
            {
                workflowId = v.WorkflowId, v.Version, sha256 = v.DefinitionSha256, v.PublishedBy, v.PublishedAt,
                definition = JsonNode.Parse(v.DefinitionJson),
            });
        });

        api.MapPost("/runs", (HttpContext ctx, StartRunRequest body, WorkflowCoordinator wf) =>
            ToResult(wf.StartRun(ctx.Principal(), body)));

        api.MapGet("/runs", (RunStore runs, int? limit, string? state, string? workflowId) =>
        {
            RunState? s = null;
            if (!string.IsNullOrWhiteSpace(state))
            {
                if (!Enum.TryParse<RunState>(state, ignoreCase: true, out var parsed)) return ApiAuth.BadRequest($"unknown state '{state}'.");
                s = parsed;
            }
            return Results.Ok(runs.ListRuns(SqliteDatabase.ClampLimit(limit ?? 50), s, workflowId).Select(r =>
            {
                var steps = runs.ListSteps(r.Id);
                return new
                {
                    r.Id, r.WorkflowId, r.WorkflowVersion, r.RequestedBy, r.PrincipalKind, state = r.State.ToString(), r.StateReason,
                    r.CreatedAt, r.EndedAt, stepCount = steps.Count,
                    stepsDone = steps.Count(x => StepStateMachine.IsTerminal(x.State)),
                };
            }));
        });

        api.MapGet("/runs/{id}", (string id, RunStore runs, WorkflowCoordinator wf, ExecutionStore executions) =>
        {
            var r = runs.GetRun(id);
            return r is null ? ApiAuth.NotFound("run not found") : Results.Json(RunDetail(r, runs, wf, executions));
        });

        api.MapPost("/runs/{id}/cancel", (HttpContext ctx, string id, WorkflowCoordinator wf) =>
            ToResult(wf.CancelRun(ctx.Principal(), id)));
    }

    // ---- DTO ----

    private static object WorkflowDto(WorkflowRecord w, RunStore runs)
    {
        var last = runs.ListRuns(1, null, w.Id).FirstOrDefault();
        return new
        {
            w.Id, w.Name, w.CreatedBy, w.CreatedAt, latestVersion = w.LatestVersion,
            lastRun = last is null ? null : new { last.Id, state = last.State.ToString(), last.CreatedAt },
        };
    }

    public static JsonObject RunDetail(RunRecord r, RunStore runs, WorkflowCoordinator wf, ExecutionStore executions)
    {
        var def = wf.Definition(r.WorkflowId, r.WorkflowVersion);
        var stepDefs = def?.Spec?.Steps?.ToDictionary(s => s.Id!, StringComparer.Ordinal) ?? new Dictionary<string, WorkflowStep>();
        var attempts = runs.ListAttempts(r.Id).ToLookup(a => a.StepId);
        var steps = runs.ListSteps(r.Id).Select(s =>
        {
            stepDefs.TryGetValue(s.StepId, out var sd);
            var current = attempts[s.StepId].FirstOrDefault(a => a.Attempt == s.Attempt);
            var exec = current?.ExecutionId is { } eid ? executions.Get(eid) : null;
            return new
            {
                id = s.StepId,
                action = sd is null ? null : $"{sd.Action}@{sd.ActionVersion}",
                dependsOn = sd?.Deps() ?? Array.Empty<string>(),
                worker = sd?.Worker,
                state = s.State.ToString(), s.StateReason, s.Attempt, maxAttempts = sd?.MaxAttempts() ?? 1,
                s.StartedAt, s.EndedAt,
                execution = exec is null ? null : new
                {
                    exec.Id, state = exec.State.ToString(), exec.StateReason, exec.WorkerId, exec.ExitCode, exec.Pid,
                    exec.StartedAt, exec.EndedAt,
                },
                attempts = attempts[s.StepId].Select(a => new
                {
                    a.Attempt, a.ExecutionId, a.WorkerId, a.CreatedAt, selection = JsonNode.Parse(a.SelectionJson),
                }),
            };
        });
        var node = JsonSerializer.SerializeToNode(new
        {
            r.Id, r.WorkflowId, r.WorkflowVersion, inputs = JsonNode.Parse(r.InputsJson), r.RequestedBy, r.PrincipalKind,
            r.IdempotencyKey, state = r.State.ToString(), r.StateReason, r.CancelRequestedBy, r.CreatedAt, r.EndedAt,
            maxParallel = def?.MaxParallel() ?? WorkflowJson.DefaultMaxParallel, steps,
        }, Web)!.AsObject();
        return node;
    }

    // ---- helpers ----

    private static async Task<(string Json, IResult? Error)> ReadBody(HttpContext ctx)
    {
        if (ctx.Request.ContentLength > MaxDefinitionBytes)
            return ("", Results.Problem(title: "Payload Too Large", detail: $"definition must be at most {MaxDefinitionBytes} bytes.", statusCode: 413));
        using var reader = new StreamReader(ctx.Request.Body);
        var buffer = new char[MaxDefinitionBytes + 1];
        var read = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
        if (read > MaxDefinitionBytes)
            return ("", Results.Problem(title: "Payload Too Large", detail: $"definition must be at most {MaxDefinitionBytes} bytes.", statusCode: 413));
        return (new string(buffer, 0, read), null);
    }

    private static IResult ToResult(WorkflowOutcome o)
    {
        if (o.Status >= 400)
        {
            var ext = new Dictionary<string, object?>();
            if (o.Errors is { Count: > 0 }) ext["errors"] = o.Errors;
            if (o.Run is not null) ext["runId"] = o.Run.Id;
            var title = o.Status switch { 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 409 => "Conflict", _ => "Error" };
            return Results.Problem(title: title, detail: o.Error, statusCode: o.Status, extensions: ext);
        }
        if (o.Version is { } v)
            return Results.Json(new
            {
                workflowId = v.WorkflowId, v.Version, sha256 = v.DefinitionSha256, v.PublishedBy, v.PublishedAt,
            }, statusCode: o.Status);
        return o.Run is { } r2
            ? Results.Json(new
            {
                r2.Id, r2.WorkflowId, r2.WorkflowVersion, r2.RequestedBy, state = r2.State.ToString(), r2.StateReason, r2.CreatedAt,
            }, statusCode: o.Status)
            : Results.StatusCode(o.Status);
    }
}
