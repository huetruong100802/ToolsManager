using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>Bản đồ lệnh cho MCP overview (1C): id ổn định, thứ tự ưu tiên, nhóm, trạng thái và mã lý do, thư mục chưa đăng ký.</summary>
    public class CommandMapTests
    {
        private const string Scripts = "{ \"scripts\": { \"dev\": \"vite\", \"test\": \"vitest\" } }";

        private static Workspace Demo(TempDir dir, ToolStore library)
        {
            dir.WriteFile(@"repo\package.json", Scripts);
            var sim = dir.WriteFile("sim.exe", "x");
            library.Add(new ToolEntry { Id = "modbus-sim", Name = "Modbus Sim", Path = sim, Description = "giả lập PLC" });

            var ws = new Workspace { Id = "w", Name = "Demo", Path = dir.Combine("repo") };
            ws.Bindings.Add(new ToolBinding { ToolId = "npm" });
            ws.Bindings.Add(new ToolBinding { ToolId = "modbus-sim" });
            ws.Profiles.Add(new Profile { Id = "web", Label = "Web dev", Kind = "npm", ActionId = "dev" });
            ws.Customs.Add(new CustomCommand { Id = "seed", Label = "Seed DB", CommandLine = "echo seed" });
            ws.Stacks.Add(new StackDef { Id = "all", Label = "Cả hệ thống", Steps = { new StackStep { Kind = "npm", ActionId = "dev", ProfileId = "web" } } });
            return ws;
        }

        [Fact]
        public void ForWorkspace_IdOnDinh_ThuTuUuTien_VaNhom()
        {
            using (var dir = new TempDir())
            {
                var library = ToolStore.Load(dir.Combine("tools.json"));
                var map = CommandMap.ForWorkspace(Demo(dir, library), library, _ => true);

                Assert.Equal(new[] { "profile:web", "stack:all", "custom:seed", "tool:modbus-sim", "action:npm:dev", "action:npm:test" },
                    map.Select(c => c.Id).ToArray());
                Assert.Equal(new[] { "run", "run", "migrate", "device", "run", "test" }, map.Select(c => c.Category).ToArray());
                Assert.All(map, c => Assert.True(c.Ready, c.Id + ": " + c.Reason));
                Assert.Equal("npm", map.Single(c => c.Id == "action:npm:dev").Source);
                Assert.Equal("Modbus Sim: giả lập PLC", map.Single(c => c.Id == "tool:modbus-sim").Description);
            }
        }

        [Fact]
        public void ForWorkspace_ThieuChuongTrinh_MoiLenhPhuThuocDeuBiChan()
        {
            using (var dir = new TempDir())
            {
                var library = ToolStore.Load(dir.Combine("tools.json"));
                var map = CommandMap.ForWorkspace(Demo(dir, library), library, p => p != "npm");

                Assert.Equal("missing_command:npm", map.Single(c => c.Id == "profile:web").Reason);
                Assert.Equal("missing_command:npm", map.Single(c => c.Id == "stack:all").Reason);
                Assert.Equal("missing_command:npm", map.Single(c => c.Id == "action:npm:test").Reason);
                Assert.True(map.Single(c => c.Id == "custom:seed").Ready);
            }
        }

        [Fact]
        public void ForWorkspace_ToolMat_ProfileHong_SecretThieu()
        {
            using (var dir = new TempDir())
            {
                var library = ToolStore.Load(dir.Combine("tools.json"));
                var ws = Demo(dir, library);
                ws.Bindings.Add(new ToolBinding { ToolId = "ghost" });
                ws.Profiles.Add(new Profile { Id = "gone", Label = "Mất", Kind = "npm", ActionId = "khong-co" });
                var group = new VariableGroup { Id = "g", Label = "dev" };
                group.Variables.Add(new GroupVariable { Name = "MODBUS_KEY", Secret = true });
                ws.VariableGroups.Add(group);
                ws.Profiles.Add(new Profile { Id = "sec", Label = "Có secret", Kind = "npm", ActionId = "dev", VariableGroupId = "g" });

                var map = CommandMap.ForWorkspace(ws, library, _ => true);

                Assert.Equal("missing_tool:ghost", map.Single(c => c.Id == "tool:ghost").Reason);
                Assert.Equal("broken_profile:gone", map.Single(c => c.Id == "profile:gone").Reason);
                Assert.Equal("missing_secret:MODBUS_KEY", map.Single(c => c.Id == "profile:sec").Reason);
            }
        }

        [Fact]
        public void ForWorkspace_ThuMucMat_LaMissingWorkspace()
        {
            using (var dir = new TempDir())
            {
                var library = ToolStore.Load(dir.Combine("tools.json"));
                var ws = Demo(dir, library);
                ws.Path = dir.Combine("da-xoa");

                var map = CommandMap.ForWorkspace(ws, library, _ => true);

                Assert.Equal("missing_workspace", map.Single(c => c.Id == "profile:web").Reason);
                Assert.Equal("missing_workspace", map.Single(c => c.Id == "custom:seed").Reason);
            }
        }

        [Fact]
        public void ForWorkspace_ProfileHoiLucChay_VanSanSang_MoTaNoiSoGiaTri()
        {
            using (var dir = new TempDir())
            {
                var library = ToolStore.Load(dir.Combine("tools.json"));
                var ws = Demo(dir, library);
                var ask = new Profile { Id = "ask", Label = "Hỏi tên", Kind = "npm", ActionId = "dev" };
                ask.Pairs = new List<ParamPair> { new ParamPair { Key = "--name", Ask = true } };
                ws.Profiles.Add(ask);

                var row = CommandMap.ForWorkspace(ws, library, _ => true).Single(c => c.Id == "profile:ask");

                Assert.True(row.Ready, row.Reason);
                Assert.Contains("hỏi 1 giá trị", row.Description);
            }
        }

        [Fact]
        public void MoTa_KhongQuaMotTramKyTu()
        {
            using (var dir = new TempDir())
            {
                var library = ToolStore.Load(dir.Combine("tools.json"));
                var ws = Demo(dir, library);
                ws.Customs.Add(new CustomCommand { Id = "dai", Label = "Dài", CommandLine = "echo " + new string('a', 300) });

                var desc = CommandMap.ForWorkspace(ws, library, _ => true).Single(c => c.Id == "custom:dai").Description;

                Assert.Equal(CommandMap.MaxDescription, desc.Length);
                Assert.EndsWith("…", desc);
            }
        }

        [Theory]
        [InlineData("profile:web", "profile", null, "web")]
        [InlineData("stack:all", "stack", null, "all")]
        [InlineData("tool:modbus-sim", "tool", null, "modbus-sim")]
        [InlineData("action:compose:up:db", "action", "compose", "up:db")]
        [InlineData("action:dotnet-launch:api:https", "action", "dotnet-launch", "api:https")]
        [InlineData("detected:npm:dev", "detected", "npm", "dev")]
        public void TryParseId_HopLe(string id, string type, string kind, string rest)
        {
            Assert.True(CommandMap.TryParseId(id, out var t, out var k, out var r));
            Assert.Equal(type, t);
            Assert.Equal(kind, k);
            Assert.Equal(rest, r);
        }

        [Theory]
        [InlineData("web")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("action:npm")]
        [InlineData("action::dev")]
        [InlineData("profile:")]
        [InlineData("khac:x")]
        public void TryParseId_SaiDang(string id)
        {
            Assert.False(CommandMap.TryParseId(id, out _, out _, out _));
        }

        [Fact]
        public void ForFolder_RepoMau_ChiDeXem_KhopSnapshot()
        {
            var fixtures = DiscoveryTests.FixtureRoot();
            using (var dir = new TempDir())
            {
                var repo = dir.Combine("sample-repo");
                DiscoveryTests.Copy(Path.Combine(fixtures, "sample-repo"), repo);

                var map = CommandMap.ForFolder(repo, _ => true);
                var actual = new StringBuilder();
                foreach (var c in map.Commands)
                {
                    var desc = c.Description.Replace("powershell -NoProfile -ExecutionPolicy Bypass -File ", "pwsh -NoProfile -File ");
                    actual.Append(c.Id).Append('|').Append(c.Source).Append('|').Append(c.Category).Append('|').Append(c.Reason).Append('|').Append(desc).Append('\n');
                }

                Assert.False(map.Truncated);
                Assert.All(map.Commands, c => Assert.Equal(ReadinessCodes.NotRegistered, c.Reason));
                var expectedFile = Path.Combine(fixtures, "sample-repo.overview.txt");
                var expected = File.Exists(expectedFile) ? File.ReadAllText(expectedFile).Replace("\r\n", "\n") : null;
                Assert.True(expected == actual.ToString(),
                    "Bản đồ lệnh của repo mẫu khác bản đã duyệt (" + expectedFile + "). Nếu thay đổi là cố ý, chép kết quả dưới đây vào file đó:\n" + actual);
            }
        }

        [Fact]
        public void ForFolder_ThieuChuongTrinh_GiuLyDoThat()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile("package.json", Scripts);
                var map = CommandMap.ForFolder(dir.Path, p => p != "npm");
                Assert.All(map.Commands, c => Assert.Equal("missing_command:npm", c.Reason));
                Assert.Contains(map.Commands, c => c.Id == "detected:npm:dev");
            }
        }
    }
}
