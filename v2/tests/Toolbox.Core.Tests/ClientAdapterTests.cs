using System.Text.Json.Nodes;
using Toolbox.Core.Clients;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>T-207–T-209: adapter client trên file mẫu trong thư mục tạm (không đụng cấu hình thật của máy).</summary>
public sealed class ClientAdapterTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-clients-").FullName;
    private string Backups => Path.Combine(_dir, "backups");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static readonly ServerRunSpec Brave = ServerRunSpec.Stdio("brave", "npx",
        ["@brave/brave-search-mcp-server@2.0.0"], new Dictionary<string, string> { ["BRAVE_API_KEY"] = "k-1" });

    private static readonly ServerRunSpec Remote = new("docs", SpecType.Http, null, [], new Dictionary<string, string>(),
        "https://example.test/mcp", new Dictionary<string, string> { ["Authorization"] = "Bearer t" });

    private JsonFileClient Json(string id, JsonDialect dialect, string serversKey = "mcpServers", string? projectFile = ".x/mcp.json") =>
        new(id, id, () => Path.Combine(_dir, "user", id + ".json"), projectFile, serversKey, dialect,
            [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => true, Backups);

    // ---------------- JSON (Cursor, VS Code, Claude Desktop) ----------------

    [Fact]
    public async Task Json_chi_thay_muc_cua_minh_giu_khoa_khac_va_sao_luu()
    {
        var client = Json("vscode", JsonDialect.VsCode, "servers");
        var path = client.ConfigPath(ClientScope.User)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """
            { "inputs": [], "servers": { "other": { "type": "stdio", "command": "x" },
              "brave": { "type": "stdio", "command": "old", "args": ["a"], "disabled": true } } }
            """, Ct);

        await client.WriteAsync(ClientScope.User, Brave, Ct);

        var root = JsonNode.Parse(await File.ReadAllTextAsync(path, Ct))!.AsObject();
        Assert.NotNull(root["inputs"]);
        Assert.Equal("x", (string?)root["servers"]!["other"]!["command"]);
        var brave = root["servers"]!["brave"]!;
        Assert.Equal("stdio", (string?)brave["type"]);
        Assert.Equal("npx", (string?)brave["command"]);
        Assert.Equal("k-1", (string?)brave["env"]!["BRAVE_API_KEY"]);
        Assert.True((bool)brave["disabled"]!); // khoá Toolbox không quản được giữ
        Assert.Single(Directory.GetFiles(Path.Combine(Backups, "vscode")));

        var read = client.Read(ClientScope.User);
        Assert.Equal(["other", "brave"], read.Select(e => e.Name));
        Assert.Equal(SpecFingerprint.Of(Brave), SpecFingerprint.Of(read[1].Spec));
    }

    [Fact]
    public async Task Json_tu_xa_theo_dialect()
    {
        var cursor = Json("cursor", JsonDialect.Cursor);
        await cursor.WriteAsync(ClientScope.User, Remote, Ct);
        var entry = JsonNode.Parse(await File.ReadAllTextAsync(cursor.ConfigPath(ClientScope.User)!, Ct))!["mcpServers"]!["docs"]!;
        Assert.Null(entry["type"]); // add-mcp transformCursorConfig: không có type
        Assert.Equal("https://example.test/mcp", (string?)entry["url"]);
        Assert.Equal("Bearer t", (string?)entry["headers"]!["Authorization"]);

        var claude = Json("std", JsonDialect.Standard);
        await claude.WriteAsync(ClientScope.User, Remote with { Type = SpecType.Sse }, Ct);
        var e2 = JsonNode.Parse(await File.ReadAllTextAsync(claude.ConfigPath(ClientScope.User)!, Ct))!["mcpServers"]!["docs"]!;
        Assert.Equal("sse", (string?)e2["type"]);
        Assert.Equal(SpecType.Sse, claude.Read(ClientScope.User).Single().Spec.Type);
    }

    [Fact]
    public async Task Json_co_chu_thich_thi_khong_ghi()
    {
        var client = Json("vscode", JsonDialect.VsCode, "servers");
        var path = client.ConfigPath(ClientScope.User)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string text = "{\n  // của tôi\n  \"servers\": {}\n}\n";
        await File.WriteAllTextAsync(path, text, Ct);
        await Assert.ThrowsAnyAsync<Exception>(() => client.WriteAsync(ClientScope.User, Brave, Ct));
        Assert.Equal(text, await File.ReadAllTextAsync(path, Ct));
    }

    [Fact]
    public async Task Json_sao_luu_giu_toi_da_20_ban()
    {
        var client = Json("cursor", JsonDialect.Cursor);
        for (var i = 0; i < 24; i++) await client.WriteAsync(ClientScope.User, Brave with { Args = [$"pkg@{i}"] }, Ct);
        Assert.Equal(ConfigBackup.Keep, Directory.GetFiles(Path.Combine(Backups, "cursor")).Length);
    }

    [Fact]
    public async Task Json_pham_vi_du_an_va_git_exclude_roi_go()
    {
        var project = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        var client = Json("cursor", JsonDialect.Cursor, projectFile: Path.Combine(".cursor", "mcp.json"));
        var scope = ClientScope.Project(project);

        var note = await client.WriteAsync(scope, Brave, Ct);

        Assert.True(File.Exists(Path.Combine(project, ".cursor", "mcp.json")));
        Assert.False(File.Exists(client.ConfigPath(ClientScope.User)!)); // không đụng phạm vi máy
        Assert.Contains("/.cursor/mcp.json", await File.ReadAllTextAsync(Path.Combine(project, ".git", "info", "exclude"), Ct));
        Assert.NotNull(note);

        await client.RemoveAsync(scope, "brave", Ct);
        Assert.Empty(client.Read(scope));
    }

    // ---------------- Codex (TOML) ----------------

    private CodexClient Codex() => new(Backups, () => Path.Combine(_dir, "codex", "config.toml"), () => null);

    [Fact]
    public async Task Codex_ghi_giu_nguyen_phan_khac_va_khoa_la()
    {
        var codex = Codex();
        var path = codex.ConfigPath(ClientScope.User)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """
            model = "gpt-5" # mô hình

            # server cũ
            [mcp_servers.brave]
            command = "old"
            args = ["a"]
            enabled = false
            startup_timeout_sec = 30.0

            [mcp_servers.brave.env]
            OLD = "1"

            [mcp_servers.brave.tools.search]
            approval_mode = "approve"

            [profiles.fast]
            model = "o4-mini"

            """.Replace("\r\n", "\n"), Ct);

        await codex.WriteAsync(ClientScope.User, Brave, Ct);

        Assert.Equal("""
            model = "gpt-5" # mô hình

            # server cũ
            [mcp_servers.brave]
            command = "npx"
            args = ["@brave/brave-search-mcp-server@2.0.0"]
            enabled = false
            startup_timeout_sec = 30.0

            [mcp_servers.brave.env]
            BRAVE_API_KEY = "k-1"

            [mcp_servers.brave.tools.search]
            approval_mode = "approve"

            [profiles.fast]
            model = "o4-mini"

            """.Replace("\r\n", "\n"), await File.ReadAllTextAsync(path, Ct));
        Assert.Single(Directory.GetFiles(Path.Combine(Backups, "codex")));
        Assert.Equal(SpecFingerprint.Of(Brave), SpecFingerprint.Of(codex.Read(ClientScope.User).Single().Spec));
    }

    [Fact]
    public async Task Codex_file_moi_http_va_ten_can_ngoac()
    {
        var codex = Codex();
        await codex.WriteAsync(ClientScope.User, Remote with { Name = "my docs" }, Ct);
        var path = codex.ConfigPath(ClientScope.User)!;
        Assert.Equal("[mcp_servers.\"my docs\"]\nurl = \"https://example.test/mcp\"\n\n[mcp_servers.\"my docs\".http_headers]\nAuthorization = \"Bearer t\"\n",
            await File.ReadAllTextAsync(path, Ct));
        var read = codex.Read(ClientScope.User).Single();
        Assert.Equal("my docs", read.Name);
        Assert.Equal(SpecType.Http, read.Spec.Type);
        Assert.Equal("Bearer t", read.Spec.Headers["Authorization"]);

        await Assert.ThrowsAsync<NotSupportedException>(() => codex.WriteAsync(ClientScope.User, Remote with { Type = SpecType.Sse }, Ct));
    }

    [Fact]
    public async Task Codex_doi_tu_stdio_sang_http_va_go()
    {
        var codex = Codex();
        var path = codex.ConfigPath(ClientScope.User)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "[mcp_servers.a]\ncommand = \"x\"\n\n[mcp_servers.docs]\ncommand = \"y\"\n[mcp_servers.docs.env]\nK = \"v\"\n\n[tail]\nz = 1\n", Ct);

        await codex.WriteAsync(ClientScope.User, Remote, Ct);
        Assert.Equal("[mcp_servers.a]\ncommand = \"x\"\n\n[mcp_servers.docs]\nurl = \"https://example.test/mcp\"\n\n[mcp_servers.docs.http_headers]\nAuthorization = \"Bearer t\"\n\n[tail]\nz = 1\n",
            await File.ReadAllTextAsync(path, Ct));

        await codex.RemoveAsync(ClientScope.User, "docs", Ct);
        Assert.Equal("[mcp_servers.a]\ncommand = \"x\"\n\n[tail]\nz = 1\n", await File.ReadAllTextAsync(path, Ct));
        Assert.Equal(["a"], codex.Read(ClientScope.User).Select(e => e.Name));
    }

    [Fact]
    public async Task Codex_doc_bang_noi_tuyen_nhung_khong_sua()
    {
        var codex = Codex();
        var path = codex.ConfigPath(ClientScope.User)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string text = "[mcp_servers]\nbrave = { command = \"npx\", args = [\"b\"], env = { K = \"v\" } }\n";
        await File.WriteAllTextAsync(path, text, Ct);

        var read = codex.Read(ClientScope.User).Single();
        Assert.Equal("npx", read.Spec.Command);
        Assert.Equal("v", read.Spec.Env["K"]);

        var e = await Assert.ThrowsAsync<ClientUnavailableException>(() => codex.WriteAsync(ClientScope.User, Brave, Ct));
        Assert.Contains("[mcp_servers.brave]", e.ManualStep);
        Assert.Equal(text, await File.ReadAllTextAsync(path, Ct));
    }

    [Fact]
    public async Task Codex_giu_CRLF_va_escape_chuoi()
    {
        var codex = Codex();
        var path = codex.ConfigPath(ClientScope.User)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "model = \"x\"\r\n", Ct);
        await codex.WriteAsync(ClientScope.User, ServerRunSpec.Stdio("w", @"C:\Program Files\nodejs\npx.cmd", ["a\"b", "x\ny"]), Ct);
        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Equal("model = \"x\"\r\n\r\n[mcp_servers.w]\r\ncommand = \"C:\\\\Program Files\\\\nodejs\\\\npx.cmd\"\r\nargs = [\"a\\\"b\", \"x\\ny\"]\r\n", text);
        var spec = codex.Read(ClientScope.User).Single().Spec;
        Assert.Equal(@"C:\Program Files\nodejs\npx.cmd", spec.Command);
        Assert.Equal(["a\"b", "x\ny"], spec.Args);
    }

    [Fact]
    public async Task Codex_pham_vi_du_an()
    {
        var project = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        var codex = Codex();
        var scope = ClientScope.Project(project);
        var note = await codex.WriteAsync(scope, Brave, Ct);
        Assert.Equal(Path.Combine(project, ".codex", "config.toml"), codex.ConfigPath(scope));
        Assert.True(File.Exists(codex.ConfigPath(scope)));
        Assert.Empty(codex.Read(ClientScope.User));
        Assert.Contains("/.codex/config.toml", await File.ReadAllTextAsync(Path.Combine(project, ".git", "info", "exclude"), Ct));
        Assert.NotNull(note);
    }

    [Fact]
    public async Task Codex_file_hong_thi_bao_loi_khong_ghi()
    {
        var codex = Codex();
        var path = codex.ConfigPath(ClientScope.User)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "[mcp_servers.a\ncommand = ", Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => codex.WriteAsync(ClientScope.User, Brave, Ct));
        Assert.Equal("[mcp_servers.a\ncommand = ", await File.ReadAllTextAsync(path, Ct));
    }

    // ---------------- Claude Code (CLI giả) ----------------

    private string FakeClaude(int exitCode = 0)
    {
        var bin = Path.Combine(_dir, "bin");
        Directory.CreateDirectory(bin);
        var log = Path.Combine(_dir, "claude.log");
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(bin, "claude.cmd");
            File.WriteAllText(cmd, $"@echo off\r\necho ARGS %*>> \"{log}\"\r\nfindstr \"^\" >> \"{log}\"\r\necho.>> \"{log}\"\r\n" +
                (exitCode == 0 ? "exit /b 0\r\n" : $"echo loi gia 1>&2\r\nexit /b {exitCode}\r\n"));
            return cmd;
        }
        var sh = Path.Combine(bin, "claude");
        File.WriteAllText(sh, $"#!/bin/sh\necho \"ARGS $*\" >> '{log}'\ncat >> '{log}'\necho >> '{log}'\n" +
            (exitCode == 0 ? "exit 0\n" : $"echo 'loi gia' >&2\nexit {exitCode}\n"));
        File.SetUnixFileMode(sh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return sh;
    }

    private string ClaudeConfig(string json)
    {
        var path = Path.Combine(_dir, ".claude.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Claude_doc_user_va_du_an_moi_cach_viet_duong_dan()
    {
        var project = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(project);
        var alt = OperatingSystem.IsWindows() ? project.Replace('\\', '/').ToUpperInvariant() : project + "/";
        var root = new JsonObject
        {
            ["mcpServers"] = new JsonObject { ["u"] = new JsonObject { ["type"] = "stdio", ["command"] = "npx", ["args"] = new JsonArray("x"), ["env"] = new JsonObject() } },
            ["projects"] = new JsonObject
            {
                [project] = new JsonObject { ["mcpServers"] = new JsonObject { ["p1"] = new JsonObject { ["type"] = "http", ["url"] = "https://a.test" } } },
                [alt] = new JsonObject { ["mcpServers"] = new JsonObject { ["p2"] = new JsonObject { ["type"] = "sse", ["url"] = "https://b.test" } } },
                [Path.Combine(_dir, "khac")] = new JsonObject { ["mcpServers"] = new JsonObject { ["no"] = new JsonObject { ["command"] = "z" } } },
            },
        };
        var client = new ClaudeCodeClient(ClaudeConfig(root.ToJsonString()), () => null);

        Assert.Equal(["u"], client.Read(ClientScope.User).Select(e => e.Name));
        var proj = client.Read(ClientScope.Project(project));
        Assert.Equal(["p1", "p2"], proj.Select(e => e.Name));
        Assert.Equal(SpecType.Sse, proj[1].Spec.Type);
    }

    [Fact]
    public async Task Claude_ghi_qua_cli_go_truoc_neu_da_co_json_qua_stdin()
    {
        var cli = FakeClaude();
        var config = ClaudeConfig("""{ "mcpServers": { "brave": { "type": "stdio", "command": "old", "args": [] } } }""");
        var client = new ClaudeCodeClient(config, () => cli);

        await client.WriteAsync(ClientScope.User, Brave, Ct);

        var log = (await File.ReadAllTextAsync(Path.Combine(_dir, "claude.log"), Ct)).Replace("\r\n", "\n");
        var remove = log.IndexOf("ARGS mcp remove --scope user brave", StringComparison.Ordinal);
        var add = log.IndexOf("ARGS mcp add-json --scope user brave -", StringComparison.Ordinal);
        Assert.True(remove >= 0 && add > remove, log);
        Assert.Contains("""{"type":"stdio","command":"npx","args":["@brave/brave-search-mcp-server@2.0.0"],"env":{"BRAVE_API_KEY":"k-1"}}""", log);
        Assert.DoesNotContain("k-1", log[..add]); // bí mật không nằm trên dòng lệnh
    }

    [Fact]
    public async Task Claude_loi_cli_va_thieu_cli()
    {
        var failing = new ClaudeCodeClient(ClaudeConfig("{}"), () => FakeClaude(exitCode: 1));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => failing.WriteAsync(ClientScope.User, Brave, Ct));
        Assert.Contains("loi gia", e.Message);

        var missing = new ClaudeCodeClient(ClaudeConfig("{}"), () => null);
        var u = await Assert.ThrowsAsync<ClientUnavailableException>(() => missing.WriteAsync(ClientScope.Project(_dir), Brave, Ct));
        Assert.Contains("claude mcp add-json --scope local brave", u.ManualStep);

        await Assert.ThrowsAsync<ArgumentException>(() => missing.WriteAsync(ClientScope.User, Brave with { Name = "a.b" }, Ct));
    }

    // ---------------- Tên, dấu vân tay ----------------

    [Theory]
    [InlineData("io.github.brave/brave-search-mcp-server", "brave-search-mcp-server")]
    [InlineData("ai.autorfp/mcp", "mcp")]
    [InlineData("com.example/my.server v2", "my-server-v2")]
    [InlineData("io.x/...", "server")]
    [InlineData("plain_name", "plain_name")]
    public void Ten_client_tu_ten_registry(string registry, string expected)
    {
        Assert.Equal(expected, ClientNames.FromRegistry(registry));
        Assert.True(ClaudeCodeClient.IsValidName(expected));
    }

    [Fact]
    public void Dau_van_tay_khong_phu_thuoc_thu_tu_env()
    {
        var a = ServerRunSpec.Stdio("x", "npx", ["a"], new Dictionary<string, string> { ["A"] = "1", ["B"] = "2" });
        var b = ServerRunSpec.Stdio("x", "npx", ["a"], new Dictionary<string, string> { ["B"] = "2", ["A"] = "1" });
        Assert.Equal(SpecFingerprint.Of(a), SpecFingerprint.Of(b));
        Assert.NotEqual(SpecFingerprint.Of(a), SpecFingerprint.Of(a with { Args = ["b"] }));
    }
}
