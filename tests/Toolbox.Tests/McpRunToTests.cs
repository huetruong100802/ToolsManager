using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using Toolbox.Core;
using Toolbox.Core.Agents;
using Toolbox.Core.Workspaces;
using Toolbox.Mcp;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>ADR-010 D6: run type=stack nhận to, chỉ chạy nhánh được chọn.</summary>
    [Collection("ChayTienTrinh")]
    public class McpRunToTests : IDisposable
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        private readonly TempDir _dir = new TempDir();
        private readonly string _workspaces, _agents, _tools, _agentId, _workspaceId;
        private McpServer _server;

        public McpRunToTests()
        {
            _tools = _dir.Combine("tools.json");
            _workspaces = _dir.Combine("workspaces.json");
            _agents = _dir.Combine("agents.json");
            Directory.CreateDirectory(_dir.Combine("repo"));
            ToolStore.Load(_tools).Save();

            var store = WorkspaceStore.Load(_workspaces);
            var ws = store.Add(new Workspace { Name = "Repo", Path = _dir.Combine("repo") });
            foreach (var name in new[] { "a", "b", "c", "d" })
                ws.Customs.Add(new CustomCommand { Id = name, Label = name, CommandLine = $"echo x> {name}.txt" });
            ws.Stacks.Add(new StackDef
            {
                Id = "st", Label = "kim cương", Graph = true,
                Steps =
                {
                    Step("a"), Step("b", "a"), Step("c", "a"), Step("d", "b", "c"),
                },
                Presets = { new StackPreset { Name = "Chỉ c", To = { "c" } } },
            });
            store.Save();
            _workspaceId = ws.Id;

            var agentStore = AgentStore.Load(_agents);
            _agentId = agentStore.Add(new AgentRecord { Name = "Claude", WorkspaceId = ws.Id }).Id;
            agentStore.Save();
            _server = new McpServer(() => ToolStore.Load(_tools), _workspaceId, () => WorkspaceStore.Load(_workspaces),
                runsDir: _dir.Combine("runs"),
                agent: new AgentContext { AgentId = _agentId, AgentsPath = _agents, ProposalsPath = _dir.Combine("p.json"), ActivityPath = _dir.Combine("a.jsonl") });
        }

        public void Dispose()
        {
            _server.Close();
            Thread.Sleep(200);
            _dir.Dispose();
        }

        private static StackStep Step(string cmd, params string[] needs) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = cmd, Id = cmd, Wait = WaitKind.Exit, Needs = needs.ToList() };

        private Dictionary<string, object> Call(string name, string arguments) =>
            Json.Deserialize<Dictionary<string, object>>(_server.Handle(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + arguments + "}}"));

        private static string Text(Dictionary<string, object> r) =>
            (string)((Dictionary<string, object>)((ArrayList)((Dictionary<string, object>)r["result"])["content"])[0])["text"];

        private static bool IsError(Dictionary<string, object> r) => (bool)((Dictionary<string, object>)r["result"])["isError"];

        private Dictionary<string, object> RunAndWait(string arguments)
        {
            var first = Call("run", arguments);
            Assert.False(IsError(first), Text(first));
            var id = (string)Json.Deserialize<Dictionary<string, object>>(Text(first))["id"];
            Dictionary<string, object> status = null;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                status = Json.Deserialize<Dictionary<string, object>>(Text(Call("run_status", "{\"id\":\"" + id + "\"}")));
                return (string)status["state"] != "running";
            }, TimeSpan.FromSeconds(30)), "lần chạy không kết thúc");
            return status;
        }

        private bool Ran(string name) => File.Exists(Path.Combine(_dir.Combine("repo"), name + ".txt"));

        [Fact]
        public void Run_Stack_To_BangIdBuoc_ChiChayNhanh()
        {
            var status = RunAndWait("{\"type\":\"stack\",\"id\":\"st\",\"to\":[\"c\"]}");

            Assert.Equal("succeeded", (string)status["state"]);
            Assert.True(Ran("a") && Ran("c"));
            Assert.False(Ran("b"));
            Assert.False(Ran("d"));
            var steps = ((ArrayList)status["steps"]).Cast<Dictionary<string, object>>().Select(s => (string)s["status"]).ToArray();
            Assert.Equal(new[] { "done", "skipped", "done", "skipped" }, steps);
        }

        [Fact]
        public void Run_Stack_To_BangSoBuoc()
        {
            var status = RunAndWait("{\"type\":\"stack\",\"id\":\"st\",\"to\":[2]}");

            Assert.Equal("succeeded", (string)status["state"]);
            Assert.True(Ran("a") && Ran("b"));
            Assert.False(Ran("c"));
        }

        [Fact]
        public void Run_Stack_KhongCoTo_ChayCaBoChay()
        {
            var status = RunAndWait("{\"type\":\"stack\",\"id\":\"st\"}");

            Assert.Equal("succeeded", (string)status["state"]);
            Assert.True(Ran("a") && Ran("b") && Ran("c") && Ran("d"));
        }

        [Fact]
        public void Run_Stack_Preset_ChayTheoPreset()
        {
            var status = RunAndWait("{\"type\":\"stack\",\"id\":\"st\",\"preset\":\"chỉ c\"}");

            Assert.Equal("succeeded", (string)status["state"]);
            Assert.True(Ran("a") && Ran("c"));
            Assert.False(Ran("b"));
            Assert.False(Ran("d"));
        }

        [Fact]
        public void Run_Stack_PresetSaiHoacCungTo_BaoLoi()
        {
            var unknown = Call("run", "{\"type\":\"stack\",\"id\":\"st\",\"preset\":\"khong-co\"}");
            var both = Call("run", "{\"type\":\"stack\",\"id\":\"st\",\"preset\":\"Chỉ c\",\"to\":[\"a\"]}");

            Assert.True(IsError(unknown));
            Assert.Contains("preset", Text(unknown));
            Assert.True(IsError(both));
            Assert.False(Ran("a"));
        }

        [Fact]
        public void Save_Stack_Presets_DiVeVaGetTraLai()
        {
            var save = Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"presets\":[{\"name\":\"Web\",\"to\":[\"d\"],\"use\":[{\"step\":\"a\",\"profile\":\"p9\"}]}]}");
            Assert.False(IsError(save), Text(save));

            var get = Call("get", "{\"type\":\"stack\",\"id\":\"st\"}");
            var data = Json.Deserialize<Dictionary<string, object>>(Text(get));
            var presets = ((ArrayList)data["presets"]).Cast<Dictionary<string, object>>().ToList();

            Assert.Single(presets);
            Assert.Equal("Web", (string)presets[0]["name"]);
            Assert.Equal("d", (string)((ArrayList)presets[0]["to"])[0]);

            var bad = Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"presets\":[{\"name\":\"X\",\"to\":[\"khong-co\"]}]}");
            Assert.True(IsError(bad));
        }

        [Theory]
        [InlineData("[\"khong-co\"]")]
        [InlineData("[9]")]
        [InlineData("[]")]
        public void Run_Stack_ToSai_BaoLoiVaKhongChayGi(string to)
        {
            var response = Call("run", "{\"type\":\"stack\",\"id\":\"st\",\"to\":" + to + "}");

            Assert.True(IsError(response));
            Assert.Contains("to", Text(response));
            Assert.False(Ran("a"));
        }
    }
}
