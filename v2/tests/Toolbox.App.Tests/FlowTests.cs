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
        Assert.Contains(h.Vm.Project.Tools, t => t.StartsWith("ai.autorfp/mcp · ", StringComparison.Ordinal) && t.Contains("Cursor") && t.Contains("Codex"));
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
}
