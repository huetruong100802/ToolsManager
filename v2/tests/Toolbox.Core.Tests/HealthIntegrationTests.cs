using Toolbox.Core.Health;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-004: kiểm sức khoẻ một MCP server npm có thật (<c>@modelcontextprotocol/server-everything</c>, server tham chiếu
/// mà tài liệu "Getting Started" của SDK C# dùng). Cần Node/npx và mạng tới registry npm; thiếu npx thì bỏ qua.
/// </summary>
public sealed class HealthIntegrationTests
{
    [Fact, Trait("Category", "Integration")]
    public async Task Server_npm_that_chay_duoc_va_co_tool()
    {
        var npx = FindOnPath(OperatingSystem.IsWindows() ? "npx.cmd" : "npx");
        if (npx is null) Assert.Skip("Không có npx trên PATH.");

        var spec = OperatingSystem.IsWindows()
            ? new StdioServerSpec("everything", "cmd.exe", ["/c", "npx", "-y", "@modelcontextprotocol/server-everything"])
            : new StdioServerSpec("everything", npx, ["-y", "@modelcontextprotocol/server-everything"]);
        var r = await HealthChecker.CheckAsync(spec, TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);
        Assert.True(r.Ok, r.Error);
        Assert.Contains("echo", r.ToolNames);
    }

    private static string? FindOnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, exe)).FirstOrDefault(File.Exists);
}
