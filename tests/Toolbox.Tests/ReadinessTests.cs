using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    public class ReadinessTests
    {
        private static ToolStore Library(TempDir dir, params ToolEntry[] tools)
        {
            var store = ToolStore.Load(dir.Combine("tools.json"));
            foreach (var tool in tools)
                store.Add(tool);
            return store;
        }

        private static Workspace Ws(TempDir dir)
        {
            var path = dir.Combine("repo");
            Directory.CreateDirectory(path);
            return new Workspace { Id = "w1", Name = "W", Path = path };
        }

        [Fact]
        public void WorkspaceDayDu_KhongCoVanDe()
        {
            using (var dir = new TempDir())
            {
                var file = dir.WriteFile("tool.exe", "x");
                var ws = Ws(dir);
                var library = Library(dir, new ToolEntry { Name = "Có file", Path = file }, new ToolEntry { Name = "Git", Command = "git" });
                ws.Bindings.Add(new ToolBinding { ToolId = "co-file" });
                ws.Bindings.Add(new ToolBinding { ToolId = "git" });
                Assert.Empty(Readiness.Check(ws, library, commandExists: p => true));
            }
        }

        [Fact]
        public void ThuMucMat_ToolKhongCoTrongThuVien_ToolMatDuongDan_LenhKhongCoTrenPath()
        {
            using (var dir = new TempDir())
            {
                var ws = new Workspace { Id = "w1", Name = "W", Path = dir.Combine("khong-co") };
                var library = Library(dir,
                    new ToolEntry { Name = "Mất", Path = dir.Combine("mat.exe") },
                    new ToolEntry { Name = "Lệnh lạ", Command = "chuong-trinh-la --x" });
                ws.Bindings.Add(new ToolBinding { ToolId = "mat" });
                ws.Bindings.Add(new ToolBinding { ToolId = "lenh-la" });
                ws.Bindings.Add(new ToolBinding { ToolId = "chua-co" });

                var issues = Readiness.Check(ws, library, commandExists: p => false);

                Assert.Contains(issues, i => i.Fix == ReadinessFix.RelocateWorkspace);
                Assert.Contains(issues, i => i.Fix == ReadinessFix.EditTool && i.TargetId == "mat" && i.Title.Contains("mất đường dẫn"));
                Assert.Contains(issues, i => i.Fix == ReadinessFix.EditTool && i.TargetId == "lenh-la" && i.Title.Contains("chuong-trinh-la"));
                var missing = issues.Single(i => i.Fix == ReadinessFix.AttachTool);
                Assert.Equal("chua-co", missing.TargetId);
                Assert.Equal("Gắn tool…", missing.FixText);
                Assert.Contains("Máy này chưa có tool", missing.Title);
                Assert.All(issues.Where(i => i.Fix != ReadinessFix.OpenProfile), i => Assert.Equal(ReadinessLevel.Error, i.Level));
            }
        }

        [Fact]
        public void ToolCanCai_NoiCanCaiDat()
        {
            using (var dir = new TempDir())
            {
                var setup = dir.WriteFile("setup.exe", "x");
                var ws = Ws(dir);
                var library = Library(dir, new ToolEntry { Name = "Cần cài", Path = dir.Combine("chua-cai.exe"), Pack = PackMode.Setup, Setup = setup });
                ws.Bindings.Add(new ToolBinding { ToolId = "can-cai" });
                var issue = Readiness.Check(ws, library, commandExists: p => true).Single();
                Assert.Equal(ReadinessFix.InstallTool, issue.Fix);
                Assert.Equal("Cài đặt", issue.FixText);
            }
        }

        [Fact]
        public void ProfileVaWorkflowTroVaoThuKhongCon_DuocBao()
        {
            using (var dir = new TempDir())
            {
                var ws = Ws(dir);
                var library = Library(dir);
                ws.Profiles.Add(new Profile { Id = "p1", Label = "Profile hỏng", Kind = TaskKey.Custom, RefId = "lenh-da-xoa", ActionId = "", VariantId = "" });
                ws.Stacks.Add(new StackDef
                {
                    Id = "s1", Label = "Workflow hỏng",
                    Steps = new List<StackStep> { new StackStep { Kind = TaskKey.Custom, ActionId = "khong-co", Wait = WaitKind.Exit } },
                });

                var issues = Readiness.Check(ws, library, commandExists: p => true);

                Assert.Contains(issues, i => i.Fix == ReadinessFix.OpenProfile && i.TargetId == "p1");
                Assert.Contains(issues, i => i.Fix == ReadinessFix.OpenWorkflow && i.TargetId == "s1" && i.Title.Contains("1 bước hỏng"));
            }
        }

        [Fact]
        public void ToolChuaCo_MotDongGanTool_KeChoDung_KhongBaoLapProfileVaWorkflow()
        {
            using (var dir = new TempDir())
            {
                var ws = Ws(dir);
                var library = Library(dir);
                ws.LibraryBindings.Add(new LibraryBinding { ToolId = "easymodbus-sim", Name = "EasyModbus Sim" });
                ws.Profiles.Add(new Profile { Id = "plc", Label = "PLC 502", Kind = "easymodbus-sim" });
                ws.Stacks.Add(new StackDef
                {
                    Id = "full", Label = "Chạy hết",
                    Steps = new List<StackStep> { new StackStep { Kind = "easymodbus-sim", ProfileId = "plc" } },
                });

                var issues = Readiness.Check(ws, library, commandExists: p => true);

                var issue = Assert.Single(issues);
                Assert.Equal(ReadinessFix.AttachTool, issue.Fix);
                Assert.Equal("easymodbus-sim", issue.TargetId);
                Assert.Equal("Máy này chưa có tool \"EasyModbus Sim\"", issue.Title);
                Assert.Contains("profile \"PLC 502\"", issue.Detail);
                Assert.Contains("workflow \"Chạy hết\"", issue.Detail);
                Assert.DoesNotContain("không còn", issue.Detail);
                Assert.Equal("missing_tool:easymodbus-sim", issue.Code);
            }
        }

        [Fact]
        public void SecretChuaNhap_MotDongNhapBien_KhongBaoLapProfileVaWorkflow()
        {
            using (var dir = new TempDir())
            {
                var ws = Ws(dir);
                var library = Library(dir, new ToolEntry { Name = "Git", Command = "git" });
                ws.Bindings.Add(new ToolBinding { ToolId = "git" });
                ws.VariableGroups.Add(new VariableGroup
                {
                    Id = "dev", Label = "Dev",
                    Variables = new List<GroupVariable> { new GroupVariable { Name = "DB_PASSWORD", Secret = true } },
                });
                ws.VariableGroups.Add(new VariableGroup
                {
                    Id = "khong-dung", Label = "Không dùng",
                    Variables = new List<GroupVariable> { new GroupVariable { Name = "X", Secret = true } },
                });
                ws.Profiles.Add(new Profile { Id = "p", Label = "Git status", Kind = "git", VariableGroupId = "dev" });
                ws.Stacks.Add(new StackDef { Id = "s", Label = "WF", Steps = new List<StackStep> { new StackStep { Kind = "git", ProfileId = "p" } } });

                var issues = Readiness.Check(ws, library, commandExists: p => true);

                var issue = Assert.Single(issues);
                Assert.Equal(ReadinessFix.EnterVariables, issue.Fix);
                Assert.Equal("Nhập biến", issue.FixText);
                Assert.Equal("dev", issue.TargetId);
                Assert.Contains("DB_PASSWORD", issue.Title);
                Assert.Contains("profile \"Git status\"", issue.Detail);
                Assert.Equal("missing_secret:DB_PASSWORD", issue.Code);
            }
        }

        [Fact]
        public void ReplaceTool_TroMoiChoDungSangToolMoi_RoiHetVanDe()
        {
            using (var dir = new TempDir())
            {
                var file = dir.WriteFile("sim.exe", "x");
                var ws = Ws(dir);
                var library = Library(dir, new ToolEntry { Name = "Modbus Sim", Path = file });
                ws.Bindings.Add(new ToolBinding { ToolId = "easymodbus-sim", Cwd = "tools", Args = "-p 502" });
                ws.LibraryBindings.Add(new LibraryBinding { ToolId = "easymodbus-sim", Name = "EasyModbus Sim" });
                ws.Profiles.Add(new Profile { Id = "plc", Label = "PLC 502", Kind = "easymodbus-sim" });
                ws.Stacks.Add(new StackDef { Id = "full", Label = "Chạy hết", Steps = new List<StackStep> { new StackStep { Kind = "easymodbus-sim", ProfileId = "plc" } } });
                Directory.CreateDirectory(Path.Combine(ws.Path, "tools"));

                Assert.Null(WorkspaceEditor.ReplaceTool(ws, "easymodbus-sim", library.Find("modbus-sim")));

                var binding = Assert.Single(ws.Bindings);
                Assert.Equal("modbus-sim", binding.ToolId);
                Assert.Equal("tools", binding.Cwd);
                Assert.Equal("-p 502", binding.Args);
                Assert.Equal("modbus-sim", ws.Profiles[0].Kind);
                Assert.Equal("modbus-sim", ws.Stacks[0].Steps[0].Kind);
                Assert.Equal("Modbus Sim", ws.LibraryBindings[0].Name);
                Assert.Empty(Readiness.Check(ws, library, commandExists: p => true));
            }
        }

        [Fact]
        public void ReplaceTool_ToolMoiDaGanSan_GiuBindingCu_KhongThemTrung()
        {
            var ws = new Workspace { Id = "w", Name = "W", Path = "C:\\x" };
            ws.Bindings.Add(new ToolBinding { ToolId = "cu" });
            ws.Bindings.Add(new ToolBinding { ToolId = "moi", Args = "--giu" });
            Assert.Null(WorkspaceEditor.ReplaceTool(ws, "cu", new ToolEntry { Id = "moi", Name = "Mới" }));
            var only = Assert.Single(ws.Bindings);
            Assert.Equal("--giu", only.Args);
            Assert.NotNull(WorkspaceEditor.ReplaceTool(ws, "cu", null));
        }

        [Theory]
        [InlineData("npm run dev", "npm")]
        [InlineData("\"C:/Program Files/x/tool.exe\" --a", "C:/Program Files/x/tool.exe")]
        [InlineData("git", "git")]
        [InlineData("   ", null)]
        public void FirstToken_LayChuongTrinhDauTien(string line, string expected) => Assert.Equal(expected, Readiness.FirstToken(line));

        [Fact]
        public void OnPath_TimTrenPathVaDuongDanTuyetDoi()
        {
            using (var dir = new TempDir())
            {
                var file = dir.WriteFile("chay-thu.cmd", "@echo off");
                var original = Environment.GetEnvironmentVariable("PATH");
                try
                {
                    Environment.SetEnvironmentVariable("PATH", dir.Path + ";" + original);
                    Assert.True(Readiness.OnPath("chay-thu"));      // thử các đuôi chạy được
                    Assert.True(Readiness.OnPath("chay-thu.cmd"));
                    Assert.True(Readiness.OnPath(file));            // đường dẫn tuyệt đối
                    Assert.True(Readiness.OnPath("cmd"));           // lệnh dựng sẵn của shell
                    Assert.False(Readiness.OnPath("chuong-trinh-khong-ton-tai-123"));
                    Assert.False(Readiness.OnPath(""));
                }
                finally
                {
                    Environment.SetEnvironmentVariable("PATH", original);
                }
            }
        }
    }
}
