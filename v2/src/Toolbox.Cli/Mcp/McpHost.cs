using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Toolbox.Cli.Mcp;

/// <summary>
/// MCP server stdio của Toolbox (R-51), dựng bằng SDK C# chính thức theo hướng dẫn "Getting Started" của SDK.
/// Dùng <c>WithTools&lt;T&gt;</c> thay cho <c>WithToolsFromAssembly</c> để không phải quét assembly bằng reflection dưới NativeAOT.
/// Log đi stderr: stdout chỉ dành cho JSON-RPC.
/// </summary>
public static class McpHost
{
    public static async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Args = args });
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services
            .AddMcpServer(o => o.ServerInfo = new() { Name = "toolbox", Version = ThisAssembly.Version })
            .WithStdioServerTransport()
            .WithTools<ToolboxTools>();
        await builder.Build().RunAsync(ct);
        return 0;
    }
}

internal static class ThisAssembly
{
    public static string Version =>
        typeof(ThisAssembly).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
