using System.Text.Json.Nodes;
using Toolbox.Core.Agents;
using Toolbox.Core.Catalog;
using Toolbox.Core.Flow;
using Toolbox.Core.Migration;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-601: nhập dữ liệu v1. Dữ liệu v1 ở đây là JSON tự dựng theo đúng tên khoá <c>[DataMember]</c> của v1 (<c>ToolEntry</c>,
/// <c>Workspace</c>, <c>StackDef</c>, <c>StackStep</c>, <c>StackRule</c>, <c>Profile</c>, <c>AgentStore.AgentInfo</c>) và dạng từ điển mặc định
/// của DataContractJsonSerializer (<c>[{"Key":…,"Value":…}]</c>); chưa thử trên dữ liệu v1 thật của người dùng.
/// </summary>
public sealed class V1ImportTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly string _v1 = Directory.CreateTempSubdirectory("tbx-v1-").FullName;
    private readonly string _proj = Directory.CreateTempSubdirectory("tbx-v1-proj-").FullName;
    private readonly string _proj2 = Directory.CreateTempSubdirectory("tbx-v1-proj2-").FullName;

    public void Dispose()
    {
        _db.Dispose();
        foreach (var d in new[] { _v1, _proj, _proj2 })
            try { Directory.Delete(d, true); } catch (IOException) { }
    }

    private void Write(string file, JsonNode node) => File.WriteAllText(Path.Combine(_v1, file), node.ToJsonString());

    private void Sample()
    {
        Write("tools.json", new JsonObject
        {
            ["tools"] = new JsonArray(
                new JsonObject { ["id"] = "npmx", ["name"] = "npm", ["path"] = "", ["command"] = "npm", ["tags"] = new JsonArray(), ["pack"] = "link",
                    ["suffixSource"] = new JsonObject { ["file"] = "package.json", ["jsonPath"] = "scripts", ["template"] = "npm run {id}" } },
                new JsonObject { ["id"] = "lint", ["name"] = "Lint tool", ["path"] = "", ["command"] = "eslint", ["args"] = ".", ["description"] = "Kiểm mã",
                    ["tags"] = new JsonArray(), ["pack"] = "link" },
                new JsonObject { ["id"] = "helpy", ["name"] = "Helpy", ["path"] = "", ["command"] = "helpy", ["tags"] = new JsonArray(), ["pack"] = "link" }),
        });
        Write("workspaces.json", new JsonObject
        {
            ["workspaces"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "w1", ["name"] = "Web app", ["path"] = _proj, ["color"] = 0,
                    ["bindings"] = new JsonArray(new JsonObject { ["kind"] = "npmx" }, new JsonObject { ["kind"] = "lint", ["args"] = "src" },
                        new JsonObject { ["kind"] = "helpy" }),
                    ["customs"] = new JsonArray(new JsonObject { ["id"] = "c1", ["label"] = "Api", ["commandLine"] = "dotnet run", ["cwd"] = "api" }),
                    ["profiles"] = new JsonArray(
                        new JsonObject { ["id"] = "p1", ["label"] = "Api cổng 5001", ["kind"] = "custom", ["action"] = "", ["variant"] = "", ["refId"] = "c1",
                            ["vals"] = new JsonArray(),
                            ["pairs"] = new JsonArray(new JsonObject { ["key"] = "--urls=", ["value"] = "http://localhost:5001" }, new JsonObject { ["key"] = "--name", ["value"] = "a b" }) },
                        new JsonObject { ["id"] = "p2", ["label"] = "Lint nhanh", ["kind"] = "lint", ["action"] = "", ["variant"] = "",
                            ["vals"] = new JsonArray(new JsonObject { ["Key"] = "args", ["Value"] = "--quiet" }) }),
                    ["stacks"] = new JsonArray(
                        new JsonObject
                        {
                            ["id"] = "s1", ["label"] = "Dev đầy đủ", ["onFail"] = "stop",
                            ["steps"] = new JsonArray(
                                new JsonObject { ["kind"] = "lint", ["action"] = "", ["profile"] = "p2", ["wait"] = "exit" },
                                new JsonObject { ["kind"] = "npmx", ["action"] = "build", ["wait"] = "exit", ["group"] = 1, ["timeout"] = 300 },
                                new JsonObject { ["kind"] = "custom", ["action"] = "", ["profile"] = "p1", ["wait"] = "log", ["waitLog"] = "Now listening", ["group"] = 1, ["timeout"] = 90 },
                                new JsonObject { ["kind"] = "npmx", ["action"] = "e2e", ["wait"] = "exit", ["retry"] = 2 },
                                new JsonObject { ["kind"] = "dotnet", ["action"] = "test", ["wait"] = "exit" },
                                new JsonObject { ["kind"] = "helpy", ["action"] = "serve", ["wait"] = "exit" }),
                            ["rules"] = new JsonArray(
                                new JsonObject { ["name"] = "Lỗi kết nối", ["on"] = "log", ["match"] = "ECONNREFUSED", ["do"] = "note" },
                                new JsonObject { ["name"] = "Dọn", ["on"] = "failed", ["do"] = "run", ["target"] = "x" }),
                        },
                        new JsonObject
                        {
                            ["id"] = "s2", ["label"] = "Đồ thị", ["graph"] = true,
                            ["steps"] = new JsonArray(
                                new JsonObject { ["id"] = "api", ["kind"] = "custom", ["action"] = "c1", ["wait"] = "port", ["port"] = 5001 },
                                new JsonObject { ["id"] = "build", ["kind"] = "npmx", ["action"] = "build", ["wait"] = "exit" },
                                new JsonObject { ["id"] = "e2e", ["kind"] = "npmx", ["action"] = "e2e", ["wait"] = "exit", ["needs"] = new JsonArray("api", "build") }),
                        }),
                    ["variableGroups"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "g1", ["label"] = "Dev", ["variables"] = new JsonArray(
                            new JsonObject { ["name"] = "API_KEY", ["value"] = "", ["secret"] = true, ["enc"] = "AQAAANCMnd8BFdERjHoAwE" }),
                    }),
                },
                new JsonObject { ["id"] = "w2", ["name"] = "Mất", ["path"] = Path.Combine(_proj, "khong-co"), ["bindings"] = new JsonArray(), ["customs"] = new JsonArray() },
                new JsonObject
                {
                    ["id"] = "w3", ["name"] = "Có mise", ["path"] = _proj2, ["archived"] = true, ["bindings"] = new JsonArray(),
                    ["customs"] = new JsonArray(new JsonObject { ["id"] = "c9", ["label"] = "Hi", ["commandLine"] = "echo hi" }),
                    ["stacks"] = new JsonArray(new JsonObject { ["id"] = "s9", ["label"] = "Chào", ["steps"] = new JsonArray(
                        new JsonObject { ["kind"] = "custom", ["action"] = "c9", ["wait"] = "exit" }) }),
                }),
        });
        Write("agents.json", new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["id"] = "a1", ["name"] = "Claude Code", ["client"] = "claude", ["workspaceId"] = "w1", ["runMode"] = "none",
                    ["allowRuns"] = new JsonArray("npm run build") },
                new JsonObject { ["id"] = "a2", ["name"] = "Codex", ["client"] = "codex", ["workspaceId"] = "", ["runMode"] = "auto" },
                new JsonObject { ["id"] = "a3", ["name"] = "Cursor", ["client"] = "cursor", ["workspaceId"] = "w2", ["runMode"] = "ask" }),
        });
        File.WriteAllText(Path.Combine(_proj2, "mise.toml"), "[tasks.x]\nrun = \"echo x\"\n");
    }

    private V1ImportReport Run() => V1Import.Run(_db.Conn, _v1, _db.Dir);

    [Fact]
    public void Khong_sua_du_lieu_v1_va_chep_ban_doc()
    {
        Sample();
        var before = Directory.GetFiles(_v1).ToDictionary(f => f, File.ReadAllText);
        var r = Run();
        foreach (var (f, text) in before) Assert.Equal(text, File.ReadAllText(f));
        Assert.Equal(3, Directory.GetFiles(_v1).Length);
        foreach (var f in V1Import.Files) Assert.True(File.Exists(Path.Combine(r.ImportDir, "v1", f)));
        Assert.StartsWith(Path.Combine(_db.Dir, "import-v1"), r.ImportDir);
        Assert.True(File.Exists(r.ReportPath));
    }

    [Fact]
    public void Thu_muc_khong_co_du_lieu_v1_thi_bao_loi()
    {
        Assert.False(V1Import.LooksLikeV1(_v1));
        Assert.Throws<DirectoryNotFoundException>(Run);
    }

    [Fact]
    public void Tool_thanh_muc_tool_cua_nguon_v1()
    {
        Sample();
        Run();
        var store = new CatalogStore(_db.Conn);
        Assert.Equal(3, store.Count(V1Import.SourceId));
        var hit = Assert.Single(store.Search("Lint", CatalogKind.Tool));
        Assert.Equal("Kiểm mã", hit.Description);
        Assert.Contains("\"command\":\"eslint\"", store.GetPayload(V1Import.SourceId, CatalogKind.Tool, "Lint tool"));
        Run(); // nhập lại thay trọn, không nhân đôi
        Assert.Equal(3, store.Count(V1Import.SourceId));
    }

    [Fact]
    public void Workspace_thanh_du_an_chua_tin_thu_muc_mat_thi_bo_qua()
    {
        Sample();
        var r = Run();
        var projects = new ProjectStore(_db.Conn);
        Assert.Contains(projects.Recent(), p => p.Path == Path.GetFullPath(_proj));
        Assert.False(projects.IsTrusted(_proj));
        Assert.Contains(r.Items, i => i.Kind == "Dự án" && i.Name == "Mất" && !i.Imported);
        Assert.Contains(r.Items, i => i.Kind == "Dự án" && i.Name == "Có mise" && i.Detail.Contains("lưu trữ"));
    }

    [Fact]
    public void Workflow_theo_lo_thanh_mise_toml_va_flow_toml()
    {
        Sample();
        var r = Run();
        var mise = MiseFile.Load(Path.Combine(_proj, "mise.toml"));
        // Bước 1: lint với profile args; tham số binding thay tham số tool.
        Assert.Equal("eslint src --quiet", mise.GetRun("dev-day-du-lint"));
        // Lô 2 (group 1) chạy song song, cùng chờ bước 1.
        var build = mise.Get("dev-day-du-build")!;
        Assert.Equal("npm run build", build.Run[0]);
        Assert.Equal(["dev-day-du-lint"], build.Depends);
        Assert.Equal("300s", build.Timeout);
        var api = mise.Get("dev-day-du-custom")!;
        Assert.Equal("dotnet run --urls=http://localhost:5001 --name \"a b\"", api.Run[0]);
        Assert.Equal("{{config_root}}/api", api.Dir);
        Assert.Equal(["dev-day-du-lint"], api.Depends);
        Assert.Null(api.Timeout); // timeout của bước chờ log là ready_timeout
        // Bước 4 chờ cả lô 2.
        Assert.Equal(["dev-day-du-build", "dev-day-du-custom"], mise.Get("dev-day-du-e2e")!.Depends);
        // Task gộp mang tên workflow.
        Assert.Equal(["dev-day-du-lint", "dev-day-du-build", "dev-day-du-custom", "dev-day-du-e2e"], mise.Get("dev-day-du")!.Depends);

        var flow = FlowFile.Load(_proj);
        Assert.Empty(flow.Problems);
        var cfg = flow.Get("dev-day-du-custom")!;
        Assert.Equal("Now listening", cfg.ReadyLog);
        Assert.Equal(TimeSpan.FromSeconds(90), cfg.ReadyTimeout);
        Assert.Contains(cfg.Rules, x => x.On == RuleOn.Log && x.Do == RuleDo.Note && x.Match == "ECONNREFUSED");
        Assert.Contains(cfg.Rules, x => x.On == RuleOn.Failed && x.Do == RuleDo.Stop); // onFail = stop

        // Bước không dựng được: tool dựng sẵn, hậu tố từ bảng khả năng; quy tắc "run" chưa có ở v2.
        Assert.Contains(r.Items, i => i.Kind == "Bước" && i.Name.EndsWith("test") && !i.Imported && i.Detail.Contains("dựng sẵn"));
        Assert.Contains(r.Items, i => i.Kind == "Bước" && i.Name.EndsWith("serve") && !i.Imported && i.Detail.Contains("bảng khả năng"));
        Assert.Contains(r.Items, i => i.Kind == "Quy tắc" && i.Name.EndsWith("Dọn") && !i.Imported);
        Assert.Contains(r.Items, i => i.Kind == "Bước" && i.Name.EndsWith("e2e") && i.Imported && i.Detail.Contains("thử lại"));
    }

    [Fact]
    public void Workflow_do_thi_buoc_khong_cho_thi_buoc_sau_khong_phu_thuoc()
    {
        Sample();
        var r = Run();
        var mise = MiseFile.Load(Path.Combine(_proj, "mise.toml"));
        Assert.Equal("dotnet run", mise.GetRun("do-thi-api"));
        // v1 chờ cổng của api; v2 không chờ cổng nên e2e chỉ chờ build, báo rõ trong báo cáo.
        Assert.Equal(["do-thi-build"], mise.Get("do-thi-e2e")!.Depends);
        Assert.Contains(r.Items, i => i.Name.EndsWith("Đồ thị › api") && i.Detail.Contains("chờ cổng 5001"));
    }

    [Fact]
    public void Du_an_da_co_mise_thi_khong_ghi_de()
    {
        Sample();
        var r = Run();
        Assert.Equal("[tasks.x]\nrun = \"echo x\"\n", File.ReadAllText(Path.Combine(_proj2, "mise.toml")));
        Assert.False(File.Exists(FlowFile.PathOf(_proj2)));
        var item = Assert.Single(r.Items, i => i.Kind == "File workflow" && i.Name == "Có mise");
        Assert.False(item.Imported);
        var copy = Directory.GetDirectories(Path.Combine(r.ImportDir, "projects")).Single();
        Assert.Equal("echo hi", MiseFile.Load(Path.Combine(copy, "mise.toml")).GetRun("chao-c9"));
    }

    [Fact]
    public void Agent_doi_che_do_va_pham_vi_khong_noi_rong()
    {
        Sample();
        new AgentStore(_db.Conn).Add("Codex", null, AgentMode.Ask);
        var r = Run();
        var store = new AgentStore(_db.Conn);
        var claude = store.Find("Claude Code")!;
        Assert.Equal(AgentMode.Deny, claude.Mode); // v1 none → deny
        Assert.Equal(Path.GetFullPath(_proj), claude.ProjectPath);
        Assert.Empty(store.AllowedRuns(claude.Id));
        Assert.Equal(AgentMode.Ask, store.Find("Codex")!.Mode); // đã có ở v2: giữ bản v2
        Assert.Null(store.Find("Cursor")); // workspace mất: không thành agent cả máy
        Assert.Contains(r.Items, i => i.Name == "Cursor" && !i.Imported);
    }

    [Fact]
    public void Bao_cao_chi_ghi_ten_bien_khong_ghi_gia_tri()
    {
        Sample();
        var r = Run();
        var text = File.ReadAllText(r.ReportPath);
        Assert.Contains("API_KEY", text);
        Assert.DoesNotContain("AQAAANCMnd8BFdERjHoAwE", text);
        Assert.Contains("Đã chuyển:", text);
        foreach (var f in Directory.GetFiles(_proj, "*.toml", SearchOption.AllDirectories))
            Assert.DoesNotContain("AQAAANCMnd8BFdERjHoAwE", File.ReadAllText(f));
    }

    [Fact]
    public void Json_hong_thi_bao_trong_bao_cao()
    {
        File.WriteAllText(Path.Combine(_v1, "tools.json"), "{ hỏng");
        var r = Run();
        Assert.Contains(r.Items, i => i.Kind == "File" && i.Name == "tools.json" && !i.Imported);
    }

    [Fact]
    public void Slug_bo_dau_tieng_viet() => Assert.Equal("dev-day-du", V1Import.Slug("Dev đầy đủ", "x"));
}
