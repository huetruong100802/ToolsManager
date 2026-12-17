using System.Text.Json;
using System.Text.Json.Nodes;
using Toolbox.Cli;
using Toolbox.Core;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Data;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>T-215: lệnh CLI trên thư mục dữ liệu tạm, client thật (Codex, Cursor) ghi vào file tạm, không mạng.</summary>
public sealed class CliCommandsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-cli-").FullName;
    private readonly ToolboxPaths _paths;
    private readonly Dictionary<string, IClientAdapter> _adapters;
    private readonly Dictionary<string, string> _env = [];

    public CliCommandsTests()
    {
        _paths = new ToolboxPaths(Path.Combine(_dir, "data"));
        _adapters = new()
        {
            ["codex"] = new CodexClient(_paths.Backups, () => Path.Combine(_dir, "codex", "config.toml"), () => null),
            ["cursor"] = new JsonFileClient("cursor", "Cursor", () => Path.Combine(_dir, "cursor", "mcp.json"), ".cursor/mcp.json", "mcpServers",
                JsonDialect.Cursor, [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => true, _paths.Backups),
        };
        Directory.CreateDirectory(_paths.DataDir);
        using var conn = Schema.OpenAndMigrate(_paths.Database);
        var store = new CatalogStore(conn);
        store.SaveSource(new CatalogSource(RegistrySync.OfficialSourceId, SourceKind.Registry, RegistryClient.OfficialBaseUrl, DateTimeOffset.UtcNow, null));
        foreach (var f in new[] { "remote-url-variables", "npm-secret-env", "cargo" })
        {
            var json = FakeHttp.Fixture("serverjson", f + ".json");
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            store.Upsert(RegistrySync.OfficialSourceId, new CatalogRecord(CatalogKind.Mcp, r.GetProperty("name").GetString()!,
                r.GetProperty("version").GetString(), null, r.GetProperty("description").GetString(), json, DateTimeOffset.UtcNow));
        }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async Task<(int Code, string Out, string Err)> Run(Func<Commands, Args, Task<int>> f, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var cmd = new Commands(o, e, _paths, k => _env.GetValueOrDefault(k), null, _adapters);
        var code = await f(cmd, new Args(args));
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task Show_muc_server_json_so_sai_lay_ten_tu_catalog()
    {
        // Gặp ở J6: catalog riêng ghi payload thiếu trường, show trả name null và không in gì.
        using (var conn = Schema.OpenAndMigrate(_paths.Database))
            new CatalogStore(conn).Upsert(RegistrySync.OfficialSourceId, new CatalogRecord(CatalogKind.Mcp, "io.github.x/so-sai", "0.1",
                "Sơ sài", "Mục thiếu packages", "{}", DateTimeOffset.UtcNow));
        var (code, outp, _) = await Run((c, a) => c.ShowAsync(a), "io.github.x/so-sai", "--json");
        Assert.Equal(0, code);
        var o = JsonNode.Parse(outp)!;
        Assert.Equal(("io.github.x/so-sai", "0.1", "Mục thiếu packages"), (o["name"]!.GetValue<string>(), o["version"]!.GetValue<string>(), o["description"]!.GetValue<string>()));
        (code, outp, _) = await Run((c, a) => c.ShowAsync(a), "io.github.x/so-sai");
        Assert.Contains("io.github.x/so-sai  0.1", outp);
        Assert.Contains("chưa có cách cài", outp);
    }

    [Fact]
    public async Task J1_tim_cai_noi_trang_thai_go()
    {
        var (code, outp, _) = await Run((c, a) => c.SearchAsync(a), "autorfp", "--json");
        Assert.Equal(0, code);
        Assert.Equal("ai.autorfp/mcp", JsonNode.Parse(outp)![0]!["name"]!.GetValue<string>());

        (code, outp, _) = await Run((c, a) => c.ShowAsync(a), "ai.autorfp/mcp", "--json");
        Assert.Equal(0, code);
        Assert.Equal("api_host", JsonNode.Parse(outp)!["options"]![0]!["inputs"]![0]!["id"]!.GetValue<string>());

        // Thiếu biến bắt buộc: báo, không ghi gì.
        (code, outp, _) = await Run((c, a) => c.AddAsync(a), "ai.autorfp/mcp", "--client", "codex", "--no-check", "--json");
        Assert.Equal(1, code);
        Assert.Equal("missing-env", JsonNode.Parse(outp)!["code"]!.GetValue<string>());

        (code, outp, _) = await Run((c, a) => c.AddAsync(a), "ai.autorfp/mcp", "--client", "codex,cursor", "--set", "api_host=api.eu.autorfp.ai", "--no-check", "--json");
        Assert.True(code == 0, outp);
        var result = JsonNode.Parse(outp)!;
        Assert.Equal("mcp", result["clientName"]!.GetValue<string>());
        Assert.All(result["clients"]!.AsArray(), c => Assert.True(c!["ok"]!.GetValue<bool>()));
        Assert.Equal("https://api.eu.autorfp.ai/mcp", _adapters["codex"].Read(ClientScope.User).Single().Spec.Url);

        (code, outp, _) = await Run((c, a) => c.StatusAsync(a), "--json");
        var installed = JsonNode.Parse(outp)!["installed"]![0]!;
        Assert.Equal("ai.autorfp/mcp", installed["name"]!.GetValue<string>());
        Assert.All(installed["connections"]!.AsArray(), c => Assert.Equal("ok", c!["state"]!.GetValue<string>()));

        (code, outp, _) = await Run((c, a) => c.AddAsync(a), "ai.autorfp/mcp", "--client", "codex", "--set", "api_host=x", "--no-check");
        Assert.Equal(1, code); // đã cài

        (code, _, _) = await Run((c, a) => c.RemoveAsync(a), "ai.autorfp/mcp");
        Assert.Equal(0, code);
        Assert.Empty(_adapters["codex"].Read(ClientScope.User));
        Assert.Empty(_adapters["cursor"].Read(ClientScope.User));
        (_, outp, _) = await Run((c, a) => c.StatusAsync(a), "--json");
        Assert.Empty(JsonNode.Parse(outp)!["installed"]!.AsArray());
    }

    [Fact]
    public async Task Bi_mat_chi_tu_bien_moi_truong_va_khong_in_ra()
    {
        if (RuntimeProbe.Probe(Runtime.Node, readVersion: false) is { Found: false }) Assert.Skip("Cần npx trên PATH.");
        var (code, _, err) = await Run((c, a) => c.AddAsync(a), "io.github.brave/brave-search-mcp-server", "--client", "codex", "--set", "BRAVE_API_KEY=lo-ra", "--no-check");
        Assert.Equal(1, code);
        Assert.Contains("secret-on-command-line", err);

        _env["BRAVE_API_KEY"] = "k-bi-mat-123";
        var project = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(project);
        string outp;
        (code, outp, err) = await Run((c, a) => c.AddAsync(a), "io.github.brave/brave-search-mcp-server", "--client", "codex", "--project", project, "--no-check", "--json");
        Assert.True(code == 0, outp + err);
        Assert.DoesNotContain("k-bi-mat-123", outp + err);
        Assert.Contains("[env: BRAVE_API_KEY]", outp); // lệnh hiển thị chỉ có tên biến
        Assert.Equal("k-bi-mat-123", _adapters["codex"].Read(ClientScope.Project(project)).Single().Spec.Env["BRAVE_API_KEY"]);
        Assert.Equal("2.2.0", Assert.Single(ProjectLock.Read(project)).Version);
        Assert.DoesNotContain("k-bi-mat-123", File.ReadAllText(ProjectLock.PathOf(project)));
    }

    [Fact]
    public async Task Goi_chua_ho_tro_va_khong_co()
    {
        var (code, _, err) = await Run((c, a) => c.AddAsync(a), "ai.qompass/bloch", "--no-check");
        Assert.Equal(1, code);
        Assert.Contains("cargo", err);
        (code, _, err) = await Run((c, a) => c.ShowAsync(a), "khong.co/server");
        Assert.Equal(3, code);
        Assert.Contains("toolbox search", err);
    }
}
