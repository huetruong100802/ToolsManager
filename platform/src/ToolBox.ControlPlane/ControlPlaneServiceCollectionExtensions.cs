using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;
using ToolBox.ControlPlane.Workers;
using ToolBox.ControlPlane.Workflows;

namespace ToolBox.ControlPlane;

public static class ControlPlaneServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký lõi Control Plane (tất cả singleton, không interface). Throw ngay khi cấu hình sai, gồm cả guard loopback.
    /// </summary>
    public static IServiceCollection AddControlPlaneCore(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new ControlPlaneOptions();
        configuration.GetSection(ControlPlaneOptions.SectionName).Bind(options);
        return services.AddControlPlaneCore(options);
    }

    public static IServiceCollection AddControlPlaneCore(this IServiceCollection services, ControlPlaneOptions options)
    {
        options.Validate();
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<AuditStore>();
        services.AddSingleton<WorkerStore>();
        services.AddSingleton<EnrollmentStore>();
        services.AddSingleton<ExecutionStore>();
        services.AddSingleton<PrincipalStore>();
        services.AddSingleton(_ => new ActionCatalog());
        services.AddSingleton<PolicyEngine>();
        services.AddSingleton<WorkerSessions>();
        services.AddSingleton<ExecutionCoordinator>();
        services.AddSingleton<WorkflowStore>();
        services.AddSingleton<RunStore>();
        services.AddSingleton<WorkerSelector>();
        services.AddSingleton<WorkflowCoordinator>();
        services.AddHostedService<ExecutionDispatcher>();
        return services;
    }
}
