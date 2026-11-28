using System.Diagnostics;
using System.Reflection;
using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Persistence;

namespace ToolBox.ControlPlane.Api;

public static class SystemEndpoints
{
    public static void MapSystemEndpoints(this RouteGroupBuilder api)
    {
        var version = typeof(SystemEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? "0.0.0";

        api.MapGet("/health", () => Results.Ok(new { status = "ok", version, pid = Environment.ProcessId }));

        api.MapGet("/me", (HttpContext ctx) =>
        {
            var p = ctx.Principal();
            return Results.Ok(new { name = p.Name, kind = p.Kind.ToString() });
        });

        api.MapGet("/actions", (ActionCatalog catalog) => Results.Ok(catalog.All.Select(a => new
        {
            a.ActionId,
            a.Version,
            risk = a.Risk.ToString(),
            a.RequiresApproval,
            @params = a.Params,
        })));

        api.MapGet("/audit", (HttpContext ctx, AuditStore audit, int? limit) =>
            ctx.RequireHuman("audit") ?? Results.Ok(audit.List(SqliteDatabase.ClampLimit(limit ?? 100, 100))));
    }
}
