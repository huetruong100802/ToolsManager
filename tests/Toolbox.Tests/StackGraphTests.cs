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
    /// <summary>W2 (ADR-009 D3): phụ thuộc giữa bước (id, needs, graph).</summary>
    [Collection("ChayTienTrinh")]
    public class StackGraphTests : IDisposable
    {
        private const string LongRunning = "ping -n 60 127.0.0.1 >nul";
        private const string ThreeSeconds = "ping -n 4 127.0.0.1 >nul";

        private readonly TempDir _dir = new TempDir();
        private readonly TaskHost _host;

        public StackGraphTests()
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

        private static StackStep Step(string cmd, string id = null, string wait = WaitKind.Exit, string log = null, params string[] needs) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = cmd, Id = id ?? cmd, Wait = wait, WaitLog = log, Needs = needs.ToList() };

        private static StackDef Graph(params StackStep[] steps) =>
            new StackDef { Id = "g1", Label = "Đồ thị", Graph = true, Steps = steps.ToList() };

        private StackRunner Runner() =>
            new StackRunner(_host) { PollInterval = TimeSpan.FromMilliseconds(30), PortTimeout = TimeSpan.FromSeconds(20) };

        private static void Finished(StackRun run) =>
            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(40)), "bộ chạy không kết thúc");

        // ---- dữ liệu ----

        [Fact]
        public void Json_IdVaNeedsKhuDoiTrip()
        {
            var stack = Graph(Step("a"), Step("b", needs: "a"));

            var json = ToJson(stack);
            var back = FromJson(json);

            Assert.Contains("\"graph\":true", json);
            Assert.Contains("\"needs\":[\"a\"]", json);
            Assert.True(back.Graph);
            Assert.Equal(new[] { "a" }, back.Steps[1].Needs.ToArray());
            Assert.Empty(back.Steps[0].Needs);
        }

        [Fact]
        public void Json_WorkflowCuKhongDungTinhNang_KhongGhiTruongMoi()
        {
            var stack = new StackDef { Id = "s", Label = "x", Steps = { new StackStep { Kind = TaskKey.Custom, ActionId = "a", Wait = WaitKind.Exit } } };

            var json = ToJson(stack);

            Assert.DoesNotContain("graph", json);
            Assert.DoesNotContain("needs", json);
            Assert.DoesNotContain("\"id\":\"\"", json);
        }

        [Fact]
        public void Json_FileCu_DocLaNeedsRongVaKhongPhaiDoThi()
        {
            const string old = "{\"id\":\"s1\",\"label\":\"x\",\"steps\":[{\"kind\":\"custom\",\"action\":\"a\"}]}";

            var back = FromJson(old);

            Assert.NotNull(back.Steps[0].Needs);
            Assert.Empty(back.Steps[0].Needs);
            Assert.False(StackPlan.IsGraph(back));
        }

        [Fact]
        public void IsGraph_CoCoHoacCoBuocCoNeeds()
        {
            Assert.False(StackPlan.IsGraph(new StackDef { Steps = { Step("a") } }));
            Assert.True(StackPlan.IsGraph(new StackDef { Graph = true, Steps = { Step("a") } }));
            Assert.True(StackPlan.IsGraph(new StackDef { Steps = { Step("a"), Step("b", needs: "a") } }));
        }

        // ---- kiểm hợp lệ ----

        [Fact]
        public void Validate_DoThiHopLe()
        {
            Assert.Null(StackPlan.Validate(Graph(Step("a"), Step("b"), Step("c", needs: new[] { "a", "b" }))));
        }

        [Fact]
        public void Validate_IdTrung_Loi()
        {
            var problem = StackPlan.Validate(Graph(Step("a"), Step("b", id: "A")));

            Assert.Contains("trùng với bước 1", problem);
        }

        [Theory]
        [InlineData("co dau cach")]
        [InlineData("-bat-dau-gach")]
        [InlineData("tiếng-việt")]
        [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        public void Validate_IdSaiDang_Loi(string id)
        {
            var problem = StackPlan.Validate(Graph(Step("a", id: id)));

            Assert.Contains("không hợp lệ", problem);
        }

        [Fact]
        public void Validate_NeedsTroToIdKhongCo_Loi()
        {
            var problem = StackPlan.Validate(Graph(Step("a"), Step("b", needs: "ma")));

            Assert.Contains("không có bước nào có id đó", problem);
        }

        [Fact]
        public void Validate_NeedsTroToChinhMinh_Loi()
        {
            var problem = StackPlan.Validate(Graph(Step("a", needs: "a")));

            Assert.Contains("đứng trước", problem);
        }

        [Fact]
        public void Validate_NeedsTroToBuocSau_Loi()
        {
            var problem = StackPlan.Validate(Graph(Step("a", needs: "b"), Step("b")));

            Assert.Contains("bước 2", problem);
            Assert.Contains("đưa bước đó lên trước", problem.ToLowerInvariant());
        }

        [Fact]
        public void Validate_ChuTrinhHaiBuoc_BiBatLaTroVeSau()
        {
            // a cần b, b cần a: một trong hai chắc chắn trỏ tới bước sau.
            Assert.NotNull(StackPlan.Validate(Graph(Step("a", needs: "b"), Step("b", needs: "a"))));
        }

        [Fact]
        public void Validate_DoThiCungGroup_Loi()
        {
            var a = Step("a");
            a.Group = 1;

            var problem = StackPlan.Validate(Graph(a, Step("b")));

            Assert.Contains("nhóm song song", problem);
        }

        [Fact]
        public void Validate_PhuThuocRong_Loi()
        {
            var b = Step("b");
            b.Needs.Add(" ");

            Assert.Contains("rỗng", StackPlan.Validate(Graph(Step("a"), b)));
        }

        [Fact]
        public void Validate_WorkflowCu_VanDungLuatNhomCu()
        {
            var stack = new StackDef { Steps = { new StackStep { Kind = TaskKey.Custom, ActionId = "a", Group = -1 } } };

            Assert.Contains("Group phải >= 0", StackPlan.Validate(stack));
        }

        [Fact]
        public void LegacyNeeds_MoiBuocChoDotLienTruoc()
        {
            var steps = new[]
            {
                new StackStep(), new StackStep { Group = 1 }, new StackStep { Group = 1 }, new StackStep(),
            };

            var needs = StackPlan.LegacyNeeds(steps);

            Assert.Empty(needs[0]);
            Assert.Equal(new[] { 0 }, needs[1].ToArray());
            Assert.Equal(new[] { 0 }, needs[2].ToArray());
            Assert.Equal(new[] { 1, 2 }, needs[3].ToArray());
        }

        // ---- form ----

        [Fact]
        public void StepEditRow_CommitVaRefresh_GiuIdKhiDoiSoBuoc()
        {
            var ws = Ws(Cmd("a", "echo a"), Cmd("b", "echo b"));
            var targets = new List<StepTarget>
            {
                new StepTarget { Kind = TaskKey.Custom, ActionId = "a", Display = "a" },
                new StepTarget { Kind = TaskKey.Custom, ActionId = "b", Display = "b" },
            };
            var r1 = new StepEditRow(ws, targets, new StackStep { Kind = TaskKey.Custom, ActionId = "a", Id = "s1" }) { Number = 1, GraphMode = true };
            var r2 = new StepEditRow(ws, targets, new StackStep { Kind = TaskKey.Custom, ActionId = "b", Id = "s2" }) { Number = 2, GraphMode = true };
            var rows = new[] { r1, r2 };

            r2.NeedsText = "1";
            Assert.True(r2.CommitNeeds(rows, out var error), error);
            Assert.Equal(new[] { "s1" }, r2.NeedsIds.ToArray());

            // Đổi chỗ hai bước: số đổi, id giữ nguyên.
            r1.Number = 2;
            r2.Number = 1;
            r2.RefreshNeedsText(rows);
            r1.RefreshNeedsText(rows);

            Assert.Equal("2", r2.NeedsText);   // vẫn chờ bước s1, nay là bước 2 (đứng sau): người dùng sẽ thấy lỗi khi lưu
            Assert.False(r2.CommitNeeds(rows, out var after));
            Assert.Contains("đứng trước", after);
        }

        [Fact]
        public void StepEditRow_ToStep_GhiIdVaNeedsKhiCoDoThi_VaGiuNhomKhiKhong()
        {
            var ws = Ws(Cmd("a", "echo a"));
            var targets = new List<StepTarget> { new StepTarget { Kind = TaskKey.Custom, ActionId = "a", Display = "a" } };
            var row = new StepEditRow(ws, targets, new StackStep { Kind = TaskKey.Custom, ActionId = "a", Id = "s1", Group = 2 }) { Number = 1 };

            var plain = row.ToStep(out _);
            row.GraphMode = true;
            row.NeedsIds.Add("s0");
            var graph = row.ToStep(out _);

            Assert.Equal(2, plain.Group);
            Assert.Empty(plain.Needs);
            Assert.Equal(0, graph.Group);
            Assert.Equal(new[] { "s0" }, graph.Needs.ToArray());
            Assert.Equal("s1", graph.Id);
        }

        // ---- chạy thật ----

        [Fact]
        public void Run_KimCuong_DChiChayKhiCaBVaCXong_VaBCSongSong()
        {
            var ws = Ws(Cmd("a", "echo a"), Cmd("b", ThreeSeconds), Cmd("c", "echo c"), Cmd("d", "echo d"));
            var stack = Graph(Step("a"), Step("b", needs: "a"), Step("c", needs: "a"), Step("d", needs: new[] { "b", "c" }));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.All(run.Steps, s => Assert.Equal(StepStatus.Done, s.Status));
            var a = _host.Find(run.Steps[0].TaskId);
            var b = _host.Find(run.Steps[1].TaskId);
            var c = _host.Find(run.Steps[2].TaskId);
            var d = _host.Find(run.Steps[3].TaskId);
            Assert.True(b.StartedAt >= a.EndedAt, "b phải chờ a");
            Assert.True(c.StartedAt >= a.EndedAt, "c phải chờ a");
            Assert.True(c.StartedAt < b.EndedAt, "b và c phải chạy song song");
            Assert.True(d.StartedAt >= b.EndedAt, "d phải chờ b chậm");
            Assert.True(d.StartedAt >= c.EndedAt, "d phải chờ c");
        }

        [Fact]
        public void Run_NhanhDocLap_KhongChoNhauNhuRanhGioiDot()
        {
            // Chế độ cũ: đợt 2 chờ cả đợt 1 (kể cả bước chậm). Ở đây "fast2" chỉ cần "fast1", nên chạy trong lúc "slow" còn đang chạy.
            var ws = Ws(Cmd("slow", ThreeSeconds), Cmd("fast1", "echo 1"), Cmd("fast2", "echo 2"));
            var stack = Graph(Step("slow"), Step("fast1"), Step("fast2", needs: "fast1"));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            var slow = _host.Find(run.Steps[0].TaskId);
            var fast1 = _host.Find(run.Steps[1].TaskId);
            var fast2 = _host.Find(run.Steps[2].TaskId);
            Assert.True(fast1.StartedAt - slow.StartedAt < TimeSpan.FromSeconds(1), "bước không có needs phải bắt đầu ngay");
            Assert.True(fast2.StartedAt < slow.EndedAt, "nhánh nhanh không được chờ nhánh chậm");
        }

        [Fact]
        public void Run_BuocLoiOMotNhanh_NhanhKiaChayNotVaBuocPhuThuocKhongChay()
        {
            var ws = Ws(Cmd("ok", ThreeSeconds), Cmd("bad", "exit 3"), Cmd("after", "echo after"));
            var stack = Graph(Step("ok"), Step("bad"), Step("after", needs: new[] { "ok", "bad" }));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Equal(StepStatus.Done, run.Steps[0].Status);
            Assert.Equal(StepStatus.Failed, run.Steps[1].Status);
            Assert.Equal(StepStatus.Pending, run.Steps[2].Status);
            Assert.Null(run.Steps[2].TaskId);
            Assert.Contains("Dừng ở bước 2", run.Message);
            Assert.Equal(1, run.FirstFailedIndex);
        }

        [Fact]
        public void Run_BuocLoi_KhongBatThemBuocChoNo()
        {
            var ws = Ws(Cmd("bad", "exit 1"), Cmd("child", "echo child"), Cmd("other", "echo other"));
            var stack = Graph(Step("bad"), Step("child", needs: "bad"), Step("other", needs: "bad"));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Single(run.StartedTaskIds);
        }

        [Fact]
        public void Run_DoThiCoChoLog_BuocSauChiChayKhiThayDong()
        {
            var ws = Ws(
                Cmd("svc", "ping -n 3 127.0.0.1 >nul & echo Server READY & " + LongRunning),
                Cmd("client", "echo client"));
            var stack = Graph(Step("svc", wait: WaitKind.Log, log: "ready"), Step("client", needs: "svc"));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            var svc = _host.Find(run.Steps[0].TaskId);
            var client = _host.Find(run.Steps[1].TaskId);
            Assert.True(client.StartedAt - svc.StartedAt >= TimeSpan.FromSeconds(0.8));
            Assert.True(svc.IsRunning);
        }

        [Fact]
        public void Run_DungGiuaChung_TrangThaiDaDung()
        {
            var ws = Ws(Cmd("slow", LongRunning), Cmd("next", "echo x"));
            var stack = Graph(Step("slow"), Step("next", needs: "slow"));

            var run = Runner().Start(ws, stack);
            SpinWait.SpinUntil(() => run.Steps[0].Status == StepStatus.Running, TimeSpan.FromSeconds(10));
            run.Stop();
            Finished(run);

            Assert.Equal(RunState.Cancelled, run.State);
            Assert.Equal(StepStatus.Pending, run.Steps[1].Status);
            Assert.Contains("bước 1", run.Message);
        }

        [Fact]
        public void Run_TuBuocN_CacBuocTruocCoiNhuXong()
        {
            var ws = Ws(Cmd("a", "echo a"), Cmd("b", "echo b"), Cmd("c", "echo c"));
            var stack = Graph(Step("a"), Step("b", needs: "a"), Step("c", needs: "b"));

            var run = Runner().Start(ws, stack, 2);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal(StepStatus.Done, run.Steps[0].Status);
            Assert.Null(run.Steps[0].TaskId);
            Assert.Null(run.Steps[1].TaskId);
            Assert.NotNull(run.Steps[2].TaskId);
        }

        [Fact]
        public void Run_DoThiSai_KhongBatGi()
        {
            var ws = Ws(Cmd("a", "echo a"), Cmd("b", "echo b"));
            var stack = Graph(Step("a", needs: "b"), Step("b"));

            var run = Runner().Start(ws, stack);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("đứng trước", run.Message);
            Assert.Empty(_host.Snapshot());
        }

        [Fact]
        public void Run_WorkflowCuKhongCoNeeds_VanChayTheoDot()
        {
            var ws = Ws(Cmd("slow", ThreeSeconds), Cmd("next", "echo n"));
            var stack = new StackDef
            {
                Id = "s", Label = "cũ",
                Steps =
                {
                    new StackStep { Kind = TaskKey.Custom, ActionId = "slow", Wait = WaitKind.Exit },
                    new StackStep { Kind = TaskKey.Custom, ActionId = "next", Wait = WaitKind.Exit },
                },
            };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            var slow = _host.Find(run.Steps[0].TaskId);
            var next = _host.Find(run.Steps[1].TaskId);
            Assert.True(next.StartedAt >= slow.EndedAt);
        }

        // ---- sửa qua WorkspaceEditor ----

        [Fact]
        public void Editor_TaoDoThiHopLe_VaTuChoiDoThiSai()
        {
            var ws = Ws(Cmd("a", "echo a"), Cmd("b", "echo b"));

            Assert.Null(WorkspaceEditor.CreateStack(ws, Graph(Step("a"), Step("b", needs: "a"))));
            var bad = Graph(Step("a", needs: "b"), Step("b"));
            bad.Id = "g2";
            var problem = WorkspaceEditor.CreateStack(ws, bad);

            Assert.Contains("đứng trước", problem);
            Assert.Single(ws.Stacks);
        }

        [Fact]
        public void Editor_UpdateStack_BatTatGraph()
        {
            var ws = Ws(Cmd("a", "echo a"), Cmd("b", "echo b"));
            WorkspaceEditor.CreateStack(ws, new StackDef { Id = "s", Label = "x", Steps = { Step("a"), Step("b") } });

            Assert.Null(WorkspaceEditor.UpdateStack(ws, "s", null, null, graph: true));
            Assert.True(ws.Stacks[0].Graph);
            Assert.Null(WorkspaceEditor.UpdateStack(ws, "s", null, null, graph: false));
            Assert.False(ws.Stacks[0].Graph);
        }

        [Fact]
        public void Readiness_DoThiSai_BaoWorkflowHong()
        {
            var ws = Ws(Cmd("a", "echo a"), Cmd("b", "echo b"));
            var bad = Graph(Step("a", needs: "b"), Step("b"));
            ws.Stacks.Add(bad);

            var map = CommandMap.ForWorkspace(ws, ToolStore.Load(_dir.Combine("tools.json")), _ => true);

            var stack = map.Single(c => c.Id == "stack:g1");
            Assert.StartsWith("broken_workflow", stack.Reason);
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
