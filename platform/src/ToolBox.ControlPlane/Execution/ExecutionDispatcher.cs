namespace ToolBox.ControlPlane.Execution;

/// <summary>
/// Nền: khi khởi động chuyển execution đang bay sang ReconciliationRequired, rồi mỗi 500 ms chạy
/// <see cref="ExecutionCoordinator.TickAsync"/> (expiry, accept-timeout, dispatch).
/// </summary>
public sealed class ExecutionDispatcher : BackgroundService
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(500);

    private readonly ExecutionCoordinator _coordinator;
    private readonly ILogger<ExecutionDispatcher> _log;

    public ExecutionDispatcher(ExecutionCoordinator coordinator, ILogger<ExecutionDispatcher> log)
    {
        _coordinator = coordinator;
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
