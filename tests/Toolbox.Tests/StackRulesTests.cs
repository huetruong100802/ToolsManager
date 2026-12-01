using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Toolbox.Core;
using Toolbox.Core.Agents;
using Toolbox.Core.Workspaces;
using Toolbox.Mcp;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>ADR-012 D1–D2: quy tắc "Khi… thì…" và nhờ agent phân tích log.</summary>
    [Collection("ChayTienTrinh")]
    public class StackRulesTests : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly TaskHost _host;

        public StackRulesTests()
        {
            _host = new TaskHost(_dir.Combine("runs"));
        }

        public void Dispose()
        {
            _host.StopAll();
            SpinWait.SpinUntil(() => _host.Running().Count == 0, TimeSpan.FromSeconds(10));
            _dir.Dispose();
        }

        private Workspace Ws(params (string Id, string Cmd)[] customs)
        {
            var ws = new Workspace { Id = "w1", Name = "Thử", Path = _dir.Path };
            foreach (var c in customs)
                ws.Customs.Add(new CustomCommand { Id = c.Id, Label = "lệnh " + c.Id, CommandLine = c.Cmd });
            return ws;
        }

        private static StackStep Step(string id, params string[] needs) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = id, Id = id, Wait = WaitKind.Exit, Needs = needs.ToList() };

        private static StackDef Def(StackRule rule, params StackStep[] steps) =>
            new StackDef { Id = "s", Label = "x", Graph = true, Steps = steps.ToList(), Rules = { rule } };

        private StackRunner Runner(Func<string, string, string> analyzer = null) =>
            new StackRunner(_host) { PollInterval = TimeSpan.FromMilliseconds(30), PortTimeout = TimeSpan.FromSeconds(20), Analyzer = analyzer ?? ((p, d) => "không dùng") };

        private static bool Eventually(Func<bool> condition, int seconds = 20) => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(seconds));

        private static string ToJson(StackDef stack)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(StackDef)).WriteObject(ms, stack);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static StackDef FromJson(string json) =>
            (StackDef)new DataContractJsonSerializer(typeof(StackDef)).ReadObject(new MemoryStream(Encoding.UTF8.GetBytes(json)));

        // ---- dữ liệu ----

        [Fact]
        public void Rules_DiVe_VaFileKhongDungQuyTacKhongDoiByte()
        {
            var plain = new StackDef { Id = "s", Label = "x", Steps = { Step("a") } };
            Assert.DoesNotContain("rules", ToJson(plain));

            var def = Def(new StackRule { Name = "Dừng khi READY", Step = "a", On = RuleOn.Log, Match = "READY", Do = RuleDo.Stop }, Step("a"));
            var back = FromJson(ToJson(def));

            var rule = Assert.Single(back.Rules);
            Assert.Equal("Dừng khi READY", rule.Name);
            Assert.Equal(RuleOn.Log, rule.On);
            Assert.Equal("READY", rule.Match);
            Assert.Equal(RuleDo.Stop, rule.Do);
            Assert.Empty(FromJson("{\"id\":\"s\",\"label\":\"x\",\"steps\":[]}").Rules);
        }

        [Fact]
        public void Clone_ChepQuyTac()
        {
            var def = Def(new StackRule { Name = "n", On = RuleOn.Failed, Do = RuleDo.Note }, Step("a"));
            var copy = def.Clone();
            copy.Rules[0].Name = "đổi";

            Assert.Equal("n", def.Rules[0].Name);
            Assert.Equal("đổi", copy.Rules[0].Name);
        }

        [Theory]
        [InlineData("", RuleOn.Failed, RuleDo.Note, "", 0, "không có tên")]
        [InlineData("n", "xyz", RuleDo.Note, "", 0, "sự kiện")]
        [InlineData("n", RuleOn.Failed, "chay", "", 0, "việc")]
        [InlineData("n", RuleOn.Log, RuleDo.Stop, "", 0, "chuỗi cần tìm")]
        [InlineData("n", RuleOn.Slow, RuleDo.Note, "", 0, "số giây")]
        [InlineData("n", RuleOn.Slow, RuleDo.Note, "", 90000, "số giây")]
        public void Validate_QuyTacSai_NeuLyDo(string name, string on, string @do, string match, int after, string expected)
        {
            var def = Def(new StackRule { Name = name, On = on, Do = @do, Match = match, AfterSec = after }, Step("a"));

            Assert.Contains(expected, StackPlan.Validate(def));
        }

        [Fact]
        public void Validate_TrungTenBuocKhongCoVaQuaNhieu()
        {
            var dup = Def(new StackRule { Name = "n", On = RuleOn.Failed, Do = RuleDo.Note }, Step("a"));
            dup.Rules.Add(new StackRule { Name = "N", On = RuleOn.Failed, Do = RuleDo.Note });
            Assert.Contains("Trùng", StackPlan.Validate(dup));

            var ghost = Def(new StackRule { Name = "n", Step = "khong-co", On = RuleOn.Failed, Do = RuleDo.Note }, Step("a"));
            Assert.Contains("khong-co", StackPlan.Validate(ghost));

            var many = Def(new StackRule { Name = "r0", On = RuleOn.Failed, Do = RuleDo.Note }, Step("a"));
            for (var i = 1; i <= StackRule.MaxRules; i++)
                many.Rules.Add(new StackRule { Name = "r" + i, On = RuleOn.Failed, Do = RuleDo.Note });
            Assert.Contains("tối đa", StackPlan.Validate(many));

            var ok = Def(new StackRule { Name = "n", Step = "a", On = RuleOn.Slow, AfterSec = 60, Do = RuleDo.Agent }, Step("a"));
            Assert.Null(StackPlan.Validate(ok));
        }

        [Fact]
        public void PruneRules_BoQuyTacTroBuocDaXoa_GiuQuyTacMoiBuoc()
        {
            var def = Def(new StackRule { Name = "a", Step = "a", On = RuleOn.Failed, Do = RuleDo.Note }, Step("a"));
            def.Rules.Add(new StackRule { Name = "b", Step = "b", On = RuleOn.Failed, Do = RuleDo.Note });
            def.Rules.Add(new StackRule { Name = "c", On = RuleOn.Failed, Do = RuleDo.Note });

            StackPlan.PruneRules(def);

            Assert.Equal(new[] { "a", "c" }, def.Rules.Select(r => r.Name).ToArray());
        }

        // ---- chạy thật ----

        [Fact]
        public void Run_QuyTacLog_Stop_DungWorkflowKhiThayDong()
        {
            var ws = Ws(("srv", "echo READY & ping -n 30 127.0.0.1 >nul"));
            var def = Def(new StackRule { Name = "Dừng khi READY", Step = "srv", On = RuleOn.Log, Match = "ready", Do = RuleDo.Stop }, Step("srv"));

            var run = Runner().Start(ws, def);

            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(RunState.Cancelled, run.State);
            Assert.True(Eventually(() => run.Notes.Any(n => n.Text.Contains("Dừng khi READY") && n.Text.Contains("Đã dừng"))));
        }

        [Fact]
        public void Run_QuyTacFailed_Agent_GhiKetQuaVaPromptCoLog()
        {
            var ws = Ws(("bad", "echo LOI-KET-NOI-DB & exit /b 3"));
            string seenPrompt = null;
            var def = Def(new StackRule { Name = "Hỏi agent", Step = "bad", On = RuleOn.Failed, Do = RuleDo.Agent }, Step("bad"));

            var run = Runner((prompt, dir) => { seenPrompt = prompt; return "Nguyên nhân: không kết nối được DB."; }).Start(ws, def);

            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(RunState.Failed, run.State);
            Assert.True(Eventually(() => run.Notes.Any(n => n.Text.Contains("không kết nối được DB"))));
            Assert.Contains("LOI-KET-NOI-DB", seenPrompt);
            Assert.Contains("DỮ LIỆU", seenPrompt);   // nêu rõ log là dữ liệu, không phải chỉ dẫn
        }

        [Fact]
        public void Run_QuyTacSlow_Note_GhiMotLanKhiBuocChayQuaLau()
        {
            var ws = Ws(("lau", "ping -n 6 127.0.0.1 >nul"));
            var def = Def(new StackRule { Name = "Báo chậm", Step = "lau", On = RuleOn.Slow, AfterSec = 1, Do = RuleDo.Note }, Step("lau"));

            var run = Runner().Start(ws, def);

            Assert.True(Eventually(() => run.Notes.Any(n => n.Text.Contains("Báo chậm"))));
            Assert.True(run.IsActive, "ghi chú phải xuất hiện khi bước còn đang chạy");
            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Single(run.Notes, n => n.Text.Contains("Báo chậm"));   // mỗi (quy tắc, bước) một lần
        }

        [Fact]
        public void Run_DungBuocDaChayDoDo_StatusLaStoppedKhongPhaiRunning()
        {
            var ws = Ws(("lau", "ping -n 60 127.0.0.1 >nul"));
            var def = new StackDef { Id = "s", Label = "x", Graph = true, Steps = { Step("lau") } };
            var run = Runner().Start(ws, def);
            Assert.True(Eventually(() => run.Steps[0].Status == StepStatus.Running));

            run.Stop();

            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(RunState.Cancelled, run.State);
            Assert.Equal(StepStatus.Stopped, run.Steps[0].Status);
            Assert.Equal(-1, run.FirstFailedIndex);
        }

        [Fact]
        public void Run_QuyTacExited_StopDeps_DungBuocPhuThuocKhiDichVuChet()
        {
            // a là "dịch vụ" chết sau ~3 giây (không chờ gì); b chờ a và chạy lâu; c độc lập.
            var ws = Ws(("a", "ping -n 3 127.0.0.1 >nul"), ("b", "ping -n 60 127.0.0.1 >nul"), ("c", "ping -n 60 127.0.0.1 >nul"));
            var def = new StackDef
            {
                Id = "s", Label = "x", Graph = true,
                Steps =
                {
                    new StackStep { Kind = TaskKey.Custom, ActionId = "a", Id = "a", Wait = WaitKind.None },
                    new StackStep { Kind = TaskKey.Custom, ActionId = "b", Id = "b", Wait = WaitKind.None, Needs = { "a" } },
                    new StackStep { Kind = TaskKey.Custom, ActionId = "c", Id = "c", Wait = WaitKind.None },
                },
                Rules = { new StackRule { Name = "A chết", Step = "a", On = RuleOn.Exited, Do = RuleDo.StopDeps } },
            };

            var run = Runner().Start(ws, def);
            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));
            var b = _host.Find(run.Steps[1].TaskId);
            var c = _host.Find(run.Steps[2].TaskId);

            Assert.True(Eventually(() => !b.IsRunning), "bước phụ thuộc phải bị dừng khi a thoát");
            Assert.True(Eventually(() => run.Notes.Any(n => n.Text.Contains("A chết") && n.Text.Contains("2"))));
            Assert.True(c.IsRunning, "bước độc lập phải chạy tiếp");
        }

        [Fact]
        public void Run_QuyTacExited_KhongNoKhiNguoiDungDungWorkflow()
        {
            var ws = Ws(("a", "ping -n 60 127.0.0.1 >nul"));
            var def = Def(new StackRule { Name = "Thoát", On = RuleOn.Exited, Do = RuleDo.Note }, new StackStep { Kind = TaskKey.Custom, ActionId = "a", Id = "a", Wait = WaitKind.None });
            var run = Runner().Start(ws, def);
            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));

            run.Stop();
            Thread.Sleep(1500);

            Assert.DoesNotContain(run.Notes, n => n.Text.Contains("Thoát"));
        }

        [Fact]
        public void Run_QuyTacRun_BatBuocDonDepBiBoQuaKhiBuocKhacLoi()
        {
            var ws = Ws(("a", "exit /b 1"), ("don", "echo don> don.txt"));
            var def = new StackDef
            {
                Id = "s", Label = "x", Graph = true,
                Steps = { Step("a"), Step("don") },
                Rules = { new StackRule { Name = "Dọn khi a lỗi", Step = "a", On = RuleOn.Failed, Do = RuleDo.Run, Target = "don" } },
            };

            var run = Runner().StartTo(ws, def, new[] { 0 });   // "don" nằm ngoài phần chạy: bị bỏ qua

            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(StepStatus.Skipped, run.Steps[1].Status);
            Assert.True(Eventually(() => File.Exists(_dir.Combine("don.txt"))), "quy tắc phải bật bước dọn dẹp");
            Assert.True(Eventually(() => run.Notes.Any(n => n.Text.Contains("Đã bật bước 2"))));
            Assert.Equal(StepStatus.Skipped, run.Steps[1].Status);   // không đổi trạng thái bước đích
        }

        [Fact]
        public void Validate_QuyTacRun_CanTargetHopLe_VaPruneBoKhiBuocDichBiXoa()
        {
            var noTarget = Def(new StackRule { Name = "n", On = RuleOn.Failed, Do = RuleDo.Run }, Step("a"));
            Assert.Contains("target", StackPlan.Validate(noTarget));

            var ghost = Def(new StackRule { Name = "n", On = RuleOn.Failed, Do = RuleDo.Run, Target = "khong-co" }, Step("a"));
            Assert.Contains("khong-co", StackPlan.Validate(ghost));

            var ok = Def(new StackRule { Name = "n", On = RuleOn.Failed, Do = RuleDo.Run, Target = "b" }, Step("a"), Step("b"));
            Assert.Null(StackPlan.Validate(ok));
            ok.Steps.RemoveAt(1);
            StackPlan.PruneRules(ok);
            Assert.Empty(ok.Rules);
        }

        [Fact]
        public void Run_QuyTacKhongChayChoBuocNgoaiPhanChay()
        {
            var ws = Ws(("a", "echo a"), ("b", "exit /b 1"));
            var def = Def(new StackRule { Name = "Lỗi b", Step = "b", On = RuleOn.Failed, Do = RuleDo.Note }, Step("a"), Step("b"));

            var run = Runner().StartTo(ws, def, new[] { 0 });

            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Empty(run.Notes);
        }

        [Fact]
        public void Run_KhongCoQuyTac_KhongCoGhiChu()
        {
            var ws = Ws(("a", "echo a"));
            var def = new StackDef { Id = "s", Label = "x", Graph = true, Steps = { Step("a") } };

            var run = Runner().Start(ws, def);

            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));
            Assert.Empty(run.Notes);
        }

        // ---- phân tích log ----

        [Fact]
        public void Resolve_UuTienDuoiChayDuocHonTenTran_NhuNpmCoCaScriptShVaCmd()
        {
            var bin = _dir.Combine("bin");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "fakeagent"), "#!/bin/sh");
            File.WriteAllText(Path.Combine(bin, "fakeagent.cmd"), "@echo off");
            var old = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + old);
            try
            {
                var resolved = AgentRunner.Resolve("fakeagent");
                Assert.True(resolved != null && resolved.EndsWith("fakeagent.cmd", StringComparison.OrdinalIgnoreCase), "Resolve trả về: " + (resolved ?? "null") + "; PATHEXT=" + Environment.GetEnvironmentVariable("PATHEXT"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", old);
            }
        }

        [Fact]
        public void BuildPrompt_ChiLayPhanCuoiVaGioiHanDoDai()
        {
            var lines = Enumerable.Range(1, 1000).Select(i => "dong-" + i).ToList();

            var prompt = LogAnalysis.BuildPrompt("1. API", "bước lỗi", lines);

            Assert.Contains("dong-1000", prompt);
            Assert.DoesNotContain("dong-850\n", prompt.Replace("\r\n", "\n"));
            Assert.Contains("không chạy lệnh, không sửa file", prompt);

            var huge = LogAnalysis.BuildPrompt("x", "y", new[] { new string('z', 50000) });
            Assert.True(huge.Length < LogAnalysis.MaxChars + 2000);
        }

        // ---- importer và MCP ----

        [Fact]
        public void PackVaNhapGoi_BoQuyTacAgentGiuStopVaNote()
        {
            var library = ToolStore.Load(_dir.Combine("tools.json"));
            var ws = Ws(("a", "echo a"));
            var src = Def(new StackRule { Name = "dừng", On = RuleOn.Failed, Do = RuleDo.Stop }, Step("a"));
            src.Rules.Add(new StackRule { Name = "hỏi", On = RuleOn.Failed, Do = RuleDo.Agent });
            ws.Stacks.Add(src);
            var zip = _dir.Combine("ws" + Packer.FileExtension);
            Packer.PackWorkspace(ws, library, new WorkspacePackSelection { StackIds = { "s" } }, zip);
            var target = new Workspace { Id = "t", Name = "Đích", Path = _dir.Combine("target") };

            var result = PackageImporter.ImportIntoWorkspace(ToolStore.Load(_dir.Combine("t-tools.json")), target, zip, _dir.Combine("inst"),
                new Dictionary<string, ConflictResolution>());

            Assert.Equal(new[] { "dừng" }, target.Stacks.Single().Rules.Select(r => r.Name).ToArray());
            Assert.Contains(result.Warnings, w => w.Contains("hỏi") && w.Contains("agent"));
        }
    }

    /// <summary>ADR-012 D1: agent MCP đặt được quy tắc dừng và ghi chú, không đặt được quy tắc agent và không xoá quy tắc agent của người dùng.</summary>
    [Collection("ChayTienTrinh")]
    public class McpRulesTests : IDisposable
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        private readonly TempDir _dir = new TempDir();
        private readonly string _workspaces, _workspaceId;
        private readonly McpServer _server;

        public McpRulesTests()
        {
            var tools = _dir.Combine("tools.json");
            _workspaces = _dir.Combine("workspaces.json");
            var agents = _dir.Combine("agents.json");
            Directory.CreateDirectory(_dir.Combine("repo"));
            ToolStore.Load(tools).Save();
            var store = WorkspaceStore.Load(_workspaces);
            var ws = store.Add(new Workspace { Name = "Repo", Path = _dir.Combine("repo") });
            ws.Customs.Add(new CustomCommand { Id = "a", Label = "a", CommandLine = "echo a" });
            ws.Stacks.Add(new StackDef
            {
                Id = "st", Label = "một", Graph = true,
                Steps = { new StackStep { Kind = TaskKey.Custom, ActionId = "a", Id = "a", Wait = WaitKind.Exit } },
                Rules = { new StackRule { Name = "người dùng hỏi agent", On = RuleOn.Failed, Do = RuleDo.Agent } },
            });
            store.Save();
            _workspaceId = ws.Id;
            var agentStore = AgentStore.Load(agents);
            var agentId = agentStore.Add(new AgentRecord { Name = "Claude", WorkspaceId = ws.Id }).Id;
            agentStore.Save();
            _server = new McpServer(() => ToolStore.Load(tools), _workspaceId, () => WorkspaceStore.Load(_workspaces),
                runsDir: _dir.Combine("runs"),
                agent: new AgentContext { AgentId = agentId, AgentsPath = agents, ProposalsPath = _dir.Combine("p.json"), ActivityPath = _dir.Combine("a.jsonl") });
        }

        public void Dispose()
        {
            _server.Close();
            Thread.Sleep(200);
            _dir.Dispose();
        }

        private Dictionary<string, object> Call(string name, string arguments) =>
            Json.Deserialize<Dictionary<string, object>>(_server.Handle(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + arguments + "}}"));

        private static string Text(Dictionary<string, object> r) =>
            (string)((Dictionary<string, object>)((ArrayList)((Dictionary<string, object>)r["result"])["content"])[0])["text"];

        private static bool IsError(Dictionary<string, object> r) => (bool)((Dictionary<string, object>)r["result"])["isError"];

        private StackDef Saved() => WorkspaceStore.Load(_workspaces).Find(_workspaceId).Stacks.Single();

        [Fact]
        public void Save_Rules_DungVaGhiChu_DiVeVaGetTraLai()
        {
            var save = Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"rules\":[{\"name\":\"Báo chậm\",\"step\":\"a\",\"on\":\"slow\",\"after\":600,\"do\":\"note\"},{\"name\":\"Dừng\",\"on\":\"log\",\"match\":\"FATAL\",\"do\":\"stop\"}]}");
            Assert.False(IsError(save), Text(save));

            var data = Json.Deserialize<Dictionary<string, object>>(Text(Call("get", "{\"type\":\"stack\",\"id\":\"st\"}")));
            var rules = ((ArrayList)data["rules"]).Cast<Dictionary<string, object>>().Select(r => (string)r["name"]).ToList();

            Assert.Contains("Báo chậm", rules);
            Assert.Contains("Dừng", rules);
            Assert.Contains("người dùng hỏi agent", rules);   // quy tắc agent của người dùng được giữ
        }

        [Fact]
        public void Save_Rules_AgentKhongDatDuocQuyTacAgent()
        {
            var save = Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"rules\":[{\"name\":\"Gọi agent\",\"on\":\"failed\",\"do\":\"agent\"}]}");

            Assert.True(IsError(save));
            Assert.Contains("giao diện", Text(save));
            Assert.DoesNotContain(Saved().Rules, r => r.Name == "Gọi agent");
        }

        [Fact]
        public void Save_Rules_KhongSuaDuocQuyTacAgentCuaNguoiDung()
        {
            var save = Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"rules\":[{\"name\":\"Người dùng hỏi agent\",\"on\":\"failed\",\"do\":\"note\"}]}");

            Assert.True(IsError(save));
            Assert.Equal(RuleDo.Agent, Saved().Rules.Single().Do);
        }

        [Fact]
        public void Save_Rules_MangRongKhongXoaQuyTacAgent_VaBoTrongGiuNguyen()
        {
            Assert.False(IsError(Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"rules\":[]}")));
            Assert.Equal(RuleDo.Agent, Saved().Rules.Single().Do);

            Assert.False(IsError(Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"label\":\"hai\"}")));
            Assert.Single(Saved().Rules);
        }

        [Fact]
        public void Save_Rules_Run_CoTargetDiVeVaGetTraLai()
        {
            var ok = Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"rules\":[{\"name\":\"Dọn\",\"on\":\"failed\",\"do\":\"run\",\"target\":\"a\"}]}");
            Assert.False(IsError(ok), Text(ok));
            var data = Json.Deserialize<Dictionary<string, object>>(Text(Call("get", "{\"type\":\"stack\",\"id\":\"st\"}")));
            var rule = ((ArrayList)data["rules"]).Cast<Dictionary<string, object>>().Single(r => (string)r["name"] == "Dọn");
            Assert.Equal("a", (string)rule["target"]);

            var bad = Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"rules\":[{\"name\":\"X\",\"on\":\"failed\",\"do\":\"run\"}]}");
            Assert.True(IsError(bad));
            Assert.Contains("target", Text(bad));
        }

        [Fact]
        public void Save_Rules_QuyTacSai_BaoLoi()
        {
            var save = Call("save", "{\"type\":\"stack\",\"id\":\"st\",\"rules\":[{\"name\":\"x\",\"on\":\"log\",\"do\":\"stop\"}]}");

            Assert.True(IsError(save));
            Assert.Contains("chuỗi cần tìm", Text(save));
        }
    }
}
