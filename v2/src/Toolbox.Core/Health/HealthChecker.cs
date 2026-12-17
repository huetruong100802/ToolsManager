using System.Diagnostics;
using ModelContextProtocol.Client;

namespace Toolbox.Core.Health;

/// <summary>Lệnh chạy một MCP server qua stdio.</summary>
public sealed record StdioServerSpec(string Name, string Command, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string?>? Environment = null, string? WorkingDirectory = null);

/// <summary>Kết quả kiểm sức khoẻ (R-25). <see cref="TokenEstimate"/> ước lượng thô: ~4 ký tự JSON định nghĩa tool một token.</summary>
public sealed record HealthResult(bool Ok, int ToolCount, IReadOnlyList<string> ToolNames, long StartupMs, int TokenEstimate, string? Error);

/// <summary>
/// Kiểm một MCP server thật sự chạy: khởi động theo đúng lệnh, gọi <c>tools/list</c> bằng SDK MCP C# chính thức.
/// Phân loại lỗi (R-26) làm ở T-211.
/// </summary>
public static class HealthChecker
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    public static async Task<HealthResult> CheckAsync(StdioServerSpec spec, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? DefaultTimeout);
        var sw = Stopwatch.StartNew();
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = spec.Name,
                Command = spec.Command,
                Arguments = [.. spec.Arguments],
                EnvironmentVariables = spec.Environment?.ToDictionary(),
                WorkingDirectory = spec.WorkingDirectory,
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: cts.Token);
            var tools = await client.ListToolsAsync(cancellationToken: cts.Token);
            sw.Stop();
            var chars = tools.Sum(t => t.Name.Length + (t.Description?.Length ?? 0) + t.ProtocolTool.InputSchema.GetRawText().Length);
            return new HealthResult(true, tools.Count, tools.Select(t => t.Name).ToList(), sw.ElapsedMilliseconds, (chars + 3) / 4, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new HealthResult(false, 0, [], sw.ElapsedMilliseconds, 0, $"Quá hạn {(timeout ?? DefaultTimeout).TotalSeconds:0} giây khi chờ server trả lời.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new HealthResult(false, 0, [], sw.ElapsedMilliseconds, 0, ex.Message);
        }
    }
}
