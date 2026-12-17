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
    /// <summary><c>toolbox mcp [--agent &lt;tên&gt;]</c>. Tên agent khớp agent người dùng thêm ở Cài đặt › Agent (T-501).</summary>
    public static async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        var a = new Args(args);
        McpSession.Configure(Toolbox.Core.ToolboxPaths.Default(), a.Value("--agent"));
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services
            .AddMcpServer(o => o.ServerInfo = new() { Name = "toolbox", Version = ThisAssembly.Version })
            .WithStdioServerTransport()
            .WithTools<ToolboxTools>();
        try { await builder.Build().RunAsync(ct); }
        finally { McpSession.Tasks.StopAll(); } // phiên kết thúc: dừng mọi tác vụ phiên đã bật (v1 SessionRuns)
        return 0;
    }
}

internal static class ThisAssembly
{
    /// <summary>
    /// Số phiên bản đầy đủ, giữ hậu tố bản thử (<c>2.0.0-beta.1</c>): lấy từ <c>AssemblyInformationalVersion</c> (MSBuild ghi từ
    /// <c>Version</c>), bỏ phần <c>+&lt;commit&gt;</c> SDK nối thêm.
    /// </summary>
    public static string Version
    {
        get
        {
            var info = System.Reflection.CustomAttributeExtensions
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(ThisAssembly).Assembly)?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info)) return info.Split('+')[0];
            return typeof(ThisAssembly).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }
    }
}
