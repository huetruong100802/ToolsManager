using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Toolbox.App.ViewModels;

namespace Toolbox.App.Tests;

/// <summary>T-301: khung cửa sổ (§5.1, §5.8).</summary>
public sealed class MainWindowTests
{
    [AvaloniaFact]
    public void Khung_co_omnibar_ba_lang_kinh_dai_hoat_dong_khong_sidebar()
    {
        using var h = new Harness();
        h.Init();
        var w = h.Window;
        Assert.NotNull(w.FindControl<TextBox>("Omnibar"));
        // Dock biểu tượng: nhãn ở AutomationProperties.Name (trình đọc màn hình) và ToolTip, không ở chữ trên nút.
        var lenses = w.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.Classes.Contains("lens"))
            .Select(b => Avalonia.Automation.AutomationProperties.GetName(b)).ToList();
        Assert.Equal(["Khám phá", "Của tôi", "Dự án"], lenses);
        Assert.All(w.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.Classes.Contains("lens")), b => Assert.IsNotType<string>(b.Content));
        Assert.Empty(w.GetVisualDescendants().OfType<SplitView>());
        Assert.NotNull(w.FindControl<ItemsControl>("ActivityChips"));
        Assert.Equal(5, h.Vm.Discover.Cards.Count);
    }

    [AvaloniaFact]
    public void Ctrl_K_va_Ctrl_so_doi_lang_kinh()
    {
        using var h = new Harness();
        h.Init();
        var omnibar = h.Window.FindControl<TextBox>("Omnibar")!;
        h.Window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        Assert.True(omnibar.IsFocused);
        h.Window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
        Assert.Equal(Lens.Mine, h.Vm.Lens);
        h.Window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.Control);
        Assert.Equal(Lens.Project, h.Vm.Lens);
        h.Window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
        Assert.Equal(Lens.Discover, h.Vm.Lens);
    }

    [AvaloniaFact]
    public void Cua_so_hep_720_van_dung_duoc()
    {
        using var h = new Harness();
        h.Window.Width = 720;
        h.Init();
        Harness.Until(() => h.Vm.Discover.Cards.Count > 0);
        // 720 px: giao diện thu 80 %, bố cục gộp một cột; mọi bảng nằm trong cửa sổ (toạ độ sau khi phóng).
        Assert.Equal(0.8, h.Window.Scale, 3);
        var split = h.Window.GetVisualDescendants().OfType<Toolbox.App.Controls.SplitPane>().First(p => p.IsEffectivelyVisible);
        Assert.True(split.IsNarrow);
        bool Inside(Control c) => c.TransformToVisual(h.Window) is { } m && new Avalonia.Rect(c.Bounds.Size).TransformToAABB(m) is var r
            && r.Right <= h.Window.Bounds.Width + 0.5;
        var shown = h.Window.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("surface") && b.IsEffectivelyVisible && b.TransformToVisual(h.Window) is { } m
                        && new Avalonia.Rect(b.Bounds.Size).TransformToAABB(m).Left < h.Window.Bounds.Width).ToList();
        Assert.NotEmpty(shown);
        Assert.All(shown, c => Assert.True(Inside(c), $"bảng tràn: {c.Bounds}"));

        // Mở một mục: bảng chi tiết chiếm cả cột, danh sách nhường chỗ; đóng thì danh sách trở lại.
        h.Vm.Discover.Cards[0].IsExpanded = true;
        Harness.Until(() => h.Window.GetVisualDescendants().OfType<ContentControl>().Any(c => c.Name == "CardDetails" && c.Content is not null));
        h.Window.UpdateLayout();
        var details = h.Window.GetVisualDescendants().OfType<ContentControl>().First(c => c.Name == "CardDetails");
        Assert.True(Inside(details));
        var list = h.Window.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "CardList");
        Assert.False(list.TransformToVisual(h.Window) is { } lm && new Avalonia.Rect(list.Bounds.Size).TransformToAABB(lm).Left < h.Window.Bounds.Width);
    }

    [Fact]
    public void Co_giao_dien_tu_dong_theo_cua_so()
    {
        Assert.Equal(1, Toolbox.App.Controls.InterfaceScale.Auto(1100, 700));   // cỡ thiết kế
        Assert.Equal(1, Toolbox.App.Controls.InterfaceScale.Auto(1366, 720));
        Assert.Equal(1.1, Toolbox.App.Controls.InterfaceScale.Auto(1600, 920)); // dư chỗ: 1600/1.1 ≥ 1440, 920/1.1 ≥ 820
        Assert.Equal(1.25, Toolbox.App.Controls.InterfaceScale.Auto(1920, 1040));
        Assert.Equal(0.9, Toolbox.App.Controls.InterfaceScale.Auto(1000, 640));
        Assert.Equal(0.8, Toolbox.App.Controls.InterfaceScale.Auto(720, 480)); // không dưới 80 %
        Assert.Equal((1600, 960, 720, 480), Toolbox.App.Controls.InterfaceScale.WindowSize(1920, 1040));
        Assert.Equal((1280, 680, 720, 480), Toolbox.App.Controls.InterfaceScale.WindowSize(1280, 680));
    }
}
