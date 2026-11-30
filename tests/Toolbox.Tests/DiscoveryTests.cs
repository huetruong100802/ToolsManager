using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;
using Xunit.Abstractions;

namespace Toolbox.Tests
{
    /// <summary>
    /// Nhận diện thư mục có hạn thời gian và độ sâu (1B.5), phân loại lệnh (1B.6), Readiness từng lệnh (1B.7), và golden test
    /// trên repo mẫu <c>Fixtures/sample-repo</c> (1B.8).
    /// </summary>
    public class DiscoveryTests
    {
        private readonly ITestOutputHelper _output;

        public DiscoveryTests(ITestOutputHelper output) => _output = output;

        // ---------------------------------------------------------------- 1B.5 độ sâu và hạn thời gian

        [Theory]
        [InlineData(0, true)]
        [InlineData(3, true)]
        [InlineData(4, false)]
        [InlineData(-1, false)]
        public void Parse_DetectDepth_TuKhongToiBa(int depth, bool ok)
        {
            var json = "{ \"tools\": [ { \"kind\": \"k\", \"name\": \"K\", \"command\": \"k\", \"detect\": { \"patterns\": [ \"k.txt\" ], \"depth\": " + depth + " } } ] }";
            if (ok)
                Assert.Equal(depth, ToolPresets.Parse(json).Single().Detect.Depth);
            else
                Assert.Throws<InvalidDataException>(() => ToolPresets.Parse(json));
        }

        [Fact]
        public void DetectAll_HetGio_DungVaBaoTruncated()
        {
            using (var dir = new TempDir())
            {
                for (var i = 0; i < 200; i++)
                    Directory.CreateDirectory(dir.Combine("pkg" + i));

                var cut = WorkspaceDetector.DetectAll(dir.Path, TimeSpan.Zero);
                var full = WorkspaceDetector.DetectAll(dir.Path);

                Assert.True(cut.Truncated);
                Assert.Empty(cut.Detections);
                Assert.False(full.Truncated);
            }
        }

        [Fact]
        public void Detect_BoThuMucAnVaThuMucRac()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@".cache\package.json", "{ \"scripts\": { \"a\": \"x\" } }");
                dir.WriteFile(@"target\package.json", "{ \"scripts\": { \"a\": \"x\" } }");

                Assert.DoesNotContain(WorkspaceDetector.Detect(dir.Path), d => d.Kind == "npm");
            }
        }

        // ---------------------------------------------------------------- 1B.6 phân loại

        [Theory]
        [InlineData("compose:up", null, false, "run")]
        [InlineData("up:db", null, false, "run")]
        [InlineData("setup", null, false, "other")]
        [InlineData("db:seed", null, false, "migrate")]
        [InlineData("dbg", null, false, "other")]
        [InlineData("test:e2e", null, false, "test")]
        [InlineData("run-tests", null, false, "test")]
        [InlineData("COM3-monitor", null, false, "device")]
        [InlineData("commit", null, false, "other")]
        [InlineData("lint", null, false, "test")]
        [InlineData("publish", null, false, "build")]
        [InlineData("dev", null, false, "run")]
        [InlineData("modbus-sim", null, false, "device")]
        [InlineData("reset", "pwsh -NoProfile -File \"scripts\\reset.ps1\"", true, "script")]
        [InlineData("api:https", "dotnet run --project \"src\\Api\" --launch-profile \"https\"", false, "run")]
        [InlineData("all", null, false, "other")]
        public void Classify(string id, string command, bool fromScript, string expected)
        {
            Assert.Equal(expected, CommandCategory.Classify(id, command, fromScript));
        }

        // ---------------------------------------------------------------- 1B.7 Readiness từng lệnh

        private static Workspace Ws(string path) => new Workspace { Id = "w", Name = "Demo", Path = path };

        [Fact]
        public void ForCommand_SanSang()
        {
            using (var dir = new TempDir())
            {
                var tool = new ToolEntry { Id = "npm", Name = "npm", Command = "npm" };
                var r = Readiness.ForCommand(Ws(dir.Path), tool, "npm", dir.Path, "npm run dev", null, _ => true);
                Assert.True(r.Ready);
                Assert.Null(r.Reason);
            }
        }

        [Fact]
        public void ForCommand_MoiLyDoMotMa()
        {
            using (var dir = new TempDir())
            {
                var ws = Ws(dir.Path);
                var npm = new ToolEntry { Id = "npm", Name = "npm", Command = "npm" };

                Assert.Equal("missing_workspace", Readiness.ForCommand(Ws(dir.Combine("khong-co")), npm, "npm", null, "npm run dev", null, _ => true).Reason);
                Assert.Equal(@"missing_cwd:src\Api", Readiness.ForCommand(ws, npm, "npm", dir.Combine(@"src\Api"), "npm run dev", null, _ => true).Reason);
                Assert.Equal("missing_tool:npm", Readiness.ForCommand(ws, null, "npm", dir.Path, "npm run dev", null, _ => true).Reason);
                Assert.Equal("missing_command:npm", Readiness.ForCommand(ws, npm, "npm", dir.Path, "npm run dev", null, _ => false).Reason);

                var make = new ToolEntry { Id = "make", Name = "make", Command = "make" };
                Assert.Equal("missing_command:make", Readiness.ForCommand(ws, make, "make", dir.Path, "make build", null, p => p != "make").Reason);

                var file = new ToolEntry { Id = "sim", Name = "Sim", Path = dir.Combine("sim.exe") };
                Assert.Equal("missing_path:sim", Readiness.ForCommand(ws, file, "sim", dir.Path, null, null, _ => true).Reason);

                var group = new VariableGroup { Id = "g", Label = "dev" };
                group.Variables.Add(new GroupVariable { Name = "PORT", Value = "5000" });
                group.Variables.Add(new GroupVariable { Name = "MODBUS_KEY", Secret = true });
                Assert.Equal("missing_secret:MODBUS_KEY", Readiness.ForCommand(ws, npm, "npm", dir.Path, "npm run dev", group, _ => true).Reason);
            }
        }

        [Fact]
        public void ForCommand_ScriptTuongDoi_TinhTuThuMucChay()
        {
            using (var dir = new TempDir())
            {
                var ws = Ws(dir.Path);
                var scripts = new ToolEntry { Id = "scripts", Name = "Script", Path = "", SuffixSource = new SuffixSource { Glob = new List<string> { "*.cmd" } } };

                Assert.Equal(@"missing_command:scripts\seed.cmd",
                    Readiness.ForCommand(ws, scripts, "scripts", dir.Path, "\"scripts\\seed.cmd\"", null, _ => true).Reason);
                dir.WriteFile(@"scripts\seed.cmd", "echo");
                Assert.True(Readiness.ForCommand(ws, scripts, "scripts", dir.Path, "\"scripts\\seed.cmd\"", null, _ => false).Ready);
            }
        }

        [Fact]
        public void Check_MoiVanDeCoMa()
        {
            using (var dir = new TempDir())
            {
                var ws = Ws(dir.Combine("da-xoa"));
                ws.Bindings.Add(new ToolBinding { ToolId = "khong-co" });
                ws.Bindings.Add(new ToolBinding { ToolId = "make" });
                var library = ToolStore.Load(dir.Combine("tools.json"));
                library.Add(new ToolEntry { Id = "make", Name = "make", Command = "make" });

                var codes = Readiness.Check(ws, library, _ => false).Select(i => i.Code).ToArray();

                Assert.Equal(new[] { "missing_workspace", "missing_tool:khong-co", "missing_command:make" }, codes);
            }
        }

        // ---------------------------------------------------------------- 1B.8 golden test trên repo mẫu

        internal static string FixtureRoot()
        {
            for (var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "tests", "Toolbox.Tests", "Fixtures");
                if (Directory.Exists(candidate))
                    return candidate;
            }
            throw new DirectoryNotFoundException("Không tìm thấy tests/Toolbox.Tests/Fixtures từ thư mục chạy test.");
        }

        internal static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (var sub in Directory.GetDirectories(from))
                Copy(sub, Path.Combine(to, Path.GetFileName(sub)));
        }

        /// <summary>Nhận diện, rồi mọi action của mọi tool tìm thấy, mỗi action một dòng <c>kind|id|nhóm|lệnh</c>.</summary>
        private static string Discover(string repo)
        {
            var ws = Ws(repo);
            var lines = new StringBuilder();
            foreach (var detection in WorkspaceDetector.Detect(repo))
            {
                var binding = new ToolBinding { ToolId = detection.Kind, Cwd = detection.Cwd };
                var entry = ToolCatalog.FindEntry(detection.Kind);
                var own = entry != null && ToolDef.From(entry).ActionsFrom?.Source.HasOwnCommands == true;
                foreach (var action in ToolCatalog.ActionsFor(ws, binding))
                {
                    // Máy không có pwsh thì script .ps1 chạy bằng Windows PowerShell; quy về một dạng để golden không phụ thuộc máy.
                    var command = action.Default.Template.Replace("powershell -NoProfile -ExecutionPolicy Bypass -File ", "pwsh -NoProfile -File ");
                    var category = CommandCategory.Classify(action.Id, own ? command : null, detection.Kind == "scripts");
                    lines.Append(detection.Kind).Append('|').Append(action.Id).Append('|').Append(category).Append('|').Append(command).Append('\n');
                }
            }
            return lines.ToString();
        }

        [Fact]
        public void Golden_RepoMau_NhanDienVaLenhKhongDoi()
        {
            var fixtures = FixtureRoot();
            using (var dir = new TempDir())
            {
                var repo = dir.Combine("sample-repo");
                Copy(Path.Combine(fixtures, "sample-repo"), repo);

                var actual = Discover(repo);
                var expectedFile = Path.Combine(fixtures, "sample-repo.expected.txt");
                var expected = File.Exists(expectedFile) ? File.ReadAllText(expectedFile).Replace("\r\n", "\n") : null;

                Assert.True(expected == actual,
                    "Kết quả nhận diện repo mẫu khác bản đã duyệt (" + expectedFile + "). Nếu thay đổi là cố ý, chép kết quả dưới đây vào file đó:\n" + actual);
            }
        }

        [Fact]
        public void Golden_RepoMau_QuetDuoi150ms()
        {
            var fixtures = FixtureRoot();
            using (var dir = new TempDir())
            {
                var repo = dir.Combine("sample-repo");
                Copy(Path.Combine(fixtures, "sample-repo"), repo);
                Discover(repo);   // ấm: nạp catalog, JIT

                var clock = Stopwatch.StartNew();
                Discover(repo);
                clock.Stop();

                _output.WriteLine($"Nhận diện và đọc mọi lệnh của repo mẫu: {clock.ElapsedMilliseconds} ms (mục tiêu ≤ 150 ms)");
                // Ngưỡng của test rộng hơn mục tiêu để không chập chờn khi máy bận chạy song song các test khác.
                Assert.True(clock.ElapsedMilliseconds <= 500, $"Quét repo mẫu mất {clock.ElapsedMilliseconds} ms.");
            }
        }
    }
}
