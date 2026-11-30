using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Toolbox.Core;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>Trộn ba chiều tools.json theo từng trường khi GUI và agent cùng sửa một tool.</summary>
    public class ToolStoreFieldMergeTests
    {
        private static ToolStore Seed(TempDir dir, out string path)
        {
            path = dir.Combine("tools.json");
            var seed = ToolStore.Load(path);
            seed.Add(new ToolEntry { Id = "sim", Name = "Sim", Path = @"C:\sim.exe", Description = "gốc" });
            seed.Save();
            return ToolStore.Load(path);
        }

        private static void AgentEdits(string path, System.Action<ToolEntry> change)
        {
            var agent = ToolStore.Load(path);
            agent.Actor = "mcp";
            var copy = agent.Find("sim").Clone();
            change(copy);
            agent.Update(copy);
            agent.Save();
        }

        [Fact]
        public void Save_HaiBenSuaHaiTruongKhacNhau_GiuCaHai()
        {
            using (var dir = new TempDir())
            {
                var gui = Seed(dir, out var path);
                var mine = gui.Find("sim").Clone();
                mine.Description = "gui sửa mô tả";
                gui.Update(mine);

                AgentEdits(path, t => t.Notes = "agent ghi chú");
                gui.Save();

                var final = ToolStore.Load(path).Find("sim");
                Assert.Equal("gui sửa mô tả", final.Description);
                Assert.Equal("agent ghi chú", final.Notes);
            }
        }

        [Fact]
        public void Save_HaiBenCungSuaMotTruong_BanCuaGuiThang()
        {
            using (var dir = new TempDir())
            {
                var gui = Seed(dir, out var path);
                var mine = gui.Find("sim").Clone();
                mine.Description = "gui";
                gui.Update(mine);

                AgentEdits(path, t => { t.Description = "agent"; t.Fingerprint = "sim.exe|1|aa"; });
                gui.Save();

                var final = ToolStore.Load(path).Find("sim");
                Assert.Equal("gui", final.Description);
                Assert.Equal("sim.exe|1|aa", final.Fingerprint);
            }
        }

        [Fact]
        public void Sync_GuiDangSuaDo_LayTruongAgentDoi_GiuDoiTuongVaTruongDangSua()
        {
            using (var dir = new TempDir())
            {
                var gui = Seed(dir, out var path);
                var open = gui.Find("sim");
                open.Description = "đang gõ";

                AgentEdits(path, t => { t.Path = @"D:\moi\sim.exe"; t.Tags = new System.Collections.Generic.List<string> { "modbus" }; });

                Assert.True(gui.Sync());
                Assert.Same(open, gui.Find("sim"));
                Assert.Equal("đang gõ", open.Description);
                Assert.Equal(@"D:\moi\sim.exe", open.Path);
                Assert.Equal(new[] { "modbus" }, open.Tags);
            }
        }

        [Fact]
        public void Sync_SauKhiTron_LanDoiTiepCuaAgentVanDuocLay()
        {
            using (var dir = new TempDir())
            {
                var gui = Seed(dir, out var path);
                gui.Find("sim").Description = "đang gõ";
                AgentEdits(path, t => t.Notes = "lần 1");
                Assert.True(gui.Sync());
                AgentEdits(path, t => t.Notes = "lần 2");
                Assert.True(gui.Sync());

                Assert.Equal("lần 2", gui.Find("sim").Notes);
                Assert.Equal("đang gõ", gui.Find("sim").Description);
            }
        }

        [Fact]
        public void MoiTruongDuocLuuDeuThamGiaTron()
        {
            var persisted = typeof(ToolEntry)
                .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(p => p.IsDefined(typeof(DataMemberAttribute), true))
                .Select(p => p.Name).OrderBy(n => n).ToArray();
            Assert.Equal(persisted, ToolStore.PersistedFields.Select(p => p.Name).OrderBy(n => n).ToArray());
            Assert.Contains("Fingerprint", persisted);
        }

        [Fact]
        public void MergeFields_ChiTruongFileDoi_DuocLay()
        {
            var before = new ToolEntry { Id = "x", Name = "X", Path = @"C:\x.exe", RunCount = 1 };
            var mine = before.Clone();
            mine.Pinned = true;
            var disk = before.Clone();
            disk.RunCount = 5;
            disk.Pinned = false;

            Assert.True(ToolStore.MergeFields(mine, before, disk));
            Assert.True(mine.Pinned);
            Assert.Equal(5, mine.RunCount);
            Assert.False(ToolStore.MergeFields(mine, before, before.Clone()));
        }
    }
}
