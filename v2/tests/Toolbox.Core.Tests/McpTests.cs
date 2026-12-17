using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Toolbox.Core.Health;

namespace Toolbox.Core.Tests;

/// <summary>T-003 và T-004 ở dạng test: client SDK nói chuyện với MCP server của chính Toolbox.</summary>
public sealed class McpTests
{
    private static StdioServerSpec ToolboxMcp()
    {
        // Toolbox.App build ra Toolbox.dll; chạy bằng `dotnet Toolbox.dll mcp`.
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        var srcApp = Path.Combine(here.Parent!.Parent!.Parent!.Parent!.Parent!.FullName, "src", "Toolbox.App", "bin", here.Parent!.Name, here.Name, "Toolbox.dll");
        return new StdioServerSpec("toolbox", ProbePaths.Dotnet, [srcApp, "mcp"]);
    }

    [Fact]
    public async Task Kiem_suc_khoe_MCP_server_cua_Toolbox()
    {
        var r = await HealthChecker.CheckAsync(ToolboxMcp(), ct: TestContext.Current.CancellationToken);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(McpAgentToolsTests.ToolNames, r.ToolNames.Order(StringComparer.Ordinal));
        Assert.True(r.TokenEstimate > 0);
    }

    [Fact]
    public async Task Goi_status_tra_ve_json()
    {
        var spec = ToolboxMcp();
        using var db = new TestDb(); // thư mục dữ liệu tạm: không đụng thư mục dữ liệu thật của máy
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = spec.Name, Command = spec.Command, Arguments = [.. spec.Arguments],
            EnvironmentVariables = new Dictionary<string, string?> { ["TOOLBOX2_DATA"] = db.Dir },
        }), cancellationToken: TestContext.Current.CancellationToken);
        var result = await client.CallToolAsync("status", cancellationToken: TestContext.Current.CancellationToken);
        Assert.StartsWith("{\"dataDir\"", result.Content.OfType<TextContentBlock>().Single().Text);
    }

    [Fact]
    public async Task Lenh_khong_ton_tai_thi_bao_loi_khong_treo()
    {
        var r = await HealthChecker.CheckAsync(new StdioServerSpec("x", "khong-co-lenh-nay-tbx", []), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(r.Ok);
        Assert.NotNull(r.Error);
    }
}
