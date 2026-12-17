using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>T-205. Các test tên bắt đầu bằng "SDK_" chuyển từ test/config.test.ts của modelcontextprotocol/mcpb.</summary>
public sealed class McpbTests
{
    private static readonly Dictionary<string, string> SystemDirs = new() { ["home"] = "/home/user", ["data"] = "/data" };
    private static readonly Dictionary<string, IReadOnlyList<string>> NoConfig = new();

    private static JsonElement M(string json)
    {
        using var d = JsonDocument.Parse(json);
        return d.RootElement.Clone();
    }

    private static ServerRunSpec? Build(JsonElement m, Dictionary<string, IReadOnlyList<string>>? cfg = null, Dictionary<string, string>? dirs = null) =>
        McpbInstaller.BuildSpec(m, "test", "/ext/path", cfg ?? NoConfig, McpbInstaller.CurrentPlatform(), dirs ?? SystemDirs, "/");

    private const string Base = """{"name":"test-extension","server":{"type":"node","entry_point":"server.js","mcp_config":{"command":"node","args":["server.js","${__dirname}"]}}""";
    private static string With(string extra) => Base + "," + extra + "}";
    private static string Plat(string json) => json.Replace("PLAT", McpbInstaller.CurrentPlatform());

    [Fact] public void SDK_khong_co_mcp_config_tra_null() => Assert.Null(Build(M("""{"name":"x"}""")));

    [Fact]
    public void SDK_thieu_cau_hinh_bat_buoc_tra_null() =>
        Assert.Null(Build(M(With(""" "user_config":{"apiKey":{"type":"string","title":"API Key","description":"API Key","required":true}}"""))));

    [Fact]
    public void SDK_thay_bien_co_ban()
    {
        var s = Build(M(Base + "}"))!;
        Assert.Equal("node", s.Command);
        Assert.Equal(["server.js", "/ext/path"], s.Args);
    }

    [Fact]
    public void SDK_ap_platform_overrides()
    {
        var s = Build(M(Plat("""{"server":{"type":"node","mcp_config":{"command":"default-command","args":["default"], "platform_overrides":{"PLAT":{"command":"platform-command","args":["platform-specific"]}}}}}""")))!;
        Assert.Equal("platform-command", s.Command);
        Assert.Equal(["platform-specific"], s.Args);
    }

    [Fact]
    public void SDK_user_config_mac_dinh()
    {
        var s = Build(M("""{"user_config":{"port":{"type":"number","title":"Port Number","default":8080}}, "server":{"type":"node","mcp_config":{"command":"node","args":["server.js","--port=${user_config.port}"]}}}"""))!;
        Assert.Equal(["server.js", "--port=8080"], s.Args);
    }

    [Fact]
    public void SDK_user_config_mang_trai_thanh_nhieu_tham_so()
    {
        var s = Build(M("""{"user_config":{"paths":{"type":"string","title":"File Paths","default":["/default"],"multiple":true}}, "server":{"type":"node","mcp_config":{"command":"node","args":["server.js","${user_config.paths}"]}}}"""),
            new() { ["paths"] = ["/user/path1", "/user/path2"] })!;
        Assert.Equal(["server.js", "/user/path1", "/user/path2"], s.Args);
    }

    [Fact]
    public void SDK_env_cua_platform_gop_voi_env_goc()
    {
        var s = Build(M(Plat("""{"user_config":{"data_directory":{"type":"directory","title":"Data Directory","required":true}}, "server":{"type":"node","mcp_config":{"command":"node","args":["server.js"], "env":{"DATA_DIR":"${user_config.data_directory}","EXISTING_VAR":"keep-me"}, "platform_overrides":{"PLAT":{"env":{"PATH":"/usr/local/bin:${HOME}/.local/bin"}}}}}}""")),
            new() { ["data_directory"] = ["/custom/data"] }, new() { ["home"] = "/home/user", ["data"] = "/data", ["HOME"] = "/home/user" })!;
        Assert.Equal("/custom/data", s.Env["DATA_DIR"]);
        Assert.Equal("keep-me", s.Env["EXISTING_VAR"]);
        Assert.Equal("/usr/local/bin:/home/user/.local/bin", s.Env["PATH"]);
    }

    [Fact]
    public void SDK_bool_thanh_chuoi()
    {
        var s = Build(M("""{"user_config":{"verbose":{"type":"boolean","title":"Verbose Mode","default":false}}, "server":{"type":"node","mcp_config":{"command":"node","args":["server.js","--verbose=${user_config.verbose}"]}}}"""),
            new() { ["verbose"] = ["true"] })!;
        Assert.Equal(["server.js", "--verbose=true"], s.Args);
    }

    [Fact]
    public void SDK_hasRequiredConfigMissing()
    {
        var m = M("""{"user_config":{"a":{"type":"string","title":"A","required":true},"b":{"type":"string","title":"B","required":true}}}""");
        Assert.True(McpbInstaller.HasRequiredConfigMissing(m, NoConfig));
        Assert.True(McpbInstaller.HasRequiredConfigMissing(m, new Dictionary<string, IReadOnlyList<string>> { ["a"] = ["x"], ["b"] = [""] }));
        Assert.True(McpbInstaller.HasRequiredConfigMissing(m, new Dictionary<string, IReadOnlyList<string>> { ["a"] = ["x"], ["b"] = [] }));
        Assert.False(McpbInstaller.HasRequiredConfigMissing(m, new Dictionary<string, IReadOnlyList<string>> { ["a"] = ["x"], ["b"] = ["y"] }));
        Assert.False(McpbInstaller.HasRequiredConfigMissing(M("{}"), NoConfig));
    }

    [Fact]
    public void Form_tu_manifest_mau_chinh_thuc()
    {
        var m = M(FakeHttp.Fixture("mcpb", "file-system-node.manifest.json"));
        var o = Assert.Single(McpbInstaller.ConfigOptions(m));
        Assert.Equal(("allowed_directories", "directory", true, true), (o.Key, o.Type, o.Multiple, o.Required));
        var s = Build(m, new() { ["allowed_directories"] = ["/a", "/b"] })!;
        Assert.Equal(["/ext/path/server/index.js", "/a", "/b"], s.Args);
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (n, c) in files)
            {
                using var w = new StreamWriter(z.CreateEntry(n).Open());
                w.Write(c);
            }
        return ms.ToArray();
    }

    [Fact]
    public async Task Tai_kiem_sha256_va_giai_nen()
    {
        var bytes = Zip(("manifest.json", FakeHttp.Fixture("mcpb", "file-system-node.manifest.json")), ("server/index.js", "//"));
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var dest = Directory.CreateTempSubdirectory("tbx-mcpb-").FullName;
        try
        {
            using var http = new HttpClient(new BytesHandler(bytes));
            await McpbInstaller.DownloadAndExtractAsync("https://x.test/a.mcpb", sha, dest, http, TestContext.Current.CancellationToken);
            Assert.True(File.Exists(Path.Combine(dest, "server", "index.js")));
            Assert.Equal("Filesystem", McpbInstaller.ReadManifest(dest).GetProperty("name").GetString());

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                McpbInstaller.DownloadAndExtractAsync("https://x.test/a.mcpb", new string('0', 64), dest, http, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                McpbInstaller.DownloadAndExtractAsync("https://x.test/a.mcpb", null, dest, http, TestContext.Current.CancellationToken));
        }
        finally { Directory.Delete(dest, true); }
    }

    [Fact]
    public void Muc_zip_tro_ra_ngoai_bi_chan()
    {
        var dest = Path.Combine(Path.GetTempPath(), "tbx-slip-" + Guid.NewGuid().ToString("N"), "ext");
        try { Assert.Throws<IOException>(() => McpbInstaller.Extract(Zip(("../evil.txt", "x"), ("manifest.json", "{}")), dest)); }
        finally { Directory.Delete(Path.GetDirectoryName(dest)!, true); }
    }

    private sealed class BytesHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}
