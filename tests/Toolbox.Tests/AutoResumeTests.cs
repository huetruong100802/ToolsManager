using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>ADR-013: chạy lại lần chạy nền bị ngắt sau khi đăng nhập, chỉ cho workflow bật cờ.</summary>
    [Collection("ChayTienTrinh")]
    public class AutoResumeTests : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly string _runs, _workspaces, _oldKey, _oldEnv;
        private readonly string _testKey = @"Software\ToolboxTests\Run-" + Guid.NewGuid().ToString("N");

        public AutoResumeTests()
        {
            _runs = _dir.Combine("runs");
            _workspaces = _dir.Combine("workspaces.json");
            _oldKey = AutoResume.RunKeyPath;
            _oldEnv = Environment.GetEnvironmentVariable(DataDir.EnvironmentVariable);
            AutoResume.RunKeyPath = _testKey;
            Environment.SetEnvironmentVariable(DataDir.EnvironmentVariable, null);
        }

        public void Dispose()
        {
            AutoResume.RunKeyPath = _oldKey;
            Environment.SetEnvironmentVariable(DataDir.EnvironmentVariable, _oldEnv);
            Registry.CurrentUser.DeleteSubKeyTree(_testKey, throwOnMissingSubKey: false);
            _dir.Dispose();
        }

        private Workspace Setup(bool resume, string stackId = "st")
        {
            var store = WorkspaceStore.Load(_workspaces);
            var ws = store.Add(new Workspace { Name = "Repo", Path = _dir.Combine("repo") });
            ws.Stacks.Add(new StackDef { Id = stackId, Label = "nền", Graph = true, ResumeOnLogon = resume });
            store.Save();
            return ws;
        }

        private void Interrupted(Workspace ws, string runId, string state = "running", int tasks = 0, DateTime? started = null, string to = null, string use = null, string stackId = "st") =>
            DetachedRuns.Write(_runs, new DetachedStatus
            {
                RunId = runId, Pid = 1999999, WorkspaceId = ws.Id, StackId = stackId, State = state, TasksRunning = tasks, To = to, Use = use,
                StartedAt = DetachedRuns.Format(started ?? DateTime.UtcNow.AddMinutes(-5)), UpdatedAt = DetachedRuns.Format(DateTime.UtcNow.AddMinutes(-5)),
            });

        private List<DetachedRequest> Resume(out List<string> report)
        {
            var launched = new List<DetachedRequest>();
            report = AutoResume.Resume(_workspaces, _runs, "Toolbox.exe", r =>
            {
                launched.Add(r);
                return new DetachedStatus { RunId = "moi" + launched.Count, WorkspaceId = r.WorkspaceId, StackId = r.StackId, State = "running" };
            });
            return launched;
        }

        [Fact]
        public void Co_ResumeOnLogon_LuuDocLaiVaClone_MacDinhKhongGhiRaFile()
        {
            var ws = Setup(true);
            Assert.True(WorkspaceStore.Load(_workspaces).Find(ws.Id).Stacks[0].ResumeOnLogon);
            Assert.True(WorkspaceStore.Load(_workspaces).Find(ws.Id).Stacks[0].Clone().ResumeOnLogon);

            var off = new TempDir();
            try
            {
                var store = WorkspaceStore.Load(off.Combine("w.json"));
                store.Add(new Workspace { Name = "x", Path = off.Path }).Stacks.Add(new StackDef { Id = "s", Label = "l" });
                store.Save();
                Assert.DoesNotContain("resumeOnLogon", File.ReadAllText(off.Combine("w.json")));
            }
            finally { off.Dispose(); }
        }

        [Fact]
        public void Sync_DangKyKhiConWorkflowBatCo_VaGoKhiHet()
        {
            var ws = Setup(true);
            Assert.True(AutoResume.Sync(WorkspaceStore.Load(_workspaces).Workspaces, "C:\\x\\Toolbox.exe"));
            Assert.True(AutoResume.IsRegistered(out var command));
            Assert.Equal("\"C:\\x\\Toolbox.exe\" --resume-runs", command);

            var store = WorkspaceStore.Load(_workspaces);
            store.Find(ws.Id).Stacks[0].ResumeOnLogon = false;
            Assert.False(AutoResume.Sync(store.Workspaces, "C:\\x\\Toolbox.exe"));
            Assert.False(AutoResume.IsRegistered(out _));
        }

        [Fact]
        public void Sync_ThuMucDuLieuTuyChinh_CoGiaTriRiengVaTruyenDataDir()
        {
            Environment.SetEnvironmentVariable(DataDir.EnvironmentVariable, _dir.Combine("data"));
            Setup(true);
            AutoResume.Sync(WorkspaceStore.Load(_workspaces).Workspaces, "C:\\x\\Toolbox.exe");

            Assert.NotEqual(AutoResume.ValueName, AutoResume.CurrentValueName);
            Assert.True(AutoResume.IsRegistered(out var command));
            Assert.Contains("--data-dir", command);
            using (var key = Registry.CurrentUser.OpenSubKey(_testKey))
                Assert.Null(key.GetValue(AutoResume.ValueName));   // không đụng giá trị mặc định
        }

        [Fact]
        public void Resume_ChayLaiLanBiNgat_DungThamSo_VaDongLanCu_LanSauKhongChayLai()
        {
            var ws = Setup(true);
            Interrupted(ws, "cu", to: "0,2", use: "1=prod");

            var launched = Resume(out var report);

            var request = Assert.Single(launched);
            Assert.Equal(new[] { 0, 2 }, request.To);
            Assert.Equal("prod", request.Uses[1]);
            Assert.Null(request.RunId);
            Assert.Single(report);
            var old = DetachedRuns.Read(DetachedRuns.StatusPath(_runs, "cu"));
            Assert.Equal("failed", old.State);
            Assert.Contains("moi1", old.Message);

            Assert.Empty(Resume(out _));   // lần cũ đã được đóng
        }

        [Fact]
        public void Resume_WorkflowKhongBatCo_KhongChayLaiVaKhongDungVaoFile()
        {
            var ws = Setup(false);
            Interrupted(ws, "cu");

            Assert.Empty(Resume(out _));
            Assert.Equal("running", DetachedRuns.Read(DetachedRuns.StatusPath(_runs, "cu")).State);
        }

        [Fact]
        public void Resume_LanDaXongBinhThuong_VaLanQuaCu_KhongChayLai()
        {
            var ws = Setup(true);
            Interrupted(ws, "xong", state: "succeeded", tasks: 0);
            Interrupted(ws, "rat-cu", started: DateTime.UtcNow.AddDays(-9));

            Assert.Empty(Resume(out _));
        }

        [Fact]
        public void Resume_CacBuocXongNhungDichVuConChayRoiBiNgat_ChayLai()
        {
            var ws = Setup(true);
            Interrupted(ws, "dichvu", state: "succeeded", tasks: 2);

            Assert.Single(Resume(out _));
            Assert.Equal(0, DetachedRuns.Read(DetachedRuns.StatusPath(_runs, "dichvu")).TasksRunning);
        }

        [Fact]
        public void Resume_NguoiDungDaXinDung_KhongChayLai()
        {
            var ws = Setup(true);
            Interrupted(ws, "cu");
            File.WriteAllText(DetachedRuns.StopPath(_runs, "cu"), "stop");

            Assert.Empty(Resume(out _));
            Assert.False(File.Exists(DetachedRuns.StopPath(_runs, "cu")));
        }

        [Fact]
        public void Resume_NhieuLanBiNgatCuaCungWorkflow_ChiChayLaiLanMoiNhat()
        {
            var ws = Setup(true);
            Interrupted(ws, "cu1", to: "0", started: DateTime.UtcNow.AddHours(-3));
            Interrupted(ws, "cu2", to: "1", started: DateTime.UtcNow.AddHours(-1));

            var launched = Resume(out _);

            Assert.Equal(new[] { 1 }, Assert.Single(launched).To);
            Assert.Equal("failed", DetachedRuns.Read(DetachedRuns.StatusPath(_runs, "cu1")).State);
        }

        [Fact]
        public void MCP_SuaWorkflow_KhongLamMatCoResumeOnLogon()
        {
            var ws = Setup(true);
            ws.Customs.Add(new CustomCommand { Id = "a", Label = "a", CommandLine = "echo a" });
            ws.Stacks[0].Steps.Add(new StackStep { Kind = TaskKey.Custom, ActionId = "a", Id = "a" });

            var problem = WorkspaceEditor.UpdateStack(ws, "st", "Tên mới", null, null, null, null, null);

            Assert.Null(problem);
            Assert.True(ws.Stacks[0].ResumeOnLogon);
        }
    }
}
