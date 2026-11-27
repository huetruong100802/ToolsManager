using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Persistence;

namespace ToolBox.ControlPlane.Api;

public static class ExecutionEndpoints
{
    public static object ToDto(ExecutionRecord e) => new
    {
        e.Id,
        e.RequestedBy,
        e.PrincipalKind,
        e.WorkerId,
        e.ActionId,
        e.ActionVersion,
        @params = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(e.ParamsJson),
        e.ParamsFingerprint,
        e.IdempotencyKey,
        state = e.State.ToString(),
        e.StateReason,
        reconcileFrom = e.ReconcileFrom?.ToString(),
        e.PolicyDecision,
        e.PolicyVersion,
        e.ApprovedBy,
        e.TimeoutSeconds,
        e.MaxOutputBytes,
        e.ExpiresAt,
        e.CreatedAt,
        e.DispatchedAt,
        e.StartedAt,
        e.EndedAt,
        e.ExitCode,
        e.Pid,
        e.StdoutBytes,
        e.StderrBytes,
        e.Truncated,
        e.OutputIncomplete,
        e.LastSeq,
    };

    private static IResult ToResult(ExecutionOutcome o)
    {
        if (o.Execution is null)
            return Results.Problem(title: o.Status == 404 ? "Not Found" : o.Status == 409 ? "Conflict" : "Bad Request",
                detail: o.Error, statusCode: o.Status);
        if (o.Status == 403)
            return Results.Problem(title: "Forbidden", detail: o.Error, statusCode: 403,
                extensions: new Dictionary<string, object?> { ["executionId"] = o.Execution.Id });
        if (o.Status >= 400)
            return Results.Problem(title: o.Status == 404 ? "Not Found" : "Conflict", detail: o.Error, statusCode: o.Status,
                extensions: new Dictionary<string, object?> { ["executionId"] = o.Execution.Id });
        return Results.Json(ToDto(o.Execution), statusCode: o.Status);
    }

    public static void MapExecutionEndpoints(this RouteGroupBuilder api, ControlPlaneOptions options)
    {
        api.MapPost("/executions", (HttpContext ctx, SubmitRequest body, ExecutionCoordinator coordinator) =>
            ToResult(coordinator.Submit(ctx.Principal(), body)));

        api.MapGet("/executions", (ExecutionStore store, int? limit, string? workerId, string? state) =>
        {
            ExecutionState? s = null;
            if (!string.IsNullOrWhiteSpace(state))
            {
                if (!Enum.TryParse<ExecutionState>(state, ignoreCase: true, out var parsed))
                    return ApiAuth.BadRequest($"unknown state '{state}'.");
                s = parsed;
            }
            return Results.Ok(store.List(SqliteDatabase.ClampLimit(limit ?? 50), workerId, s).Select(ToDto));
        });

        api.MapGet("/executions/{id}", (string id, ExecutionStore store) =>
        {
            var e = store.Get(id);
            if (e is null) return ApiAuth.NotFound("execution not found");
            // Record phẳng + đuôi output (≤16 KB, UTF-8 lossy).
            var node = System.Text.Json.JsonSerializer.SerializeToNode(ToDto(e),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!.AsObject();
            node["stdoutTail"] = store.Tail(id, "STDOUT");
            node["stderrTail"] = store.Tail(id, "STDERR");
            return Results.Json(node);
        });

        api.MapGet("/executions/{id}/events", (string id, ExecutionStore store, long? afterSeq, int? limit) =>
        {
            if (store.Get(id) is null) return ApiAuth.NotFound("execution not found");
            return Results.Ok(store.ListEvents(id, afterSeq ?? 0, limit ?? 200).Select(ev => new
            {
                ev.Seq,
                ev.Kind,
                ev.At,
                data = Convert.ToBase64String(ev.Data),
            }));
        });

        api.MapPost("/executions/{id}/approve", (HttpContext ctx, string id, ExecutionCoordinator coordinator) =>
            ctx.RequireHuman("approve execution", id) ?? ToResult(coordinator.Approve(ctx.Principal(), id)));

        api.MapPost("/executions/{id}/deny", (HttpContext ctx, string id, ExecutionCoordinator coordinator) =>
            ctx.RequireHuman("deny execution", id) ?? ToResult(coordinator.Deny(ctx.Principal(), id)));

        api.MapPost("/executions/{id}/cancel", async (HttpContext ctx, string id, ExecutionCoordinator coordinator) =>
            ToResult(await coordinator.CancelAsync(ctx.Principal(), id, ctx.RequestAborted)));

        // DevTools tắt thì không map endpoint: framework trả 404 (A-10 chỉ dùng khi bật).
        if (options.DevTools)
        {
            api.MapPost("/dev/executions/{id}/redispatch", async (HttpContext ctx, string id, ExecutionCoordinator coordinator) =>
                ctx.RequireHuman("redispatch execution", id) is { } denied
                    ? denied
                    : ToResult(await coordinator.RedispatchAsync(ctx.Principal(), id, ctx.RequestAborted)));
        }
    }
}
