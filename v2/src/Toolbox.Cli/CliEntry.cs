using System.Text.Json;
using Toolbox.Cli.Mcp;
using Toolbox.Core.Health;

namespace Toolbox.Cli;

/// <summary>
/// Điểm vào dòng lệnh. <c>Toolbox.exe</c> không tham số mở GUI; có tham số thì vào đây (plan §4.1, "một exe").
/// Bộ lệnh đầy đủ của R-50 làm ở T-215/T-503; hiện có <c>mcp</c> (T-003) và <c>check</c> (T-004).
/// </summary>
public static class CliEntry
{
    public static readonly string[] Commands = ["mcp", "check", "version", "help"];

    public static bool IsCommand(string[] args) =>
        args.Length > 0 && (Commands.Contains(args[0]) || args[0] is "--help" or "-h" or "--version");

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr)
    {
        switch (args[0])
        {
            case "mcp":
                return await McpHost.RunAsync(args[1..]);
            case "check":
                return await CheckAsync(args[1..], stdout, stderr);
            case "version" or "--version":
                await stdout.WriteLineAsync(ThisAssembly.Version);
                return 0;
            default:
                await stdout.WriteLineAsync("""
                    Toolbox v2 (đang dựng, P0)
                      toolbox                     mở giao diện
                      toolbox mcp                 chạy MCP server qua stdio
                      toolbox check [--json] -- <lệnh> [tham số…]
                                                  khởi động một MCP server stdio, gọi tools/list và báo kết quả
                      toolbox version
                    """);
                return 0;
        }
    }

    private static async Task<int> CheckAsync(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var json = args.Contains("--json");
        var sep = Array.IndexOf(args, "--");
        if (sep < 0 || sep == args.Length - 1)
        {
            await stderr.WriteLineAsync("Cách dùng: toolbox check [--json] -- <lệnh> [tham số…]");
            return 2;
        }

        var cmd = args[sep + 1];
        var spec = new StdioServerSpec(cmd, cmd, args[(sep + 2)..]);
        var r = await HealthChecker.CheckAsync(spec);
        if (json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(r, CliJson.Default.HealthResult));
        }
        else if (r.Ok)
        {
            await stdout.WriteLineAsync($"Chạy được · {r.ToolCount} tool · ~{r.TokenEstimate} token · khởi động {r.StartupMs} ms");
            foreach (var n in r.ToolNames) await stdout.WriteLineAsync("  " + n);
            if (r.Code != HealthCode.Ok) await stdout.WriteLineAsync($"Cảnh báo [{r.Code}]: {r.Error}");
        }
        else
        {
            await stdout.WriteLineAsync($"Lỗi [{r.Code}] sau {r.StartupMs} ms: {r.Error}");
            if (r.Fix is not null) await stdout.WriteLineAsync("Cách sửa: " + r.Fix);
        }
        return r.Ok ? 0 : 1;
    }
}
