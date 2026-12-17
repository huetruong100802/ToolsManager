using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Toolbox.App.ViewModels;
using Toolbox.App.Views;

namespace Toolbox.App.Tests;

public sealed class MainWindowTests
{
    private static (MainWindow w, MainViewModel vm) Open()
    {
        var vm = new MainViewModel();
        var w = new MainWindow { DataContext = vm };
        w.Show();
        return (w, vm);
    }

    [AvaloniaFact]
    public void Khung_co_omnibar_va_ba_lang_kinh_khong_sidebar()
    {
        var (w, _) = Open();
        Assert.NotNull(w.FindControl<TextBox>("Omnibar"));
        var lenses = w.GetVisualDescendants().OfType<ToggleButton>().Select(b => b.Content as string).ToList();
        Assert.Equal(["Khám phá", "Của tôi", "Dự án"], lenses);
        Assert.Empty(w.GetVisualDescendants().OfType<SplitView>());
    }

    [AvaloniaFact]
    public void Bam_lang_kinh_thi_doi_lang_kinh_va_chi_mot_cai_bat()
    {
        var (w, vm) = Open();
        var mine = w.GetVisualDescendants().OfType<ToggleButton>().Single(b => (string?)b.Content == "Của tôi");
        mine.IsChecked = true;
        Assert.Equal(Lens.Mine, vm.Lens);
        Assert.False(vm.IsDiscover);
        Assert.Contains("Của tôi", vm.LensHint);
    }

    [AvaloniaFact]
    public void Ctrl_K_dua_con_tro_ve_omnibar()
    {
        var (w, _) = Open();
        var omnibar = w.FindControl<TextBox>("Omnibar")!;
        w.Focus();
        w.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        Assert.True(omnibar.IsFocused);
    }
}
