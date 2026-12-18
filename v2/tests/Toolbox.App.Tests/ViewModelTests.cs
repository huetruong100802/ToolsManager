using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Toolbox.App.ViewModels;

namespace Toolbox.App.Tests;

/// <summary>Omnibar (T-304), dải hoạt động (T-305), token (§5.7a).</summary>
public sealed class ViewModelTests
{
    [Theory]
    [InlineData("dong bo", "Đồng bộ catalog", true)]
    [InlineData("kta", "Kiểm tất cả", true)]
    [InlineData("MỞ CÀI", "Mở cài đặt", true)]
    [InlineData("xyz", "Kiểm tất cả", false)]
    public void Tim_mo_bo_dau(string q, string text, bool match) => Assert.Equal(match, PaletteViewModel.Fuzzy(q, text));

    [AvaloniaFact]
    public void Lenh_omnibar_bang_phim()
    {
        using var h = new Harness();
        h.Init();
        h.Window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        h.Window.KeyTextInput(">cai dat");
        Harness.Until(() => h.Vm.Palette.IsOpen && h.Vm.Palette.Items.Count > 0);
        Assert.Equal("Mở cài đặt", h.Vm.Palette.Items[0].Text);
        h.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Harness.Until(() => h.Vm.Lens == Lens.Settings);
        Assert.Equal("", h.Vm.Query);
        Assert.False(h.Vm.Palette.IsOpen);

        // ↑↓ chọn dòng, Esc đóng menu và xoá ô.
        h.Window.KeyTextInput(">");
        Harness.Until(() => h.Vm.Palette.Items.Count > 3);
        h.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.True(h.Vm.Palette.Items[1].IsSelected);
        h.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(h.Vm.Palette.IsOpen);
        Assert.Equal("", h.Vm.Query);
    }

    [AvaloniaFact]
    public void Chu_thuong_ngoai_kham_pha_tim_tren_tat_ca()
    {
        using var h = new Harness();
        h.Init();
        h.Vm.Lens = Lens.Mine;
        h.Vm.Query = "brave";
        Harness.Until(() => h.Vm.Palette.Items.Any(i => i.Group == "Khám phá"));
        Harness.Wait(h.Vm.Palette.RunSelectedAsync());
        Assert.Equal(Lens.Discover, h.Vm.Lens);
        Assert.Contains(h.Vm.Discover.Cards, c => c.IsExpanded && c.Name == "io.github.brave/brave-search-mcp-server");
    }

    [AvaloniaFact]
    public void Phim_mui_ten_space_esc_tren_the()
    {
        using var h = new Harness();
        h.Init();
        h.Window.Focus();
        h.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.Same(h.Vm.Discover.Cards[1], h.Vm.Discover.SelectedCard);
        h.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Assert.True(h.Vm.Discover.Cards[1].IsExpanded);
        h.Vm.Discover.Cards[2].IsExpanded = true; // chỉ một thẻ mở một lúc
        Assert.False(h.Vm.Discover.Cards[1].IsExpanded);
        h.Window.Focus();
        h.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.DoesNotContain(h.Vm.Discover.Cards, c => c.IsExpanded);
    }

    [AvaloniaFact]
    public void Dai_hoat_dong_loi_do_ctrl_J_thu_lai_huy()
    {
        using var h = new Harness();
        var attempts = 0;
        var gate = new TaskCompletionSource();
        var job = h.Vm.Activity.Run("Việc thử", async (j, ct) =>
        {
            attempts++;
            j.Write($"lần {attempts}");
            if (attempts == 1) throw new InvalidOperationException("hỏng");
            await gate.Task.WaitAsync(ct);
        });
        Harness.Until(() => job.State == JobState.Failed);
        Assert.StartsWith("Lỗi", job.ChipText);

        h.Window.Focus();
        h.Window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.Control);
        Assert.Same(job, h.Vm.Activity.Selected);
        Assert.True(h.Window.FindControl<Avalonia.Controls.Border>("LogPanel")!.IsVisible);

        job.RetryCommand.Execute(null);
        Harness.Until(() => job.State == JobState.Running);
        Assert.Equal(["lần 2"], job.Log);
        job.CancelCommand.Execute(null);
        Harness.Until(() => job.State == JobState.Cancelled);
        h.Window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.Control);
        Assert.False(h.Vm.Activity.IsPanelOpen);
    }

    [AvaloniaFact]
    public void Viec_xong_khong_loi_thi_bang_tu_thu()
    {
        using var h = new Harness();
        var gate = new TaskCompletionSource();
        var job = h.Vm.Activity.Run("Việc dài", (_, _) => gate.Task);
        job.OpenCommand.Execute(null);
        Assert.True(h.Vm.Activity.IsPanelOpen);
        gate.SetResult();
        Harness.Until(() => job.State == JobState.Done);
        Assert.False(h.Vm.Activity.IsPanelOpen);
    }

    /// <summary>§5.7a: ba bậc chữ và màu trạng thái đạt WCAG AA (≥ 4,5:1) trên nền, bề mặt, bề mặt phụ, cả sáng lẫn tối.</summary>
    [Fact]
    public void Token_dat_tuong_phan_AA()
    {
        var doc = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Tokens.axaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var theme in new[] { "Light", "Dark" })
        {
            var dict = doc.Descendants().Single(e => (string?)e.Attribute(x + "Key") == theme);
            var c = dict.Elements().ToDictionary(e => (string)e.Attribute(x + "Key")!, e => e.Value.Trim());
            // Hàng đang chọn nền AccentSoft; chữ nhấn (AccentText) trên mọi nền; chữ trên nút nhấn (OnAccent trên Accent).
            var pairs = from fg in new[] { "Text1", "Text2", "Text3", "Ok", "Warn", "Bad", "AccentText" }
                        from bg in new[] { "Bg", "BgTop", "Surface", "SurfaceAlt", "AccentSoft" }
                        select (fg, bg);
            foreach (var (fg, bg) in pairs.Append(("OnAccent", "Accent")))
            {
                var ratio = Contrast(c[$"Tb{fg}Color"], c[$"Tb{bg}Color"]);
                Assert.True(ratio >= 4.5, $"{theme}: {fg} trên {bg} = {ratio:0.00}:1 < 4,5:1");
            }
            // Màu nhấn của FluentTheme (App.axaml) phải trùng token, để nút accent và chữ nhấn cùng một màu.
            var app = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "App.axaml"));
            Assert.Contains($"x:Key=\"{theme}\" Accent=\"{c["TbAccentColor"]}\"", app);
        }
    }

    private static double Contrast(string a, string b)
    {
        static double L(string hex)
        {
            var m = Regex.Match(hex, "([0-9A-Fa-f]{6})$");
            var v = Convert.ToInt32(m.Groups[1].Value, 16);
            static double C(int c) { var s = c / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * C(v >> 16 & 255) + 0.7152 * C(v >> 8 & 255) + 0.0722 * C(v & 255);
        }
        var (l1, l2) = (L(a), L(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }
}
