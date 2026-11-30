using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>W3 (ADR-009 D5): truyền giá trị giữa bước bằng dòng ::toolbox-set-env::.</summary>
    [Collection("ChayTienTrinh")]
    public class StackExportsTests : IDisposable
    {
        private const string LongRunning = "ping -n 60 127.0.0.1 >nul";

        private readonly TempDir _dir = new TempDir();
        private readonly TaskHost _host;

        public StackExportsTests()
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

        private static StackStep Step(string cmd, string wait = WaitKind.Exit, string[] exports = null, string[] needs = null, string log = null, int timeout = 0) =>
            new StackStep
            {
                Kind = TaskKey.Custom, ActionId = cmd, Id = cmd, Wait = wait, WaitLog = log, TimeoutSec = timeout,
                Exports = (exports ?? new string[0]).ToList(), Needs = (needs ?? new string[0]).ToList(),
            };

        private StackRunner Runner() =>
            new StackRunner(_host) { PollInterval = TimeSpan.FromMilliseconds(30), PortTimeout = TimeSpan.FromSeconds(20) };

        private static void Finished(StackRun run) =>
            Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(40)), "bộ chạy không kết thúc");

        /// <summary>Lệnh in nguyên các dòng trong file (tránh phải thoát ký tự của cmd).</summary>
        private string Prints(params string[] lines)
        {
            var file = _dir.Combine("print-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllLines(file, lines);
            return "type \"" + file + "\"";
        }

        private string Read(string name) => File.ReadAllText(_dir.Combine(name)).Trim();

        // ---- đọc dòng ----

        [Theory]
        [InlineData("::toolbox-set-env::URL=http://localhost:5000", "URL", "http://localhost:5000")]
        [InlineData("   ::toolbox-set-env::A = b c ", "A", "b c")]
        [InlineData("::toolbox-set-env::A=b=c", "A", "b=c")]
        [InlineData("::toolbox-set-env::EMPTY=", "EMPTY", "")]
        public void TryParse_DongHopLe(string line, string name, string value)
        {
            Assert.True(StepExports.TryParse(line, out var n, out var v));
            Assert.Equal(name, n);
            Assert.Equal(value, v);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("URL=http://x")]
        [InlineData("x ::toolbox-set-env::A=b")]
        [InlineData("::toolbox-set-env::khongcodauBang")]
        [InlineData("::toolbox-set-env::=giatri")]
        public void TryParse_KhongPhaiDongXuat(string line)
        {
            Assert.False(StepExports.TryParse(line, out _, out _));
        }

        [Theory]
        [InlineData("API_URL", true)]
        [InlineData("_x1", true)]
        [InlineData("1abc", false)]
        [InlineData("co dau cach", false)]
        [InlineData("a-b", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void CheckName(string name, bool ok)
        {
            Assert.Equal(ok, StepExports.CheckName(name) == null);
        }

        [Theory]
        [InlineData("http://localhost:5000/path?x=1", true)]
        [InlineData("a b", true)]
        [InlineData("a&b", false)]
        [InlineData("a|b", false)]
        [InlineData("a<b", false)]
        [InlineData("a>b", false)]
        [InlineData("a^b", false)]
        [InlineData("a\"b", false)]
        [InlineData("50%", false)]
        [InlineData("a\tb", false)]
        public void CheckValue(string value, bool ok)
        {
            Assert.Equal(ok, StepExports.CheckValue("X", value) == null);
        }

        [Fact]
        public void CheckValue_QuaDai_Loi()
        {
            Assert.NotNull(StepExports.CheckValue("X", new string('a', StepExports.MaxValueLength + 1)));
            Assert.Null(StepExports.CheckValue("X", new string('a', StepExports.MaxValueLength)));
        }

        // ---- dữ liệu ----

        [Fact]
        public void Json_ExportsKhuDoiTrip_VaKhongGhiKhiRong()
        {
            var with = new StackDef { Id = "s", Label = "x", Steps = { Step("a", exports: new[] { "URL", "TOKEN_ID" }) } };
            var without = new StackDef { Id = "s", Label = "x", Steps = { Step("a") } };

            var json = ToJson(with);
            var back = FromJson(json);

            Assert.Contains("\"exports\":[\"URL\",\"TOKEN_ID\"]", json);
            Assert.Equal(new[] { "URL", "TOKEN_ID" }, back.Steps[0].Exports.ToArray());
            Assert.DoesNotContain("exports", ToJson(without));
        }

        [Fact]
        public void Json_FileCu_ExportsRongKhongNull()
        {
            var back = FromJson("{\"id\":\"s\",\"label\":\"x\",\"steps\":[{\"kind\":\"custom\",\"action\":\"a\"}]}");

            Assert.NotNull(back.Steps[0].Exports);
            Assert.Empty(back.Steps[0].Exports);
        }

        [Fact]
        public void Clone_ChepExportsRieng()
        {
            var step = Step("a", exports: new[] { "URL" });

            var copy = step.Clone();
            copy.Exports.Add("KHAC");

            Assert.Single(step.Exports);
            Assert.Equal(2, copy.Exports.Count);
        }

        [Fact]
        public void Resolve_TenXuatSai_Hong()
        {
            var resolved = StackResolver.Resolve(Ws(Cmd("a", "echo x")), Step("a", exports: new[] { "co dau cach" }), 0);

            Assert.True(resolved.IsBroken);
            Assert.Contains("không hợp lệ", resolved.Problem);
        }

        [Fact]
        public void Resolve_XuatMaLenhOCuaSoRieng_Hong()
        {
            var resolved = StackResolver.Resolve(Ws(Cmd("a", "echo x", window: true)), Step("a", exports: new[] { "URL" }), 0);

            Assert.True(resolved.IsBroken);
            Assert.Contains("cửa sổ riêng", resolved.Problem);
        }

        // ---- form ----

        [Fact]
        public void StepEditRow_ExportsText_DiVeVoiStep_VaBaoLoiTenSai()
        {
            var ws = Ws(Cmd("a", "echo a"));
            var targets = new List<StepTarget> { new StepTarget { Kind = TaskKey.Custom, ActionId = "a", Display = "a" } };
            var row = new StepEditRow(ws, targets, Step("a", exports: new[] { "URL", "ID" })) { Number = 1 };

            Assert.Equal("URL, ID", row.ExportsText);
            row.ExportsText = "A, B;A";
            var step = row.ToStep(out var error);
            Assert.Null(error);
            Assert.Equal(new[] { "A", "B" }, step.Exports.ToArray());

            row.ExportsText = "1sai";
            Assert.Null(row.ToStep(out var bad));
            Assert.Contains("không hợp lệ", bad);
        }

        // ---- chạy thật ----

        [Fact]
        public void Run_TuanTu_BuocSauNhanBienVaGhiNhanTenDaXuat()
        {
            var ws = Ws(
                Cmd("a", "echo ::toolbox-set-env::URL=http://localhost:5000"),
                Cmd("b", "echo [%URL%] > out.txt"));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("a", exports: new[] { "URL" }), Step("b") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal("[http://localhost:5000]", Read("out.txt"));
            Assert.Contains("đã xuất URL", run.Steps[0].Detail);
            Assert.DoesNotContain("localhost", run.Steps[0].Detail);   // chỉ ghi tên, không ghi giá trị
        }

        [Fact]
        public void Run_BuocGiuaKhongXuat_BuocSauVanNhanBienCuaBuocDau()
        {
            var ws = Ws(Cmd("a", "echo ::toolbox-set-env::X=1"), Cmd("b", "echo b"), Cmd("c", "echo [%X%] > out.txt"));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("a", exports: new[] { "X" }), Step("b"), Step("c") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal("[1]", Read("out.txt"));
        }

        [Fact]
        public void Run_DoThi_NhanBienQuaBuocTrungGian_NhanhKhongLienQuanKhongNhan()
        {
            var ws = Ws(
                Cmd("a", "echo ::toolbox-set-env::X=42"),
                Cmd("b", "echo b"),
                Cmd("c", "echo [%X%] > c.txt"),
                Cmd("e", "echo [%X%] > e.txt"));
            var stack = new StackDef
            {
                Id = "g", Label = "x", Graph = true,
                Steps = { Step("a", exports: new[] { "X" }), Step("b", needs: new[] { "a" }), Step("c", needs: new[] { "b" }), Step("e") },
            };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal("[42]", Read("c.txt"));
            Assert.Equal("[%X%]", Read("e.txt"));
        }

        [Fact]
        public void Run_TenKhongKhaiBao_BiBoQua()
        {
            var ws = Ws(
                Cmd("a", Prints("::toolbox-set-env::OKVAR=ok", "::toolbox-set-env::EVILVAR=evil")),
                Cmd("b", "echo [%OKVAR%] [%EVILVAR%] > out.txt"));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("a", exports: new[] { "OKVAR" }), Step("b") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal("[ok] [%EVILVAR%]", Read("out.txt"));
        }

        [Fact]
        public void Run_NhomBienThangKhiTrungTen()
        {
            var ws = Ws(Cmd("a", "echo ::toolbox-set-env::X=tu-buoc"), Cmd("b", "echo [%X%] > out.txt"));
            ws.VariableGroups.Add(new VariableGroup
            {
                Id = "g1", Label = "nhóm", Variables = { new GroupVariable { Name = "X", Value = "tu-nhom" } },
            });
            var second = Step("b");
            second.RunGroupId = "g1";
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("a", exports: new[] { "X" }), second } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal("[tu-nhom]", Read("out.txt"));
        }

        [Fact]
        public void Run_GiaTriCoKyTuCmd_BuocLoiVaBuocSauKhongChay()
        {
            var ws = Ws(Cmd("a", Prints("::toolbox-set-env::URL=a&b")), Cmd("b", "echo b > out.txt"));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("a", exports: new[] { "URL" }), Step("b") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("ký tự \"&\"", run.Message);
            Assert.False(File.Exists(_dir.Combine("out.txt")));
        }

        [Fact]
        public void Run_TacVuThoatMaChuaXuat_BaoLoi()
        {
            var ws = Ws(Cmd("a", "echo khong xuat gi"));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("a", exports: new[] { "URL" }) } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("chưa xuất URL", run.Message);
        }

        [Fact]
        public void Run_ChoXuatHetHan_BaoLoi()
        {
            var ws = Ws(Cmd("a", LongRunning));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("a", wait: WaitKind.None, exports: new[] { "URL" }, timeout: 1) } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("hết 1 giây chờ xuất URL", run.Message);
        }

        [Fact]
        public void Run_DichVuXuatBienRoiBaoSanSang_BuocSauNhanBien()
        {
            var ws = Ws(
                Cmd("svc", "echo ::toolbox-set-env::SVC_PORT=5001 & echo READY & " + LongRunning),
                Cmd("client", "echo [%SVC_PORT%] > out.txt"));
            var stack = new StackDef
            {
                Id = "s", Label = "x",
                Steps = { Step("svc", wait: WaitKind.Log, log: "ready", exports: new[] { "SVC_PORT" }), Step("client") },
            };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal("[5001]", Read("out.txt"));
            Assert.True(_host.Find(run.Steps[0].TaskId).IsRunning);
        }

        [Fact]
        public void Run_TacVuDungLaiDaXuatTruoc_LayTuBoDem()
        {
            var ws = Ws(Cmd("svc", "echo ::toolbox-set-env::SVC_PORT=7 & " + LongRunning), Cmd("client", "echo [%SVC_PORT%] > out.txt"));
            var first = Step("svc", wait: WaitKind.None, exports: new[] { "SVC_PORT" }, timeout: 5);
            var spec = StackResolver.Resolve(ws, first, 0).Spec;
            var existing = _host.Start(spec.Clone());
            Assert.True(SpinWait.SpinUntil(() => existing.Lines().Any(l => l.Contains("SVC_PORT")), TimeSpan.FromSeconds(10)));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { first, Step("client") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(run.Steps[0].Reused);
            Assert.Equal("[7]", Read("out.txt"));
        }

        [Fact]
        public void Run_WorkflowKhongXuatGi_KhongDoiMoiTruongTacVu()
        {
            var ws = Ws(Cmd("a", "echo a"));
            var stack = new StackDef { Id = "s", Label = "x", Steps = { Step("a") } };

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Null(_host.Find(run.Steps[0].TaskId).Spec.Env);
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
