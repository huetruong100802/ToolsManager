using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>W1 (ADR-009 D1, D2): chờ dòng log và hạn chờ riêng từng bước.</summary>
    [Collection("ChayTienTrinh")]
    public class StackLogWaitTests : IDisposable
    {
        private const string LongRunning = "ping -n 60 127.0.0.1 >nul";

        private readonly TempDir _dir = new TempDir();
        private readonly TaskHost _host;

        public StackLogWaitTests()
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

        private static CustomCommand Cmd(string id, string line, bool window = false) =>
            new CustomCommand { Id = id, Label = "lệnh " + id, CommandLine = line, Window = window };

        private static StackStep Step(string customId, string wait = null, string log = null, int timeout = 0) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = customId, Wait = wait, WaitLog = log, TimeoutSec = timeout };

        private static StackDef Stack(params StackStep[] steps) =>
            new StackDef { Id = "s1", Label = "Bộ thử", Steps = steps.ToList() };

        private StackRunner Runner() =>
            new StackRunner(_host) { PollInterval = TimeSpan.FromMilliseconds(30), PortTimeout = TimeSpan.FromSeconds(20) };

        private static void Finished(StackRun run) =>
            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)), "bộ chạy không kết thúc");

        private static void Eventually(Func<bool> condition, string what) =>
            Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(15)), "không đạt: " + what);

        // ---- dữ liệu ----

        [Fact]
        public void Json_WaitLogVaTimeoutKhuDoiTrip()
        {
            var stack = Stack(Step("a", WaitKind.Log, "Now listening", 45));

            var json = ToJson(stack);
            var back = FromJson(json);

            Assert.Contains("\"waitLog\":\"Now listening\"", json);
            Assert.Contains("\"timeout\":45", json);
            Assert.Equal("Now listening", back.Steps[0].WaitLog);
            Assert.Equal(45, back.Steps[0].TimeoutSec);
        }

        [Fact]
        public void Json_BuocKhongDungTinhNangMoi_KhongGhiTruongMoi()
        {
            var json = ToJson(Stack(Step("a", WaitKind.Exit)));

            Assert.DoesNotContain("waitLog", json);
            Assert.DoesNotContain("timeout", json);
        }

        [Fact]
        public void Json_FileCu_DocLaKhongCoLogVaHan()
        {
            const string old = "{\"id\":\"s1\",\"label\":\"x\",\"steps\":[{\"kind\":\"custom\",\"action\":\"a\",\"wait\":\"exit\"}]}";

            var back = FromJson(old);

            Assert.Null(back.Steps[0].WaitLog);
            Assert.Equal(0, back.Steps[0].TimeoutSec);
        }

        [Fact]
        public void Clone_ChepDuMoiTruongDuocLuu()
        {
            var step = new StackStep
            {
                Kind = "k", ActionId = "a", VariantId = "v", ProfileId = "p", Wait = WaitKind.Log, Port = 8, Group = 2,
                WaitLog = "ready", TimeoutSec = 9,
            };

            var copy = step.Clone();

            Assert.Equal(ToJson(Stack(step)), ToJson(Stack(copy)));
            Assert.NotSame(step, copy);
        }

        // ---- đối chiếu ----

        [Fact]
        public void Resolve_ChoLogMaKhongCoChuoi_Hong()
        {
            var resolved = StackResolver.Resolve(Ws(Cmd("a", "echo x")), Step("a", WaitKind.Log), 0);

            Assert.True(resolved.IsBroken);
            Assert.Contains("waitLog", resolved.Problem);
        }

        [Fact]
        public void Resolve_ChoLogOCuaSoRieng_Hong()
        {
            var resolved = StackResolver.Resolve(Ws(Cmd("a", "echo x", window: true)), Step("a", WaitKind.Log, "x"), 0);

            Assert.True(resolved.IsBroken);
            Assert.Contains("cửa sổ riêng", resolved.Problem);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(StackStep.MaxTimeoutSec + 1)]
        public void Resolve_HanChoNgoaiKhoang_Hong(int timeout)
        {
            var resolved = StackResolver.Resolve(Ws(Cmd("a", "echo x")), Step("a", WaitKind.Exit, timeout: timeout), 0);

            Assert.True(resolved.IsBroken);
            Assert.Contains("Hạn chờ", resolved.Problem);
        }

        [Fact]
        public void Resolve_LogHopLe_KhongHong()
        {
            var resolved = StackResolver.Resolve(Ws(Cmd("a", "echo x")), Step("a", WaitKind.Log, "x", 30), 0);

            Assert.False(resolved.IsBroken);
            Assert.Equal(WaitKind.Log, resolved.Wait);
        }

        // ---- chạy thật ----

        [Fact]
        public void Run_ChoDongLog_BuocSauChiBatDauSauKhiThayDong()
        {
            var ws = Ws(
                Cmd("svc", "echo khoi dong & ping -n 3 127.0.0.1 >nul & echo Server READY now & " + LongRunning),
                Cmd("next", "echo xong"));
            var stack = Stack(Step("svc", WaitKind.Log, "ready now"), Step("next", WaitKind.Exit));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            var svc = _host.Find(run.Steps[0].TaskId);
            var next = _host.Find(run.Steps[1].TaskId);
            Assert.True(svc.IsRunning, "dịch vụ vẫn phải chạy sau khi đạt điều kiện chờ");
            Assert.True(next.StartedAt - svc.StartedAt >= TimeSpan.FromSeconds(0.8), "bước sau chạy trước khi dịch vụ in dòng sẵn sàng");
            Assert.Contains(svc.Lines(), l => l.Contains("READY"));
        }

        [Fact]
        public void Run_ChoDongLog_HetHan_BaoLoiVaGiuTacVu()
        {
            var ws = Ws(Cmd("svc", "echo khong bao gio & " + LongRunning));
            var stack = Stack(Step("svc", WaitKind.Log, "sẵn sàng", timeout: 1));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("hết 1 giây chờ dòng log", run.Message);
            Assert.Equal(StepStatus.Failed, run.Steps[0].Status);
            Assert.True(_host.Find(run.Steps[0].TaskId).IsRunning, "hết hạn không tự dừng tác vụ (ADR-009 D2)");
        }

        [Fact]
        public void Run_ChoDongLog_TacVuThoatTruocKhiThay_BaoLoi()
        {
            var ws = Ws(Cmd("svc", "echo chi vay thoi"));
            var stack = Stack(Step("svc", WaitKind.Log, "READY"));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("trước khi thấy dòng log", run.Message);
        }

        [Fact]
        public void Run_ChoDongLog_TacVuInRoiThoatNgay_VanThay()
        {
            var ws = Ws(Cmd("svc", "echo READY"));
            var stack = Stack(Step("svc", WaitKind.Log, "ready"));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
        }

        [Fact]
        public void Run_ChoDongLog_TacVuDungLaiDaCoDongTrongBoDem_ThayNgay()
        {
            var ws = Ws(Cmd("svc", "echo READY & " + LongRunning));
            var step = Step("svc", WaitKind.Log, "ready", timeout: 5);
            var spec = StackResolver.Resolve(ws, step, 0).Spec;
            var existing = _host.Start(spec.Clone());
            Eventually(() => existing.Lines().Any(l => l.Contains("READY")), "tác vụ có sẵn in READY");

            var run = Runner().Start(ws, Stack(step));
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(run.Steps[0].Reused);
            Assert.Equal(existing.Id, run.Steps[0].TaskId);
        }

        [Fact]
        public void Run_ChoDongLog_TacVuDungLaiChuaCoDongVaBoDemChuaDay_VanChoDenHetHan()
        {
            var ws = Ws(Cmd("svc", "echo chua san sang & " + LongRunning));
            var step = Step("svc", WaitKind.Log, "READY", timeout: 1);
            var spec = StackResolver.Resolve(ws, step, 0).Spec;
            var existing = _host.Start(spec.Clone());
            Eventually(() => existing.Lines().Any(l => l.Contains("chua san sang")), "tác vụ có sẵn đã in dòng đầu");

            var run = Runner().Start(ws, Stack(step));
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("hết 1 giây chờ dòng log", run.Message);
        }

        [Fact]
        public void Run_ChoThoat_HetHan_BaoLoi()
        {
            var ws = Ws(Cmd("slow", LongRunning));
            var stack = Stack(Step("slow", WaitKind.Exit, timeout: 1));

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("hết 1 giây chờ lệnh kết thúc", run.Message);
        }

        [Fact]
        public void Run_ChoCong_HanRiengThangHanMacDinh()
        {
            var ws = Ws(Cmd("svc", LongRunning));
            var runner = new StackRunner(_host, port => false) { PollInterval = TimeSpan.FromMilliseconds(30), PortTimeout = TimeSpan.FromSeconds(60) };
            var step = new StackStep { Kind = TaskKey.Custom, ActionId = "svc", Wait = WaitKind.Port, Port = 45123, TimeoutSec = 1 };

            var run = runner.Start(ws, Stack(step));
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("hết 1 giây chờ cổng 45123", run.Message);
        }

        [Fact]
        public void Run_LineReceived_BanNoiDungDongDaCheSecret()
        {
            var seen = new System.Collections.Concurrent.ConcurrentBag<string>();
            _host.LineReceived += (info, line) => seen.Add(line);
            var spec = new TaskSpec
            {
                WorkspaceId = "w1", Label = "x", CommandLine = "echo mat khau la hunter22", Cwd = _dir.Path, Key = "k",
                Secrets = new System.Collections.Generic.List<string> { "hunter22" },
            };

            var task = _host.Start(spec);
            Eventually(() => !task.IsRunning, "tác vụ kết thúc");

            Assert.Contains(seen, l => l.Contains("mat khau la"));
            Assert.DoesNotContain(seen, l => l.Contains("hunter22"));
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
