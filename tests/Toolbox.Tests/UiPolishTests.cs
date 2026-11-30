using System.Collections.Generic;
using System.Linq;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>Trang chủ báo lệnh bị chặn như tab Chạy; dòng Thư viện không trống và báo lệnh không có trên PATH.</summary>
    public class UiPolishTests
    {
        [Fact]
        public void TheWorkspace_LenhBiChan_MangMaLyDo()
        {
            var ws = new Workspace { Id = "w", Name = "W", Path = "C:\\x" };
            var quicks = new List<QuickCommand>
            {
                new QuickCommand { Id = "w:a:make:test:", Title = "test", CommandLine = "make test", Source = QuickSource.Action, WorkspaceId = "w", ToolId = "make", ActionId = "test" },
                new QuickCommand { Id = "w:a:npm:dev:", Title = "dev", CommandLine = "npm run dev", Source = QuickSource.Action, WorkspaceId = "w", ToolId = "npm", ActionId = "dev" },
            };
            var blocked = new Dictionary<string, string> { ["action:make:test"] = "missing_command:make" };
            var items = HomeFeed.CardCommands(ws, quicks, null, blocked).ToList();
            Assert.Equal("missing_command:make", items.Single(i => i.Title == "test").BlockReason);
            Assert.Null(items.Single(i => i.Title == "dev").BlockReason);
        }

        [Fact]
        public void MapId_KhopIdCuaBanDoLenh()
        {
            Assert.Equal("profile:p1", HomeFeed.MapId(new QuickCommand { Source = QuickSource.Profile, RefId = "p1" }));
            Assert.Equal("custom:c1", HomeFeed.MapId(new QuickCommand { Source = QuickSource.Custom, RefId = "c1" }));
            Assert.Equal("action:npm:dev", HomeFeed.MapId(new QuickCommand { Source = QuickSource.Action, ToolId = "npm", ActionId = "dev" }));
            Assert.Null(HomeFeed.MapId(new QuickCommand { Source = QuickSource.Action, ToolId = "git", ActionId = "" }));
        }

        [Fact]
        public void ThuVien_DongPhuKhongTrong()
        {
            Assert.Equal("Mô tả", new ToolItem(new ToolEntry { Name = "A", Description = "Mô tả", Path = "C:\\a.exe" }).Subtitle);
            Assert.Equal("Lệnh npm", new ToolItem(new ToolEntry { Name = "npm", Command = "npm" }).Subtitle);
            Assert.Equal("a.exe", new ToolItem(new ToolEntry { Name = "A", Path = "C:\\tools\\a.exe" }).Subtitle);
            Assert.Equal("N", new ToolItem(new ToolEntry { Name = ".NET launch profile" }).Initial);
        }

        [Fact]
        public void ThuVien_LenhKhongCoTrenPath_BaoTrenDong()
        {
            var item = new ToolItem(new ToolEntry { Name = "make", Command = "make" });
            Assert.True(item.ApplyProbe(true, false, commandFound: false));
            Assert.True(item.CommandMissing);
            Assert.Equal(ToolStatus.CommandMissing, item.Status);
            Assert.Contains("make", item.Warning);
            Assert.False(item.HasProblem); // không lẫn vào bộ lọc "không tìm thấy file"
            Assert.True(item.ApplyProbe(true, false, commandFound: true));
            Assert.Null(item.Warning);
            Assert.True(ToolItem.CommandFound(new ToolEntry { Name = "x", Path = "C:\\a.exe" }));
        }
    }
}
