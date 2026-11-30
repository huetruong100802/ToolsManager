using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>W4 (ADR-009 D6, D10): dọn tác vụ khi workflow lỗi, và các trường mới đi theo gói chia sẻ.</summary>
    [Collection("ChayTienTrinh")]
    public class StackOnFailTests : IDisposable
    {
        private const string LongRunning = "ping -n 60 127.0.0.1 >nul";

        private readonly TempDir _dir = new TempDir();
        private readonly TaskHost _host;

        public StackOnFailTests()
        {
            _host = new TaskHost(_dir.Combine("runs"));
        }

        public void Dispose()
        {
            _host.StopAll();
            SpinWait.SpinUntil(() => _host.Running().Count == 0, TimeSpan.FromSeconds(10));
            _dir.Dispose();
        }

        private Workspace Ws(params CustomCommand[] commands)
        {
            var ws = new Workspace { Id = "w1", Name = "Thử", Path = _dir.Path };
            ws.Customs.AddRange(commands);
            return ws;
        }

        private static CustomCommand Cmd(string id, string line) =>
            new CustomCommand { Id = id, Label = "lệnh " + id, CommandLine = line };

        private static StackStep Step(string cmd, string wait = WaitKind.Exit, params string[] needs) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = cmd, Id = cmd, Wait = wait, Needs = needs.ToList() };

        private StackRunner Runner() =>
            new StackRunner(_host) { PollInterval = TimeSpan.FromMilliseconds(30), PortTimeout = TimeSpan.FromSeconds(20) };

        private static void Finished(StackRun run) =>
            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(40)), "bộ chạy không kết thúc");

        // ---- dữ liệu ----

        [Fact]
        public void Json_OnFailKhuDoiTrip_VaKhongGhiKhiMacDinh()
        {
            var stop = new StackDef { Id = "s", Label = "x", OnFail = OnFailKind.Stop, Steps = { Step("a") } };
            var plain = new StackDef { Id = "s", Label = "x", Steps = { Step("a") } };

            var json = ToJson(stop);

            Assert.Contains("\"onFail\":\"stop\"", json);
            Assert.Equal("stop", FromJson(json).OnFail);
            Assert.DoesNotContain("onFail", ToJson(plain));
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData("", true)]
        [InlineData("keep", true)]
        [InlineData("STOP", true)]
        [InlineData("kill", false)]
        public void Validate_OnFail(string value, bool ok)
        {
            var problem = StackPlan.Validate(new StackDef { OnFail = value, Steps = { Step("a") } });

            Assert.Equal(ok, problem == null);
            if (!ok)
                Assert.Contains("onFail", problem);
        }

        [Fact]
        public void Editor_OnFail_TaoSuaGiuVaXoa()
        {
            var ws = Ws(Cmd("a", "echo a"));
            Assert.Null(WorkspaceEditor.CreateStack(ws, new StackDef { Id = "s", Label = "x", OnFail = "stop", Steps = { Step("a") } }));
            Assert.Equal("stop", ws.Stacks[0].OnFail);

            Assert.Null(WorkspaceEditor.UpdateStack(ws, "s", "mới", null));                 // không truyền: giữ
            Assert.Equal("stop", ws.Stacks[0].OnFail);
            Assert.Null(WorkspaceEditor.UpdateStack(ws, "s", null, null, onFail: ""));      // rỗng: về mặc định
            Assert.Null(ws.Stacks[0].OnFail);
            Assert.Contains("onFail", WorkspaceEditor.UpdateStack(ws, "s", null, null, onFail: "kill"));
            Assert.Null(ws.Stacks[0].OnFail);

            var bad = new StackDef { Id = "t", Label = "y", OnFail = "kill", Steps = { Step("a") } };
            Assert.Contains("onFail", WorkspaceEditor.CreateStack(ws, bad));
        }

        // ---- chạy thật ----

        [Fact]
        public void Run_OnFailStop_DungTacVuDaBatKhiLoi()
        {
            var ws = Ws(Cmd("svc", LongRunning), Cmd("bad", "exit 1"));
            var stack = new StackDef { Id = "s", Label = "x", OnFail = OnFailKind.Stop, Steps = { Step("svc", WaitKind.None), Step("bad") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("Đã dừng 1 tác vụ", run.Message);
            var svc = _host.Find(run.Steps[0].TaskId);
            Assert.True(SpinWait.SpinUntil(() => !svc.IsRunning, TimeSpan.FromSeconds(10)), "tác vụ nền phải bị dừng");
            Assert.Equal(TaskState.Stopped, svc.State);
        }

        [Fact]
        public void Run_MacDinh_GiuTacVuKhiLoi()
        {
            var ws = Ws(Cmd("svc", LongRunning), Cmd("bad", "exit 1"));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("svc", WaitKind.None), Step("bad") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.DoesNotContain("Đã dừng", run.Message);
            Assert.True(_host.Find(run.Steps[0].TaskId).IsRunning);
        }

        [Fact]
        public void Run_OnFailStop_ThanhCongThiKhongDung()
        {
            var ws = Ws(Cmd("svc", LongRunning), Cmd("ok", "echo ok"));
            var stack = new StackDef { Id = "s", Label = "x", OnFail = OnFailKind.Stop, Steps = { Step("svc", WaitKind.None), Step("ok") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(_host.Find(run.Steps[0].TaskId).IsRunning);
        }

        [Fact]
        public void Run_OnFailStop_KhongDungTacVuDungLaiTuTruoc()
        {
            var ws = Ws(Cmd("svc", LongRunning), Cmd("bad", "exit 1"));
            var stack = new StackDef { Id = "s", Label = "x", OnFail = OnFailKind.Stop, Steps = { Step("svc", WaitKind.None), Step("bad") } };
            var existing = _host.Start(StackResolver.Resolve(ws, stack.Steps[0], 0).Spec.Clone());

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.True(run.Steps[0].Reused);
            Assert.True(existing.IsRunning, "tác vụ có từ trước không phải do lần chạy này bật");
        }

        [Fact]
        public void Run_DoThiOnFailStop_DungCaNhanhDangChay()
        {
            var ws = Ws(Cmd("svc", LongRunning), Cmd("bad", "exit 1"), Cmd("after", "echo x"));
            var stack = new StackDef
            {
                Id = "g", Label = "x", Graph = true, OnFail = OnFailKind.Stop,
                Steps = { Step("svc", WaitKind.None), Step("bad"), Step("after", WaitKind.Exit, "svc", "bad") },
            };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Equal(StepStatus.Pending, run.Steps[2].Status);
            var svc = _host.Find(run.Steps[0].TaskId);
            Assert.True(SpinWait.SpinUntil(() => !svc.IsRunning, TimeSpan.FromSeconds(10)));
        }

        // ---- chia sẻ ----

        [Fact]
        public void Pack_VaNhapGoi_GiuMoiTruongCuaWorkflow()
        {
            var library = ToolStore.Load(_dir.Combine("tools.json"));
            var ws = Ws(Cmd("api", "echo api"), Cmd("web", "echo web"));
            ws.Stacks.Add(new StackDef
            {
                Id = "dev", Label = "Dev", Graph = true, OnFail = OnFailKind.Stop,
                Steps =
                {
                    new StackStep { Kind = TaskKey.Custom, ActionId = "api", Id = "api", Wait = WaitKind.Log, WaitLog = "listening", TimeoutSec = 30, Exports = { "API_URL" } },
                    new StackStep { Kind = TaskKey.Custom, ActionId = "web", Id = "web", Needs = { "api" } },
                },
            });
            var zip = _dir.Combine("ws" + Packer.FileExtension);
            Packer.PackWorkspace(ws, library, new WorkspacePackSelection { StackIds = { "dev" } }, zip);
            var target = new Workspace { Id = "t", Name = "Đích", Path = _dir.Combine("target") };

            PackageImporter.ImportIntoWorkspace(ToolStore.Load(_dir.Combine("t-tools.json")), target, zip, _dir.Combine("inst"),
                new Dictionary<string, ConflictResolution>());

            var stack = target.Stacks.Single();
            Assert.True(stack.Graph);
            Assert.Equal(OnFailKind.Stop, stack.OnFail);
            Assert.Equal(WaitKind.Log, stack.Steps[0].Wait);
            Assert.Equal("listening", stack.Steps[0].WaitLog);
            Assert.Equal(30, stack.Steps[0].TimeoutSec);
            Assert.Equal(new[] { "API_URL" }, stack.Steps[0].Exports.ToArray());
            Assert.Equal(new[] { "api" }, stack.Steps[1].Needs.ToArray());
            Assert.Null(StackPlan.Validate(stack));
            Assert.NotEqual(ws.Customs[0].Id, stack.Steps[0].ActionId);   // id lệnh riêng được map sang id mới, id bước giữ nguyên
        }

        private static string ToJson(StackDef stack)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(StackDef)).WriteObject(stream, stack);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static StackDef FromJson(string json)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (StackDef)new DataContractJsonSerializer(typeof(StackDef)).ReadObject(stream);
        }
    }
}
