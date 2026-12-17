using System.Text.Json;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>T-202–T-204: dựng lệnh từ 11 <c>server.json</c> thật (fixtures/serverjson). Kết quả mong đợi suy tay theo mã VS Code.</summary>
public sealed class RunSpecBuilderTests
{
    private static JsonElement Server(string file)
    {
        using var doc = JsonDocument.Parse(FakeHttp.Fixture("serverjson", file + ".json"));
        return doc.RootElement.Clone();
    }

    private static RunSpecResult First(string file, string registryType)
    {
        var s = Server(file);
        return RunSpecBuilder.Build(s, RunSpecBuilder.Options(s).First(o => o.RegistryType == registryType));
    }

    private static Dictionary<string, string> V(params (string K, string V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    [Fact]
    public void Npm_bien_moi_truong_bi_mat()
    {
        var r = First("npm-secret-env", "npm");
        Assert.Equal("npx", r.Spec.Command);
        Assert.Equal(["--registry", "https://registry.npmjs.org", "@brave/brave-search-mcp-server@2.2.0"], r.Spec.Args);
        Assert.Equal("${input:BRAVE_API_KEY}", r.Spec.Env["BRAVE_API_KEY"]);
        var key = Assert.Single(r.Inputs);
        Assert.True(key.Password && key.IsRequired);

        var (none, missing) = RunSpecBuilder.Resolve(r, V());
        Assert.Null(none);
        Assert.Equal(["BRAVE_API_KEY"], missing);
        var (spec, _) = RunSpecBuilder.Resolve(r, V(("BRAVE_API_KEY", "k-123")));
        Assert.Equal("k-123", spec!.Env["BRAVE_API_KEY"]);
    }

    [Fact]
    public void Npm_runtimeArguments_va_named_khong_gia_tri()
    {
        var r = First("npm-runtime-args", "npm");
        Assert.Equal(["-y", "--package", "@aquex/stage1@0.8.0", "stage1-mcp", "--out", "${input:out}"], r.Spec.Args);
        Assert.Equal("out", Assert.Single(r.Inputs).Id);
        Assert.Empty(r.Notices); // runtimeHint = npx khớp lệnh
    }

    [Fact]
    public void Goi_chay_http_cuc_bo_chua_ho_tro_nhung_co_ban_tu_xa()
    {
        var opts = RunSpecBuilder.Options(Server("npm-http-transport"));
        Assert.False(opts.Single(o => o.RegistryType == "npm").Supported);
        var remote = opts.Single(o => o.IsRemote);
        var r = RunSpecBuilder.Build(Server("npm-http-transport"), remote);
        Assert.Equal((SpecType.Http, "https://sosumi.ai/mcp"), (r.Spec.Type, r.Spec.Url));
    }

    [Fact]
    public void Pypi_tham_so_co_bien_va_mac_dinh()
    {
        var r = First("pypi-arg-variables", "pypi");
        Assert.Equal("uvx", r.Spec.Command);
        Assert.Equal(["--index-url", "https://pypi.org", "mcp-proxy-for-aws@1.1.6", "https://ecs-mcp.${input:region}.api.aws/mcp",
            "--profile", "${input:profile}", "--region", "${input:region}"], r.Spec.Args);
        Assert.Equal(["region", "profile"], r.Inputs.Select(i => i.Id)); // region khai hai lần, gộp
        var (spec, _) = RunSpecBuilder.Resolve(r, V());
        Assert.Equal("https://ecs-mcp.us-east-1.api.aws/mcp", spec!.Args[3]);
        Assert.Equal("default", spec.Args[5]);
    }

    [Fact]
    public void RuntimeHint_khac_lenh_thi_ghi_chu()
    {
        var r = First("pypi-hint-python", "pypi");
        Assert.Equal(["aaaa-nexus-mcp@0.1.1", "-m", "aaaa_nexus_mcp"], r.Spec.Args);
        Assert.Contains(r.Notices, n => n.Contains("'python'"));
    }

    [Fact]
    public void Nuget_bien_moi_truong_ghep_tu_nhieu_bien()
    {
        var r = First("nuget-env-variables", "nuget");
        Assert.Equal("dnx", r.Spec.Command);
        Assert.Equal(["Devart.Mcp.MySql@1.1.0", "--yes", "--source", "https://api.nuget.org/v3/index.json", "--", "run"], r.Spec.Args);
        Assert.Equal(["database", "license_key", "password", "port", "server", "user"], r.Inputs.Select(i => i.Id));
        Assert.True(r.Inputs.Single(i => i.Id == "password").Password);
        var (spec, missing) = RunSpecBuilder.Resolve(r, V(("database", "app"), ("license_key", "L"), ("password", "p")));
        Assert.Empty(missing);
        Assert.Equal("Server=localhost;Port=3306;Database=app;User Id=root;Password=p;License Key=L;", spec!.Env["DEVART_MCP_MYSQL_CONNECTION"]);
    }

    [Fact]
    public void Nuget_runtimeArguments()
    {
        var r = First("nuget-runtime-args", "nuget");
        Assert.Equal(["--yes", "OfficeIMO.Tool@3.5.1", "--yes", "--source", "https://api.nuget.org/v3/index.json", "--", "mcp", "serve", "--stdio"], r.Spec.Args);
        Assert.Equal("OFFICEIMO_MCP_ALLOWED_ROOTS", Assert.Single(r.Inputs).Id);
    }

    [Fact]
    public void Oci_docker_run_va_bien_bi_mat_trong_tham_so()
    {
        var r = First("oci-runtime-args", "oci");
        Assert.Equal("docker", r.Spec.Command);
        Assert.Equal(["run", "-i", "--rm", "-p", "127.0.0.1:8085:8085", "-e", "GITHUB_OAUTH_CALLBACK_PORT=8085",
            "-e", "GITHUB_PERSONAL_ACCESS_TOKEN=${input:token}", "ghcr.io/github/github-mcp-server:2.3.0"], r.Spec.Args);
        var token = Assert.Single(r.Inputs);
        Assert.True(token.Password);
        Assert.False(token.IsRequired);
        var (spec, _) = RunSpecBuilder.Resolve(r, V());
        Assert.Equal("GITHUB_PERSONAL_ACCESS_TOKEN=", spec!.Args[8]);
    }

    [Fact]
    public void Remote_header_bi_mat()
    {
        var s = Server("oci-runtime-args");
        var r = RunSpecBuilder.Build(s, RunSpecBuilder.Options(s).Single(o => o.IsRemote));
        Assert.Equal("https://api.githubcopilot.com/mcp/", r.Spec.Url);
        Assert.Equal("${input:Authorization}", r.Spec.Headers["Authorization"]);
        Assert.True(Assert.Single(r.Inputs).Password);
    }

    [Fact]
    public void Remote_url_co_bien_chon()
    {
        var r = First("remote-url-variables", RunSpecBuilder.Remote);
        Assert.Equal("https://${input:api_host}/mcp", r.Spec.Url);
        var host = Assert.Single(r.Inputs);
        Assert.Equal(["api.autorfp.ai", "api.eu.autorfp.ai", "api.us.autorfp.ai"], host.Options);
        var (spec, _) = RunSpecBuilder.Resolve(r, V(("api_host", "api.eu.autorfp.ai")));
        Assert.Equal("https://api.eu.autorfp.ai/mcp", spec!.Url);
    }

    [Fact]
    public void Cargo_hien_thi_nhung_chua_ho_tro_cai()
    {
        var s = Server("cargo");
        var o = Assert.Single(RunSpecBuilder.Options(s));
        Assert.False(o.Supported);
        Assert.Equal("Gói cargo chưa hỗ trợ cài.", o.Reason);
        Assert.Throws<NotSupportedException>(() => RunSpecBuilder.Build(s, o));
    }

    [Fact]
    public void Mcpb_la_lua_chon_hop_le()
    {
        var opts = RunSpecBuilder.Options(Server("mcpb"));
        Assert.True(opts.Single(o => o.RegistryType == "mcpb").Supported);
        Assert.Null(RunSpecBuilder.CommandFor("mcpb"));
    }
}
