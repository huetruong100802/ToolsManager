using ToolBox.ControlPlane.Workflows;

namespace ToolBox.ControlPlane.Execution;

/// <summary>
/// Nền: khi khởi động chuyển execution đang bay sang ReconciliationRequired, rồi mỗi 500 ms chạy
/// <see cref="ExecutionCoordinator.TickAsync"/> (expiry, accept-timeout, dispatch), sau đó
/// <see cref="WorkflowCoordinator.TickAsync"/> (đọc kết quả bước, lan phụ thuộc, submit bước sẵn sàng).
/// Workflow không cần bước phục hồi riêng: mọi trạng thái nằm trong SQLite và được suy lại từ execution.
/// </summary>
public sealed class ExecutionDispatcher : BackgroundService
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(500);

    private readonly ExecutionCoordinator _coordinator;
    private readonly WorkflowCoordinator _workflows;
    private readonly ILogger<ExecutionDispatcher> _log;

    public ExecutionDispatcher(ExecutionCoordinator coordinator, WorkflowCoordinator workflows, ILogger<ExecutionDispatcher> log)
    {
        _coordinator = coordinator;
        _workflows = workflows;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            _coordinator.RecoverAfterRestart();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Restart recovery failed");
        }

        using var timer = new PeriodicTimer(TickInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await _coordinator.TickAsync(stoppingToken);
                    await _workflows.TickAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Dispatcher tick failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // dừng host
        }
    }
}
