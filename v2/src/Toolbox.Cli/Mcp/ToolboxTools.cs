using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Toolbox.Cli.Mcp;

/// <summary>
/// Công cụ MCP của Toolbox. Hiện chỉ có <c>ping</c> để kiểm khung (T-003); 8 công cụ của R-51 làm ở T-502.
/// </summary>
[McpServerToolType]
public sealed class ToolboxTools
{
    [McpServerTool(Name = "ping", ReadOnly = true), Description("Kiểm Toolbox còn trả lời. Trả về 'pong' kèm phiên bản.")]
    public static string Ping() => $"pong (toolbox {ThisAssembly.Version})";
}
