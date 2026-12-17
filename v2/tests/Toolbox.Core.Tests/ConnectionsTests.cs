using Toolbox.Core.Clients;
using Toolbox.Core.Data;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>T-210: phạm vi dự án và phát hiện lệch (R-21, R-22) trên client thật (Codex, Cursor) với file tạm.</summary>
public sealed class ConnectionsTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TestDb _db = new();
    private string Dir => _db.Dir;

    public void Dispose() => _db.Dispose();

    private long Installed(string name)
    {
        Db.Exec(_db.Conn, $"INSERT INTO installed (kind, name, installed_at) VALUES ('mcp', '{name}', '2026-12-17T00:00:00Z');");
        return (long)Db.Scalar(_db.Conn, "SELECT last_insert_rowid();")!;
    }

    [Fact]
    public async Task Khop_lech_mat_va_giu_ban_nao()
    {
        var codex = new CodexClient(Path.Combine(Dir, "bk"), () => Path.Combine(Dir, "codex", "config.toml"), () => null);
        var cursor = new JsonFileClient("cursor", "Cursor", () => Path.Combine(Dir, "cursor.json"), ".cursor/mcp.json", "mcpServers",
            JsonDialect.Cursor, [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => true, Path.Combine(Dir, "bk"));
        var adapters = new Dictionary<string, IClientAdapter> { ["codex"] = codex, ["cursor"] = cursor };
        var conns = new Connections(_db.Conn);
        var project = Path.Combine(Dir, "proj");
        Directory.CreateDirectory(project);

        var id = Installed("io.github.x/weather");
        var spec = ServerRunSpec.Stdio(ClientNames.FromRegistry("io.github.x/weather"), "npx", ["weather@1"]);
        await conns.ConnectAsync(id, codex, ClientScope.User, spec, Ct);
        await conns.ConnectAsync(id, codex, ClientScope.Project(project), spec, Ct);
        // Cursor không lưu type: SSE đọc lại thành HTTP; vẫn phải "khớp" vì vân tay lấy từ bản đọc lại.
        var sse = new ServerRunSpec("weather", SpecType.Sse, null, [], new Dictionary<string, string>(), "https://w.test/sse", new Dictionary<string, string>());
        await conns.ConnectAsync(id, cursor, ClientScope.User, sse, Ct);

        var rows = conns.List();
        Assert.Equal(3, rows.Count);
        Assert.All(Connections.Check(rows, adapters), r => Assert.Equal(DriftState.Khop, r.State));
        Assert.Equal(ScopeKind.Project, rows[1].Scope.Kind);

        // Sửa tay bản máy, xoá tay bản dự án.
        var userToml = codex.ConfigPath(ClientScope.User)!;
        await File.WriteAllTextAsync(userToml, (await File.ReadAllTextAsync(userToml, Ct)).Replace("weather@1", "weather@2"), Ct);
        await codex.RemoveAsync(ClientScope.Project(project), "weather", Ct);

        var reports = Connections.Check(conns.List(), adapters);
        Assert.Equal([DriftState.Lech, DriftState.Mat, DriftState.Khop], reports.Select(r => r.State));
        Assert.Equal(["weather@2"], reports[0].Current!.Args);

        // Giữ bản đã sửa tay.
        conns.Accept(reports[0].Connection, reports[0].Current!);
        // Giữ bản của Toolbox: ghi lại.
        await conns.ConnectAsync(id, codex, ClientScope.Project(project), spec, Ct);
        Assert.All(Connections.Check(conns.List(), adapters), r => Assert.Equal(DriftState.Khop, r.State));

        await conns.DisconnectAsync(id, codex, ClientScope.Project(project), "weather", Ct);
        Assert.Equal(2, conns.List().Count);
        Assert.Empty(codex.Read(ClientScope.Project(project)));
        Assert.Single(codex.Read(ClientScope.User));
    }
}
