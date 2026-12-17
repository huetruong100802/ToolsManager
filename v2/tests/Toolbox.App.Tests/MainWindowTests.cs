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
        var lenses = w.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.Classes.Contains("lens")).Select(b => b.Content as string).ToList();
        Assert.Equal(["Khám phá", "Của tôi", "Dự án"], lenses);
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
        var cards = h.Window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("surface") && b.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(cards);
        Assert.All(cards, c => Assert.True(c.Bounds.Width <= 720, $"thẻ rộng {c.Bounds.Width}"));
    }
}
