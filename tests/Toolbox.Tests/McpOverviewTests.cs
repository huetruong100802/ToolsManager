using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Toolbox.Core;
using Toolbox.Core.Agents;
using Toolbox.Core.Workspaces;
using Toolbox.Mcp;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>
    /// overview thành bản đồ lệnh (1C): lệnh nhóm theo loại kèm trạng thái, tối đa 50 mục, lọc theo nhóm, thư mục con và thư mục
    /// chưa đăng ký chỉ để xem, run nhận id của bản đồ và từ chối id detected:..., phiên toàn máy chỉ xem.
    /// </summary>
    public class McpOverviewTests
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        private sealed class Fixture
        {
            public string Root, Repo, ToolsPath, WorkspacesPath, AgentsPath, ProposalsPath, ActivityPath, WorkspaceId, AgentId, MachineAgentId;
        }

        private static Fixture Create(TempDir dir, int profiles = 0)
        {
            var f = new Fixture
            {
                Root = dir.Path,
                Repo = dir.Combine("repo"),
                ToolsPath = dir.Combine("tools.json"),
                WorkspacesPath = dir.Combine("workspaces.json"),
                AgentsPath = dir.Combine("agents.json"),
                ProposalsPath = dir.Combine("proposals.json"),
                ActivityPath = dir.Combine("activity.jsonl"),
            };
            dir.WriteFile(@"repo\package.json", "{ \"scripts\": { \"dev\": \"vite\", \"test\": \"vitest\" } }");
            dir.WriteFile(@"repo\Makefile", "build:\n\tcc\n");
            dir.WriteFile(@"repo\web\package.json", "{ \"scripts\": { \"serve\": \"x\" } }");
            var library = ToolStore.Load(f.ToolsPath);
            library.Add(ToolPresets.ToEntry(ToolPresets.Find("npm")));   // như thư viện thật sau khi seed preset
            library.Save();

            var workspaces = WorkspaceStore.Load(f.WorkspacesPath);
            var ws = workspaces.Add(new Workspace { Name = "Repo A", Path = f.Repo });
            ws.Bindings.Add(new ToolBinding { ToolId = "npm" });
            for (var i = 0; i < profiles; i++)
                ws.Profiles.Add(new Profile { Id = "p" + i, Label = "profile số " + i, Kind = "npm", ActionId = "dev" });
            workspaces.Save();
            f.WorkspaceId = ws.Id;

            var agents = AgentStore.Load(f.AgentsPath);
            f.AgentId = agents.Add(new AgentRecord { Name = "Claude", WorkspaceId = ws.Id }).Id;
            f.MachineAgentId = agents.Add(new AgentRecord { Name = "Toàn máy" }).Id;
            agents.Save();
            return f;
        }

        private static AgentContext Agent(Fixture f, string id) =>
            new AgentContext { AgentId = id, AgentsPath = f.AgentsPath, ProposalsPath = f.ProposalsPath, ActivityPath = f.ActivityPath };

        private static McpServer Server(Fixture f, bool hasEverything = true) => new McpServer(
            () => ToolStore.Load(f.ToolsPath), f.WorkspaceId, () => WorkspaceStore.Load(f.WorkspacesPath),
            runsDir: Path.Combine(f.Root, "runs"), agent: Agent(f, f.AgentId))
        { CommandExists = _ => hasEverything };

        private static McpServer Machine(Fixture f) => new McpServer(
            () => ToolStore.Load(f.ToolsPath), null, () => WorkspaceStore.Load(f.WorkspacesPath),
            runsDir: Path.Combine(f.Root, "runs"), agent: Agent(f, f.MachineAgentId))
        { CommandExists = _ => true };

        private static Dictionary<string, object> Call(McpServer server, string name, object arguments) =>
            Json.Deserialize<Dictionary<string, object>>(server.Handle(Json.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                ["params"] = new Dictionary<string, object> { ["name"] = name, ["arguments"] = arguments },
            })));

        private static string Text(Dictionary<string, object> r) =>
            (string)((Dictionary<string, object>)((ArrayList)((Dictionary<string, object>)r["result"])["content"])[0])["text"];

        private static bool IsError(Dictionary<string, object> r) => (bool)((Dictionary<string, object>)r["result"])["isError"];

        private static Dictionary<string, object> Data(Dictionary<string, object> r)
        {
            Assert.False(IsError(r), Text(r));
            return Json.Deserialize<Dictionary<string, object>>(Text(r));
        }

        /// <summary>Mọi mục của bản đồ, phẳng ra (nhóm, mục).</summary>
        private static List<(string Category, Dictionary<string, object> Row)> Rows(Dictionary<string, object> data) =>
            ((Dictionary<string, object>)data["commands"])
                .SelectMany(g => ((ArrayList)g.Value).Cast<Dictionary<string, object>>().Select(r => (g.Key, r)))
                .ToList();

        private static string[] Ids(Dictionary<string, object> data) => Rows(data).Select(r => (string)r.Row["id"]).ToArray();

        private static string[] ToolNames(McpServer server)
        {
            var response = Json.Deserialize<Dictionary<string, object>>(server.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"));
            return ((ArrayList)((Dictionary<string, object>)response["result"])["tools"]).Cast<Dictionary<string, object>>().Select(t => (string)t["name"]).ToArray();
        }

        [Fact]
        public void Overview_BanDoLenh_NhomTheoLoai_GiuTruongCu()
        {
            using (var dir = new TempDir())
            {
                var data = Data(Call(Server(Create(dir, profiles: 1)), "overview", new Dictionary<string, object>()));

                Assert.Equal(true, data["registered"]);
                Assert.Equal(1, ((Dictionary<string, object>)data["counts"])["profiles"]);
                Assert.True(data.ContainsKey("pendingProposals"));
                Assert.True(data.ContainsKey("runMode"));
                Assert.Equal(new[] { "profile:p0", "action:npm:dev", "action:npm:test" }, Ids(data).OrderBy(x => x == "profile:p0" ? 0 : 1).ThenBy(x => x).ToArray());

                var rows = Rows(data);
                Assert.Equal("test", rows.Single(r => (string)r.Row["id"] == "action:npm:test").Category);
                Assert.All(rows, r => Assert.Equal(new[] { "desc", "id", "source", "status" }, r.Row.Keys.OrderBy(k => k).ToArray()));
                Assert.Equal(false, data["truncated"]);
                Assert.Equal(true, ((Dictionary<string, object>)data["readinessSummary"])["ready"]);
            }
        }

        [Fact]
        public void Overview_NguonChuaGan_HienTrongSuggestions()
        {
            using (var dir = new TempDir())
            {
                var data = Data(Call(Server(Create(dir)), "overview", new Dictionary<string, object>()));
                var kinds = ((ArrayList)data["suggestions"]).Cast<Dictionary<string, object>>().Select(s => (string)s["kind"]).ToArray();
                Assert.Contains("make", kinds);
                Assert.DoesNotContain("npm", kinds);
            }
        }

        [Fact]
        public void Overview_QuaNamMuoiMuc_CatVaBaoTruncated_UuTienProfile()
        {
            using (var dir = new TempDir())
            {
                var data = Data(Call(Server(Create(dir, profiles: 60)), "overview", new Dictionary<string, object>()));

                Assert.Equal(50, Ids(data).Length);
                Assert.Equal(true, data["truncated"]);
                Assert.Equal(62, data["total"]);
                Assert.All(Ids(data), id => Assert.StartsWith("profile:", id));
            }
        }

        [Fact]
        public void Overview_LocTheoNhom_VaBoLenhBiChan()
        {
            using (var dir = new TempDir())
            {
                var f = Create(dir);
                Assert.Equal(new[] { "action:npm:test" }, Ids(Data(Call(Server(f), "overview", new Dictionary<string, object> { ["category"] = "test" }))));

                var blocked = Data(Call(Server(f, hasEverything: false), "overview", new Dictionary<string, object>()));
                Assert.All(Rows(blocked), r =>
                {
                    Assert.Equal("blocked", r.Row["status"]);
                    Assert.Equal("missing_command:npm", r.Row["reason"]);
                });
                Assert.Contains("missing_command:npm", ((ArrayList)((Dictionary<string, object>)blocked["readinessSummary"])["issues"]).Cast<string>());
                Assert.Empty(Ids(Data(Call(Server(f, hasEverything: false), "overview", new Dictionary<string, object> { ["includeBlocked"] = false }))));

                Assert.True(IsError(Call(Server(f), "overview", new Dictionary<string, object> { ["category"] = "khac" })));
            }
        }

        [Fact]
        public void Overview_ThuMucCon_ChiDeXem_ThuMucNgoai_TuChoi()
        {
            using (var dir = new TempDir())
            {
                var f = Create(dir);
                var sub = Data(Call(Server(f), "overview", new Dictionary<string, object> { ["path"] = "web" }));
                Assert.Equal(false, sub["registered"]);
                Assert.Equal(new[] { "detected:npm:serve" }, Ids(sub));
                Assert.Equal("not_registered", Rows(sub).Single().Row["reason"]);

                Directory.CreateDirectory(dir.Combine("other"));
                var outside = Call(Server(f), "overview", new Dictionary<string, object> { ["path"] = dir.Combine("other") });
                Assert.True(IsError(outside));
                Assert.True(IsError(Call(Server(f), "overview", new Dictionary<string, object> { ["path"] = @"..\other" })));
            }
        }

        [Fact]
        public void Run_IdCuaBanDo_DoiSangKieuCu()
        {
            using (var dir = new TempDir())
            {
                var server = Server(Create(dir));
                var profile = Call(server, "run", new Dictionary<string, object> { ["id"] = "profile:khong-co" });
                Assert.True(IsError(profile));
                Assert.Contains("profile \"khong-co\"", Text(profile));

                var action = Call(server, "run", new Dictionary<string, object> { ["id"] = "action:ghost:up:db" });
                Assert.True(IsError(action));
                Assert.Contains("ghost", Text(action));
            }
        }

        [Fact]
        public void Run_IdDetected_TuChoi()
        {
            using (var dir = new TempDir())
            {
                var result = Call(Server(Create(dir)), "run", new Dictionary<string, object> { ["id"] = "detected:npm:serve" });
                Assert.True(IsError(result));
                Assert.Contains("không chạy được", Text(result));
            }
        }

        [Fact]
        public void ToanMay_CoOverviewChiDeXem_KhongCoRun()
        {
            using (var dir = new TempDir())
            {
                var f = Create(dir);
                var names = ToolNames(Machine(f));
                Assert.Contains("overview", names);
                Assert.DoesNotContain("run", names);
                Assert.True(IsError(Call(Machine(f), "run", new Dictionary<string, object> { ["id"] = "action:npm:dev" })));
                Assert.True(IsError(Call(Machine(f), "overview", new Dictionary<string, object>())));
            }
        }

        [Fact]
        public void ToanMay_ThuMucChuaDangKy_BanDoChiDeXem()
        {
            using (var dir = new TempDir())
            {
                var f = Create(dir);
                dir.WriteFile(@"new-repo\Makefile", "test:\n\tgo test\n");

                var data = Data(Call(Machine(f), "overview", new Dictionary<string, object> { ["path"] = dir.Combine("new-repo") }));

                Assert.Equal(false, data["registered"]);
                Assert.Equal(new[] { "detected:make:test" }, Ids(data));
                Assert.Equal("blocked", Rows(data).Single().Row["status"]);
                Assert.True(IsError(Call(Machine(f), "overview", new Dictionary<string, object> { ["path"] = dir.Combine("khong-co") })));
                Assert.True(IsError(Call(Machine(f), "overview", new Dictionary<string, object> { ["path"] = "relative" })));
            }
        }

        [Fact]
        public void ToanMay_ThuMucDaLaWorkspace_ChoBanDoCuaWorkspace()
        {
            using (var dir = new TempDir())
            {
                var f = Create(dir);
                var data = Data(Call(Machine(f), "overview", new Dictionary<string, object> { ["path"] = f.Repo + "\\" }));

                Assert.Equal(true, data["registered"]);
                Assert.Equal(f.WorkspaceId, data["workspaceId"]);
                Assert.Contains("action:npm:dev", Ids(data));
            }
        }

        [Fact]
        public void AgentWorkspace_GoiOverviewToanMay_BiTuChoiVìSaiPhamVi()
        {
            using (var dir = new TempDir())
            {
                var f = Create(dir);
                var wrong = new McpServer(() => ToolStore.Load(f.ToolsPath), null, () => WorkspaceStore.Load(f.WorkspacesPath), agent: Agent(f, f.AgentId));
                Assert.True(IsError(Call(wrong, "overview", new Dictionary<string, object> { ["path"] = f.Repo })));
            }
        }
    }
}
