using System.IO;
using System.Linq;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>Bộ đọc dựng sẵn (launchSettings, compose, tasks.json) và năm preset mới của catalog v5.</summary>
    public class SourceReadersTests
    {
        private const string ApiLaunch = @"{
  // comment như Visual Studio đôi khi để lại
  ""profiles"": {
    ""https"": { ""commandName"": ""Project"", ""applicationUrl"": ""https://localhost:7001;http://localhost:5000"" },
    ""IIS Express"": { ""commandName"": ""IISExpress"" },
  }
}";

        [Theory]
        [InlineData("Run API (dev)", "run-api-dev")]
        [InlineData("Api:https", "api:https")]
        [InlineData("Mở trang (dev)", "mo-trang-dev")]
        [InlineData("  ", null)]
        [InlineData("(((", null)]
        public void ToId(string text, string expected)
        {
            Assert.Equal(expected, BuiltinReaders.ToId(text));
        }

        // ---------------------------------------------------------------- launchSettings

        [Fact]
        public void LaunchSettings_MoiProfileProjectMotMuc()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@"src\Api\Properties\launchSettings.json", ApiLaunch);
                dir.WriteFile(@"src\Worker\Properties\launchSettings.json", @"{ ""profiles"": { ""Worker (dev)"": { ""commandName"": ""Project"" } } }");

                var items = BuiltinReaders.ReadLaunchSettings(dir.Path);

                Assert.Equal(new[] { "api:https", "worker:worker-dev" }, items.Select(i => i.Id).ToArray());
                Assert.Equal("dotnet run --project \"src\\Api\" --launch-profile \"https\"", items[0].Command);
                Assert.Equal("https://localhost:7001;http://localhost:5000", items[0].Description);
                Assert.Equal("dotnet run --project \"src\\Worker\" --launch-profile \"Worker (dev)\"", items[1].Command);
                Assert.All(items, i => Assert.True(ToolCatalog.IsSafeCommand(i.Command), i.Command));
            }
        }

        [Fact]
        public void LaunchSettings_ProjectOGoc_KhongCanProject()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@"Properties\launchSettings.json", @"{ ""profiles"": { ""dev"": { ""commandName"": ""Project"" } } }");

                var item = Assert.Single(BuiltinReaders.ReadLaunchSettings(dir.Path));

                Assert.Equal(Path.GetFileName(dir.Path).ToLowerInvariant() + ":dev", item.Id);
                Assert.Equal("dotnet run --launch-profile \"dev\"", item.Command);
            }
        }

        [Fact]
        public void LaunchSettings_QuaSau_ThuMucRac_FileHong_DeuBo()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@"a\b\Ok\Properties\launchSettings.json", @"{ ""profiles"": { ""p"": { ""commandName"": ""Project"" } } }");
                dir.WriteFile(@"a\b\c\QuaSau\Properties\launchSettings.json", @"{ ""profiles"": { ""p"": { ""commandName"": ""Project"" } } }");
                dir.WriteFile(@"bin\Rac\Properties\launchSettings.json", @"{ ""profiles"": { ""p"": { ""commandName"": ""Project"" } } }");
                dir.WriteFile(@"Hong\Properties\launchSettings.json", @"{ ""profiles"": ");

                Assert.Equal(new[] { "ok:p" }, BuiltinReaders.ReadLaunchSettings(dir.Path).Select(i => i.Id).ToArray());
            }
        }

        // ---------------------------------------------------------------- compose

        [Fact]
        public void Compose_ThutHaiDauCach_BoBlockKhacVaComment()
        {
            var names = BuiltinReaders.ComposeServiceNames(new[]
            {
                "# compose cho dev",
                "name: demo",
                "services:",
                "  api:   # API chính",
                "    image: demo/api",
                "    ports:",
                "      - \"5000:5000\"",
                "",
                "  \"db\":",
                "    image: postgres",
                "volumes:",
                "  data:",
            });

            Assert.Equal(new[] { "api", "db" }, names.ToArray());
        }

        [Fact]
        public void Compose_ThutBonDauCach()
        {
            var names = BuiltinReaders.ComposeServiceNames(new[]
            {
                "services:",
                "    web:",
                "        build: .",
                "        environment:",
                "            KEY: value",
                "    redis: { image: redis }",
            });

            Assert.Equal(new[] { "web", "redis" }, names.ToArray());
        }

        [Fact]
        public void Compose_SinhUpDownVaToiDaMuoiService()
        {
            using (var dir = new TempDir())
            {
                var lines = new[] { "services:" }.Concat(Enumerable.Range(1, 12).Select(i => $"  s{i:00}:\n    image: x"));
                dir.WriteFile("docker-compose.yml", string.Join("\n", lines));

                var items = BuiltinReaders.ReadComposeServices(dir.Path);

                Assert.Equal(12, items.Count);
                Assert.Equal("docker compose up", items[0].Command);
                Assert.Equal("docker compose down", items[1].Command);
                Assert.Equal("up:s01", items[2].Id);
                Assert.Equal("docker compose up s01", items[2].Command);
                Assert.Equal("up:s10", items.Last().Id);
            }
        }

        [Fact]
        public void Compose_UuTienComposeYaml_VaKhongCoServiceThiRong()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile("compose.yaml", "services:\n  moi:\n    image: x\n");
                dir.WriteFile("docker-compose.yml", "services:\n  cu:\n    image: x\n");
                Assert.Contains(BuiltinReaders.ReadComposeServices(dir.Path), i => i.Id == "up:moi");
            }
            using (var dir = new TempDir())
            {
                dir.WriteFile("compose.yaml", "volumes:\n  data:\n");
                Assert.Empty(BuiltinReaders.ReadComposeServices(dir.Path));
            }
        }

        // ---------------------------------------------------------------- tasks.json

        [Fact]
        public void VsCodeTasks_ChiNhanTaskShellProcessTuDu()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@".vscode\tasks.json", @"{
  // VS Code cho phép comment và dấu phẩy thừa
  ""version"": ""2.0.0"",
  ""tasks"": [
    { ""label"": ""build"", ""type"": ""shell"", ""command"": ""dotnet"", ""args"": [ ""build"", ""${workspaceFolder}/src"" ], ""detail"": ""Build cả solution"" },
    { ""label"": ""Mở trang (dev)"", ""type"": ""process"", ""command"": ""echo"", ""args"": [ ""http://localhost:5000"" ] },
    { ""label"": ""win"", ""type"": ""shell"", ""command"": ""./run.sh"", ""windows"": { ""command"": ""pwsh"", ""args"": [ ""-File"", ""run me.ps1"" ] } },
    { ""label"": ""npm build"", ""type"": ""npm"", ""script"": ""build"" },
    { ""label"": ""all"", ""type"": ""shell"", ""command"": ""echo"", ""dependsOn"": [ ""build"" ] },
    { ""label"": ""file hiện tại"", ""type"": ""shell"", ""command"": ""node"", ""args"": [ ""${file}"" ] },
    { ""label"": ""khác cwd"", ""type"": ""shell"", ""command"": ""make"", ""options"": { ""cwd"": ""${workspaceFolder}/fw"" } },
    { ""label"": ""nối lệnh"", ""type"": ""shell"", ""command"": ""npm ci && npm test"" },
  ],
}");

                var items = BuiltinReaders.ReadVsCodeTasks(dir.Path);
                var safe = items.Where(i => ToolCatalog.IsSafeCommand(i.Command)).ToList();

                Assert.Equal(new[] { "build", "mo-trang-dev", "win" }, safe.Select(i => i.Id).ToArray());
                Assert.Equal("dotnet build ./src", safe[0].Command);
                Assert.Equal("Build cả solution", safe[0].Description);
                Assert.Equal("echo http://localhost:5000", safe[1].Command);
                Assert.Equal("pwsh -File \"run me.ps1\"", safe[2].Command);
            }
        }

        [Fact]
        public void VsCodeTasks_FileHongHoacThieu_TraRong()
        {
            using (var dir = new TempDir())
            {
                Assert.Empty(BuiltinReaders.ReadVsCodeTasks(dir.Path));
                dir.WriteFile(@".vscode\tasks.json", "{ \"tasks\": [ ");
                Assert.Empty(BuiltinReaders.ReadVsCodeTasks(dir.Path));
            }
        }

        // ---------------------------------------------------------------- preset v5, từ nhận diện tới action

        [Fact]
        public void Catalog_V5_CoNamPresetMoiMangSince5()
        {
            var kinds = ToolPresets.Parse(ToolPresets.DefaultJson()).Select(t => t.Kind).ToArray();

            Assert.Equal(new[] { "dotnet", "git", "angular", "npm", "make", "scripts", "dotnet-launch", "compose", "vscode-tasks" }, kinds);
            Assert.Contains("\"schemaVersion\": 5", ToolPresets.DefaultJson());
        }

        [Fact]
        public void Upgrade_CatalogV4ThatCuaNguoiDung_NhanDuNamPresetMoi()
        {
            using (var dir = new TempDir())
            {
                const string v4 = @"{ ""schemaVersion"": 4, ""tools"": [
  { ""kind"": ""dotnet"", ""name"": "".NET"", ""command"": ""dotnet"", ""detect"": { ""patterns"": [ ""*.sln"" ], ""depth"": 0 } },
  { ""kind"": ""npm"", ""name"": ""npm"", ""command"": ""npm"", ""actionsFrom"": { ""file"": ""package.json"", ""jsonPath"": ""scripts"", ""template"": ""pnpm run {id}"" } } ] }";
                var path = dir.WriteFile("catalog.json", v4);

                var kinds = ToolPresets.Parse(ToolPresets.UpgradeOutdated(path, v4)).Select(t => t.Kind).ToArray();

                Assert.Equal(new[] { "dotnet", "npm", "make", "scripts", "dotnet-launch", "compose", "vscode-tasks" }, kinds);
            }
        }

        [Fact]
        public void Detect_RepoCoDuNguon_NhanDuPresetMoi()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile("App.sln", "");
                dir.WriteFile(@"src\Api\Properties\launchSettings.json", ApiLaunch);
                dir.WriteFile("Makefile", ".PHONY: build\nbuild: ## Build\n\tdotnet build\n_internal:\n\techo\nCC := gcc\n");
                dir.WriteFile(@"scripts\reset.ps1", "# Xoá dữ liệu dev\n");
                dir.WriteFile("compose.yaml", "services:\n  db:\n    image: postgres\n");
                dir.WriteFile(@".vscode\tasks.json", "{ \"tasks\": [ { \"label\": \"lint\", \"type\": \"shell\", \"command\": \"dotnet format\" } ] }");
                dir.WriteFile(@"tools\README.md", "thư mục tools không có script");

                var kinds = WorkspaceDetector.Detect(dir.Path).Select(d => d.Kind).ToArray();

                Assert.Equal(new[] { "dotnet", "make", "scripts", "dotnet-launch", "compose", "vscode-tasks" }, kinds);
            }
        }

        [Fact]
        public void Detect_ThuMucToolsKhongCoScript_KhongNhanScripts()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@"tools\README.md", "");
                dir.WriteFile(@"scripts\notes.txt", "");

                Assert.DoesNotContain(WorkspaceDetector.Detect(dir.Path), d => d.Kind == "scripts");
            }
        }

        [Fact]
        public void ActionsFor_PresetMoi_RaLenhDayDuVaMoTa()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile("Makefile", ".PHONY: build\nbuild:\n\tdotnet build\n_internal:\n\techo\nCC := gcc\ntest: build\n");
                dir.WriteFile(@"scripts\seed.cmd", "@echo off\nREM Nạp dữ liệu mẫu\n");
                dir.WriteFile("compose.yaml", "services:\n  db:\n    image: postgres\n");
                var ws = new Workspace { Id = "w", Name = "Demo", Path = dir.Path };

                var make = ToolCatalog.ActionsFor(ws, new ToolBinding { ToolId = "make" });
                Assert.Equal(new[] { "", "build", "test" }, make.Select(a => a.Id).ToArray());
                Assert.Equal("make build", make[1].Default.Template);

                var scripts = ToolCatalog.ActionsFor(ws, new ToolBinding { ToolId = "scripts" });
                var seed = Assert.Single(scripts);
                Assert.Equal("\"scripts\\seed.cmd\"", seed.Default.Template);
                Assert.Equal("Nạp dữ liệu mẫu", seed.Description);

                var compose = ToolCatalog.ActionsFor(ws, new ToolBinding { ToolId = "compose" });
                Assert.Equal(new[] { "", "up", "down", "up:db" }, compose.Select(a => a.Id).ToArray());
                Assert.Equal("docker compose up db", compose[3].Default.Template);
            }
        }

        [Fact]
        public void ToEntry_PresetChiLaNguonLenh_KhongBaoThieuFile()
        {
            var preset = ToolPresets.Parse(ToolPresets.DefaultJson()).Single(t => t.Kind == "vscode-tasks");

            var entry = ToolPresets.ToEntry(preset);

            Assert.True(entry.IsSourceOnly);
            Assert.False(entry.IsCommand);
            Assert.Equal((true, false), ToolItem.Probe(entry));
            Assert.False(ToolPresets.ToEntry(ToolPresets.Parse(ToolPresets.DefaultJson()).Single(t => t.Kind == "make")).IsSourceOnly);
        }
    }
}
