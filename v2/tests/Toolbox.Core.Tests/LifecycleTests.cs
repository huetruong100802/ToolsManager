using System.Text.Json;
using Toolbox.Core.Clients;
using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>T-214: lock toàn máy + lock dự án (R-16), khác biệt và áp cập nhật (R-17), gỡ đúng thứ tự (R-18).</summary>
public sealed class LifecycleTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TestDb _db = new();
    private string Dir => _db.Dir;
    public void Dispose() => _db.Dispose();

    private static RunSpecResult Brave()
    {
        using var doc = JsonDocument.Parse(FakeHttp.Fixture("serverjson", "npm-secret-env.json"));
        var s = doc.RootElement.Clone();
        return RunSpecBuilder.Build(s, RunSpecBuilder.Options(s).First(o => o.RegistryType == "npm"));
    }

    private (Lifecycle Life, InstalledStore Store, Connections Conns, CodexClient Codex, JsonFileClient Cursor, ToolboxPaths Paths) Setup()
    {
        var codex = new CodexClient(Path.Combine(Dir, "bk"), () => Path.Combine(Dir, "codex", "config.toml"), () => null);
        var cursor = new JsonFileClient("cursor", "Cursor", () => Path.Combine(Dir, "cursor.json"), ".cursor/mcp.json", "mcpServers",
            JsonDialect.Cursor, [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => true, Path.Combine(Dir, "bk"));
        var paths = new ToolboxPaths(Path.Combine(Dir, "data"));
        var store = new InstalledStore(_db.Conn);
        var conns = new Connections(_db.Conn);
        var life = new Lifecycle(store, conns, null, new Dictionary<string, IClientAdapter> { ["codex"] = codex, ["cursor"] = cursor }, paths);
        return (life, store, conns, codex, cursor, paths);
    }

    [Fact]
    public async Task Cai_cap_nhat_go_mcp()
    {
        var (life, store, conns, codex, cursor, paths) = Setup();
        var r = Brave();
        var values = new Dictionary<string, string> { ["BRAVE_API_KEY"] = "k-bi-mat" };
        var meta = McpInstallMeta.From(r, "@brave/brave-search-mcp-server", values);
        Assert.DoesNotContain("k-bi-mat", meta.ToJson()); // lock không chứa bí mật

        var pkg = Path.Combine(paths.Packages, "brave");
        Directory.CreateDirectory(pkg);
        var id = store.Add("mcp", "io.github.brave/brave-search-mcp-server", r.Version, null, pkg, meta.ToJson());
        var project = Path.Combine(Dir, "proj");
        Directory.CreateDirectory(project);
        var name = ClientNames.FromRegistry("io.github.brave/brave-search-mcp-server");
        var (spec, _) = RunSpecBuilder.Resolve(r with { Spec = r.Spec with { Name = name } }, values);
        await conns.ConnectAsync(id, codex, ClientScope.User, spec!, Ct);
        await conns.ConnectAsync(id, cursor, ClientScope.Project(project), spec!, Ct);
        ProjectLock.Put(project, new("mcp", "io.github.brave/brave-search-mcp-server", "npm", "@brave/brave-search-mcp-server", r.Version, null, "2026-12-17T00:00:00Z"));
        Assert.Equal("2.2.0", Assert.Single(ProjectLock.Read(project)).Version);

        // Bản mới: đổi phiên bản gói, thêm một biến bắt buộc.
        var next = r with
        {
            Version = "2.3.0",
            Spec = r.Spec with { Args = [.. r.Spec.Args.SkipLast(1), "@brave/brave-search-mcp-server@2.3.0"],
                Env = new Dictionary<string, string>(r.Spec.Env) { ["BRAVE_REGION"] = "${input:BRAVE_REGION}" } },
            Inputs = [.. r.Inputs, new InputVariable("BRAVE_REGION", "Vùng", false, true, null, null)],
        };
        var diff = UpdateDiff.Compare(McpInstallMeta.FromJson(store.Get(id)!.MetaJson!).AsResult(store.Get(id)!.Version), next);
        Assert.Contains("Phiên bản: 2.2.0 → 2.3.0", diff);
        Assert.Contains("Biến mới: BRAVE_REGION (bắt buộc)", diff);
        Assert.Contains(diff, d => d.StartsWith("Tham số:", StringComparison.Ordinal));
        Assert.DoesNotContain(diff, d => d.Contains("k-bi-mat"));

        // Thiếu biến bắt buộc mới (và bí mật không có DPAPI ngoài Windows): không đổi gì.
        var missing = await life.ApplyMcpUpdateAsync(id, next, null, new Dictionary<string, string> { ["BRAVE_API_KEY"] = "k-bi-mat" }, Ct);
        Assert.Equal(["BRAVE_REGION"], missing);
        Assert.Equal("2.2.0", store.Get(id)!.Version);

        Assert.Empty(await life.ApplyMcpUpdateAsync(id, next, null,
            new Dictionary<string, string> { ["BRAVE_API_KEY"] = "k-bi-mat", ["BRAVE_REGION"] = "vn" }, Ct));
        Assert.Equal("2.3.0", store.Get(id)!.Version);
        var written = codex.Read(ClientScope.User).Single(e => e.Name == name).Spec;
        Assert.Equal("@brave/brave-search-mcp-server@2.3.0", written.Args[^1]);
        Assert.Equal("vn", written.Env["BRAVE_REGION"]);
        Assert.Contains("\"BRAVE_REGION\": \"vn\"", store.Get(id)!.MetaJson); // giá trị thường được giữ
        Assert.All(Connections.Check(conns.List(), new Dictionary<string, IClientAdapter> { ["codex"] = codex, ["cursor"] = cursor }),
            x => Assert.Equal(DriftState.Khop, x.State));

        // Gỡ: client trước, rồi file Toolbox quản lý, rồi lock.
        var notes = await life.RemoveAsync(id, Ct);
        Assert.Empty(notes);
        Assert.Empty(codex.Read(ClientScope.User));
        Assert.Empty(cursor.Read(ClientScope.Project(project)));
        Assert.False(Directory.Exists(pkg));
        Assert.Empty(conns.List());
        Assert.Null(store.Get(id));
        Assert.Empty(ProjectLock.Read(project));
    }

    [Fact]
    public async Task Khong_xoa_thu_khong_quan_ly()
    {
        var (life, store, _, _, _, _) = Setup();
        var outside = Path.Combine(Dir, "ngoai");
        Directory.CreateDirectory(outside);
        var id = store.Add("tool", "x", "1", null, outside, null);
        var notes = await life.RemoveAsync(id, Ct);
        Assert.True(Directory.Exists(outside));
        Assert.Contains(notes, n => n.Contains(outside));
    }

    [Fact]
    public async Task Go_skill_giu_thu_muc_da_sua()
    {
        var (life, store, _, _, _, _) = Setup();
        var src = Path.Combine(Dir, "src", "demo");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "SKILL.md"), "---\nname: demo\ndescription: d\n---\n");
        var project = Path.Combine(Dir, "proj");
        Directory.CreateDirectory(project);
        var r = SkillInstaller.Install(src, "demo", ["claude-code", "codex"], ClientScope.Project(project), "acme/skills", "github");
        var id = store.Add("skill", "demo", null, r.Hash, null, new SkillInstallMeta(r.Dirs, ["claude-code", "codex"], project).ToJson());
        File.AppendAllText(Path.Combine(r.Dirs[1], "SKILL.md"), "sửa tay\n");

        var notes = await life.RemoveAsync(id, Ct);
        Assert.False(Directory.Exists(r.Dirs[0]));
        Assert.True(Directory.Exists(r.Dirs[1]));
        Assert.Single(notes);
        Assert.Empty(SkillInstaller.ReadLock(project));
    }

    [Fact]
    public void Lock_du_an_on_dinh_va_sap_xep()
    {
        var project = Path.Combine(Dir, "p");
        ProjectLock.Put(project, new("skill", "b", "acme/x", null, null, "h", "t"));
        ProjectLock.Put(project, new("mcp", "a", "npm", "a-pkg", "1.0.0", null, "t"));
        var text = File.ReadAllText(ProjectLock.PathOf(project));
        Assert.True(text.IndexOf("\"mcp:a\"", StringComparison.Ordinal) < text.IndexOf("\"skill:b\"", StringComparison.Ordinal));
        Assert.DoesNotContain("null", text);
        Assert.EndsWith("}\n", text);
        ProjectLock.Remove(project, "skill", "b");
        Assert.Equal("a", Assert.Single(ProjectLock.Read(project)).Name);
    }
}
