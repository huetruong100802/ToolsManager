using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Api;

public sealed record CreateTokenRequest(int? TtlMinutes, int? MaxUses);

public static class EnrollmentEndpoints
{
    public static void MapEnrollmentEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/enrollment-tokens", (HttpContext ctx, EnrollmentStore store, AuditStore audit, CreateTokenRequest? body) =>
        {
            if (ctx.RequireHuman("create enrollment token") is { } denied) return denied;
            var ttl = body?.TtlMinutes ?? 15;
            var uses = body?.MaxUses ?? 1;
            if (ttl is < 1 or > 60) return ApiAuth.BadRequest("ttlMinutes must be 1..60.");
            if (uses is < 1 or > 10) return ApiAuth.BadRequest("maxUses must be 1..10.");
            var (token, expiresAt) = store.CreateToken(ctx.Principal().Name, ttl, uses);
            audit.Append(ctx.Principal().Name, "admin", "enrollment_token_created", null, $"{{\"ttlMinutes\":{ttl},\"maxUses\":{uses}}}");
            return Results.Ok(new { token, expiresAt });
        });

        api.MapGet("/enrollments", (EnrollmentStore store, string? status, int? limit) =>
        {
            store.ExpireOld();
            return Results.Ok(store.List(string.IsNullOrWhiteSpace(status) ? null : status, SqliteDatabase.ClampLimit(limit ?? 50)));
        });

        api.MapPost("/enrollments/{id}/approve", (HttpContext ctx, string id, EnrollmentStore store, AuditStore audit) =>
            Decide(ctx, id, store, audit, approve: true));
        api.MapPost("/enrollments/{id}/reject", (HttpContext ctx, string id, EnrollmentStore store, AuditStore audit) =>
            Decide(ctx, id, store, audit, approve: false));
    }

    private static IResult Decide(HttpContext ctx, string id, EnrollmentStore store, AuditStore audit, bool approve)
    {
        var verb = approve ? "approve" : "reject";
        if (ctx.RequireHuman($"{verb} enrollment", id) is { } denied) return denied;
        var existing = store.Get(id);
        if (existing is null) return ApiAuth.NotFound("enrollment not found");
        if (!store.Decide(id, approve, ctx.Principal().Name))
            return ApiAuth.Conflict($"enrollment is {existing.Status}; only a pending, unexpired enrollment can be decided.");
        audit.Append(ctx.Principal().Name, "admin", approve ? "enrollment_approved" : "enrollment_rejected", id,
            $"{{\"hostId\":\"{existing.HostId}\",\"context\":\"{existing.Context}\"}}");
        return Results.Ok(store.Get(id));
    }
}
