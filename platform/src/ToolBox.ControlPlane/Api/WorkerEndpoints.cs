using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Api;

public static class WorkerEndpoints
{
    public static object ToDto(WorkerRecord w, WorkerSessions sessions) => new
    {
        w.Id,
        w.HostId,
        w.Hostname,
        w.Context,
        w.Os,
        w.Arch,
        w.WorkerVersion,
        w.Status,
        w.ApprovedBy,
        w.CreatedAt,
        w.RevokedAt,
        w.LastSeenAt,
        w.LastPid,
        online = w.Status == WorkerStatus.Active && sessions.IsOnline(w.Id),
        w.CapabilitiesAt,
        capabilities = WorkerStore.ParseCapabilities(w.CapabilitiesJson),
    };

    public static void MapWorkerEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/workers", (WorkerStore store, WorkerSessions sessions, int? limit) =>
            Results.Ok(store.List(SqliteDatabase.ClampLimit(limit ?? 50)).Select(w => ToDto(w, sessions))));

        api.MapGet("/workers/{id}", (string id, WorkerStore store, WorkerSessions sessions) =>
            store.Get(id) is { } w ? Results.Ok(ToDto(w, sessions)) : ApiAuth.NotFound("worker not found"));

        api.MapPost("/workers/{id}/revoke", (HttpContext ctx, string id, WorkerStore store, WorkerSessions sessions, AuditStore audit,
            ILogger<WorkerStore> log) =>
        {
            if (ctx.RequireHuman("revoke worker", id) is { } denied) return denied;
            var w = store.Get(id);
            if (w is null) return ApiAuth.NotFound("worker not found");
            if (!store.Revoke(id)) return ApiAuth.Conflict("worker is already revoked.");
            var closed = sessions.Remove(id); // huỷ session đang mở; credential bị từ chối từ lần connect sau
            audit.Append(ctx.Principal().Name, "admin", "worker_revoked", id, $"{{\"sessionClosed\":{(closed ? "true" : "false")}}}");
            log.LogInformation("Worker {WorkerId} revoked by {Principal}; session closed: {Closed}", id, ctx.Principal().Name, closed);
            return Results.Ok(ToDto(store.Get(id)!, sessions));
        });
    }
}
