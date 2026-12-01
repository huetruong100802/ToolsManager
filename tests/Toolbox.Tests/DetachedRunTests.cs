using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>ADR-012 D3: lần chạy nền tách khỏi cửa sổ, ghi trạng thái ra file, dừng bằng file.</summary>
    [Collection("ChayTienTrinh")]
    public class DetachedRunTests : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly string _runs, _workspaces;
        private readonly List<Task> _running = new List<Task>();

        public DetachedRunTests()
        {
            _runs = _dir.Combine("runs");
            _workspaces = _dir.Combine("workspaces.json");
        }

        public void Dispose()
        {
            foreach (var stop in Directory.Exists(_runs) ? Directory.GetFiles(_runs, "*.run.json") : new string[0])
                File.WriteAllText(stop.Replace(DetachedRuns.StatusSuffix, DetachedRuns.StopSuffix), "stop");
            Task.WaitAll(_running.ToArray(), TimeSpan.FromSeconds(20));
            Thread.Sleep(200);
            _dir.Dispose();
        }

        private static StackStep Step(string id, string wait = WaitKind.Exit, params string[] needs) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = id, Id = id, Wait = wait, Needs = needs.ToList() };

        private Workspace Setup(params (string Id, string Cmd, string Wait)[] steps)
        {
            Directory.CreateDirectory(_dir.Combine("repo"));
            var store = WorkspaceStore.Load(_workspaces);
            var ws = store.Add(new Workspace { Name = "Repo", Path = _dir.Combine("repo") });
            var def = new StackDef { Id = "st", Label = "nền", Graph = true };
            var previous = (string)null;
            foreach (var s in steps)
            {
                ws.Customs.Add(new CustomCommand { Id = s.Id, Label = s.Id, CommandLine = s.Cmd });
                def.Steps.Add(Step(s.Id, s.Wait, previous == null ? new string[0] : new[] { previous }));
                previous = s.Id;
            }
            ws.Stacks.Add(def);
            store.Save();
            return ws;
        }

        private DetachedRequest Request(Workspace ws, string id = "r1") => new DetachedRequest { RunId = id, WorkspaceId = ws.Id, StackId = "st" };

        private Task<int> StartHeadless(DetachedRequest request)
        {
            var task = Task.Run(() => HeadlessRunner.Run(request, _workspaces, _runs, TimeSpan.FromMilliseconds(100)));
            _running.Add(task);
            return task;
        }

        private DetachedStatus Status(string id = "r1") => DetachedRuns.Read(DetachedRuns.StatusPath(_runs, id));

        private static bool Eventually(Func<bool> c, int seconds = 30) => SpinWait.SpinUntil(c, TimeSpan.FromSeconds(seconds));

        [Fact]
        public void Headless_ChayXongGhiTrangThaiTungBuoc()
        {
            var ws = Setup(("a", "echo a> a.txt", WaitKind.Exit), ("b", "echo b> b.txt", WaitKind.Exit));

            var task = StartHeadless(Request(ws));

            Assert.True(task.Wait(TimeSpan.FromSeconds(40)));
            Assert.Equal(0, task.Result);
            var status = Status();
            Assert.Equal("succeeded", status.State);
            Assert.Equal(new[] { "done", "done" }, status.Steps.Select(s => s.Status).ToArray());
            Assert.True(File.Exists(_dir.Combine("repo", "a.txt")) && File.Exists(_dir.Combine("repo", "b.txt")));
            Assert.All(status.Steps, s => Assert.False(string.IsNullOrEmpty(s.LogPath)));
            Assert.Equal(0, status.TasksRunning);
        }

        [Fact]
        public void Headless_FileDung_DungWorkflowDangChay()
        {
            var ws = Setup(("lau", "ping -n 60 127.0.0.1 >nul", WaitKind.Exit));
            var task = StartHeadless(Request(ws));
            Assert.True(Eventually(() => Status()?.Steps.FirstOrDefault()?.Status == "running"));

            DetachedRuns.RequestStop(_runs, "r1");

            Assert.True(task.Wait(TimeSpan.FromSeconds(30)), "tiến trình nền phải thoát sau khi có file dừng");
            Assert.Equal("cancelled", Status().State);
            Assert.Equal(1, task.Result);
        }

        [Fact]
        public void Headless_DichVuChayMai_SongTiepSauKhiBuocXongVaDungBangFile()
        {
            var ws = Setup(("svc", "ping -n 120 127.0.0.1 >nul", WaitKind.None));
            var task = StartHeadless(Request(ws));

            Assert.True(Eventually(() => Status()?.State == "succeeded" && Status().TasksRunning == 1));
            Assert.False(task.IsCompleted, "còn tác vụ dịch vụ nên tiến trình nền phải ở lại");
            Assert.NotNull(DetachedRuns.FindActive(_runs, ws.Id, "st"));

            DetachedRuns.RequestStop(_runs, "r1");

            Assert.True(task.Wait(TimeSpan.FromSeconds(30)));
            Assert.Null(DetachedRuns.FindActive(_runs, ws.Id, "st"));
        }

        [Fact]
        public void Headless_ChoAgentPhanTichXongMoiThoat_VaGhiKetQuaVaoTrangThai()
        {
            var ws = Setup(("bad", "echo LOI & exit /b 1", WaitKind.Exit));
            var store = WorkspaceStore.Load(_workspaces);
            store.Find(ws.Id).Stacks[0].Rules.Add(new StackRule { Name = "Hỏi", Step = "bad", On = RuleOn.Failed, Do = RuleDo.Agent });
            store.Save();

            var code = HeadlessRunner.Run(Request(ws), _workspaces, _runs, TimeSpan.FromMilliseconds(50),
                analyzer: (prompt, dir) => { Thread.Sleep(1500); return "KET-QUA-AGENT"; });

            Assert.Equal(1, code);
            var status = Status();
            Assert.Contains(status.Notes, n => n.Contains("KET-QUA-AGENT"));
        }

        [Fact]
        public void Headless_WorkflowKhongCo_GhiLoi()
        {
            var ws = Setup(("a", "echo a", WaitKind.Exit));
            var request = Request(ws);
            request.StackId = "khong-co";

            var code = HeadlessRunner.Run(request, _workspaces, _runs, TimeSpan.FromMilliseconds(50));

            Assert.Equal(2, code);
            Assert.Contains("khong-co", Status().Message);
        }

        [Fact]
        public void Headless_ChayToiMotBuocVaDoiProfile()
        {
            var ws = Setup(("a", "echo a> a.txt", WaitKind.Exit), ("b", "echo b> b.txt", WaitKind.Exit));
            var request = Request(ws);
            request.To.Add(0);

            Assert.Equal(0, HeadlessRunner.Run(request, _workspaces, _runs, TimeSpan.FromMilliseconds(50)));

            var status = Status();
            Assert.Equal(new[] { "done", "skipped" }, status.Steps.Select(s => s.Status).ToArray());
            Assert.False(File.Exists(_dir.Combine("repo", "b.txt")));
        }

        // ---- bóng trong cửa sổ ----

        [Fact]
        public void Mirror_PhanAnhTrangThaiTuFileVaDungQuaFileDung()
        {
            var ws = Setup(("lau", "ping -n 60 127.0.0.1 >nul", WaitKind.Exit));
            var task = StartHeadless(Request(ws));
            Assert.True(Eventually(() => Status()?.Steps.FirstOrDefault()?.Status == "running"));
            var host = new TaskHost(_dir.Combine("gui-runs"));
            var mirror = new DetachedMirror(host, ws, ws.Stacks[0], Status(), _runs, TimeSpan.FromMilliseconds(100));
            var changed = 0;
            mirror.Run.Changed += () => Interlocked.Increment(ref changed);
            mirror.Start();

            Assert.True(mirror.Run.IsActive);
            Assert.Equal(StepStatus.Running, mirror.Run.Steps[0].Status);
            Assert.StartsWith(DetachedRuns.LogPrefix, mirror.Run.Steps[0].TaskId);

            mirror.Run.Stop();

            Assert.True(Eventually(() => mirror.Run.State == RunState.Cancelled));
            Assert.True(changed > 0);
            Assert.True(task.Wait(TimeSpan.FromSeconds(30)));
            mirror.Dispose();
        }

        [Fact]
        public void Mirror_TienTrinhNenChetDotNgot_BaoLoiThayVaoChoMai()
        {
            var ws = Setup(("a", "echo a", WaitKind.Exit));
            var dead = new DetachedStatus
            {
                RunId = "chet", Pid = 1999999, PidStartTicks = 1, WorkspaceId = ws.Id, StackId = "st", Label = "nền", State = "running",
                StartedAt = DetachedRuns.Format(DateTime.UtcNow.AddMinutes(-5)), UpdatedAt = DetachedRuns.Format(DateTime.UtcNow.AddMinutes(-2)),
                Steps = { new DetachedStep { Label = "a", Status = "running" } },
            };
            DetachedRuns.Write(_runs, dead);
            var host = new TaskHost(_dir.Combine("gui-runs"));

            var mirror = new DetachedMirror(host, ws, ws.Stacks[0], dead, _runs);
            mirror.Refresh();

            Assert.Equal(RunState.Failed, mirror.Run.State);
            Assert.Contains("đột ngột", mirror.Run.Message);
        }

        // ---- tham số và trạng thái ----

        [Fact]
        public void Arguments_DiVeVaTuChoiThamSoSai()
        {
            var request = new DetachedRequest { RunId = "r9", WorkspaceId = "w", StackId = "s", To = { 2, 0 }, Uses = { { 1, "p-alt" } } };

            var back = DetachedRuns.ParseArguments(DetachedRuns.Arguments(request), out var error);

            Assert.Null(error);
            Assert.Equal(new[] { 2, 0 }, back.To.ToArray());
            Assert.Equal("p-alt", back.Uses[1]);
            Assert.Null(DetachedRuns.ParseArguments(new[] { "--run-stack", "r" }, out error));
            Assert.NotNull(error);
            Assert.Null(DetachedRuns.ParseArguments(new[] { "--run-stack", "..\\x", "--workspace", "w", "--stack", "s" }, out error));
            Assert.Null(DetachedRuns.ParseArguments(new[] { "--run-stack", "r", "--workspace", "w", "--stack", "s", "--to", "a" }, out error));
            Assert.Null(DetachedRuns.ParseArguments(new[] { "--run-stack", "r", "--workspace", "w", "--stack", "s", "--use", "1" }, out error));
        }

        [Fact]
        public void FindLatestFinished_ChiLayLanDaXongTrongHanVaDungWorkflow()
        {
            DetachedRuns.Write(_runs, new DetachedStatus { RunId = "moi", Pid = 1999999, WorkspaceId = "w", StackId = "s", State = "failed", UpdatedAt = DetachedRuns.Format(DateTime.UtcNow.AddHours(-2)) });
            DetachedRuns.Write(_runs, new DetachedStatus { RunId = "cu", Pid = 1999999, WorkspaceId = "w", StackId = "s", State = "succeeded", UpdatedAt = DetachedRuns.Format(DateTime.UtcNow.AddHours(-30)) });
            DetachedRuns.Write(_runs, new DetachedStatus { RunId = "khac", Pid = 1999999, WorkspaceId = "w", StackId = "khac", State = "succeeded", UpdatedAt = DetachedRuns.Format(DateTime.UtcNow.AddMinutes(-1)) });

            Assert.Equal("moi", DetachedRuns.FindLatestFinished(_runs, "w", "s", TimeSpan.FromHours(24)).RunId);
            Assert.Null(DetachedRuns.FindLatestFinished(_runs, "w", "s", TimeSpan.FromHours(1)));
        }

        [Fact]
        public void IsAlive_SoCaGioBatDauDeKhongNhamPid()
        {
            var self = System.Diagnostics.Process.GetCurrentProcess();
            var ok = new DetachedStatus { Pid = self.Id, PidStartTicks = self.StartTime.ToUniversalTime().Ticks };
            var reused = new DetachedStatus { Pid = self.Id, PidStartTicks = self.StartTime.ToUniversalTime().Ticks - TimeSpan.FromMinutes(5).Ticks };

            Assert.True(DetachedRuns.IsAlive(ok));
            Assert.False(DetachedRuns.IsAlive(reused));
        }

        [Fact]
        public void Prune_XoaTrangThaiCuDaXongGiuLanDangChay()
        {
            var old = new DetachedStatus { RunId = "cu", Pid = 1999999, State = "succeeded", UpdatedAt = DetachedRuns.Format(DateTime.UtcNow.AddDays(-30)) };
            var self = System.Diagnostics.Process.GetCurrentProcess();
            var live = new DetachedStatus { RunId = "song", Pid = self.Id, PidStartTicks = self.StartTime.ToUniversalTime().Ticks, State = "running", UpdatedAt = DetachedRuns.Format(DateTime.UtcNow.AddDays(-30)) };
            DetachedRuns.Write(_runs, old);
            DetachedRuns.Write(_runs, live);

            DetachedRuns.Prune(_runs, TimeSpan.FromDays(7));

            Assert.False(File.Exists(DetachedRuns.StatusPath(_runs, "cu")));
            Assert.True(File.Exists(DetachedRuns.StatusPath(_runs, "song")));
        }

        // ---- tiến trình thật: Toolbox.exe --run-stack ----

        [Fact]
        public void Launch_BatToolboxExeThat_ChayXongGhiTrangThai()
        {
            var exe = typeof(DetachedRuns).Assembly.Location;
            Assert.EndsWith("Toolbox.exe", exe);
            var data = _dir.Combine("data");
            Directory.CreateDirectory(data);
            var repo = _dir.Combine("repo");
            Directory.CreateDirectory(repo);
            var store = WorkspaceStore.Load(Path.Combine(data, "workspaces.json"));
            var ws = store.Add(new Workspace { Name = "Repo", Path = repo });
            ws.Customs.Add(new CustomCommand { Id = "a", Label = "a", CommandLine = "echo that> that.txt" });
            ws.Stacks.Add(new StackDef { Id = "st", Label = "nền", Graph = true, Steps = { Step("a") } });
            store.Save();
            var runs = Path.Combine(data, "runs");

            var first = DetachedRuns.Launch(exe, runs, new DetachedRequest { WorkspaceId = ws.Id, StackId = "st" },
                env: new Dictionary<string, string> { ["TOOLBOX_DATA"] = data });

            Assert.NotEqual(System.Diagnostics.Process.GetCurrentProcess().Id, first.Pid);   // một tiến trình khác
            Assert.True(Eventually(() => DetachedRuns.Read(DetachedRuns.StatusPath(runs, first.RunId))?.State == "succeeded"));
            Assert.True(File.Exists(Path.Combine(repo, "that.txt")));
            Assert.True(Eventually(() => !DetachedRuns.IsAlive(first)), "tiến trình nền phải thoát khi xong việc");
        }
    }
}
