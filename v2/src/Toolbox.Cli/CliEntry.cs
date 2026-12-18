using System.Text.Json;
using Toolbox.Cli.Mcp;
using Toolbox.Core;
using Toolbox.Core.Health;

namespace Toolbox.Cli;

/// <summary>
/// Điểm vào dòng lệnh. <c>Toolbox.exe</c> không tham số mở GUI; có tham số thì vào đây (plan §4.1, "một exe").
/// R-50: <c>mcp</c> (T-003), <c>check</c> (T-004, T-211), <c>search/show/add/remove/connect/status</c> (T-215); <c>run/logs/project/propose</c> (T-503).
/// </summary>
public static class CliEntry
{
    public static readonly string[] Commands = ["mcp", "search", "show", "add", "remove", "connect", "check", "status", "outdated", "update", "prune", "run", "logs", "project", "propose", "version", "help"];

    public static bool IsCommand(string[] args) =>
        args.Length > 0 && (Commands.Contains(args[0]) || args[0] is "--help" or "-h" or "--version");

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct = default)
    {
        switch (args[0])
        {
            case "add" or "remove" or "connect" or "update" or "prune" when args.Contains("--agent"):
                await stderr.WriteLineAsync("Lỗi: " + AgentCommands.AgentCannotInstall(args[0]));
                return 3;
            case "run" or "logs" or "project" or "propose":
            {
                var aa = new Args(args[1..]);
                var ac = new AgentCommands(stdout, stderr, ToolboxPaths.Default());
                return args[0] switch
                {
                    "run" => await ac.RunAsync(aa, ct),
                    "logs" => await ac.LogsAsync(aa),
                    "project" => await ac.ProjectAsync(aa, ct),
                    _ => await ac.ProposeAsync(aa),
                };
            }
            case "mcp":
                return await McpHost.RunAsync(args[1..]);
            case "check" when args.Contains("--"):
                return await CheckAsync(args[1..], stdout, stderr);
            case "search" or "show" or "add" or "remove" or "connect" or "check" or "status" or "outdated" or "update" or "prune":
                var a = new Args(args[1..]);
                var cmd = new Commands(stdout, stderr, ToolboxPaths.Default(), prompt: Console.IsInputRedirected ? null : ReadSecret);
                return args[0] switch
                {
                    "search" => await cmd.SearchAsync(a),
                    "show" => await cmd.ShowAsync(a),
                    "add" => await cmd.AddAsync(a),
                    "remove" => await cmd.RemoveAsync(a),
                    "connect" => await cmd.ConnectAsync(a),
                    "check" when a.Positional.Count == 1 => await cmd.CheckInstalledAsync(a),
                    "check" => await CheckAsync([], stdout, stderr),
                    "outdated" => await cmd.OutdatedAsync(a),
                    "update" => await cmd.UpdateAsync(a),
                    "prune" => await cmd.PruneAsync(a),
                    _ => await cmd.StatusAsync(a),
                };
            case "version" or "--version":
                await stdout.WriteLineAsync(ThisAssembly.Version);
                return 0;
            default:
                await stdout.WriteLineAsync("""
                    Toolbox v2 (đang dựng)
                      toolbox                         mở giao diện
                      toolbox search <từ> [--kind mcp|skill|plugin] [--sync]
                      toolbox show <tên>              các cách cài, lệnh, biến cần nhập, runtime
                      toolbox add <tên> [--client a,b] [--project <thư mục>] [--set K=V]… [--no-check]
                                                      cài, ghi vào client, kiểm; bí mật lấy từ biến môi trường cùng tên
                      toolbox connect <tên> --client a,b [--project <thư mục>]
                      toolbox remove <tên> [--project <thư mục> | --all]
                                                      gỡ khỏi một nơi (mặc định máy này); --all gỡ mọi bản
                      toolbox check <tên> [--project <thư mục>] | check -- <lệnh> [tham số…]
                      toolbox outdated [--offline] [--all-rows]
                                                      nơi nào dùng bản cũ (thoát 1 nếu có)
                      toolbox update <tên> [--project <thư mục> | --all] [--latest]
                                                      lên bản mới cho một nơi hoặc mọi nơi
                      toolbox prune [--dry-run]       gỡ các bản không còn nơi nào dùng
                      toolbox status                  đã cài, lệch/mất, client, runtime
                      toolbox project [thư mục]       stack, task mise, công cụ, lần chạy gần đây
                      toolbox project init [thư mục]  tạo mise.toml theo stack và .toolbox/project.toml (không ghi đè)
                      toolbox project sync [thư mục]  cài đủ công cụ dự án cần (dự án phải được tin)
                      toolbox run <task> [--project <thư mục>] [--wait <giây>] [--hold] [--agent <tên>]
                                                      chạy task mise và các task nó cần (dự án phải được tin)
                      toolbox logs [id] [--project <thư mục>] [--tail <số dòng>]
                      toolbox propose <tên> --agent <tên agent> [--reason "…"] [--pin <bản>]
                                                      agent đề xuất cài; người dùng duyệt ở Toolbox
                      toolbox mcp [--agent <tên>]     chạy MCP server qua stdio
                      toolbox version
                    Mọi lệnh nhận --json. Agent gọi kèm --agent <tên> (thêm agent ở Cài đặt › Agent). Client: claude-code, codex, cursor, vscode, claude-desktop.
                    """);
                return 0;
        }
    }

    /// <summary>Hỏi bí mật không hiện chữ (chỉ khi có terminal).</summary>
    private static string? ReadSecret(string label)
    {
        Console.Error.Write(label + ": ");
        var sb = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
            if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
        Console.Error.WriteLine();
        return sb.ToString();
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
