using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Toolbox.App.ViewModels;
using Toolbox.Core.Clients;
using Toolbox.Core.Health;
using Toolbox.Core.Install;

namespace Toolbox.App.Tests;

/// <summary>
/// Ảnh headless sáng/tối/trống cho mỗi lăng kính (§5.8, tiêu chí T-301, T-303, T-305, T-306). Ảnh ghi vào
/// <c>TOOLBOX_SHOTS</c> hoặc <c>v2/artifacts/screens</c>. Ảnh là bằng chứng để người xem, test chỉ kiểm ảnh có nội dung.
/// </summary>
public sealed class ScreenshotTests
{
    private static string ShotsDir()
    {
        if (Environment.GetEnvironmentVariable("TOOLBOX_SHOTS") is { Length: > 0 } d) return Directory.CreateDirectory(d).FullName;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Toolbox.slnx"))) dir = dir.Parent;
        return Directory.CreateDirectory(Path.Combine(dir?.FullName ?? Path.GetTempPath(), "artifacts", "screens")).FullName;
    }

    private static void Shot(Harness h, string name)
    {
        Harness.Until(() => true);
        using var frame = h.Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Không chụp được khung hình.");
        Assert.True(frame.PixelSize.Width >= 720);
        frame.Save(Path.Combine(ShotsDir(), name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static void Theme(string variant) =>
        Application.Current!.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;

    /// <summary>Một mục đã cài, một kết nối bị sửa tay, một bộ, một server tự thêm vào Codex, một lần kiểm lỗi 401.</summary>
    private static void SeedMine(Harness h)
    {
        var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        card.IsExpanded = true;
        card.Inputs.Single().Value = "api.eu.autorfp.ai";
        Harness.Wait(card.PrimaryAsync());
        File.WriteAllText(h.CursorConfig, File.ReadAllText(h.CursorConfig).Replace("api.eu.autorfp.ai", "api.us.autorfp.ai"));
        File.AppendAllText(h.CodexConfig, "\n[mcp_servers.tu-them]\ncommand = \"uvx\"\nargs = [\"mcp-server-fetch\"]\n");
        using var conn = h.Vm.Services.Open();
        var item = new InstalledStore(conn).Find("mcp", "ai.autorfp/mcp")!;
        new HealthStore(conn).Record(item.Id, new HealthResult(false, 0, [], 812, 0, "Server trả 401 Unauthorized.", HealthCode.Unauthorized, "Kiểm lại token rồi nhập lại."));
        var b = new BundleStore(conn).Create("Web");
        new BundleStore(conn).Add(b, item.Id);
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Chup_moi_lang_kinh(string theme)
    {
        Theme(theme);
        try
        {
            using var h = new Harness();
            h.Init();
            Shot(h, $"kham-pha-{theme}");

            h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp").IsExpanded = true;
            Shot(h, $"kham-pha-the-mo-{theme}");

            h.Vm.Query = ">";
            Harness.Until(() => h.Vm.Palette.IsOpen);
            Shot(h, $"omnibar-lenh-{theme}");
            h.Vm.Escape();

            SeedMine(h);
            h.Vm.Lens = Lens.Mine;
            Harness.Wait(h.Vm.Mine.RefreshAsync());
            foreach (var c in h.Vm.Mine.Attention) c.IsExpanded = true;
            Shot(h, $"cua-toi-{theme}");

            h.Vm.Activity.TogglePanelCommand.Execute(null);
            Shot(h, $"nhat-ky-{theme}");
            h.Vm.Activity.ClosePanelCommand.Execute(null);

            h.Vm.Lens = Lens.Project;
            Harness.Wait(h.Vm.Project.RefreshAsync());
            Shot(h, $"du-an-trong-{theme}");

            Harness.Wait(h.Vm.Project.OpenAsync(h.Dir));
            h.Vm.Lens = Lens.Project;
            Harness.Wait(h.Vm.Project.RefreshAsync());
            Shot(h, $"du-an-{theme}");

            // Khám phá khi đã mở dự án (§11, 2026-12-18 lần 3): "Cài cho" chọn sẵn dự án, bảng chi tiết hiện file sẽ ghi trong dự án.
            h.Vm.Lens = Lens.Discover;
            h.Vm.Discover.Cards.First(c => c.Name == "io.github.brave/brave-search-mcp-server").IsExpanded = true;
            Shot(h, $"kham-pha-du-an-{theme}");
            h.Vm.Escape();
            h.Vm.Lens = Lens.Project;

            // Repo mới clone (J4): chưa tin, một mục cần giá trị, một mục cài được, một skill không khôi phục tự động được.
            var repo = Directory.CreateDirectory(Path.Combine(h.Dir, "repo-moi")).FullName;
            var file = Toolbox.Core.Projects.ProjectFile.LoadOrNew(repo);
            file.AddClients(["codex", "cursor"]);
            file.PutMcp(new("ai.autorfp/mcp", "1.0.0", ["api_host"]));
            file.PutMcp(new("io.github.brave/brave-search-mcp-server", "2.2.0", ["BRAVE_API_KEY"]));
            file.Save(repo);
            Directory.CreateDirectory(Path.Combine(repo, "api"));
            File.WriteAllText(Path.Combine(repo, "api", "Api.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            Directory.CreateDirectory(Path.Combine(repo, "web"));
            File.WriteAllText(Path.Combine(repo, "web", "angular.json"), "{}");
            h.Env["BRAVE_API_KEY"] = "gia-tri-thu";
            Harness.Wait(h.Vm.Project.OpenAsync(repo));
            Shot(h, $"du-an-moi-{theme}");
            h.Env.Clear();

            // Sơ đồ workflow (T-404): monorepo, một task đang chọn, bảng sửa nở bên dưới.
            File.WriteAllText(Path.Combine(repo, "mise.toml"), FlowTests.WorkflowSample);
            Harness.Wait(h.Vm.Project.RefreshAsync());
            h.Vm.Project.OpenWorkflow();
            FlowTests.Click(h, "build:web");
            Shot(h, $"workflow-{theme}");
            h.Vm.Project.Workflow.CloseEditorCommand.Execute(null);
            Shot(h, $"workflow-them-{theme}");
            h.Vm.Project.CloseWorkflow();

            // Chạy (T-405): dự án đã tin, dịch vụ api sẵn sàng có cổng, smoke xong, lint không chạy; dấu "chỉ Toolbox" trên api.
            var svc = Directory.CreateDirectory(Path.Combine(h.Dir, "svc")).FullName;
            File.WriteAllText(Path.Combine(svc, "mise.toml"), FlowTests.RunSample);
            Directory.CreateDirectory(Path.Combine(svc, ".toolbox"));
            File.WriteAllText(Path.Combine(svc, ".toolbox", "flow.toml"), FlowTests.RunFlow);
            Directory.CreateDirectory(Path.Combine(svc, ".git")); // repo git chưa có CI: hiện nút "Tạo CI GitHub Actions" (T-406)
            File.WriteAllText(Path.Combine(svc, ".git", "HEAD"), "ref: refs/heads/main\n");
            var started = new System.Collections.Concurrent.ConcurrentDictionary<string, FlowTests.FakeProcess>();
            h.Vm.Services.Launcher = FlowTests.FakeLauncher(started);
            Harness.Wait(h.Vm.Project.OpenAsync(svc));
            Harness.Wait(h.Vm.Project.TrustAsync());
            h.Vm.Project.OpenWorkflow();
            FlowTests.Click(h, "smoke");
            h.Vm.Project.Workflow.RunToCommand.Execute(null);
            Harness.Until(() => !h.Vm.Project.Workflow.IsRunning && h.Vm.Project.Workflow.HasRunText);
            h.Vm.Project.Workflow.CloseEditorCommand.Execute(null);
            Shot(h, $"workflow-chay-{theme}");
            h.Vm.Project.Workflow.StopCommand.Execute(null);
            Harness.Until(() => !h.Vm.Project.Workflow.HasLiveProcesses);
            h.Vm.Project.CloseWorkflow();
            Harness.Wait(h.Vm.Project.RefreshAsync());
            Shot(h, $"du-an-lan-chay-{theme}");
            h.Vm.Services.Launcher = null;

            // T-501: hai agent (một dự án, một toàn máy), một đề xuất chạy và một đề xuất cài đang chờ.
            Harness.Wait(h.Vm.Services.Db(conn =>
            {
                var agents = new Toolbox.Core.Agents.AgentStore(conn);
                var claude = agents.Add("claude-code", svc, Toolbox.Core.Agents.AgentMode.Ask);
                agents.Touch(claude.Id, "claude-code", "2.1.0");
                var codex = agents.Add("codex", null, Toolbox.Core.Agents.AgentMode.Auto);
                Toolbox.Core.Agents.RunApprovals.Check(conn, claude, "run_task", new Dictionary<string, string?> { ["project"] = svc, ["task"] = "test" }, svc);
                new Toolbox.Core.Agents.ProposalStore(conn).Add(codex, Toolbox.Core.Agents.ProposalKind.Install, "io.github.brave/brave-search-mcp-server",
                    reason: "Cần tìm web để đọc tài liệu API mới.");
                return 0;
            }));
            h.Vm.Lens = Lens.Mine;
            Harness.Wait(h.Vm.Mine.RefreshAsync());
            Shot(h, $"cua-toi-de-xuat-{theme}");

            h.Vm.Lens = Lens.Settings;
            Harness.Wait(h.Vm.Settings.RefreshAsync(), 60_000); // dò runtime có khi chậm trên máy CI lạnh
            Shot(h, $"cai-dat-{theme}");

            // T-503: đã cài lệnh toolbox (thư mục tạm của test, chưa có trong PATH nên có dòng nhắc).
            h.Vm.Settings.InstallShim();
            var status = FlowTests.Named<Avalonia.Controls.TextBlock>(h, "ShimStatus");
            var scroll = Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Avalonia.Controls.ScrollViewer>(status)!;
            var at = status.TranslatePoint(new Avalonia.Point(0, 0), (Avalonia.Visual)scroll.Content!)!.Value;
            scroll.Offset = new Avalonia.Vector(0, Math.Max(0, at.Y - 120));
            Shot(h, $"cai-dat-lenh-toolbox-{theme}");

            // T-601: đã nhập một thư mục v1 nhỏ (một workspace, một workflow một bước).
            var v1 = Directory.CreateDirectory(Path.Combine(h.Dir, "v1")).FullName;
            var webApp = Directory.CreateDirectory(Path.Combine(h.Dir, "web-app")).FullName;
            File.WriteAllText(Path.Combine(v1, "workspaces.json"), "{\"workspaces\":[{\"id\":\"w1\",\"name\":\"Web app\",\"path\":" +
                System.Text.Json.Nodes.JsonValue.Create(webApp).ToJsonString() +
                ",\"bindings\":[],\"customs\":[{\"id\":\"c1\",\"label\":\"Build\",\"commandLine\":\"npm run build\"}]," +
                "\"stacks\":[{\"id\":\"s1\",\"label\":\"Dev\",\"steps\":[{\"kind\":\"custom\",\"action\":\"c1\",\"wait\":\"exit\"}]}]}]}");
            h.Vm.Settings.V1Dir = v1;
            Harness.Wait(h.Vm.Settings.ImportV1Async(), 60_000);
            var imported = FlowTests.Named<Avalonia.Controls.TextBlock>(h, "ImportV1Status");
            Harness.Until(() => imported.IsEffectivelyVisible);
            at = imported.TranslatePoint(new Avalonia.Point(0, 0), (Avalonia.Visual)scroll.Content!)!.Value;
            scroll.Offset = new Avalonia.Vector(0, Math.Max(0, at.Y - 200));
            Shot(h, $"cai-dat-nhap-v1-{theme}");
        }
        finally { Theme("default"); }
    }

    /// <summary>Cỡ giao diện tự động: cửa sổ hẹp 720 × 560 (thu 80 %, một cột, mục mở chiếm cả cột) và rộng 1600 × 960 (phóng 110 %).</summary>
    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Chup_co_cua_so(string theme)
    {
        Theme(theme);
        try
        {
            using var h = new Harness();
            h.Init();
            h.Window.Width = 1600;
            h.Window.Height = 960;
            Harness.Until(() => Math.Abs(h.Window.Scale - 1.1) < 0.001);
            Shot(h, $"khung-1600-{theme}");
            h.Window.Width = 720;
            h.Window.Height = 560;
            Harness.Until(() => Math.Abs(h.Window.Scale - 0.8) < 0.001);
            Shot(h, $"khung-720-{theme}");
            h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp").IsExpanded = true;
            Shot(h, $"khung-720-mo-{theme}");
        }
        finally { Theme("default"); }
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Chup_trang_thai_trong(string theme)
    {
        Theme(theme);
        try
        {
            using var h = new Harness(seed: false);
            // Không gọi InitializeAsync: nó sẽ đồng bộ registry thật khi danh mục trống.
            Harness.Wait(h.Vm.RefreshInstalledAsync());
            Harness.Wait(h.Vm.Discover.RefreshAsync());
            Assert.True(h.Vm.Discover.IsEmptyCatalog);
            Shot(h, $"kham-pha-trong-{theme}");
            h.Vm.Lens = Lens.Mine;
            Harness.Wait(h.Vm.Mine.RefreshAsync());
            Assert.True(h.Vm.Mine.IsEmpty);
            Shot(h, $"cua-toi-trong-{theme}");
        }
        finally { Theme("default"); }
    }
    /// <summary>§11, 2026-12-18 lần 4: bản mới ở Khám phá, nguồn "Tìm trong" + dán link, dự án khác bản sau git pull.</summary>
    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Chup_ban_moi_nguon_va_repo_doi(string theme)
    {
        Theme(theme);
        try
        {
            using var h = new Harness();
            h.Init();
            var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
            card.IsExpanded = true;
            card.Inputs.Single().Value = "api.autorfp.ai";
            Harness.Wait(card.PrimaryAsync());
            Harness.Until(() => card.IsInstalled && !card.Busy);
            card.IsExpanded = false;
            UpdateSourceTests.Publish(h, UpdateSourceTests.Autorfp110);
            Harness.Wait(h.Vm.Discover.RefreshAsync());
            card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
            card.IsExpanded = true;
            Harness.Until(() => card.UpdateChanges.Count > 0);
            Shot(h, $"kham-pha-ban-moi-{theme}");

            h.Vm.Lens = Lens.Mine;
            Harness.Wait(h.Vm.Mine.RefreshAsync());
            Shot(h, $"cua-toi-ban-moi-{theme}");

            h.Vm.Lens = Lens.Discover;
            h.Vm.Escape();
            var skills = UpdateSourceTests.GitRepo(Path.Combine(h.Dir, "team-skills"),
                ("skills/release-notes/SKILL.md", "---\nname: release-notes\ndescription: Viết ghi chú phát hành từ commit.\n---\n# r\n"));
            h.Vm.Discover.LinkText = "file://" + skills;
            Harness.Wait(h.Vm.Discover.AddLinkCommand.ExecuteAsync(null), 30_000);
            Shot(h, $"kham-pha-nguon-{theme}");

            // Cập nhật lên 1.1.0 cho cả máy; rồi git pull đem về project.toml ghi 1.0.0: dự án cần bản riêng 1.0.0 (máy giữ 1.1.0), chip "Repo đổi".
            card.IsExpanded = true;
            Harness.Wait(card.UpdateCommand.ExecuteAsync(null));
            Harness.Until(() => !card.HasUpdate && !card.Busy);
            var project = Directory.CreateDirectory(Path.Combine(h.Dir, "shop-api")).FullName;
            Harness.Wait(h.Vm.Project.OpenAsync(project));
            h.Vm.Lens = Lens.Project;
            Harness.Wait(h.Vm.Project.TrustCommand.ExecuteAsync(null));
            var file = Toolbox.Core.Projects.ProjectFile.LoadOrNew(project);
            file.PutMcp(new Toolbox.Core.Projects.ProjectMcp("ai.autorfp/mcp", "1.0.0", ["api_host"]));
            file.Save(project);
            Harness.Until(() => h.Vm.Project.Needs.Count == 1 && h.Vm.Activity.Jobs.Any(j => j.ChipText.StartsWith("Repo đổi", StringComparison.Ordinal)));
            Shot(h, $"du-an-khac-ban-{theme}");
        }
        finally { Theme("default"); }
    }

    /// <summary>§11, 2026-12-18 lần 5: mỗi nơi một bản, ô "Phiên bản" kiểu IDE, dùng chung bản đã cài, đổi riêng dự án.</summary>
    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Chup_moi_noi_mot_ban(string theme)
    {
        Theme(theme);
        try
        {
            using var h = new Harness();
            h.Versions[("ai.autorfp/mcp", "1.0.0")] = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "serverjson", "remote-url-variables.json"));
            h.Versions[("ai.autorfp/mcp", "1.1.0")] = UpdateSourceTests.Autorfp110;
            h.Init();
            UpdateSourceTests.Publish(h, UpdateSourceTests.Autorfp110);
            Harness.Wait(h.Vm.Discover.RefreshAsync());
            var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
            card.IsExpanded = true;
            Harness.Until(() => card.HasVersions);
            card.Inputs.Single().Value = "api.autorfp.ai";
            card.SelectedVersion = card.Versions.Single(v => v.Version == "1.0.0");
            Shot(h, $"kham-pha-phien-ban-{theme}");
            Harness.Wait(card.PrimaryAsync());
            Harness.Until(() => card.IsInstalled && !card.Busy);

            var web = Directory.CreateDirectory(Path.Combine(h.Dir, "web")).FullName;
            h.Host.NextFolder = web;
            Harness.Wait(h.Vm.Discover.TargetProjectCommand.ExecuteAsync(null));
            card.IsExpanded = true;
            Harness.Until(() => card.ProjectScope && card.HasVersions);
            card.SelectedVersion = card.Versions.Single(v => v.Version == "1.0.0");
            Shot(h, $"kham-pha-dung-chung-{theme}");
            Harness.Wait(card.PrimaryAsync());
            Harness.Until(() => card.IsInstalled && !card.Busy);

            card.SelectedVersion = card.Versions.Single(v => v.Version == "1.1.0");
            Harness.Wait(card.PrimaryAsync());
            Harness.Until(() => card.Installed?.Version == "1.1.0" && !card.Busy);
            card.IsExpanded = true;
            Harness.Until(() => card.PrecedenceNote is not null);
            h.Window.Height = 900; // thấy cả "Đang dùng ở" và lưu ý client nào dùng bản nào
            Shot(h, $"kham-pha-moi-noi-mot-ban-{theme}");
            h.Window.Height = 720;

            // Repo lùi về 1.0.0 (git pull): dòng "Khác bản" của Dự án, Cài đủ đổi riêng dự án, máy này giữ bản của mình.
            Toolbox.Core.Install.ProjectLock.Put(web, Toolbox.Core.Install.ProjectLock.Read(web).Single() with { Version = "1.0.0" });
            h.Vm.Lens = Lens.Project;
            Harness.Wait(h.Vm.Project.TrustCommand.ExecuteAsync(null));
            Harness.Wait(h.Vm.Project.RefreshAsync());
            Harness.Until(() => h.Vm.Project.Needs.Count == 1);
            Shot(h, $"du-an-doi-rieng-{theme}");
        }
        finally { Theme("default"); }
    }

    /// <summary>§11, 2026-12-18 lần 6: cập nhật theo nơi ("Chỉ dự án web", "Mọi nơi"), gỡ theo nơi, dọn kho, cập nhật bộ, kiểm skill.</summary>
    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Chup_cap_nhat_theo_noi(string theme)
    {
        Theme(theme);
        try
        {
            using var h = new Harness();
            h.Versions[("ai.autorfp/mcp", "1.0.0")] = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "serverjson", "remote-url-variables.json"));
            h.Versions[("ai.autorfp/mcp", "1.1.0")] = UpdateSourceTests.Autorfp110;
            h.Init();
            var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
            card.IsExpanded = true;
            card.Inputs.Single().Value = "api.autorfp.ai";
            Harness.Wait(card.PrimaryAsync());
            Harness.Until(() => card.IsInstalled && !card.Busy);
            UpdateSourceTests.Publish(h, UpdateSourceTests.Autorfp110);
            Harness.Wait(h.Vm.Discover.RefreshAsync());
            card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");

            var web = Directory.CreateDirectory(Path.Combine(h.Dir, "web")).FullName;
            h.Host.NextFolder = web;
            Harness.Wait(h.Vm.Discover.TargetProjectCommand.ExecuteAsync(null));
            card.IsExpanded = true;
            Harness.Until(() => card.ProjectScope && card.HasVersions);
            card.SelectedVersion = card.Versions.Single(v => v.Version == "1.0.0");
            Harness.Wait(card.PrimaryAsync());
            Harness.Until(() => card.IsInstalled && !card.Busy);
            card.IsExpanded = true;
            Harness.Until(() => card.CanUpdateOnlyHere);
            Shot(h, $"kham-pha-cap-nhat-theo-noi-{theme}");

            h.Window.Height = 900;
            Harness.Wait(card.RemoveCommand.ExecuteAsync(null));
            Harness.Until(() => true);
            h.Window.GetVisualDescendants().OfType<Avalonia.Controls.Button>().First(b => b.Name == "RemoveButton").FindAncestorOfType<Avalonia.Controls.ScrollViewer>()!.ScrollToEnd();
            Shot(h, $"kham-pha-go-theo-noi-{theme}");
            card.ConfirmRemove = false;
            h.Window.Height = 720;

            // Của tôi: một bản thừa, một bộ có bản mới.
            Harness.Wait(h.Vm.Services.Db(conn =>
            {
                new Toolbox.Core.Install.InstalledStore(conn).Add("mcp", "ai.autorfp/mcp", "0.9.0", null, null, null);
                var bundles = new Toolbox.Core.Install.BundleStore(conn);
                bundles.Add(bundles.Create("team"), Toolbox.Core.Install.Places.At(conn, "mcp", "ai.autorfp/mcp", Toolbox.Core.Clients.ClientScope.User)!.Id);
                return 0;
            }));
            h.Vm.Lens = Lens.Mine;
            Harness.Wait(h.Vm.Mine.RefreshAsync());
            Harness.Until(() => h.Vm.Mine.HasUnused);
            Shot(h, $"cua-toi-don-kho-{theme}");

            // Dự án: kiểm cập nhật skill.
            var src = Directory.CreateDirectory(Path.Combine(h.Dir, "src", "review-skill")).FullName;
            File.WriteAllText(Path.Combine(src, "SKILL.md"), "---\nname: review-skill\ndescription: Soát code.\n---\n\n# Bản 1\n");
            Toolbox.Core.Install.SkillInstaller.Install(src, "review-skill", ["codex"], Toolbox.Core.Clients.ClientScope.Project(web), Path.Combine(h.Dir, "src"), "local");
            File.WriteAllText(Path.Combine(src, "SKILL.md"), "---\nname: review-skill\ndescription: Soát code.\n---\n\n# Bản 2\n");
            h.Vm.Lens = Lens.Project;
            Harness.Wait(h.Vm.Project.OpenAsync(web));
            Harness.Wait(h.Vm.Project.CheckSkillsCommand.ExecuteAsync(null));
            Harness.Until(() => h.Vm.Project.HasSkillUpdates);
            Shot(h, $"du-an-kiem-skill-{theme}");
        }
        finally { Theme("default"); }
    }
}
