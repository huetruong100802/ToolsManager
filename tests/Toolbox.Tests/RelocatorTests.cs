using System;
using System.IO;
using System.Linq;
using System.Threading;
using Toolbox.Core;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>Tìm lại file của tool bị dời đi: lọc theo tên, dung lượng rồi SHA-256; khớp hẳn thì tự trỏ lại, chỉ cùng tên thì hỏi.</summary>
    public class RelocatorTests
    {
        private static readonly TimeSpan Plenty = TimeSpan.FromSeconds(30);

        /// <summary>Tool đăng ký ở <c>old\sim.exe</c> (có fingerprint), rồi file bị xoá khỏi chỗ cũ.</summary>
        private static ToolEntry MovedTool(TempDir dir, string content, bool withFingerprint = true)
        {
            var old = dir.WriteFile(@"old\sim.exe", content);
            var tool = new ToolEntry { Id = "sim", Name = "Sim", Path = old, Fingerprint = withFingerprint ? Library.Fingerprint(old) : null };
            File.Delete(old);
            return tool;
        }

        [Fact]
        public void ParseFingerprint_DocDungDangCuaLibrary()
        {
            using (var dir = new TempDir())
            {
                var file = dir.WriteFile("a.exe", "abc");
                var parts = Relocator.ParseFingerprint(Library.Fingerprint(file));
                Assert.Equal("a.exe", parts.Name);
                Assert.Equal(3, parts.Size);
                Assert.Equal(64, parts.Hash.Length);
            }
            Assert.Null(Relocator.ParseFingerprint(null));
            Assert.Null(Relocator.ParseFingerprint("a.exe|x|abc"));
            Assert.Null(Relocator.ParseFingerprint("a.exe|3"));
        }

        [Fact]
        public void Find_KhopFingerprint_TraVeExact_BoQuaFileCungTenKhacNoiDung()
        {
            using (var dir = new TempDir())
            {
                var tool = MovedTool(dir, "ban-goc");
                // "a" được duyệt trước "b": file cùng tên cùng dung lượng nhưng khác nội dung không được nhận là đúng file.
                var decoy = dir.WriteFile(@"root\a\sim.exe", "ban-khac");
                var moved = dir.WriteFile(@"root\b\sau\sim.exe", "ban-goc");

                var result = Relocator.Find(tool, new[] { dir.Combine("root") }, Plenty, CancellationToken.None);

                Assert.NotNull(result.Exact);
                Assert.Equal(moved, result.Exact.Path, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(RelocateMatch.Exact, result.Exact.Match);
                Assert.Contains(result.Candidates, c => string.Equals(c.Path, decoy, StringComparison.OrdinalIgnoreCase) && c.Match == RelocateMatch.SameName);
                Assert.False(result.Incomplete);
            }
        }

        [Fact]
        public void Find_ToolKhongCoFingerprint_ChiTraVeFileCungTen()
        {
            using (var dir = new TempDir())
            {
                var tool = MovedTool(dir, "ban-goc", withFingerprint: false);
                var moved = dir.WriteFile(@"root\x\sim.exe", "ban-goc");
                dir.WriteFile(@"root\x\khac.exe", "ban-goc");

                var result = Relocator.Find(tool, new[] { dir.Combine("root") }, Plenty, CancellationToken.None);

                Assert.Null(result.Exact);
                var only = Assert.Single(result.Candidates);
                Assert.Equal(moved, only.Path, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(RelocateMatch.SameName, only.Match);
            }
        }

        [Fact]
        public void Find_GocLongNhau_BoQuaNodeModules_KhongDemHaiLan()
        {
            using (var dir = new TempDir())
            {
                var tool = MovedTool(dir, "ban-goc", withFingerprint: false);
                dir.WriteFile(@"root\node_modules\sim.exe", "ban-goc");
                var real = dir.WriteFile(@"root\app\sim.exe", "ban-goc");

                // root\app nằm trong root: không được đếm hai lần.
                var result = Relocator.Find(tool, new[] { dir.Combine("root"), dir.Combine("root", "app") }, Plenty, CancellationToken.None);

                var only = Assert.Single(result.Candidates);
                Assert.Equal(real, only.Path, StringComparer.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void Find_HetGioHoacBiHuy_DungVaBaoChuaXong()
        {
            using (var dir = new TempDir())
            {
                var tool = MovedTool(dir, "ban-goc");
                dir.WriteFile(@"root\sim.exe", "ban-goc");

                Assert.True(Relocator.Find(tool, new[] { dir.Combine("root") }, TimeSpan.Zero, CancellationToken.None).Incomplete);

                using (var cancel = new CancellationTokenSource())
                {
                    cancel.Cancel();
                    var result = Relocator.Find(tool, new[] { dir.Combine("root") }, Plenty, cancel.Token);
                    Assert.True(result.Incomplete);
                    Assert.Null(result.Exact);
                }
            }
        }

        [Fact]
        public void Find_GocKhongTonTai_KhongNem()
        {
            using (var dir = new TempDir())
            {
                var tool = MovedTool(dir, "ban-goc");
                var result = Relocator.Find(tool, new[] { dir.Combine("khong-co") }, Plenty, CancellationToken.None);
                Assert.Null(result.Exact);
                Assert.Empty(result.Candidates);
            }
        }

        [Fact]
        public void NearRoot_LaChaCuaThuMucGanNhatConTonTai_KhongBaoGioLaGocO()
        {
            using (var dir = new TempDir())
            {
                Directory.CreateDirectory(dir.Combine("tools", "a"));
                // tools\a còn, tools\a\b đã mất: tìm từ tools, để bắt cả trường hợp thư mục cài bị đổi tên (tools\a → tools\a2).
                Assert.Equal(dir.Combine("tools"), Relocator.NearRoot(dir.Combine("tools", "a", "b", "sim.exe")), StringComparer.OrdinalIgnoreCase);
            }
            var drive = Path.GetPathRoot(Path.GetTempPath());
            Assert.Null(Relocator.NearRoot(Path.Combine(drive, "sim.exe")));
            Assert.Null(Relocator.NearRoot(null));
        }

        [Fact]
        public void CanRelocate_ChiToolFileMatDuongDan()
        {
            using (var dir = new TempDir())
            {
                var present = dir.WriteFile("a.exe", "x");
                Assert.False(Relocator.CanRelocate(new ToolEntry { Name = "A", Path = present }));
                Assert.True(Relocator.CanRelocate(new ToolEntry { Name = "A", Path = dir.Combine("mat.exe") }));
                Assert.False(Relocator.CanRelocate(new ToolEntry { Name = "A", Command = "npm run dev", Path = dir.Combine("mat") }));
                Assert.False(Relocator.CanRelocate(new ToolEntry { Name = "A" }));
            }
        }

        [Fact]
        public void Apply_DoiPathVeLink_GhiChangesLogVaBackup()
        {
            using (var dir = new TempDir())
            {
                var storePath = dir.Combine("data", "tools.json");
                var store = ToolStore.Load(storePath);
                store.Add(new ToolEntry { Id = "sim", Name = "Sim", Path = dir.Combine("old", "sim.exe"), Store = StoreMode.Copy, Fingerprint = "sim.exe|3|abc", Args = "--port 502" });
                store.Save();

                var tool = store.Find("sim");
                var saved = Relocator.Apply(store, tool, dir.Combine("new", "sim.exe"), fingerprint: null);

                var reread = ToolStore.Load(storePath).Find("sim");
                Assert.Equal(dir.Combine("new", "sim.exe"), reread.Path);
                Assert.Equal(StoreMode.Link, reread.Store);
                Assert.Equal("sim.exe|3|abc", reread.Fingerprint); // không có fingerprint mới thì giữ cái cũ
                Assert.Equal("--port 502", reread.Args);
                Assert.Equal(dir.Combine("old", "sim.exe"), tool.Path); // không sửa entry đang hiện trên giao diện
                Assert.Equal(saved.Path, reread.Path);

                var log = File.ReadAllLines(dir.Combine("data", "changes.log"));
                Assert.Contains(log, l => l.Contains("\tupdate\tsim\t"));
                Assert.NotEmpty(Directory.GetFiles(dir.Combine("data", "backup"), "tools-*.json"));
            }
        }

        [Fact]
        public void RelocateQuestion_NoiRoFileVaViSaoPhaiHoi()
        {
            var tool = new ToolEntry { Name = "Sim", Path = @"C:\cu\sim.exe" };
            var best = new RelocateCandidate { Path = @"D:\moi\sim.exe", Size = 2048, ProductName = "Sim Pro", FileVersion = "2.1", LastWriteTime = new DateTime(2026, 11, 1) };
            var found = new RelocateResult { Incomplete = true };
            found.Candidates.Add(best);
            found.Candidates.Add(new RelocateCandidate { Path = @"E:\sim.exe" });

            var text = Views.LibraryView.RelocateQuestion(tool, best, found);

            Assert.Contains(@"D:\moi\sim.exe", text);
            Assert.Contains("Sim Pro 2.1", text);
            Assert.Contains("chỉ so được theo tên", text);
            Assert.Contains("Còn 1 file", text);
            Assert.Contains("quá thời gian", text);
        }
    }

    /// <summary>Fingerprint ghi từ GUI khi thêm hoặc sửa tool.</summary>
    public class FingerprintOnEditTests
    {
        [Fact]
        public void FingerprintAfterEdit_ToolMoi_TinhTuFile_ThuMucVaLenhKhongCo()
        {
            using (var dir = new TempDir())
            {
                var file = dir.WriteFile("sim.exe", "abc");
                Assert.Equal(Library.Fingerprint(file), Library.FingerprintAfterEdit(new ToolEntry { Path = file }, null, null));
                Assert.Null(Library.FingerprintAfterEdit(new ToolEntry { Path = dir.Path }, null, null));
                Assert.Null(Library.FingerprintAfterEdit(new ToolEntry { Path = dir.Path, Command = "npm test" }, null, "cu"));
            }
        }

        [Fact]
        public void FingerprintAfterEdit_DuongDanKhongDoi_GiuCaiCu_KhongDocFile()
        {
            using (var dir = new TempDir())
            {
                var file = dir.WriteFile("sim.exe", "abc");
                // Fingerprint cũ cố ý sai: nếu hàm đọc lại file thì sẽ ra giá trị khác.
                Assert.Equal("cu", Library.FingerprintAfterEdit(new ToolEntry { Path = file }, file.ToUpperInvariant(), "cu"));
            }
        }

        [Fact]
        public void FingerprintAfterEdit_DoiSangFileKhac_TinhLai_DoiSangChoChuaCo_GiuCaiCu()
        {
            using (var dir = new TempDir())
            {
                var oldFile = dir.WriteFile("a.exe", "abc");
                var newFile = dir.WriteFile("b.exe", "abcd");
                var old = Library.Fingerprint(oldFile);
                Assert.Equal(Library.Fingerprint(newFile), Library.FingerprintAfterEdit(new ToolEntry { Path = newFile }, oldFile, old));
                Assert.Equal(old, Library.FingerprintAfterEdit(new ToolEntry { Path = dir.Combine("o-chua-cam", "a.exe") }, oldFile, old));
            }
        }

        [Fact]
        public void FingerprintGhiTuGui_ThamGiaTronVoiThayDoiCuaAgent()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("tools.json");
                var seed = ToolStore.Load(path);
                seed.Add(new ToolEntry { Id = "sim", Name = "Sim", Path = @"C:\sim.exe" });
                seed.Add(new ToolEntry { Id = "other", Name = "Other", Path = @"C:\other.exe" });
                seed.Save();

                var gui = ToolStore.Load(path);

                // Agent ghi fingerprint cho "sim": GUI chưa sửa "sim" nên Sync phải lấy về, không giữ bản cũ trong bộ nhớ.
                var agent = ToolStore.Load(path);
                agent.Actor = "mcp";
                var bySim = agent.Find("sim").Clone();
                bySim.Fingerprint = "sim.exe|1|aa";
                agent.Update(bySim);
                agent.Save();
                Assert.True(gui.Sync());
                Assert.Equal("sim.exe|1|aa", gui.Find("sim").Fingerprint);

                // GUI ghi fingerprint cho "other" trong lúc agent sửa "sim": cả hai cùng còn sau khi GUI lưu.
                var byGui = gui.Find("other").Clone();
                byGui.Fingerprint = "other.exe|2|bb";
                gui.Update(byGui);
                var agent2 = ToolStore.Load(path);
                var simAgain = agent2.Find("sim").Clone();
                simAgain.Notes = "agent ghi chú";
                agent2.Update(simAgain);
                agent2.Save();
                gui.Save();

                var final = ToolStore.Load(path);
                Assert.Equal("other.exe|2|bb", final.Find("other").Fingerprint);
                Assert.Equal("agent ghi chú", final.Find("sim").Notes);
                Assert.Equal("sim.exe|1|aa", final.Find("sim").Fingerprint);
            }
        }
    }
}
