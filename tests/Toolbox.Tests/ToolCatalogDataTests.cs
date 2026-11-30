using System.IO;
using System.Linq;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>Danh mục tool đọc từ JSON: thêm tool mới chỉ cần khai báo, không sửa code.</summary>
    public class ToolCatalogDataTests
    {
        private const string Flutter = @"{
  ""tools"": [
    {
      ""kind"": ""flutter"",
      ""name"": ""Flutter"",
      ""rule"": ""pubspec.yaml"",
      ""command"": ""flutter"",
      ""detect"": { ""patterns"": [ ""pubspec.yaml"" ], ""depth"": 0 }
    }
  ]
}";

        [Fact]
        public void Parse_ToolMoi_DocDuocDetectVaLenhGoc()
        {
            var tool = ToolPresets.Parse(Flutter).Single();

            Assert.Equal("flutter", tool.Kind);
            Assert.Equal("flutter", tool.Command);
            Assert.Equal(new[] { "pubspec.yaml" }, tool.Detect.Patterns.ToArray());
            Assert.Null(tool.ActionsFrom);
        }

        [Fact]
        public void Parse_ThieuLenhGocVaActionsFrom_BiTuChoi()
        {
            const string json = @"{ ""tools"": [ { ""kind"": ""x"", ""name"": ""X"" } ] }";

            Assert.Throws<InvalidDataException>(() => ToolPresets.Parse(json));
        }

        [Fact]
        public void Parse_LenhGocCoKyTuNguyHiem_BiTuChoi()
        {
            const string json = @"{ ""tools"": [ { ""kind"": ""x"", ""name"": ""X"", ""command"": ""x & calc"" } ] }";

            Assert.Throws<InvalidDataException>(() => ToolPresets.Parse(json));
        }

        [Fact]
        public void Parse_TrungKind_BiTuChoi()
        {
            const string json = @"{ ""tools"": [
  { ""kind"": ""flutter"", ""name"": ""A"", ""command"": ""flutter"" },
  { ""kind"": ""FLUTTER"", ""name"": ""B"", ""command"": ""flutter"" } ] }";

            Assert.Throws<InvalidDataException>(() => ToolPresets.Parse(json));
        }

        [Fact]
        public void Parse_DuongDanRaNgoaiThuMuc_BiTuChoi()
        {
            const string json = @"{ ""tools"": [
  { ""kind"": ""x"", ""name"": ""X"", ""detect"": { ""patterns"": [ ""..\\secret.txt"" ] } } ] }";

            Assert.Throws<InvalidDataException>(() => ToolPresets.Parse(json));
        }

        [Fact]
        public void Parse_KhongCoMangTools_BiTuChoi()
        {
            Assert.Throws<InvalidDataException>(() => ToolPresets.Parse("{\"khac\": 1}"));
        }

        [Fact]
        public void ReadKeys_LayProjectTuAngularJson()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile("angular.json", "{\"projects\":{\"admin\":{},\"customer\":{}}}");

                var keys = ToolCatalog.ReadKeys(dir.Combine("angular.json"), "projects");

                Assert.Equal(new[] { "admin", "customer" }, keys.ToArray());
            }
        }

        // Nguồn danh sách của tool kiểu npm: mỗi mục một action, nhãn là chính chữ đó.
        private const string Make = @"{ ""tools"": [ {
  ""kind"": ""make"", ""name"": ""Make"",
  ""actionsFrom"": { ""file"": ""Makefile"", ""pattern"": ""^([A-Za-z0-9_.-]+):"", ""template"": ""make {id}"" } } ] }";

        private static ValueSource MakeSource(string source)
        {
            var json = Make.Replace("\"file\": \"Makefile\", \"pattern\": \"^([A-Za-z0-9_.-]+):\"", source);
            return ToolPresets.Parse(json).Single().ActionsFrom.Source;
        }

        [Fact]
        public void Options_TuPatternTrongMakefile_LayNhomMotCuaMoiDong()
        {
            using (var dir = new TempDir())
            {
                dir.WriteFile("Makefile", "build:\n\tdotnet build\ntest:\n\tdotnet test\n# bình luận\n");

                var source = MakeSource("\"file\": \"Makefile\", \"pattern\": \"^([A-Za-z0-9_.-]+):\"");

                Assert.Equal(new[] { "build", "test" }, ToolCatalog.ReadSource(dir.Path, source).ToArray());
            }
        }

        [Fact]
        public void Options_ValuesGhiSan_KhongCanFile()
        {
            var source = MakeSource("\"values\": [ \"admin\", \"customer\" ]");

            Assert.Equal(new[] { "admin", "customer" }, ToolCatalog.ReadSource(null, source).ToArray());
        }

        [Fact]
        public void ReadSource_SetupKhongCoFile_KhongCoGoiYNhungKhongLoi()
        {
            using (var dir = new TempDir())
            {
                var source = MakeSource("\"file\": \"Makefile\", \"pattern\": \"^([A-Za-z0-9_.-]+):\"");

                Assert.Empty(ToolCatalog.ReadSource(dir.Path, source));
                Assert.Empty(ToolCatalog.ReadSource(null, source));
            }
        }

        [Fact]
        public void Parse_PatternKhongCoNhom_BiTuChoi()
        {
            Assert.Throws<InvalidDataException>(() => MakeSource("\"file\": \"Makefile\", \"pattern\": \"^build:\""));
        }

        [Fact]
        public void Parse_PatternSai_BiTuChoi()
        {
            Assert.Throws<InvalidDataException>(() => MakeSource("\"file\": \"Makefile\", \"pattern\": \"(\""));
        }

        [Fact]
        public void Parse_ValuesCoKyTuLa_BiTuChoi()
        {
            Assert.Throws<InvalidDataException>(() => MakeSource("\"values\": [ \"a&b\" ]"));
        }

        [Fact]
        public void Parse_NguonRaNgoaiThuMuc_BiTuChoi()
        {
            Assert.Throws<InvalidDataException>(() => MakeSource("\"file\": \"..\\\\Makefile\", \"pattern\": \"^([a-z]+):\""));
        }

        [Fact]
        public void Upgrade_CatalogSchemaCu_SaoLuuRoiGhiBanMacDinh()
        {
            using (var dir = new TempDir())
            {
                const string old = "{ \"schemaVersion\": 2, \"tools\": [ { \"kind\": \"x\", \"name\": \"X\", \"actions\": [] } ] }";
                var path = dir.WriteFile("catalog.json", old);

                var text = ToolPresets.UpgradeOutdated(path, old);

                Assert.NotEqual(old, text);
                Assert.Equal(text, File.ReadAllText(path));
                Assert.Equal(old, File.ReadAllText(path + ".v2.bak"));
                Assert.Contains(ToolPresets.Parse(text), t => t.Kind == "dotnet" && t.Command == "dotnet");
            }
        }

        [Fact]
        public void Upgrade_CatalogMoiHoacKhongCoSchema_KhongDungToi()
        {
            using (var dir = new TempDir())
            {
                const string mine = "{ \"tools\": [ { \"kind\": \"x\", \"name\": \"X\", \"command\": \"x\" } ] }";
                var path = dir.WriteFile("catalog.json", mine);

                Assert.Same(mine, ToolPresets.UpgradeOutdated(path, mine));
                Assert.Equal(mine, File.ReadAllText(path));
                Assert.False(File.Exists(path + ".v0.bak"));
            }
        }

        // Bản mặc định giả lập lên v5: dotnet, npm có từ trước; make ra đời ở v5.
        private const string FreshV5 = @"{
  ""schemaVersion"": 5,
  ""tools"": [
    { ""kind"": ""dotnet"", ""name"": "".NET"", ""command"": ""dotnet"" },
    { ""kind"": ""npm"", ""name"": ""npm"", ""command"": ""npm"",
      ""actionsFrom"": { ""file"": ""package.json"", ""jsonPath"": ""scripts"", ""template"": ""npm run {id}"" } },
    { ""kind"": ""make"", ""name"": ""make"", ""command"": ""make"", ""since"": 5,
      ""detect"": { ""patterns"": [ ""Makefile"" ], ""depth"": 0 },
      ""actionsFrom"": { ""file"": ""Makefile"", ""pattern"": ""^([A-Za-z0-9][A-Za-z0-9_.-]*)\\s*:(?!=)"", ""template"": ""make {id}"" } }
  ]
}";

        [Fact]
        public void Upgrade_TuV4_GiuPresetCuaBanVaChiThemPresetMoi()
        {
            using (var dir = new TempDir())
            {
                // Bạn đã sửa template của npm, thêm flutter và xoá dotnet.
                const string mine = @"{ ""schemaVersion"": 4, ""tools"": [
  { ""kind"": ""npm"", ""name"": ""npm"", ""command"": ""npm"",
    ""actionsFrom"": { ""file"": ""package.json"", ""jsonPath"": ""scripts"", ""template"": ""pnpm run {id}"" } },
  { ""kind"": ""flutter"", ""name"": ""Flutter"", ""command"": ""flutter"" } ] }";
                var path = dir.WriteFile("catalog.json", mine);

                var text = ToolPresets.UpgradeOutdated(path, mine, FreshV5);

                var tools = ToolPresets.Parse(text);
                Assert.Equal(new[] { "npm", "flutter", "make" }, tools.Select(t => t.Kind).ToArray());
                Assert.Equal("pnpm run {id}", tools.Single(t => t.Kind == "npm").ActionsFrom.Template);
                Assert.Equal(@"^([A-Za-z0-9][A-Za-z0-9_.-]*)\s*:(?!=)", tools.Single(t => t.Kind == "make").ActionsFrom.Source.Pattern);
                Assert.Contains("\"schemaVersion\": 5", text);
                Assert.Equal(text, File.ReadAllText(path));
                Assert.Equal(mine, File.ReadAllText(path + ".v4.bak"));
            }
        }

        [Fact]
        public void Upgrade_TuV4_BanDaTuCoKindTrungThiGiuBanCuaBan()
        {
            using (var dir = new TempDir())
            {
                const string mine = @"{ ""schemaVersion"": 4, ""tools"": [ { ""kind"": ""Make"", ""name"": ""Make của tôi"", ""command"": ""mingw32-make"" } ] }";
                var path = dir.WriteFile("catalog.json", mine);

                var tools = ToolPresets.Parse(ToolPresets.UpgradeOutdated(path, mine, FreshV5));

                var make = Assert.Single(tools);
                Assert.Equal("mingw32-make", make.Command);
            }
        }

        [Fact]
        public void Upgrade_TuV4_FileSaiDangThiDeNguyen()
        {
            using (var dir = new TempDir())
            {
                const string mine = @"{ ""schemaVersion"": 4, ""tools"": { ""npm"": {} } }";
                var path = dir.WriteFile("catalog.json", mine);

                Assert.Same(mine, ToolPresets.UpgradeOutdated(path, mine, FreshV5));
                Assert.Equal(mine, File.ReadAllText(path));
                Assert.False(File.Exists(path + ".v4.bak"));
            }
        }

        [Fact]
        public void Upgrade_TuV4_PresetCuaBanLoiThiDeNguyen()
        {
            using (var dir = new TempDir())
            {
                const string mine = @"{ ""schemaVersion"": 4, ""tools"": [ { ""kind"": ""x"", ""name"": ""X"" } ] }";   // thiếu command và actionsFrom
                var path = dir.WriteFile("catalog.json", mine);

                Assert.Same(mine, ToolPresets.UpgradeOutdated(path, mine, FreshV5));
                Assert.False(File.Exists(path + ".v4.bak"));
            }
        }

        [Fact]
        public void Upgrade_CungBan_KhongDungToi()
        {
            using (var dir = new TempDir())
            {
                var path = dir.WriteFile("catalog.json", FreshV5);
                Assert.Same(FreshV5, ToolPresets.UpgradeOutdated(path, FreshV5, FreshV5));
            }
        }

        [Fact]
        public void Upgrade_DuoiV4_VanGhiDeBanMacDinh()
        {
            using (var dir = new TempDir())
            {
                const string old = @"{ ""schemaVersion"": 3, ""tools"": [ { ""kind"": ""flutter"", ""name"": ""Flutter"", ""command"": ""flutter"" } ] }";
                var path = dir.WriteFile("catalog.json", old);

                var text = ToolPresets.UpgradeOutdated(path, old, FreshV5);

                Assert.Equal(FreshV5, text);
                Assert.Equal(old, File.ReadAllText(path + ".v3.bak"));
            }
        }

        [Fact]
        public void ToEntry_PresetCoNguon_SinhToolThuVienCoSuffixSource()
        {
            var preset = ToolPresets.Parse(Make).Single();

            var entry = ToolPresets.ToEntry(preset);
            var view = ToolDef.From(entry);

            Assert.Equal("make", entry.Id);
            Assert.Equal("", entry.Path);
            Assert.Equal(Toolbox.Core.PackMode.None, entry.Pack);
            Assert.Equal("Makefile", entry.SuffixSource.File);
            Assert.Equal("make {id}", entry.SuffixSource.Template);
            Assert.Equal("make", view.Kind);
            Assert.Null(view.Detect);
            Assert.Equal(SourceKind.Pattern, view.ActionsFrom.Source.Kind);
        }

        [Fact]
        public void From_NguonRaNgoaiThuMuc_BoQuaNguon()
        {
            var entry = new Toolbox.Core.ToolEntry
            {
                Id = "x", Name = "X", Command = "x",
                SuffixSource = new Toolbox.Core.SuffixSource { File = "..\\a.json", JsonPath = "scripts" },
            };

            var view = ToolDef.From(entry);

            Assert.Null(view.ActionsFrom);
            Assert.Equal("x", view.Command);
        }

        [Fact]
        public void BaseCommand_ToolFile_LaDuongDanTrongNgoacKep()
        {
            var entry = new Toolbox.Core.ToolEntry { Id = "x", Path = @"C:\tools\x.exe" };

            Assert.Equal("\"C:\\tools\\x.exe\"", entry.BaseCommand);
        }

        [Fact]
        public void Build_LenhConCoCongVaHauTo_GhepDungThuTu()
        {
            var serve = CapabilityFixtures.Angular("serve", CapabilityFixtures.Port("angular", "serve", "--port")).Default;

            var line = CommandBuilder.Build(serve, new System.Collections.Generic.Dictionary<string, string> { ["port"] = "4200", ["args"] = "dxfac" });

            Assert.Equal("npx ng serve --port 4200 dxfac", line);
        }
    }
}
