using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>ADR-010: chạy một phần (StartTo) và bố cục sơ đồ.</summary>
    [Collection("ChayTienTrinh")]
    public class StackPartialRunTests : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly TaskHost _host;

        public StackPartialRunTests()
        {
            _host = new TaskHost(_dir.Combine("runs"));
        }

        public void Dispose()
        {
            _host.StopAll();
            SpinWait.SpinUntil(() => _host.Running().Count == 0, TimeSpan.FromSeconds(10));
            _dir.Dispose();
        }

        private Workspace Ws(params string[] names)
        {
            var ws = new Workspace { Id = "w1", Name = "Thử", Path = _dir.Path };
            // Mỗi lệnh ghi một file đánh dấu <tên>.txt trong thư mục workspace.
            foreach (var name in names)
                ws.Customs.Add(new CustomCommand { Id = name, Label = "lệnh " + name, CommandLine = $"echo x> {name}.txt" });
            return ws;
        }

        private static StackStep Step(string cmd, params string[] needs) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = cmd, Id = cmd, Wait = WaitKind.Exit, Needs = needs.ToList() };

        private static StackDef Graph(params StackStep[] steps) =>
            new StackDef { Id = "g1", Label = "Đồ thị", Graph = true, Steps = steps.ToList() };

        private StackRunner Runner() =>
            new StackRunner(_host) { PollInterval = TimeSpan.FromMilliseconds(30), PortTimeout = TimeSpan.FromSeconds(20) };

        private static void Finished(StackRun run) =>
            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(40)), "bộ chạy không kết thúc");

        private bool Ran(string name) => File.Exists(_dir.Combine(name + ".txt"));

        // ---- phần chạy ----

        [Fact]
        public void RunTo_LayCacBuocCanVaChinhNo()
        {
            var stack = Graph(Step("a"), Step("b", "a"), Step("c", "a"), Step("d", "b", "c"), Step("e"));

            Assert.Equal(new[] { 0, 1, 2, 3 }, StackPlan.RunTo(stack, new[] { 3 }).ToArray());
            Assert.Equal(new[] { 0, 2 }, StackPlan.RunTo(stack, new[] { 2 }).ToArray());
            Assert.Equal(new[] { 4 }, StackPlan.RunTo(stack, new[] { 4 }).ToArray());
            Assert.Equal(new[] { 0, 1, 4 }, StackPlan.RunTo(stack, new[] { 1, 4 }).ToArray());
        }

        [Fact]
        public void RunTo_ChiSoNgoaiKhoang_Loi()
        {
            var stack = Graph(Step("a"));

            Assert.Throws<ArgumentException>(() => StackPlan.RunTo(stack, new[] { 1 }));
            Assert.Throws<ArgumentException>(() => StackPlan.RunTo(stack, new[] { -1 }));
        }

        [Fact]
        public void StartTo_DoThi_ChiChayNhanhDuocChon()
        {
            var ws = Ws("a", "b", "c", "d", "e");
            var stack = Graph(Step("a"), Step("b", "a"), Step("c", "a"), Step("d", "b", "c"), Step("e"));

            var run = Runner().StartTo(ws, stack, new[] { 2 });
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(run.IsPartial);
            Assert.True(Ran("a"));
            Assert.True(Ran("c"));
            Assert.False(Ran("b"));
            Assert.False(Ran("d"));
            Assert.False(Ran("e"));
            Assert.Equal(new[] { StepStatus.Done, StepStatus.Skipped, StepStatus.Done, StepStatus.Skipped, StepStatus.Skipped },
                run.Steps.Select(s => s.Status).ToArray());
            Assert.Contains("2/5", run.Message);
        }

        [Fact]
        public void StartTo_BuocCuoi_ChayCaBonBuocCanVaBoQuaNhanhDocLap()
        {
            var ws = Ws("a", "b", "c", "d", "e");
            var stack = Graph(Step("a"), Step("b", "a"), Step("c", "a"), Step("d", "b", "c"), Step("e"));

            var run = Runner().StartTo(ws, stack, new[] { 3 });
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(Ran("a") && Ran("b") && Ran("c") && Ran("d"));
            Assert.False(Ran("e"));
            Assert.Equal(StepStatus.Skipped, run.Steps[4].Status);
        }

        [Fact]
        public void StartTo_WorkflowTuanTu_ChayTuDauToiBuocChon()
        {
            var ws = Ws("a", "b", "c");
            var stack = new StackDef
            {
                Id = "s", Label = "tuần tự",
                Steps = { Step("a"), Step("b"), Step("c") },
            };
            foreach (var step in stack.Steps)
                step.Needs.Clear();

            var run = Runner().StartTo(ws, stack, new[] { 1 });
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(Ran("a") && Ran("b"));
            Assert.False(Ran("c"));
            Assert.Equal(StepStatus.Skipped, run.Steps[2].Status);
        }

        [Fact]
        public void StartTo_WorkflowCoNhomSongSong_DungPhuThuocNgam()
        {
            var ws = Ws("a", "b", "c", "d");
            var stack = new StackDef { Id = "s", Label = "đợt" };
            stack.Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "a", Wait = WaitKind.Exit });
            stack.Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "b", Wait = WaitKind.Exit, Group = 1 });
            stack.Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "c", Wait = WaitKind.Exit, Group = 1 });
            stack.Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "d", Wait = WaitKind.Exit });

            var run = Runner().StartTo(ws, stack, new[] { 1 });   // b: chờ a, không chờ c
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(Ran("a") && Ran("b"));
            Assert.False(Ran("c"));
            Assert.False(Ran("d"));

            var all = Runner().StartTo(ws, stack, new[] { 3 });    // d: chờ cả b và c
            Finished(all);
            Assert.True(Ran("c") && Ran("d"));
        }

        [Fact]
        public void StartTo_BuocHongNgoaiPhanChay_KhongChan()
        {
            var ws = Ws("a", "b");
            var broken = new StackStep { Kind = TaskKey.Custom, ActionId = "khong-co", Id = "x", Wait = WaitKind.Exit };
            var stack = Graph(Step("a"), Step("b", "a"), broken);

            var run = Runner().StartTo(ws, stack, new[] { 1 });
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal(StepStatus.Skipped, run.Steps[2].Status);
        }

        [Fact]
        public void StartTo_BuocHongTrongPhanChay_BaoLoiVaKhongBatGi()
        {
            var ws = Ws("b");
            var broken = new StackStep { Kind = TaskKey.Custom, ActionId = "khong-co", Id = "a", Wait = WaitKind.Exit };
            var stack = Graph(broken, Step("b", "a"));

            var run = Runner().StartTo(ws, stack, new[] { 1 });
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.False(Ran("b"));
            Assert.Equal(StepStatus.Failed, run.Steps[0].Status);
        }

        [Fact]
        public void StartTo_ChiSoSai_VaDanhSachRong_NemLoi()
        {
            var ws = Ws("a");
            var stack = Graph(Step("a"));

            Assert.Throws<ArgumentException>(() => Runner().StartTo(ws, stack, new[] { 5 }));
            Assert.Throws<ArgumentException>(() => Runner().StartTo(ws, stack, new int[0]));
        }

        [Fact]
        public void Start_ChayCaWorkflow_KhongPhaiMotPhan()
        {
            var ws = Ws("a", "b");
            var stack = Graph(Step("a"), Step("b", "a"));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.False(run.IsPartial);
            Assert.DoesNotContain(run.Steps, s => s.Status == StepStatus.Skipped);
            Assert.Equal("Đã chạy xong 2 bước.", run.Message);
        }

        // ---- bố cục ----

        [Fact]
        public void Layout_KimCuong_MoiNhanhMotLan()
        {
            var stack = Graph(Step("a"), Step("b", "a"), Step("c", "a"), Step("d", "b", "c"));

            var cells = StackGraphLayout.Compute(stack);

            Assert.Equal((0, 0), (cells[0].Column, cells[0].Lane));
            Assert.Equal((1, 0), (cells[1].Column, cells[1].Lane));
            Assert.Equal((1, 1), (cells[2].Column, cells[2].Lane));
            Assert.Equal(2, cells[3].Column);
            Assert.Equal(0, cells[3].Lane);
        }

        [Fact]
        public void Layout_HaiGocDocLap_HaiLan()
        {
            var cells = StackGraphLayout.Compute(Graph(Step("api"), Step("db"), Step("web", "api")));

            Assert.Equal(0, cells[0].Column);
            Assert.Equal(0, cells[1].Column);
            Assert.NotEqual(cells[0].Lane, cells[1].Lane);
            Assert.Equal(1, cells[2].Column);
            Assert.Equal(cells[0].Lane, cells[2].Lane);
        }

        [Fact]
        public void Layout_KhongCoHaiNutCungONut()
        {
            var stack = Graph(Step("a"), Step("b"), Step("c"), Step("d", "a"), Step("e", "b"), Step("f", "a", "b", "c"), Step("g", "d", "e"));

            var cells = StackGraphLayout.Compute(stack);

            Assert.Equal(cells.Length, cells.Select(c => (c.Column, c.Lane)).Distinct().Count());
        }

        [Fact]
        public void Layout_WorkflowCuTheoDot_DungPhuThuocNgam()
        {
            var stack = new StackDef { Id = "s", Label = "đợt" };
            stack.Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "a" });
            stack.Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "b", Group = 1 });
            stack.Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "c", Group = 1 });
            stack.Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "d" });

            var cells = StackGraphLayout.Compute(stack);

            Assert.Equal(new[] { 0, 1, 1, 2 }, cells.Select(c => c.Column).ToArray());
            Assert.NotEqual(cells[1].Lane, cells[2].Lane);
        }

        [Fact]
        public void Layout_WorkflowSai_XepMotHang()
        {
            var stack = Graph(Step("a", "khong-co"), Step("b"));

            var cells = StackGraphLayout.Compute(stack);

            Assert.Equal(new[] { 0, 1 }, cells.Select(c => c.Column).ToArray());
            Assert.All(cells, c => Assert.Equal(0, c.Lane));
        }
    }
}
