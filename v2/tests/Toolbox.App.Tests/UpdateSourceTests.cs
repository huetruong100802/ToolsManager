using System.Diagnostics;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Toolbox.App.ViewModels;
using Toolbox.Core.Catalog;
using Toolbox.Core.Install;
using Toolbox.Core.Projects;

namespace Toolbox.App.Tests;

/// <summary>
/// Phản hồi 2026-12-18 lần 4 (§11): tìm dựa trên gì (nguồn, dán link GitHub), tải thế nào (dòng "tải từ đâu"), repo đổi sau git pull
/// (theo dõi file khai công cụ), bản mới (thấy, xem khác biệt, cập nhật; Cài đủ đúng bản lock).
/// </summary>
public sealed class UpdateSourceTests
{
    private const string Autorfp = "ai.autorfp/mcp";

    private static T Named<T>(Harness h, string name) where T : Control =>
        h.Window.GetVisualDescendants().OfType<T>().First(c => c.Name == name && c.IsEffectivelyVisible);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "serverjson", name + ".json"));

    internal static string Autorfp110 => Fixture("remote-url-variables")
        .Replace("\"version\": \"1.0.0\"", "\"version\": \"1.1.0\"").Replace("{api_host}/mcp", "{api_host}/mcp/v2");

    /// <summary>Registry có bản mới (như sau khi đồng bộ).</summary>
    internal static void Publish(Harness h, string json) => Harness.Wait(h.Vm.Services.Db(conn =>
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        new CatalogStore(conn).Upsert(RegistrySync.OfficialSourceId, new CatalogRecord(CatalogKind.Mcp, r.GetProperty("name").GetString()!,
            r.GetProperty("version").GetString(), r.GetProperty("title").GetString(), r.GetProperty("description").GetString(), json, DateTimeOffset.UtcNow));
        return 0;
    }));

    private static bool ButtonVisible(Harness h, string name) =>
        h.Window.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetName(b) == name && b.IsEffectivelyVisible);

    [AvaloniaFact]
    public void Ban_moi_hien_o_kham_pha_va_cua_toi_xem_khac_biet_roi_cap_nhat()
    {
        using var h = new Harness();
        h.Init();
        var card = h.Vm.Discover.Cards.First(c => c.Name == Autorfp);
        card.IsExpanded = true;
        card.Inputs.Single().Value = "api.autorfp.ai";
        Harness.Wait(card.PrimaryCommand.ExecuteAsync(null));
        Harness.Until(() => card.IsInstalled && !card.Busy);
        Assert.False(card.HasUpdate);
        card.IsExpanded = false;

        Publish(h, Autorfp110);
        Harness.Wait(h.Vm.Discover.RefreshAsync());
        card = h.Vm.Discover.Cards.First(c => c.Name == Autorfp);
        Assert.True(card.HasUpdate);
        Assert.Equal("Có bản 1.1.0 · máy này", card.RowStatus);
        Assert.Equal("warn", card.StatusKind);
        Assert.True(ButtonVisible(h, "Cập nhật"));

        // Của tôi: vào Cần chú ý, nói có bản mới.
        h.Vm.Lens = Lens.Mine;
        Harness.Wait(h.Vm.Mine.RefreshAsync());
        var mine = Assert.Single(h.Vm.Mine.Attention);
        Assert.Equal("Có bản 1.1.0", mine.StatusText);
        Assert.Equal("Cập nhật lên 1.1.0", mine.UpdateText);

        // Bấm nút trên hàng: lần đầu mở thẻ, thấy khác biệt và nơi đang dùng; lần nữa thì cập nhật.
        h.Vm.Lens = Lens.Discover;
        Harness.Wait(card.UpdateCommand.ExecuteAsync(null));
        Assert.True(card.IsExpanded);
        Harness.Until(() => card.UpdateChanges.Count > 0);
        Assert.Contains(card.UpdateChanges, c => c.StartsWith("URL:", StringComparison.Ordinal));
        Assert.Contains("Đang dùng 1.0.0 ở máy này", card.UpdateSub);
        Assert.Null(card.UpdateProblem);
        Assert.True(Named<Border>(h, "UpdateBox").IsEffectivelyVisible);
        Harness.Wait(card.UpdateCommand.ExecuteAsync(null));
        Harness.Until(() => !card.HasUpdate && !card.Busy);
        Assert.Equal("1.1.0", card.Installed!.Version);
        Assert.Contains("https://api.autorfp.ai/mcp/v2", File.ReadAllText(h.CursorConfig));
        Assert.Contains(h.Vm.Activity.Jobs, j => j.ChipText == "Xong · AutoRFP.ai: 1.0.0 → 1.1.0");

        h.Vm.Lens = Lens.Mine;
        Harness.Wait(h.Vm.Mine.RefreshAsync());
        Assert.Empty(h.Vm.Mine.Attention);
        Assert.Single(h.Vm.Mine.InUse);
    }

    [AvaloniaFact]
    public void The_noi_ro_tai_tu_dau_va_cach_chay_tren_hang()
    {
        using var h = new Harness();
        h.Init();
        var brave = h.Vm.Discover.Cards.First(c => c.Name == "io.github.brave/brave-search-mcp-server");
        Assert.Equal("MCP · npm", brave.BadgeText);
        brave.IsExpanded = true;
        Harness.Until(() => h.Window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "InstallHow" && t.IsEffectivelyVisible));
        Assert.StartsWith("npx tải gói npm @brave/brave-search-mcp-server@2.2.0 từ registry.npmjs.org", brave.InstallHow);
        Assert.Equal(brave.InstallHow, Named<TextBlock>(h, "InstallHow").Text);

        var remote = h.Vm.Discover.Cards.First(c => c.Name == Autorfp);
        Assert.Equal("MCP · từ xa", remote.BadgeText);
        remote.IsExpanded = true;
        Assert.Equal("Không tải gì về máy: client gọi thẳng máy chủ của server qua mạng.", remote.InstallHow);
    }

    internal static string GitRepo(string root, params (string Path, string Content)[] files)
    {
        foreach (var (p, c) in files)
        {
            var path = Path.Combine(root, p);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, c);
        }
        foreach (var args in new[] { new[] { "init", "-q", "-b", "main" }, ["add", "-A"], ["-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init"] })
        {
            var psi = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, p.StandardError.ReadToEnd());
        }
        return root;
    }

    [AvaloniaFact]
    public void Tom_tat_noi_tim_trong_dau_va_dan_link_github_de_them()
    {
        using var h = new Harness();
        h.Init();
        var d = h.Vm.Discover;
        var registry = Assert.Single(d.SourceInfos);
        Assert.Equal("Registry MCP chính thức", registry.Title);
        Assert.Contains("server.json", registry.What);
        Assert.Equal("5", registry.CountText);
        Assert.Equal(1, Named<ItemsControl>(h, "SourceList").ItemCount);

        // Repo chỉ có README: không đoán lệnh, nói rõ vì sao.
        var readme = GitRepo(Path.Combine(h.Dir, "readme-only"), ("README.md", "# x\nnpx -y x-mcp\n"));
        d.LinkText = "file://" + readme;
        Harness.Wait(d.AddLinkCommand.ExecuteAsync(null), 30_000);
        Assert.True(d.LinkFailed);
        Assert.Contains("README", d.LinkResult);
        Assert.Single(d.SourceInfos);

        // Repo có SKILL.md: thêm thành nguồn skill, tìm được ngay.
        var skills = GitRepo(Path.Combine(h.Dir, "team-skills"), ("skills/release-notes/SKILL.md", "---\nname: release-notes\ndescription: Viết ghi chú phát hành.\n---\n# r\n"));
        d.LinkText = "file://" + skills;
        Harness.Wait(d.AddLinkCommand.ExecuteAsync(null), 30_000);
        Assert.False(d.LinkFailed, d.LinkResult);
        Assert.Equal("Đã thêm 1 skill. Gõ tên vào ô tìm để thấy.", d.LinkResult);
        Assert.Equal("", d.LinkText);
        Assert.Equal(2, d.SourceInfos.Count);
        Assert.Contains(d.SourceInfos, s => s.Title == "team-skills" && s.What.StartsWith("Skill", StringComparison.Ordinal));
        h.Vm.Query = "release";
        Harness.Until(() => d.Cards.Any(c => c.Name == "release-notes"));
        Assert.Contains(d.Sources, c => c.Text == "team-skills");
    }

    [AvaloniaFact]
    public void Repo_doi_sau_git_pull_thi_bao_va_cai_du_dung_ban_lock()
    {
        using var h = new Harness();
        h.Init();
        h.Env["api_host"] = "api.autorfp.ai";
        var project = Directory.CreateDirectory(Path.Combine(h.Dir, "shop-api")).FullName;
        Harness.Wait(h.Vm.Project.OpenAsync(project));
        h.Vm.Lens = Lens.Project;

        // Người khác (hoặc agent) khai thêm một MCP server và commit; máy này git pull: Toolbox thấy và báo.
        var file = ProjectFile.LoadOrNew(project);
        file.PutMcp(new ProjectMcp(Autorfp, "1.1.0", ["api_host"]));
        file.Save(project);
        Harness.Until(() => h.Vm.Activity.Jobs.Any(j => j.ChipText == "Repo đổi · shop-api: 1 mục cần cài"));
        Harness.Until(() => h.Vm.Project.Needs.Count == 1);
        var need = h.Vm.Project.Needs.Single();
        Assert.Equal("Cần cài", need.StateText);
        Assert.Contains("tải đúng bản 1.1.0", need.Need.Detail);

        // Tin dự án, Cài đủ: lấy đúng bản 1.1.0 từ registry (catalog chỉ có 1.0.0).
        h.Versions[(Autorfp, "1.1.0")] = Autorfp110;
        Harness.Wait(h.Vm.Project.TrustCommand.ExecuteAsync(null));
        Harness.Wait(h.Vm.Project.InstallAllCommand.ExecuteAsync(null));
        Harness.Until(() => h.Vm.Project.Needs.All(n => n.Need.State == NeedState.Ok));
        Assert.Equal("1.1.0", Harness.Wait(h.Vm.Services.Db(conn => new InstalledStore(conn).Find("mcp", Autorfp)!.Version)));

        // Repo lùi về 1.0.0 (git pull lần nữa): dòng "Khác bản", Cài đủ đổi bản (không dùng chung ở đâu khác).
        file = ProjectFile.Load(project)!;
        file.PutMcp(new ProjectMcp(Autorfp, "1.0.0", ["api_host"]));
        file.Save(project);
        Assert.Empty(ProjectLock.Read(project)); // Cài đủ không ghi file của repo (như pnpm install --frozen-lockfile)
        Harness.Until(() => h.Vm.Project.Needs.SingleOrDefault()?.StateText == "Khác bản");
        Assert.True(h.Vm.Project.CanInstallAll);
        Harness.Wait(h.Vm.Project.InstallAllCommand.ExecuteAsync(null));
        Harness.Until(() => h.Vm.Project.Needs.All(n => n.Need.State == NeedState.Ok));
        Assert.Equal("1.0.0", Harness.Wait(h.Vm.Services.Db(conn => new InstalledStore(conn).Find("mcp", Autorfp)!.Version)));
    }

    /// <summary>
    /// Lăng kính Dự án tự làm mới và đọc file mới trước khi watcher kịp báo (máy chậm, CI Windows): vẫn phải có chip "Repo đổi".
    /// Trước đây lần làm mới đặt luôn mốc "số mục thiếu", watcher thấy không tăng nên im.
    /// </summary>
    [AvaloniaFact]
    public void Lam_moi_doc_file_truoc_watcher_van_bao_repo_doi()
    {
        using var h = new Harness();
        h.Init();
        var project = Directory.CreateDirectory(Path.Combine(h.Dir, "shop-api")).FullName;
        Harness.Wait(h.Vm.Project.OpenAsync(project));
        h.Vm.Lens = Lens.Project;
        Harness.Wait(h.Vm.Project.RefreshAsync());
        var file = ProjectFile.LoadOrNew(project);
        file.PutMcp(new ProjectMcp(Autorfp, "1.0.0", ["api_host"]));
        file.Save(project);
        Harness.Wait(h.Vm.Project.RefreshAsync()); // làm mới đọc file mới trước
        Assert.Single(h.Vm.Project.Needs);
        Harness.Wait(h.Vm.Project.OnRepoChangedAsync()); // rồi watcher mới báo
        Assert.Contains(h.Vm.Activity.Jobs, j => j.ChipText == "Repo đổi · shop-api: 1 mục cần cài");
    }
}
