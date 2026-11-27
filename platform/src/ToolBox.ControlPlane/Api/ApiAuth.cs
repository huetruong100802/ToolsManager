using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Api;

/// <summary>Xác thực header X-Api-Key cho /api/v1 (trừ /health). Thiếu hoặc sai → 401 ProblemDetails.</summary>
public static class ApiAuth
{
    public const string Header = "X-Api-Key";
    private const string ItemKey = "tb.principal";

    public static IApplicationBuilder UseApiKeyAuth(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var path = ctx.Request.Path;
        if (path.StartsWithSegments("/api/v1") && !path.StartsWithSegments("/api/v1/health"))
        {
            var store = ctx.RequestServices.GetRequiredService<PrincipalStore>();
            var principal = store.Authenticate(ctx.Request.Headers[Header].FirstOrDefault());
            if (principal is null)
            {
                await Results.Problem(title: "Unauthorized", detail: "Missing or invalid X-Api-Key.", statusCode: StatusCodes.Status401Unauthorized)
                    .ExecuteAsync(ctx);
                return;
            }
            ctx.Items[ItemKey] = principal;
        }
        await next();
    });

    public static Principal Principal(this HttpContext ctx) => (Principal)ctx.Items[ItemKey]!;

    /// <summary>Null nếu principal là Human; nếu không trả 403 và ghi audit.</summary>
    public static IResult? RequireHuman(this HttpContext ctx, string what, string? target = null)
    {
        var p = ctx.Principal();
        if (p.IsHuman) return null;
        ctx.RequestServices.GetRequiredService<AuditStore>()
            .Append(p.Name, "security", "forbidden", target, $"{{\"attempted\":\"{what}\"}}");
        return Results.Problem(title: "Forbidden", detail: $"{what} requires a Human principal.", statusCode: StatusCodes.Status403Forbidden);
    }

    public static IResult NotFound(string what) =>
        Results.Problem(title: "Not Found", detail: what, statusCode: StatusCodes.Status404NotFound);

    public static IResult Conflict(string detail) =>
        Results.Problem(title: "Conflict", detail: detail, statusCode: StatusCodes.Status409Conflict);

    public static IResult BadRequest(string detail) =>
        Results.Problem(title: "Bad Request", detail: detail, statusCode: StatusCodes.Status400BadRequest);
}
