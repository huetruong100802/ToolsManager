using System;
using System.Collections;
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
    /// <summary>ADR-011: preset (chạy tới bước nào, đổi profile nào) và thử lại bước lỗi.</summary>
    [Collection("ChayTienTrinh")]
    public class StackPresetRetryTests : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly TaskHost _host;

        public StackPresetRetryTests()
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

        private static string ToJson(StackDef stack)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(StackDef)).WriteObject(ms, stack);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static StackDef FromJson(string json)
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (StackDef)new DataContractJsonSerializer(typeof(StackDef)).ReadObject(ms);
        }

        // ---- dữ liệu ----

        [Fact]
        public void Json_PresetVaRetryKhuDoiTrip_KhongGhiKhiKhongDung()
        {
            var stack = Graph(Step("a"), Step("b", "a"));
            stack.Steps[1].Retry = 2;
            stack.Steps[1].RetryDelaySec = 3;
            stack.Presets.Add(new StackPreset { Name = "Chỉ b", To = { "b" }, Use = { new StackUse { Step = "a", Profile = "p1" } } });

            var json = ToJson(stack);
            var back = FromJson(json);

            Assert.Contains("\"presets\"", json);
            Assert.Equal(2, back.Steps[1].Retry);
            Assert.Equal(3, back.Steps[1].RetryDelaySec);
            Assert.Equal("Chỉ b", back.Presets[0].Name);
            Assert.Equal(new[] { "b" }, back.Presets[0].To.ToArray());
            Assert.Equal("p1", back.Presets[0].Use[0].Profile);

            var plain = ToJson(Graph(Step("a")));
            Assert.DoesNotContain("presets", plain);
            Assert.DoesNotContain("retry", plain);
        }

        [Fact]
        public void Json_FileCu_KhongCoPreset()
        {
            var back = FromJson("{\"id\":\"s\",\"label\":\"x\",\"steps\":[{\"kind\":\"custom\",\"action\":\"a\"}]}");

            Assert.NotNull(back.Presets);
            Assert.Empty(back.Presets);
            Assert.Equal(0, back.Steps[0].Retry);
        }

        [Fact]
        public void Clone_ChepPresetSau()
        {
            var stack = Graph(Step("a"));
            stack.Presets.Add(new StackPreset { Name = "p", To = { "a" } });

            var copy = stack.Clone();
            copy.Presets[0].To.Clear();

            Assert.Single(stack.Presets[0].To);
        }

        [Theory]
        [InlineData("", "a", null, "không có tên")]
        [InlineData("p", "khong-co", null, "không có bước nào có id")]
        [InlineData("p", "a", "khong-co", "không có bước nào có id")]
        public void Validate_PresetSai(string name, string to, string useStep, string expected)
        {
            var stack = Graph(Step("a"));
            var preset = new StackPreset { Name = name, To = { to } };
            if (useStep != null)
                preset.Use.Add(new StackUse { Step = useStep, Profile = "p1" });
            stack.Presets.Add(preset);

            Assert.Contains(expected, StackPlan.Validate(stack));
        }

        [Fact]
        public void Validate_PresetTrungTenVaThieuProfile()
        {
            var dup = Graph(Step("a"));
            dup.Presets.Add(new StackPreset { Name = "P", To = { "a" } });
            dup.Presets.Add(new StackPreset { Name = "p", To = { "a" } });
            var noProfile = Graph(Step("a"));
            noProfile.Presets.Add(new StackPreset { Name = "x", Use = { new StackUse { Step = "a", Profile = "" } } });

            Assert.Contains("Trùng tên preset", StackPlan.Validate(dup));
            Assert.Contains("chưa chọn profile", StackPlan.Validate(noProfile));
        }

        [Fact]
        public void Validate_RetryNgoaiKhoang_BuocHong()
        {
            var ws = Ws("a");
            var step = Step("a");
            step.Retry = 99;

            var resolved = StackResolver.Resolve(ws, step, 0);

            Assert.True(resolved.IsBroken);
            Assert.Contains("thử lại", resolved.Problem);
        }

        [Fact]
        public void PrunePresets_GoThamChieuBuocDaXoa()
        {
            var stack = Graph(Step("a"), Step("b", "a"), Step("c", "b"));
            stack.Presets.Add(new StackPreset { Name = "chỉ c", To = { "c" } });
            stack.Presets.Add(new StackPreset { Name = "b hoặc c", To = { "b", "c" } });
            stack.Presets.Add(new StackPreset { Name = "đổi", Use = { new StackUse { Step = "a", Profile = "p" }, new StackUse { Step = "c", Profile = "p" } } });

            StackGraphEditor.Remove(stack, 2);   // xoá c

            Assert.Equal(new[] { "b hoặc c", "đổi" }.Length, stack.Presets.Count);
            Assert.Equal(new[] { "b" }, stack.Presets.First(p => p.Name == "b hoặc c").To.ToArray());
            Assert.Single(stack.Presets.First(p => p.Name == "đổi").Use);
            Assert.Null(StackPlan.Validate(stack));
        }

        // ---- chạy với preset ----

        [Fact]
        public void StartPreset_ChayToiBuocDuocChon()
        {
            var ws = Ws("a", "b", "c");
            var stack = Graph(Step("a"), Step("b", "a"), Step("c"));
            stack.Presets.Add(new StackPreset { Name = "Chỉ b", To = { "b" } });

            var run = Runner().StartPreset(ws, stack, "chỉ B");
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(Ran("a") && Ran("b"));
            Assert.False(Ran("c"));
            Assert.Equal(StepStatus.Skipped, run.Steps[2].Status);
        }

        [Fact]
        public void StartPreset_DoiProfileMotBuoc_GiuPhuThuocVaKhongDoiWorkflowDaLuu()
        {
            var ws = Ws("a", "b", "alt");
            ws.Profiles.Add(new Profile { Id = "p-alt", Label = "Thay thế", Kind = ProfileKind.Custom, RefId = "alt" });
            var stack = Graph(Step("a"), Step("b", "a"));
            stack.Presets.Add(new StackPreset { Name = "thay a", Use = { new StackUse { Step = "a", Profile = "p-alt" } } });

            var run = Runner().StartPreset(ws, stack, "thay a");
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.True(Ran("alt"));
            Assert.False(Ran("a"));      // lệnh gốc của bước a không chạy
            Assert.True(Ran("b"));       // b vẫn chờ bước a (đã đổi) xong
            Assert.True(run.Steps[0].Overridden);
            Assert.False(run.Steps[1].Overridden);
            Assert.Equal("a", stack.Steps[0].ActionId);   // workflow đã lưu không đổi
            Assert.Null(stack.Steps[0].ProfileId);
        }

        [Fact]
        public void StartWith_ProfileKhongCo_NemLoi()
        {
            var ws = Ws("a");
            var stack = Graph(Step("a"));

            var ex = Assert.Throws<ArgumentException>(() => Runner().StartWith(ws, stack, null, new Dictionary<int, string> { { 0, "khong-co" } }));
            Assert.Contains("khong-co", ex.Message);
        }

        [Fact]
        public void StartPreset_KhongCoPreset_NemLoi()
        {
            var ws = Ws("a");

            Assert.Throws<ArgumentException>(() => Runner().StartPreset(ws, Graph(Step("a")), "không có"));
        }

        // ---- thử lại ----

        [Fact]
        public void Retry_BuocLoiLanDauThanhCongLanSau()
        {
            // Lần đầu: file cờ chưa có -> tạo cờ rồi thoát mã 1. Lần sau: có cờ -> thoát mã 0.
            var flag = _dir.Combine("flag.txt");
            var ws = new Workspace { Id = "w1", Name = "Thử", Path = _dir.Path };
            ws.Customs.Add(new CustomCommand { Id = "flaky", Label = "flaky", CommandLine = $"if exist \"{flag}\" (exit 0) else (echo x> \"{flag}\" & exit 1)" });
            var step = Step("flaky");
            step.Retry = 2;
            var stack = Graph(step);

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Succeeded, run.State);
            Assert.Equal(StepStatus.Done, run.Steps[0].Status);
        }

        [Fact]
        public void Retry_HetLuot_LoiNeuSoLanDaThu()
        {
            var ws = new Workspace { Id = "w1", Name = "Thử", Path = _dir.Path };
            ws.Customs.Add(new CustomCommand { Id = "bad", Label = "bad", CommandLine = "exit 1" });
            var step = Step("bad");
            step.Retry = 2;
            var stack = Graph(step);

            var run = Runner().Start(ws, stack);
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.Contains("đã thử 3 lần", run.Steps[0].Detail);
        }

        [Fact]
        public void Retry_KhongKhaiBao_ChayMotLan()
        {
            var ws = new Workspace { Id = "w1", Name = "Thử", Path = _dir.Path };
            ws.Customs.Add(new CustomCommand { Id = "bad", Label = "bad", CommandLine = "exit 1" });

            var run = Runner().Start(ws, Graph(Step("bad")));
            Finished(run);

            Assert.Equal(RunState.Failed, run.State);
            Assert.DoesNotContain("đã thử", run.Steps[0].Detail);
        }

        [Fact]
        public void Retry_NguoiDungDung_KhongThuLai()
        {
            var ws = new Workspace { Id = "w1", Name = "Thử", Path = _dir.Path };
            ws.Customs.Add(new CustomCommand { Id = "bad", Label = "bad", CommandLine = "exit 1" });
            var step = Step("bad");
            step.Retry = 5;
            step.RetryDelaySec = 30;
            var run = Runner().Start(ws, Graph(step));

            Assert.True(SpinWait.SpinUntil(() => (run.Steps[0].Detail ?? "").Contains("thử lại sau"), TimeSpan.FromSeconds(20)));
            run.Stop();
            Finished(run);

            Assert.Equal(RunState.Cancelled, run.State);
        }
    }
}
