using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Toolbox.App.ViewModels;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Install;

namespace Toolbox.App.Tests;

/// <summary>
/// Khám phá theo phản hồi 2026-12-18 lần 3 (§11): "Cài cho" máy này hay dự án (một trạng thái ở header và bảng chi tiết, hiện file sẽ ghi),
/// ô tìm ngay trong Khám phá, nút mở repo (GitHub) và nút tải trên từng hàng.
/// </summary>
public sealed class DiscoverScopeTests
{
    private static T Named<T>(Harness h, string name) where T : Control =>
        h.Window.GetVisualDescendants().OfType<T>().First(c => c.Name == name && c.IsEffectivelyVisible);

    [AvaloniaFact]
    public void Cai_cho_may_hay_du_an_mot_trang_thai_va_hien_file_se_ghi()
    {
        using var h = new Harness();
        // Client không có cấu hình theo dự án (như Claude Desktop): tắt khi cài cho dự án.
        h.Adapters["desk"] = new JsonFileClient("desk", "Desktop", () => Path.Combine(h.Dir, "desk.json"), null, "mcpServers",
            JsonDialect.Cursor, [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => true, h.Paths.Backups);
        h.Init();
        var d = h.Vm.Discover;

        // Chưa mở dự án: cài cho máy này; header nói rõ ghi vào cấu hình chung.
        Assert.False(d.ForProject);
        Assert.Contains("máy này", d.ScopeHint);
        var card = d.Cards.First(c => c.Name == "ai.autorfp/mcp");
        card.IsExpanded = true;
        Assert.False(card.ProjectScope);
        Assert.Equal("Chọn thư mục dự án…", card.ProjectTileSub);
        Assert.True(card.Clients.Single(c => c.Id == "desk").IsAvailable);
        Assert.Contains(card.WriteTargets, t => t.StartsWith("Codex CLI: ", StringComparison.Ordinal) && t.EndsWith("config.toml", StringComparison.Ordinal));
        Assert.DoesNotContain(card.WriteTargets, t => t.Contains("project.toml", StringComparison.Ordinal));

        // Bấm "Dự án…" ở header khi chưa mở dự án: chọn thư mục, rồi cài cho dự án đó; thẻ đang mở theo cùng.
        var project = Directory.CreateDirectory(Path.Combine(h.Dir, "shop-api")).FullName;
        h.Host.NextFolder = project;
        Harness.Wait(d.TargetProjectCommand.ExecuteAsync(null));
        Assert.True(d.ForProject);
        Assert.True(card.ProjectScope);
        Assert.Contains("shop-api", d.ScopeHint);
        Assert.Equal("shop-api", d.ProjectTargetText);
        Assert.Equal("Dự án shop-api", card.ProjectScopeText);
        var desk = card.Clients.Single(c => c.Id == "desk");
        Assert.False(desk.IsAvailable);
        Assert.Equal("không có cấu hình theo dự án", desk.Reason);
        Assert.Contains("Codex CLI: .codex/config.toml", card.WriteTargets);
        Assert.Contains("Cursor: .cursor/mcp.json", card.WriteTargets);
        Assert.Contains(card.WriteTargets, t => t.Contains(".toolbox/project.toml", StringComparison.Ordinal));

        // Bỏ chọn một client: danh sách file sẽ ghi đổi theo.
        card.Clients.Single(c => c.Id == "cursor").IsChecked = false;
        Assert.DoesNotContain("Cursor: .cursor/mcp.json", card.WriteTargets);
        card.Clients.Single(c => c.Id == "cursor").IsChecked = true;

        // Ô "Máy này" ở bảng chi tiết đổi luôn header; đổi lại ở header thì thẻ theo; lựa chọn client cũ được giữ.
        card.UseMachineCommand.Execute(null);
        Assert.False(d.ForProject);
        Assert.True(card.Clients.Single(c => c.Id == "desk").IsAvailable);
        d.TargetProjectCommand.Execute(null);
        Assert.True(card.ProjectScope);

        // Cài cho dự án: ghi cấu hình trong thư mục dự án và project.toml, không đụng cấu hình chung.
        card.Inputs.Single().Value = "api.eu.autorfp.ai";
        Harness.Wait(card.PrimaryCommand.ExecuteAsync(null));
        Harness.Until(() => card.IsInstalled && !card.Busy);
        Assert.True(File.Exists(Path.Combine(project, ".toolbox", "project.toml")));
        Assert.True(File.Exists(Path.Combine(project, ".cursor", "mcp.json")));
        Assert.False(File.Exists(h.CursorConfig));
        Assert.False(File.Exists(Path.Combine(h.Dir, "desk.json")));
        Assert.Equal("Đã cài · dự án này", card.RowStatus);

        // Đóng dự án: về "máy này".
        Harness.Wait(h.Vm.Project.CloseCommand.ExecuteAsync(null));
        Assert.False(d.ForProject);
        Assert.Equal("Dự án…", d.ProjectTargetText);
        // Máy này chưa có (chỉ dự án shop-api có bản riêng): hàng nói có ở đâu, nút tải vẫn hiện để cài cho máy.
        Assert.Equal("Có ở dự án shop-api", card.RowStatus);
        Assert.False(card.IsInstalled);
        Assert.True(card.CanInstall);
    }

    [AvaloniaFact]
    public void Mo_du_an_thi_kham_pha_chon_san_du_an_va_header_co_hai_nut()
    {
        using var h = new Harness();
        h.Init();
        var project = Directory.CreateDirectory(Path.Combine(h.Dir, "web")).FullName;
        Harness.Wait(h.Vm.Project.OpenAsync(project));
        Assert.True(h.Vm.Discover.ForProject);

        Harness.Until(() => h.Window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "TargetMachine" && b.IsEffectivelyVisible));
        var machine = Named<Button>(h, "TargetMachine");
        var proj = Named<Button>(h, "TargetProject");
        Assert.Equal("Cài cho máy này", AutomationProperties.GetName(machine));
        Assert.Contains("on", proj.Classes);
        Assert.DoesNotContain("on", machine.Classes);
        machine.Command!.Execute(null);
        Harness.Until(() => machine.Classes.Contains("on"));
        Assert.False(h.Vm.Discover.ForProject);
    }

    [AvaloniaFact]
    public void O_tim_cua_kham_pha_dung_chung_chu_voi_omnibar()
    {
        using var h = new Harness();
        h.Init();
        var box = Named<TextBox>(h, "DiscoverSearch");
        Assert.Contains("5", box.PlaceholderText); // số mục trong danh mục

        box.Focus();
        h.Window.KeyTextInput("brave");
        Harness.Until(() => h.Vm.Discover.Cards.Count == 1);
        Assert.Equal("brave", h.Vm.Query);
        Assert.True(h.Vm.Discover.HasSearch);
        Assert.Contains("brave", h.Vm.Discover.Cards[0].Name);

        // Enter trong ô tìm mở mục đầu (như omnibar).
        h.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Harness.Until(() => h.Vm.Discover.HasOpenCard);

        // Gõ lệnh ở omnibar không hiện vào ô tìm của Khám phá.
        h.Vm.Query = ">";
        Harness.Until(() => h.Vm.Palette.IsOpen);
        Assert.Equal("", h.Vm.Discover.SearchText);
        h.Vm.Escape();

        h.Vm.Discover.SearchText = "fetch-nothing-xyz";
        Harness.Until(() => h.Vm.Discover.NoMatch);
        h.Vm.Discover.ClearSearchCommand.Execute(null);
        Assert.Equal("", h.Vm.Query);
        Harness.Until(() => h.Vm.Discover.Cards.Count == 5);
    }

    [AvaloniaFact]
    public void Hang_co_nut_github_va_nut_tai_bam_tai_mo_bang_truoc_khi_cai()
    {
        using var h = new Harness();
        h.Init();
        var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        Assert.True(card.HasSource);
        Assert.True(card.IsGitHub);
        Assert.Equal("IcGithub", card.SourceIcon);
        Assert.True(card.CanInstall);
        Assert.False(card.ShowStatus);
        Assert.Equal("IcDownload", card.PrimaryIcon);

        var buttons = h.Window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        Assert.Contains(buttons, b => AutomationProperties.GetName(b) == "Mở repo trên GitHub");
        var install = buttons.First(b => AutomationProperties.GetName(b) == "Cài và nối");

        // Bấm nút tải: mở bảng chi tiết (lệnh, client, nơi cài) chứ chưa cài (§4.3: luôn xem kế hoạch trước).
        install.Command!.Execute(install.CommandParameter);
        Harness.Until(() => card.IsExpanded);
        Assert.False(card.IsInstalled);
        Assert.Equal(card, h.Vm.Discover.OpenCard);

        // Mở repo: đúng URL của server.json.
        card.OpenSourceCommand.Execute(null);
        Harness.Until(() => h.Host.Opened.Count == 1);
        Assert.StartsWith("https://github.com/", h.Host.Opened[0], StringComparison.Ordinal);
    }

    private static JsonElement Json(string s)
    {
        using var doc = JsonDocument.Parse(s);
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData("""{"repository":{"url":"https://github.com/a/b","source":"github"}}""", "https://github.com/a/b", true)]
    [InlineData("""{"repository":{"url":"https://gitlab.com/a/b"}}""", "https://gitlab.com/a/b", false)]
    [InlineData("""{"repository":{"url":"file:///etc/passwd"}}""", null, false)]
    [InlineData("""{"repository":{"url":"javascript:alert(1)"}}""", null, false)]
    [InlineData("""{"repository":{"url":"C:\\Windows\\notepad.exe"}}""", null, false)]
    [InlineData("""{"name":"x"}""", null, false)]
    public void Nguon_mcp_chi_nhan_http(string payload, string? url, bool github)
    {
        var got = CardViewModel.SourceUrlOf(CatalogKind.Mcp, Json(payload));
        Assert.Equal(url, got);
        Assert.Equal(github, CardViewModel.IsGitHubUrl(got));
    }

    [Fact]
    public void Nguon_skill_tro_thu_muc_skill_o_dung_commit_plugin_lay_homepage()
    {
        Assert.Equal("https://github.com/anthropics/skills/tree/abc123/skills/pdf",
            CardViewModel.SourceUrlOf(CatalogKind.Skill, Json("""{"repo":"https://github.com/anthropics/skills.git","commit":"abc123","path":"skills/pdf"}""")));
        Assert.Equal("https://example.org/skills",
            CardViewModel.SourceUrlOf(CatalogKind.Skill, Json("""{"repo":"https://example.org/skills","commit":"abc","path":"pdf"}""")));
        Assert.Null(CardViewModel.SourceUrlOf(CatalogKind.Skill, Json("""{"repo":"/home/u/skills","commit":"abc","path":"pdf"}""")));
        Assert.Equal("https://example.com/plugin",
            CardViewModel.SourceUrlOf(CatalogKind.Plugin, Json("""{"marketplace":"m","plugin":{"name":"p","homepage":"https://example.com/plugin"}}""")));
        Assert.Null(CardViewModel.SourceUrlOf(CatalogKind.Plugin, Json("""{"marketplace":"m","plugin":{"name":"p"}}""")));
    }

    [Fact]
    public void Noi_da_noi_theo_du_an_dang_mo()
    {
        var a = Path.Combine(Path.GetTempPath(), "a");
        var b = Path.Combine(Path.GetTempPath(), "b");
        var c = Path.Combine(Path.GetTempPath(), "c");
        static InstalledItem Row(long id, string v) => new(id, "mcp", "x/y", v, null, null, null, true, "2026-12-18T00:00:00Z");
        static Place At(ClientScope s, InstalledItem i) => new(s, i, ["cursor"]);
        var one = Row(1, "1.0.0");
        Assert.Null(MainViewModel.WhereText([], a));
        Assert.Equal("máy này", MainViewModel.WhereText([At(ClientScope.User, one)], null));
        Assert.Equal("máy này, dự án này", MainViewModel.WhereText([At(ClientScope.User, one), At(ClientScope.Project(a), one)], a));
        Assert.Equal("dự án này, dự án b", MainViewModel.WhereText([At(ClientScope.Project(b), one), At(ClientScope.Project(a), one)], a));
        // Khác bản thì kèm bản từng nơi.
        Assert.Equal("máy này 1.0.0, dự án này 1.1.0", MainViewModel.WhereText([At(ClientScope.User, one), At(ClientScope.Project(a), Row(2, "1.1.0"))], a));
        Assert.Equal("máy này, dự án a, 2 nơi khác",
            MainViewModel.WhereText([At(ClientScope.User, one), At(ClientScope.Project(a), one), At(ClientScope.Project(b), one), At(ClientScope.Project(c), one)], null));
    }

    [Fact]
    public void Duong_dan_ngan_trong_du_an_va_thu_muc_nguoi_dung()
    {
        var proj = Path.Combine(Path.GetTempPath(), "p1");
        Assert.Equal(".cursor/mcp.json", CardViewModel.ShowPath(Path.Combine(proj, ".cursor", "mcp.json"), ClientScope.Project(proj)));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal("~/.codex/config.toml", CardViewModel.ShowPath(Path.Combine(home, ".codex", "config.toml"), ClientScope.User));
        Assert.Equal("~/.claude.json (mục của dự án)", CardViewModel.ShowPath(Path.Combine(home, ".claude.json"), ClientScope.Project(proj)));
    }
}
