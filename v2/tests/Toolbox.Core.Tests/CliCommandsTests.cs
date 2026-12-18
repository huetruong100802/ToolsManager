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
    public async Task Moi_noi_mot_ban_outdated_update_remove_prune()
    {
        const string name = "ai.autorfp/mcp";
        var proj = Directory.CreateDirectory(Path.Combine(_dir, "shop")).FullName;
        var (code, outp, _) = await Run((c, a) => c.AddAsync(a), name, "--client", "codex", "--set", "api_host=api.eu.autorfp.ai", "--no-check", "--json");
        Assert.True(code == 0, outp);
        (code, outp, _) = await Run((c, a) => c.AddAsync(a), name, "--client", "cursor", "--project", proj, "--set", "api_host=api.eu.autorfp.ai", "--no-check", "--json");
        Assert.True(code == 0, outp);

        // Catalog có 1.1.0: outdated thoát 1, mỗi nơi một dòng.
        var v110 = FakeHttp.Fixture("serverjson", "remote-url-variables.json").Replace("\"version\": \"1.0.0\"", "\"version\": \"1.1.0\"").Replace("{api_host}/mcp", "{api_host}/mcp/v2");
        using (var conn = Schema.OpenAndMigrate(_paths.Database))
            new CatalogStore(conn).Upsert(RegistrySync.OfficialSourceId, new CatalogRecord(CatalogKind.Mcp, name, "1.1.0", null, "x", v110, DateTimeOffset.UtcNow));
        (code, outp, _) = await Run((c, a) => c.OutdatedAsync(a), "--json", "--offline");
        Assert.Equal(1, code);
        var rows = JsonNode.Parse(outp)!.AsArray();
        Assert.Equal(["máy này", "dự án shop"], rows.Select(r => r!["place"]!.GetValue<string>()).Order().Reverse());
        Assert.All(rows, r => Assert.Equal("1.1.0", r!["latest"]!.GetValue<string>()));

        // Dự án ghim đúng 1.0.0: update không tự vượt; --latest thì lên và ghi lại project.toml. Máy này giữ 1.0.0.
        (code, outp, _) = await Run((c, a) => c.UpdateAsync(a), name, "--project", proj, "--json");
        Assert.Equal(1, code);
        Assert.Equal("no-target", JsonNode.Parse(outp)!["code"]!.GetValue<string>());
        (code, outp, _) = await Run((c, a) => c.UpdateAsync(a), name, "--project", proj, "--latest", "--json");
        Assert.True(code == 0, outp);
        Assert.Equal("1.1.0", JsonNode.Parse(outp)!["to"]!.GetValue<string>());
        Assert.Equal("1.1.0", Toolbox.Core.Projects.ProjectFile.Load(proj)!.Mcp.Single().Version);
        Assert.Equal("https://api.eu.autorfp.ai/mcp", _adapters["codex"].Read(ClientScope.User).Single().Spec.Url);

        // Máy này lên 1.1.0: cùng cách cài, cùng giá trị với dòng của dự án → gộp, còn một dòng.
        (code, outp, _) = await Run((c, a) => c.UpdateAsync(a), name, "--json");
        Assert.True(code == 0, outp);
        Assert.Equal("https://api.eu.autorfp.ai/mcp/v2", _adapters["codex"].Read(ClientScope.User).Single().Spec.Url);
        using (var conn = Schema.OpenAndMigrate(_paths.Database)) Assert.Single(new InstalledStore(conn).FindAll("mcp", name));
        (code, _, _) = await Run((c, a) => c.OutdatedAsync(a), "--offline");
        Assert.Equal(0, code);

        // Gỡ khỏi máy này: dự án giữ. Gỡ lần nữa không có --project: báo nơi đang dùng, không gỡ dự án.
        (code, outp, _) = await Run((c, a) => c.RemoveAsync(a), name, "--json");
        Assert.True(code == 0, outp);
        Assert.Contains("dự án shop vẫn dùng bản 1.1.0", outp);
        Assert.Empty(_adapters["codex"].Read(ClientScope.User));
        Assert.Single(_adapters["cursor"].Read(ClientScope.Project(proj)));
        (code, outp, _) = await Run((c, a) => c.RemoveAsync(a), name, "--json");
        Assert.Equal(1, code);
        Assert.Contains("dự án shop", JsonNode.Parse(outp)!["error"]!.GetValue<string>());

        // Dọn kho: dòng không ai dùng.
        using (var conn = Schema.OpenAndMigrate(_paths.Database)) new InstalledStore(conn).Add("mcp", name, "0.9.0", null, null, null);
        (code, outp, _) = await Run((c, a) => c.PruneAsync(a), "--dry-run", "--json");
        Assert.Equal("0.9.0", JsonNode.Parse(outp)!["removed"]![0]!["version"]!.GetValue<string>());
        (code, outp, _) = await Run((c, a) => c.PruneAsync(a));
        Assert.Contains("0.9.0", outp);
        using (var conn = Schema.OpenAndMigrate(_paths.Database)) Assert.Single(new InstalledStore(conn).FindAll("mcp", name));

        (code, _, _) = await Run((c, a) => c.RemoveAsync(a), name, "--project", proj);
        Assert.Equal(0, code);
        Assert.Empty(_adapters["cursor"].Read(ClientScope.Project(proj)));
        Assert.Empty(Toolbox.Core.Projects.ProjectFile.Load(proj)?.Mcp ?? []);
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
