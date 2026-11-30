using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>Nguồn lệnh có lệnh riêng cho từng mục (glob, bộ đọc): khai báo, đọc, lọc an toàn và lưu vào thư viện.</summary>
    public class SourceItemTests
    {
        private static ToolDef ParseOne(string actionsFrom) =>
            ToolPresets.Parse("{ \"tools\": [ { \"kind\": \"k\", \"name\": \"K\", \"actionsFrom\": " + actionsFrom + " } ] }").Single();

        [Theory]
        [InlineData("make build", true)]
        [InlineData("pwsh -NoProfile -File \"scripts\\reset db.ps1\"", true)]
        [InlineData("dotnet run --project \"src/Api\" --launch-profile \"https\"", true)]
        [InlineData("docker compose up api", true)]
        [InlineData("npm run build && del /q *", false)]
        [InlineData("echo hi | more", false)]
        [InlineData("echo %PATH%", false)]
        [InlineData("run {args}", false)]
        [InlineData("a \"b", false)]
        [InlineData("a b\"c\"", false)]
        [InlineData("a\nb", false)]
        [InlineData("   ", false)]
        public void IsSafeCommand(string command, bool safe)
        {
            Assert.Equal(safe, ToolCatalog.IsSafeCommand(command));
        }

        [Fact]
        public void Parse_Glob_KhongCanTemplate()
        {
            var tool = ParseOne("{ \"glob\": [ \"*.ps1\", \"*.cmd\" ], \"folders\": [ \"scripts\", \"tools/\" ] }");

            var source = tool.ActionsFrom.Source;
            Assert.Equal(SourceKind.Glob, source.Kind);
            Assert.True(source.HasOwnCommands);
            Assert.Equal(new[] { "*.ps1", "*.cmd" }, source.Globs.ToArray());
            Assert.Equal(new[] { "scripts", "tools" }, source.Folders.ToArray());
            Assert.Null(tool.ActionsFrom.Template);
        }

        [Theory]
        [InlineData("{ \"glob\": [ \"*.ps1\" ], \"template\": \"x {id}\" }")]
        [InlineData("{ \"glob\": \"*.ps1\" }")]
        [InlineData("{ \"glob\": [ \"scripts/*.ps1\" ] }")]
        [InlineData("{ \"glob\": [ \"*.ps1\" ], \"folders\": [ \"..\\\\ngoai\" ] }")]
        [InlineData("{ \"glob\": [] }")]
        [InlineData("{ \"reader\": \"khong-co-bo-doc-nay\" }")]
        public void Parse_NguonSai_BiTuChoi(string actionsFrom)
        {
            Assert.Throws<InvalidDataException>(() => ParseOne(actionsFrom));
        }

        [Fact]
        public void ReadItems_BoDoc_LocMucKhongAnToanVaTrungTen()
        {
            var name = "test-" + Guid.NewGuid().ToString("N");
            SourceReaders.Register(name, root => new[]
            {
                new SourceItem("ok", "make ok", "Mục hợp lệ"),
                new SourceItem("xau", "make x && rm -rf /"),
                new SourceItem("ten xau", "make y"),
                new SourceItem("ok", "make ok-lan-hai"),
                new SourceItem("theo-template"),
            });
            var tool = ParseOne("{ \"reader\": \"" + name + "\" }");

            var items = ToolCatalog.ReadItems(Path.GetTempPath(), tool.ActionsFrom.Source);

            Assert.Equal(new[] { "ok", "theo-template" }, items.Select(i => i.Id).ToArray());
            Assert.Equal("make ok", items[0].Command);
            Assert.Equal("Mục hợp lệ", items[0].Description);
            Assert.Equal(new[] { "ok", "theo-template" }, ToolCatalog.ReadSource(Path.GetTempPath(), tool.ActionsFrom.Source).ToArray());
        }

        [Fact]
        public void ReadItems_BoDocNem_TraRong()
        {
            var name = "test-" + Guid.NewGuid().ToString("N");
            SourceReaders.Register(name, root => throw new IOException("hỏng"));
            var tool = ParseOne("{ \"reader\": \"" + name + "\" }");

            Assert.Empty(ToolCatalog.ReadItems(Path.GetTempPath(), tool.ActionsFrom.Source));
        }

        [Fact]
        public void Glob_MoiScriptMotMuc_KemLenhVaMoTa()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@"scripts\reset.ps1", "#requires -Version 7\n# Xoá dữ liệu dev\nRemove-Item x\n");
                dir.WriteFile(@"scripts\seed.cmd", "@echo off\nREM Nạp dữ liệu mẫu\necho ok\n");
                dir.WriteFile(@"scripts\khong-mo-ta.ps1", "Write-Host 1\n# comment sau code\n");
                dir.WriteFile(@"scripts\notes.txt", "không phải script");
                dir.WriteFile(@"scripts\format.ps1xml", "<xml/>");
                dir.WriteFile(@"tools\build all.cmd", ":: Build tất cả\n");

                var items = SourceReaders.Glob(dir.Path, new[] { "*.ps1", "*.cmd", "*.bat" }, new[] { "scripts", "tools" }, _ => true);

                Assert.Equal(new[] { "khong-mo-ta", "reset", "seed", "build-all" }, items.Select(i => i.Id).ToArray());
                var reset = items.Single(i => i.Id == "reset");
                Assert.Equal("pwsh -NoProfile -File \"scripts\\reset.ps1\"", reset.Command);
                Assert.Equal("Xoá dữ liệu dev", reset.Description);
                Assert.Equal("\"scripts\\seed.cmd\"", items.Single(i => i.Id == "seed").Command);
                Assert.Equal("Nạp dữ liệu mẫu", items.Single(i => i.Id == "seed").Description);
                Assert.Null(items.Single(i => i.Id == "khong-mo-ta").Description);
                Assert.Equal("Build tất cả", items.Single(i => i.Id == "build-all").Description);
                Assert.All(items, i => Assert.True(ToolCatalog.IsSafeCommand(i.Command), i.Command));
            }
        }

        [Fact]
        public void Glob_KhongCoPwsh_DungWindowsPowerShell()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@"scripts\reset.ps1", "# x\n");

                var item = SourceReaders.Glob(dir.Path, new[] { "*.ps1" }, new[] { "scripts" }, _ => false).Single();

                Assert.Equal("powershell -NoProfile -ExecutionPolicy Bypass -File \"scripts\\reset.ps1\"", item.Command);
            }
        }

        [Fact]
        public void Glob_TrungTen_ThemThuMucLamTienTo_VaChiTimHaiCap()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile(@"scripts\reset.ps1", "");
                dir.WriteFile(@"tools\reset.ps1", "");
                dir.WriteFile(@"scripts\db\migrate.ps1", "");
                dir.WriteFile(@"scripts\db\sau\qua-sau.ps1", "");
                dir.WriteFile(@"scripts\.an\an.ps1", "");

                var ids = SourceReaders.Glob(dir.Path, new[] { "*.ps1" }, new[] { "scripts", "tools" }, _ => true).Select(i => i.Id).ToArray();

                Assert.Equal(new[] { "scripts.reset", "migrate", "tools.reset" }, ids);
            }
        }

        [Fact]
        public void Glob_ThuMucKhongCo_TraRong()
        {
            using (var dir = new TempDir())
                Assert.Empty(SourceReaders.Glob(dir.Path, new[] { "*.ps1" }, new[] { "scripts" }, _ => true));
        }

        [Fact]
        public void SuffixSource_GlobVaBoDoc_LuuDocLaiVaSinhNguonDung()
        {
            var entry = new ToolEntry
            {
                Id = "scripts", Name = "Scripts", Path = "",
                SuffixSource = new SuffixSource { Glob = new List<string> { "*.ps1" }, Folders = new List<string> { "scripts" } },
            };

            var copy = Json.Clone(entry);

            Assert.Equal(new[] { "*.ps1" }, copy.SuffixSource.Glob.ToArray());
            Assert.Equal(new[] { "scripts" }, copy.SuffixSource.Folders.ToArray());
            Assert.Contains("\"glob\"", Json.Canonical(entry));
            Assert.True(copy.SuffixSource.IsAdvanced);
            var from = ToolDef.From(copy).ActionsFrom;
            Assert.Equal(SourceKind.Glob, from.Source.Kind);
        }

        [Fact]
        public void SuffixSource_IsAdvanced_ChiKhiKhongPhaiDangFileJsonPath()
        {
            Assert.False(new SuffixSource { File = "package.json", JsonPath = "scripts" }.IsAdvanced);
            Assert.True(new SuffixSource { Reader = "x" }.IsAdvanced);
            Assert.True(new SuffixSource { File = "Makefile", Pattern = "^(a):" }.IsAdvanced);
        }

        [Fact]
        public void ToEntry_PresetGlob_GiuGlobVaFolders()
        {
            var entry = ToolPresets.ToEntry(ParseOne("{ \"glob\": [ \"*.ps1\" ], \"folders\": [ \"scripts\" ] }"));

            Assert.Equal(new[] { "*.ps1" }, entry.SuffixSource.Glob.ToArray());
            Assert.Equal(new[] { "scripts" }, entry.SuffixSource.Folders.ToArray());
            Assert.Null(entry.SuffixSource.Template);
        }
    }
}
