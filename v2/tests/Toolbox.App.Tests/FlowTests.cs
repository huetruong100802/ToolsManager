using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Toolbox.App.ViewModels;
using Toolbox.Core.Clients;
using Toolbox.Core.Health;
using Toolbox.Core.Install;

namespace Toolbox.App.Tests;

/// <summary>
/// J1–J3 trên giao diện thật (headless), lái bằng phím như người dùng: T-302, T-303, T-304, T-305.
/// Đây là test tự động; tiêu chí "bấm tay, ghi thời gian" vẫn chờ chạy trên máy người dùng (plan §11 P3).
/// </summary>
public sealed class FlowTests
{
    private static void Type(Harness h, string text) => h.Window.KeyTextInput(text);
    private static void Key(Harness h, PhysicalKey k, RawInputModifiers m = RawInputModifiers.None) => h.Window.KeyPressQwerty(k, m);

    [AvaloniaFact]
    public void J1_chi_bang_ban_phim_tim_cai_noi_hai_client()
    {
        using var h = new Harness();
        h.Init();
        var sw = Stopwatch.StartNew();

        // 1. Ctrl+K, gõ tên.
        Key(h, PhysicalKey.K, RawInputModifiers.Control);
        Type(h, "autorfp");
        Harness.Until(() => h.Vm.Discover.Cards.Count == 1);
        Assert.Equal("ai.autorfp/mcp", h.Vm.Discover.Cards[0].Name);

        // 2. Enter: mở thẻ, con trỏ vào ô đầu (ô chọn api_host).
        Key(h, PhysicalKey.Enter);
        var card = h.Vm.Discover.Cards[0];
        Harness.Until(() => card.IsExpanded && h.Window.FocusManager?.GetFocusedElement() is ComboBox);
        var combo = (ComboBox)h.Window.FocusManager!.GetFocusedElement()!;

        // 3. Chọn giá trị bằng phím, Ctrl+Enter: Cài & Nối.
        Key(h, PhysicalKey.ArrowDown);
        Harness.Until(() => combo.SelectedItem is not null);
        Assert.Equal(Lens.Discover, h.Vm.Lens); // ↓ trong ô chọn không bị cửa sổ bắt
        var host = (string)combo.SelectedItem!;
        Key(h, PhysicalKey.Enter, RawInputModifiers.Control);
        try { Harness.Until(() => card.IsInstalled && !card.Busy); }
        catch (TimeoutException) { throw new Exception($"jobs={h.Vm.Activity.Jobs.Count} {string.Join("|", h.Vm.Activity.Jobs.SelectMany(j => j.Log))} value='{card.Inputs[0].Value}' combo={combo.SelectedItem} open={combo.IsDropDownOpen} focus={h.Window.FocusManager?.GetFocusedElement()} err={card.Error}"); }
        sw.Stop();

        Assert.Contains($"https://{host}/mcp", File.ReadAllText(h.CursorConfig));
        Assert.Contains($"https://{host}/mcp", File.ReadAllText(h.CodexConfig));
        Assert.Equal("Nối", card.PrimaryText);
        var job = h.Vm.Activity.Jobs.Last();
        Assert.Equal(JobState.Done, job.State);
        Assert.Contains("nối 2/2 client", job.ChipText);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), $"J1 mất {sw.Elapsed}");
        TestContext.Current.SendDiagnosticMessage($"J1 (headless, không kiểm sức khoẻ): {sw.ElapsedMilliseconds} ms");
    }

    [AvaloniaFact]
    public void Thieu_bien_bat_buoc_thi_bao_loi_khong_ghi_gi()
    {
        using var h = new Harness();
        h.Init();
        var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        card.IsExpanded = true;
        Harness.Wait(card.PrimaryAsync());
        Assert.False(card.IsInstalled);
        Assert.Contains("api_host", card.Error);
        Assert.False(File.Exists(h.CursorConfig));
        Assert.Equal(JobState.Failed, h.Vm.Activity.Jobs.Last().State);
    }

    [AvaloniaFact]
    public void J2_ap_bo_cho_du_an_thu_hai_them_client()
    {
        using var h = new Harness();
        h.Init();
        // Cài vào Cursor trước (chỉ một client).
        var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        card.IsExpanded = true;
        card.Inputs.Single().Value = "api.autorfp.ai";
        card.Clients.Single(c => c.Id == "codex").IsChecked = false;
        Harness.Wait(card.PrimaryAsync());
        Assert.False(File.Exists(h.CodexConfig));

        // Tạo bộ, thêm mục.
        h.Vm.Lens = Lens.Mine;
        Harness.Wait(h.Vm.Mine.RefreshAsync());
        h.Vm.Mine.BundleName = "Web";
        Harness.Wait(h.Vm.Mine.CreateBundleAsync());
        var item = h.Vm.Mine.InUse.Single();
        Harness.Wait(item.BundleTargets.Single().AddCommand.ExecuteAsync(null));
        Assert.Single(h.Vm.Mine.Bundles.Single().Bundle.Items);

        // Dự án thứ hai: # → Mở thư mục…
        var project = Directory.CreateDirectory(Path.Combine(h.Dir, "du-an-2")).FullName;
        h.Host.NextFolder = project;
        h.Vm.Query = "#";
        Harness.Until(() => h.Vm.Palette.Items.Any(i => i.Text == "Mở thư mục…"));
        Harness.Wait(h.Vm.Palette.Items.Single(i => i.Text == "Mở thư mục…").Run());
        Assert.Equal(project, h.Vm.Project.Path);

        // Thao tác: Áp… → (client đã tích sẵn, phạm vi dự án chọn sẵn) → Áp bộ.
        h.Vm.Lens = Lens.Mine;
        Harness.Wait(h.Vm.Mine.RefreshAsync());
        var bundle = h.Vm.Mine.Bundles.Single();
        bundle.StartApplyCommand.Execute(null);
        Assert.True(bundle.ProjectScope);
        Harness.Wait(bundle.ApplyCommand.ExecuteAsync(null));

        Assert.Contains("https://api.autorfp.ai/mcp", File.ReadAllText(Path.Combine(project, ".cursor", "mcp.json")));
        Assert.Contains("https://api.autorfp.ai/mcp", File.ReadAllText(Path.Combine(project, ".codex", "config.toml")));
        Assert.Contains("\"mcp:ai.autorfp/mcp\"", File.ReadAllText(Path.Combine(project, ".toolbox", "lock.json")));
        h.Vm.Lens = Lens.Project;
        Harness.Wait(h.Vm.Project.RefreshAsync());
        var need = Assert.Single(h.Vm.Project.Needs, n => n.Name == "ai.autorfp/mcp");
        Assert.Equal("Đủ", need.StateText);
        Assert.Contains("Cursor", h.Vm.Project.ClientsText);
        Assert.Equal(["Web"], Toolbox.Core.Projects.ProjectFile.Load(project)!.Bundles); // áp bộ ghi tên bộ, không ghi từng mục
    }

    [AvaloniaFact]
    public void J3_loi_401_noi_nguyen_nhan_va_mot_nut_sua()
    {
        using var h = new Harness();
        h.Init();
        var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        card.IsExpanded = true;
        card.Inputs.Single().Value = "api.autorfp.ai";
        Harness.Wait(card.PrimaryAsync());
        using (var conn = h.Vm.Services.Open())
        {
            var id = new InstalledStore(conn).Find("mcp", "ai.autorfp/mcp")!.Id;
            new HealthStore(conn).Record(id, new HealthResult(false, 0, [], 300, 0, "HTTP 401 Unauthorized", HealthCode.Unauthorized, "Kiểm lại token."));
        }

        // Của tôi: mục lên "Cần chú ý", nói nguyên nhân, một nút sửa.
        h.Vm.Lens = Lens.Mine;
        Harness.Wait(h.Vm.RefreshInstalledAsync());
        var mine = h.Vm.Mine.Attention.Single();
        Assert.Equal("Lỗi", mine.StatusText);
        Assert.StartsWith("Sai hoặc hết hạn token", mine.HealthText);
        Assert.Equal("Nhập lại giá trị", mine.FixText);

        // Bấm sửa: thẻ ở Khám phá mở ra, chế độ nhập lại; nhập giá trị mới, Lưu và nối lại → client được ghi lại.
        Harness.Wait(mine.FixCommand.ExecuteAsync(null));
        Assert.Equal(Lens.Discover, h.Vm.Lens);
        var again = h.Vm.Discover.Cards.Single(c => c.IsExpanded);
        Assert.True(again.ReenterMode);
        again.Inputs.Single().Value = "api.eu.autorfp.ai";
        Harness.Wait(again.SaveValuesCommand.ExecuteAsync(null));
        Assert.Contains("https://api.eu.autorfp.ai/mcp", File.ReadAllText(h.CursorConfig));
        Assert.Contains("https://api.eu.autorfp.ai/mcp", File.ReadAllText(h.CodexConfig));
        Assert.False(again.ReenterMode);
    }

    [AvaloniaFact]
    public void Thieu_runtime_nut_sua_chep_lenh_cai()
    {
        using var h = new Harness();
        h.Init();
        using (var conn = h.Vm.Services.Open())
        {
            var id = new InstalledStore(conn).Add("mcp", "io.github.brave/brave-search-mcp-server", "2.2.0", null, null, null);
            new HealthStore(conn).Record(id, new HealthResult(false, 0, [], 1, 0, "Không tìm thấy npx.", HealthCode.MissingRuntime, "mise use -g node@lts"));
        }
        Harness.Wait(h.Vm.RefreshInstalledAsync());
        var card = h.Vm.Discover.Cards.First(c => c.Name == "io.github.brave/brave-search-mcp-server");
        Assert.Equal("Lỗi", card.StatusText);
        Assert.Equal("Chép lệnh cài", card.FixText);
        Harness.Wait(card.FixCommand.ExecuteAsync(null));
        Assert.Equal("mise use -g node@lts", h.Host.Copied);
    }

    [AvaloniaFact]
    public void Lech_cho_chon_giu_ban_nao_va_nhan_quan_ly()
    {
        using var h = new Harness();
        h.Init();
        var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        card.IsExpanded = true;
        card.Inputs.Single().Value = "api.autorfp.ai";
        Harness.Wait(card.PrimaryAsync());
        File.WriteAllText(h.CursorConfig, File.ReadAllText(h.CursorConfig).Replace("api.autorfp.ai", "sua-tay.example"));
        File.AppendAllText(h.CodexConfig, "\n[mcp_servers.tu-them]\ncommand = \"uvx\"\nargs = [\"mcp-server-fetch\"]\n");

        h.Vm.Lens = Lens.Mine;
        Harness.Wait(h.Vm.Mine.RefreshAsync());
        var item = h.Vm.Mine.Attention.Single();
        Assert.Equal("Lệch", item.StatusText);
        var drifted = item.Connections.Single(c => c.IsDrifted);
        Harness.Wait(drifted.RewriteCommand.ExecuteAsync(null));
        Assert.Contains("https://api.autorfp.ai/mcp", File.ReadAllText(h.CursorConfig));
        Assert.Empty(h.Vm.Mine.Attention);

        var u = h.Vm.Mine.Unmanaged.Single();
        Assert.Equal("tu-them", u.Title);
        Harness.Wait(u.AdoptCommand.ExecuteAsync(null));
        Assert.Empty(h.Vm.Mine.Unmanaged);
        Assert.Contains(h.Vm.Mine.InUse, c => c.Name == "tu-them" && c.Meta.Contains("nhận quản lý"));

        // Lọc theo client bằng omnibar @.
        h.Vm.Query = "@curs";
        Harness.Until(() => h.Vm.Palette.Items.Count == 1);
        Harness.Wait(h.Vm.Palette.RunSelectedAsync());
        Assert.Equal("cursor", h.Vm.Mine.FilterClient);
        Assert.DoesNotContain(h.Vm.Mine.InUse, c => c.Name == "tu-them");
    }

    [AvaloniaFact]
    public void Go_tu_the_can_bam_hai_lan()
    {
        using var h = new Harness();
        h.Init();
        var card = h.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        card.IsExpanded = true;
        card.Inputs.Single().Value = "api.autorfp.ai";
        Harness.Wait(card.PrimaryAsync());
        Harness.Wait(card.RemoveCommand.ExecuteAsync(null));
        Assert.True(card.ConfirmRemove);
        Assert.True(card.IsInstalled);
        Harness.Wait(card.RemoveCommand.ExecuteAsync(null));
        Assert.False(card.IsInstalled);
        Assert.DoesNotContain("autorfp", File.ReadAllText(h.CursorConfig));
    }

    /// <summary>
    /// J4 (T-401) trên giao diện: máy A cài cho dự án (ghi project.toml + lock trong repo), máy B (thư mục dữ liệu khác) mở cùng repo:
    /// thấy thiếu gì, phải tin dự án, có giá trị thì một nút "Cài đủ"; file của repo không đổi.
    /// </summary>
    [AvaloniaFact]
    public void J4_may_thu_hai_mo_du_an_tin_roi_cai_du()
    {
        using var a = new Harness();
        using var b = new Harness();
        var project = Directory.CreateDirectory(Path.Combine(a.Dir, "repo")).FullName;

        // Máy A: cài + nối cho dự án.
        a.Init();
        Harness.Wait(a.Vm.Project.OpenAsync(project));
        var card = a.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        card.IsExpanded = true;
        card.ProjectScope = true;
        card.Inputs[0].Value = "api.eu.autorfp.ai";
        Harness.Wait(card.PrimaryCommand.ExecuteAsync(null));
        Harness.Until(() => card.IsInstalled && !card.Busy);
        var toml = File.ReadAllText(Path.Combine(project, ".toolbox", "project.toml"));
        var lockText = File.ReadAllText(Path.Combine(project, ".toolbox", "lock.json"));

        // Máy B: mở dự án ở lăng kính Dự án.
        b.Init();
        Harness.Wait(b.Vm.Project.OpenAsync(project));
        b.Vm.Lens = Lens.Project;
        Harness.Wait(b.Vm.Project.RefreshAsync());
        var need = Assert.Single(b.Vm.Project.Needs);
        Assert.Equal("Cần nhập giá trị", need.StateText);
        Assert.True(b.Vm.Project.ShowTrustBanner);
        Assert.False(b.Vm.Project.CanInstallAll);

        // "Mở thẻ để nhập": sang Khám phá, thẻ mở, phạm vi dự án chọn sẵn.
        Harness.Wait(need.ActCommand.ExecuteAsync(null));
        Assert.Equal(Lens.Discover, b.Vm.Lens);
        var bCard = b.Vm.Discover.Cards.First(c => c.Name == "ai.autorfp/mcp");
        Assert.True(bCard.IsExpanded);
        Assert.True(bCard.ProjectScope);

        // Hoặc đặt biến môi trường cùng tên, rồi tin dự án và Cài đủ.
        b.Env["api_host"] = "api.us.autorfp.ai";
        b.Vm.Lens = Lens.Project;
        Harness.Wait(b.Vm.Project.RefreshAsync());
        Assert.Equal("Cần cài", b.Vm.Project.Needs.Single().StateText);
        Assert.False(b.Vm.Project.CanInstallAll);
        Harness.Wait(b.Vm.Project.TrustCommand.ExecuteAsync(null));
        Assert.False(b.Vm.Project.ShowTrustBanner);
        Assert.True(b.Vm.Project.CanInstallAll);
        Harness.Wait(b.Vm.Project.InstallAllCommand.ExecuteAsync(null));
        Harness.Until(() => b.Vm.Project.Needs.Count == 1 && b.Vm.Project.Needs[0].StateText == "Đủ");

        Assert.Equal(JobState.Done, b.Vm.Activity.Jobs.Last().State);
        Assert.Contains("https://api.us.autorfp.ai/mcp", File.ReadAllText(Path.Combine(project, ".cursor", "mcp.json")));
        Assert.Equal(toml, File.ReadAllText(Path.Combine(project, ".toolbox", "project.toml")));
        Assert.Equal(lockText, File.ReadAllText(Path.Combine(project, ".toolbox", "lock.json")));
    }

    /// <summary>
    /// T-501 trên giao diện: thêm agent ở Cài đặt (phạm vi dự án đang mở, chế độ hỏi), đổi chế độ, đề xuất của agent hiện ở
    /// Của tôi › Cần chú ý; duyệt chạy một lần / luôn / từ chối; duyệt đề xuất cài mở Khám phá (không cài); gỡ agent.
    /// </summary>
    [AvaloniaFact]
    public void Cai_skill_toolbox_cho_agent_o_cai_dat()
    {
        using var h = new Harness();
        h.Init();
        var repo = Directory.CreateDirectory(Path.Combine(h.Dir, "repo")).FullName;
        Harness.Wait(h.Vm.Services.Db(conn => new Toolbox.Core.Agents.AgentStore(conn).Add("claude-code", repo, Toolbox.Core.Agents.AgentMode.Ask)));
        h.Vm.Lens = Lens.Settings;
        Harness.Wait(h.Vm.Settings.RefreshAsync(), 60_000); // dò runtime có khi chậm trên máy CI lạnh
        var row = Assert.Single(h.Vm.Settings.Agents);
        Assert.Equal("Claude Code", Named<ComboBox>(h, "SkillClientBox").SelectedItem);
        Assert.StartsWith("Chưa cài skill toolbox cho Claude Code", Named<TextBlock>(h, "SkillStatus").Text);
        Assert.False(Named<Button>(h, "RemoveSkillButton").IsVisible);

        Named<Button>(h, "InstallSkillButton").Command!.Execute(null);
        var md = Path.Combine(repo, ".claude", "skills", "toolbox", "SKILL.md");
        Assert.Contains("--agent claude-code", File.ReadAllText(md));
        Assert.True(row.SkillInstalled);
        Assert.Equal("Cài lại skill", Named<Button>(h, "InstallSkillButton").Content);
        Assert.StartsWith("Skill toolbox đã cài cho Claude Code", row.SkillText);

        row.SkillClient = "Codex"; // đổi client thì trạng thái theo client đó
        Assert.False(row.SkillInstalled);
        row.SkillClient = "Claude Code";
        Assert.True(row.SkillInstalled);
        Named<Button>(h, "RemoveSkillButton").Command!.Execute(null);
        Assert.False(File.Exists(md));
        Assert.False(row.SkillInstalled);
    }

    [AvaloniaFact]
    public void Nhap_du_lieu_v1_o_cai_dat()
    {
        using var h = new Harness();
        h.Init();
        var repo = Directory.CreateDirectory(Path.Combine(h.Dir, "repo")).FullName;
        var v1 = Directory.CreateDirectory(Path.Combine(h.Dir, "v1")).FullName;
        h.Vm.Lens = Lens.Settings;
        Harness.Wait(h.Vm.Settings.RefreshAsync(), 60_000); // dò runtime có khi chậm trên máy CI lạnh
        Named<TextBox>(h, "V1DirBox").Text = v1;
        Named<Button>(h, "ImportV1Button").Command!.Execute(null);
        Harness.Until(() => h.Vm.Settings.ImportV1Error is not null);
        Assert.Contains("Không thấy", Named<TextBlock>(h, "ImportV1Error").Text);

        var ws = new System.Text.Json.Nodes.JsonObject
        {
            ["workspaces"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = "w1", ["name"] = "Repo", ["path"] = repo, ["bindings"] = new System.Text.Json.Nodes.JsonArray(),
                ["customs"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["id"] = "c1", ["label"] = "Build", ["commandLine"] = "echo build" }),
                ["stacks"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = "s1", ["label"] = "Dev",
                    ["steps"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["kind"] = "custom", ["action"] = "c1", ["wait"] = "exit" }),
                }),
            }),
        };
        File.WriteAllText(Path.Combine(v1, "workspaces.json"), ws.ToJsonString());
        Named<Button>(h, "ImportV1Button").Command!.Execute(null);
        Harness.Until(() => h.Vm.Settings.ImportV1Text is not null);
        Assert.Null(h.Vm.Settings.ImportV1Error);
        Assert.StartsWith("Đã chuyển 4 mục, bỏ qua 0", Named<TextBlock>(h, "ImportV1Status").Text);
        Assert.Contains("run = \"echo build\"", File.ReadAllText(Path.Combine(repo, "mise.toml")));
        Assert.True(File.Exists(h.Vm.Settings.ImportV1Report));
        Assert.False(Harness.Wait(h.Vm.Services.Db(conn => new Toolbox.Core.ProjectStore(conn).IsTrusted(repo))));
    }

    [AvaloniaFact]
    public void Cai_lenh_toolbox_o_cai_dat()
    {
        using var h = new Harness();
        h.Init();
        var bin = Path.Combine(h.Dir, "bin");
        h.Vm.Lens = Lens.Settings;
        Harness.Wait(h.Vm.Settings.RefreshAsync(), 60_000); // dò runtime có khi chậm trên máy CI lạnh
        Assert.False(h.Vm.Settings.ShimInstalled);
        Assert.StartsWith("Chưa cài", Named<TextBlock>(h, "ShimStatus").Text);
        Assert.False(Named<Button>(h, "RemoveShimButton").IsVisible);

        Named<Button>(h, "InstallShimButton").Command!.Execute(null);
        Assert.True(h.Vm.Settings.ShimInstalled);
        Assert.True(File.Exists(Path.Combine(bin, "toolbox")));
        Assert.Equal((Path.GetFullPath(bin), true), Assert.Single(h.PathCalls));
        Assert.Equal("Cài lại", Named<Button>(h, "InstallShimButton").Content);
        Assert.NotNull(h.Vm.Settings.ShimHint); // thư mục tạm không có trong PATH

        Named<Button>(h, "RemoveShimButton").Command!.Execute(null);
        Assert.False(File.Exists(Path.Combine(bin, "toolbox")));
        Assert.Equal((Path.GetFullPath(bin), false), h.PathCalls[1]);

        // File toolbox của người dùng: không ghi đè, báo lỗi.
        File.WriteAllText(Path.Combine(bin, "toolbox"), "#!/bin/sh\necho rieng\n");
        Named<Button>(h, "InstallShimButton").Command!.Execute(null);
        Assert.Contains("không ghi đè", h.Vm.Settings.ShimError);
        Assert.Equal("#!/bin/sh\necho rieng\n", File.ReadAllText(Path.Combine(bin, "toolbox")));
    }

    [AvaloniaFact]
    public void Agent_quan_ly_o_cai_dat_va_duyet_de_xuat_o_cua_toi()
    {
        using var h = new Harness();
        h.Init();
        var repo = Directory.CreateDirectory(Path.Combine(h.Dir, "repo")).FullName;
        Harness.Wait(h.Vm.Project.OpenAsync(repo));

        h.Vm.Lens = Lens.Settings;
        Harness.Wait(h.Vm.Settings.RefreshAsync(), 60_000); // dò runtime có khi chậm trên máy CI lạnh
        Assert.True(h.Vm.Settings.NewAgentProjectScope);
        h.Vm.Settings.NewAgentName = "claude-code";
        Harness.Wait(h.Vm.Settings.AddAgentAsync());
        var row = Assert.Single(h.Vm.Settings.Agents);
        Assert.Equal(Toolbox.Core.Agents.AgentMode.Ask, row.Agent.Mode);
        Assert.Equal(repo, row.Agent.ProjectPath);
        h.Vm.Settings.NewAgentName = "Claude-Code";
        Harness.Wait(h.Vm.Settings.AddAgentAsync());
        Assert.NotNull(h.Vm.Settings.AgentError); // trùng tên
        Assert.Single(h.Vm.Settings.Agents);

        var args = new Dictionary<string, string?> { ["project"] = repo, ["task"] = "build" };
        string? Ask() => Harness.Wait(h.Vm.Services.Db(conn =>
            Toolbox.Core.Agents.RunApprovals.Check(conn, new Toolbox.Core.Agents.AgentStore(conn).Find("claude-code")!, "run_task", args, repo)));
        Assert.NotNull(Ask());
        Harness.Wait(h.Vm.Services.Db(conn => new Toolbox.Core.Agents.ProposalStore(conn).Add(
            new Toolbox.Core.Agents.AgentStore(conn).Find("claude-code")!, Toolbox.Core.Agents.ProposalKind.Install, "ai.autorfp/mcp", reason: "cần RFP")));

        // Đề xuất đến từ tiến trình khác (MCP): chip "Chờ duyệt" ở dải hoạt động.
        Harness.Wait(h.Vm.CheckProposalsAsync());
        Assert.Contains(h.Vm.Activity.Jobs, j => j.ChipText == "Chờ duyệt · claude-code xin chạy build");
        Assert.Contains(h.Vm.Activity.Jobs, j => j.ChipText == "Chờ duyệt · claude-code đề xuất cài ai.autorfp/mcp");
        var chips = h.Vm.Activity.Jobs.Count;
        Harness.Wait(h.Vm.CheckProposalsAsync());
        Assert.Equal(chips, h.Vm.Activity.Jobs.Count); // không báo lại

        h.Vm.Lens = Lens.Mine;
        Harness.Wait(h.Vm.Mine.RefreshAsync());
        Assert.True(h.Vm.Mine.HasAttention);
        Assert.Equal(2, h.Vm.Mine.Proposals.Count);
        Assert.Equal(2, Named<ItemsControl>(h, "ProposalList").ItemCount);

        // Chạy: một lần → agent gọi lại chạy được đúng một lần.
        var run = h.Vm.Mine.Proposals.Single(p => p.IsRun);
        Assert.Contains("run_task", run.Detail);
        Harness.Wait(run.ApproveCommand.ExecuteAsync(null));
        Assert.Null(Ask());
        Assert.NotNull(Ask());
        // Luôn cho → không hỏi lại.
        Harness.Wait(h.Vm.Mine.RefreshAsync());
        Harness.Wait(h.Vm.Mine.Proposals.Single(p => p.IsRun).AlwaysCommand.ExecuteAsync(null));
        Assert.Null(Ask());
        Assert.Null(Ask());

        // Cài: duyệt không cài, chỉ mở thẻ của mục ở Khám phá; agent của dự án → mở đúng dự án, chọn sẵn "Cài cho dự án".
        var install = h.Vm.Mine.Proposals.Single(p => !p.IsRun);
        Harness.Wait(install.ApproveCommand.ExecuteAsync(null));
        Assert.Equal(Lens.Discover, h.Vm.Lens);
        Assert.Equal("ai.autorfp/mcp", h.Vm.Discover.OpenCard?.Name);
        Assert.Equal(Path.GetFullPath(repo), h.Vm.Project.Path);
        Assert.True(h.Vm.Discover.OpenCard!.ProjectScope);
        Assert.True(h.Vm.Discover.ForProject);
        Assert.Empty(Harness.Wait(h.Vm.Services.Db(conn => new Toolbox.Core.Install.InstalledStore(conn).List())));
        Assert.Empty(h.Vm.Mine.Proposals);

        // Cài đặt: lệnh đã cho luôn, đổi chế độ sang cấm, quên, gỡ.
        h.Vm.Lens = Lens.Settings;
        Harness.Wait(h.Vm.Settings.RefreshAsync(), 60_000); // dò runtime có khi chậm trên máy CI lạnh
        row = h.Vm.Settings.Agents.Single();
        Assert.Equal(1, row.Allowed);
        row.Mode = h.Vm.Settings.AgentModes[(int)Toolbox.Core.Agents.AgentMode.Deny];
        Harness.Until(() => h.Vm.Settings.Agents.Single().Agent.Mode == Toolbox.Core.Agents.AgentMode.Deny);
        Assert.Equal(Toolbox.Core.Agents.RunApprovals.DeniedMessage, Ask());
        Harness.Wait(h.Vm.Settings.Agents.Single().ForgetCommand.ExecuteAsync(null));
        Assert.Equal(0, h.Vm.Settings.Agents.Single().Allowed);
        Harness.Wait(h.Vm.Settings.Agents.Single().RemoveCommand.ExecuteAsync(null));
        Assert.Empty(h.Vm.Settings.Agents);
        Assert.Contains(Harness.Wait(h.Vm.Services.Db(conn => new Toolbox.Core.Agents.ActivityLog(conn).Read())), e => e.Action == "approve");
    }

    /// <summary>T-402 trên giao diện: dự án Go → thấy stack, tạo mise.toml mẫu (mở cho xem), không ghi đè lần hai, nút tìm công cụ theo stack.</summary>
    [AvaloniaFact]
    public void Du_an_phat_hien_stack_va_tao_mise_toml()
    {
        using var h = new Harness();
        h.Init();
        var repo = Directory.CreateDirectory(Path.Combine(h.Dir, "svc")).FullName;
        File.WriteAllText(Path.Combine(repo, "go.mod"), "module example.com/svc\n\ngo 1.24\n");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        File.WriteAllText(Path.Combine(repo, ".git", "HEAD"), "ref: refs/heads/main\n");
        Harness.Wait(h.Vm.Project.OpenAsync(repo));
        Assert.False(h.Vm.Project.CanCreateCi); // chưa có mise.toml
        var chip = Assert.Single(h.Vm.Project.Stacks);
        Assert.Equal("Go", chip.Text);
        Assert.True(h.Vm.Project.CanCreateMise);

        Harness.Wait(h.Vm.Project.CreateMiseCommand.ExecuteAsync(null));
        var mise = Path.Combine(repo, "mise.toml");
        Assert.Contains("go = \"1.24\"", File.ReadAllText(mise));
        Assert.Contains(mise, h.Host.Opened);
        Assert.True(h.Vm.Project.HasMise);
        Assert.False(h.Vm.Project.CanCreateMise);

        // T-406: mise.toml mẫu có task ci → tạo workflow GitHub Actions, mở cho xem, không ghi đè lần hai.
        Assert.True(h.Vm.Project.CanCreateCi);
        Harness.Wait(h.Vm.Project.CreateCiCommand.ExecuteAsync(null));
        var ci = Path.Combine(repo, ".github", "workflows", "ci.yml");
        Assert.Equal(Toolbox.Core.Flow.CiWorkflow.Render("main"), File.ReadAllText(ci));
        Assert.Contains(ci, h.Host.Opened);
        Assert.False(h.Vm.Project.CanCreateCi);

        chip.FindCommand.Execute(null);
        Assert.Equal(Lens.Discover, h.Vm.Lens);
        Assert.Equal("golang", h.Vm.Query);
    }

    internal const string WorkflowSample = """
        # monorepo: api .NET, web Angular
        [tools]
        dotnet = "10"

        [tasks."install:web"]
        run = "npm ci"
        dir = "{{config_root}}/web"

        [tasks."build:web"]
        run = "npx ng build"
        depends = ["install:web"]
        dir = "{{config_root}}/web"

        [tasks."build:api"]
        run = "dotnet build api"   # giữ chú thích

        [tasks.build]
        depends = ["build:*"]
        run = "echo xong"

        [tasks.test]
        run = "dotnet test api"
        depends = ["build"]

        [tasks.ci]
        depends = ["build", "test"]
        run = "echo ci"

        """;

    [AvaloniaFact]
    public void Workflow_so_do_sua_duoc_va_giu_dinh_dang()
    {
        using var h = new Harness();
        h.Init();
        var repo = Directory.CreateDirectory(Path.Combine(h.Dir, "mono")).FullName;
        var mise = Path.Combine(repo, "mise.toml");
        File.WriteAllText(mise, WorkflowSample);
        Harness.Wait(h.Vm.Project.OpenAsync(repo));
        h.Vm.Lens = Lens.Project;
        Harness.Until(() => NamedOrNull<Button>(h, "OpenWorkflowButton") is { IsEffectivelyVisible: true });
        Named<Button>(h, "OpenWorkflowButton").Command!.Execute(null);
        var wf = h.Vm.Project.Workflow;
        Assert.True(h.Vm.Project.IsWorkflowOpen);

        // Sơ đồ: 6 nút trên giao diện, cột theo độ sâu; build:* giải ra hai cạnh.
        Harness.Until(() => NodeButtons(h).Count == 6);
        Assert.Equal("6 task, 6 phụ thuộc", wf.Summary);
        var x = wf.Nodes.ToDictionary(n => n.Name, n => n.X);
        Assert.True(x["install:web"] < x["build:web"] && x["build:web"] < x["build"] && x["build"] < x["test"] && x["test"] < x["ci"]);
        Assert.Equal(x["install:web"], x["build:api"]);
        Assert.Equal(6, wf.Edges.Count);

        // Bấm nút "build:api": bảng sửa nở bên dưới; cạnh của nó nổi bật.
        Click(h, "build:api");
        Assert.True(Named<Grid>(h, "Editor").IsEffectivelyVisible);
        Assert.Contains(wf.Edges, e => e.Highlight);
        // Không được chờ task đang chờ nó (build, test, ci): tránh vòng.
        Assert.Equal(["install:web", "build:web"], wf.Candidates);
        Named<TextBox>(h, "TimeoutBox").Text = "5m";
        Named<TextBox>(h, "RunBox").Text = "dotnet restore api\ndotnet build api --no-restore";
        Named<Button>(h, "SaveTaskButton").Command!.Execute(null);
        var text = File.ReadAllText(mise);
        Assert.Contains("timeout = \"5m\"", text);
        Assert.Contains("run = [\"dotnet restore api\", \"dotnet build api --no-restore\"]", text);
        Assert.StartsWith("# monorepo: api .NET, web Angular\n[tools]\ndotnet = \"10\"\n\n[tasks.\"install:web\"]", text.Replace("\r", ""));
        Assert.Equal("Đã lưu task build:api.", wf.Message);

        // Nối: build:api chờ install:web.
        wf.Candidate = "install:web";
        Named<Button>(h, "AddNeedButton").Command!.Execute(null);
        Assert.Contains("depends = [\"install:web\"]", File.ReadAllText(mise));
        Assert.Equal(7, wf.Edges.Count);

        // Thêm task mới từ hàng dưới sơ đồ, rồi cho ci chờ nó.
        h.Vm.Escape();
        Assert.True(Named<Grid>(h, "AddTaskRow").IsEffectivelyVisible);
        Named<TextBox>(h, "NewNameBox").Text = "lint:web";
        Named<TextBox>(h, "NewRunBox").Text = "npx ng lint";
        Named<Button>(h, "AddTaskButton").Command!.Execute(null);
        Assert.Equal("lint:web", wf.SelectedName);
        Harness.Until(() => NodeButtons(h).Count == 7);
        Click(h, "ci");
        wf.Candidate = "lint:web";
        wf.AddNeedCommand.Execute(null);
        Assert.Equal(["build", "test", "lint:web"], Toolbox.Core.Flow.MiseFile.Load(mise).Get("ci")!.Depends);

        // Bỏ phụ thuộc bằng chip.
        wf.Needs.Single(n => n.Text == "test").RemoveCommand.Execute(null);
        Assert.Equal(["build", "lint:web"], Toolbox.Core.Flow.MiseFile.Load(mise).Get("ci")!.Depends);

        // File đổi ngoài Toolbox (ví dụ sửa trong editor): không ghi đè, tải lại.
        File.AppendAllText(mise, "\n[tasks.tay]\nrun = \"echo tay\"\n");
        wf.EditDescription = "CI";
        wf.SaveCommand.Execute(null);
        Assert.Contains("đổi ngoài Toolbox", wf.Message);
        Assert.Contains(wf.Nodes, n => n.Name == "tay");
        Assert.DoesNotContain("description = \"CI\"", File.ReadAllText(mise));

        // Xoá task: bỏ khỏi danh sách chờ của task khác; giữ chú thích nơi khác.
        Click(h, "lint:web");
        wf.DeleteCommand.Execute(null);
        Assert.Equal(["build"], Toolbox.Core.Flow.MiseFile.Load(mise).Get("ci")!.Depends);
        Assert.Contains("# giữ chú thích", File.ReadAllText(mise));
        Assert.False(wf.HasSelection);

        // Esc: quay lại dự án.
        Key(h, PhysicalKey.Escape);
        Assert.False(h.Vm.Project.IsWorkflowOpen);
    }

    /// <summary>Tiến trình giả cho lớp chạy: kịch bản theo tên task.</summary>
    internal sealed class FakeProcess(Action<string> onLine) : Toolbox.Core.Flow.IFlowProcess
    {
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> Exited => _exit.Task;
        public bool Killed { get; private set; }
        public void Emit(string line) => onLine(line);
        public void Exit(int code) => _exit.TrySetResult(code);
        public void Kill() { Killed = true; _exit.TrySetResult(137); }
    }

    internal static Toolbox.Core.Flow.FlowLauncher FakeLauncher(System.Collections.Concurrent.ConcurrentDictionary<string, FakeProcess> started) => (dir, task, onLine) =>
    {
        var p = new FakeProcess(onLine);
        started[task] = p;
        _ = Task.Run(() =>
        {
            if (task == "api") p.Emit("info: Now listening on: http://localhost:5000"); // dịch vụ: chạy tới khi bị dừng
            else { p.Emit(task + " ok"); p.Exit(0); }
        });
        return p;
    };

    internal const string RunSample = """
        [tasks.api]
        run = "dotnet run --project api"
        [tasks.smoke]
        run = "curl -f localhost:5000/health"
        depends = ["api"]
        [tasks.lint]
        run = "dotnet format --verify-no-changes"
        """;

    internal const string RunFlow = """
        # phần chỉ Toolbox
        [task.api]
        ready_log = "Now listening on"

        [[task.api.rule]]
        on = "exited"
        do = "note"
        """;

    [AvaloniaFact]
    public void Workflow_chay_can_tin_cho_log_dich_vu_roi_dung()
    {
        using var h = new Harness();
        h.Init();
        var started = new System.Collections.Concurrent.ConcurrentDictionary<string, FakeProcess>();
        h.Vm.Services.Launcher = FakeLauncher(started);
        var repo = Directory.CreateDirectory(Path.Combine(h.Dir, "svc")).FullName;
        File.WriteAllText(Path.Combine(repo, "mise.toml"), RunSample);
        Directory.CreateDirectory(Path.Combine(repo, ".toolbox"));
        File.WriteAllText(Path.Combine(repo, ".toolbox", "flow.toml"), RunFlow);
        Harness.Wait(h.Vm.Project.OpenAsync(repo));
        h.Vm.Lens = Lens.Project;
        h.Vm.Project.OpenWorkflow();
        var wf = h.Vm.Project.Workflow;
        Harness.Until(() => NodeButtons(h).Count == 3);

        // Dấu "chỉ trong Toolbox" trên nút api (§5.5).
        var api = wf.Nodes.Single(n => n.Name == "api");
        Assert.True(api.HasToolboxPart);
        Assert.Contains("chờ dòng log \"Now listening on\"", api.ToolboxTip);
        Assert.False(wf.Nodes.Single(n => n.Name == "lint").HasToolboxPart);

        // R-33: chưa tin thì không chạy gì.
        Assert.True(Named<Button>(h, "TrustFromGraphButton").IsEffectivelyVisible);
        Named<Button>(h, "RunAllButton").Command!.Execute(null);
        Assert.Contains("chưa được tin", wf.Message);
        Assert.Empty(started);

        Harness.Wait(wf.TrustCommand.ExecuteAsync(null));
        Assert.False(wf.NeedsTrust);

        // Chạy tới smoke: api bật trước, smoke chỉ bật sau khi api in dòng sẵn sàng; lint không chạy.
        Click(h, "smoke");
        Assert.Equal("Chạy tới smoke", Named<Button>(h, "RunToButton").Content);
        Named<Button>(h, "RunToButton").Command!.Execute(null);
        Harness.Until(() => !wf.IsRunning && wf.HasRunText);
        Assert.Equal(["api", "smoke"], started.Keys.Order());
        Assert.Equal("sẵn sàng · :5000", wf.Nodes.Single(n => n.Name == "api").StateText);
        Assert.Equal("xong", wf.Nodes.Single(n => n.Name == "smoke").StateText);
        Assert.Equal("", wf.Nodes.Single(n => n.Name == "lint").StateText);
        Assert.Contains("dịch vụ còn chạy: api", wf.RunText);
        Assert.True(Named<Button>(h, "StopRunButton").IsEffectivelyVisible);
        var job = h.Vm.Activity.Jobs.Last();
        Harness.Until(() => job.Log.Contains("[smoke] smoke ok"));
        Assert.Equal("Chạy tới smoke · svc", job.Title);

        // Dừng: tắt dịch vụ; quy tắc exited không báo vì người dùng dừng.
        Named<Button>(h, "StopRunButton").Command!.Execute(null);
        Harness.Until(() => !wf.HasLiveProcesses);
        Assert.True(started["api"].Killed);
        Assert.Equal("đã dừng", wf.Nodes.Single(n => n.Name == "api").StateText);
        Assert.Empty(wf.RunNotes);

        // Sửa dòng log sẵn sàng ở bảng sửa: ghi flow.toml, giữ chú thích.
        Click(h, "api");
        Named<TextBox>(h, "ReadyLogBox").Text = "Application started";
        Named<Button>(h, "SaveTaskButton").Command!.Execute(null);
        var flow = File.ReadAllText(Path.Combine(repo, ".toolbox", "flow.toml"));
        Assert.Contains("ready_log = \"Application started\"", flow);
        Assert.StartsWith("# phần chỉ Toolbox", flow);

        // Lần chạy ghi vào cơ sở dữ liệu, hiện ở lăng kính Dự án; log có tên task. Trạng thái cuối được ghi ở nền sau khi
        // sơ đồ báo xong, nên chờ việc ở dải hoạt động kết thúc rồi mới mở lăng kính Dự án.
        Harness.Until(() => job.State != JobState.Running);
        h.Vm.Escape();
        h.Vm.Escape();
        Assert.False(h.Vm.Project.IsWorkflowOpen);
        Harness.Until(() => h.Vm.Project.Runs.Count == 1);
        var row = h.Vm.Project.Runs[0];
        Assert.Equal("Chạy tới smoke", row.Title);
        Assert.Equal("xong", row.StatusText);
        Assert.True(row.HasLog);
    }

    internal static T? NamedOrNull<T>(Harness h, string name) where T : Control =>
        h.Window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    internal static T Named<T>(Harness h, string name) where T : Control =>
        NamedOrNull<T>(h, name) ?? throw new InvalidOperationException("Không thấy " + name);

    internal static List<Button> NodeButtons(Harness h) =>
        h.Window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("node") && b.IsEffectivelyVisible).ToList();

    internal static void Click(Harness h, string task)
    {
        Harness.Until(() => NodeButtons(h).Any(b => (b.DataContext as FlowNodeViewModel)?.Name == task));
        NodeButtons(h).First(b => ((FlowNodeViewModel)b.DataContext!).Name == task).Command!.Execute(null);
        Harness.Until(() => h.Vm.Project.Workflow.SelectedName == task);
    }
}
