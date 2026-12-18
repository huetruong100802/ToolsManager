using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Toolbox.App.Services;
using Toolbox.App.ViewModels;

namespace Toolbox.App.Views;

/// <summary>Cửa sổ chính. Phím tắt §5.3/§5.6 chuyển cho ViewModel; clipboard, chọn thư mục, mở liên kết làm ở đây (<see cref="IUiHost"/>).</summary>
public sealed partial class MainWindow : Window, IUiHost
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        LogPanel.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) SizeLog(); };
        SizeChanged += (_, _) => { ApplyScale(); SizeLog(); };
    }

    /// <summary>Hệ số phóng giao diện đang dùng (Controls/InterfaceScale.Auto theo cỡ cửa sổ).</summary>
    public double Scale { get; private set; } = 1;

    /// <summary>Cỡ giao diện tự động: phóng/thu cả cây giao diện theo cỡ cửa sổ (px logic).</summary>
    private void ApplyScale()
    {
        var z = Controls.InterfaceScale.Auto(Bounds.Width, Bounds.Height);
        if (Math.Abs(z - Scale) < 0.001 && Zoom.LayoutTransform is not null) return;
        Scale = z;
        Zoom.LayoutTransform = Math.Abs(z - 1) < 0.001 ? null : new Avalonia.Media.ScaleTransform(z, z);
    }

    /// <summary>Kích thước mở theo vùng làm việc của màn hình: 1600 × 960 nếu đủ chỗ, tối thiểu 720 × 480 (gọi trước khi hiện cửa sổ).</summary>
    public void FitToScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        var (w, h, minW, minH) = Controls.InterfaceScale.WindowSize(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling);
        MinWidth = minW;
        MinHeight = minH;
        Width = w;
        Height = h;
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.Host = this;
            vm.FocusOmnibarRequested += () => { Omnibar.Focus(); Omnibar.CaretIndex = Omnibar.Text?.Length ?? 0; };
            vm.FocusCardRequested += FocusCard;
        }
    }

    private ItemsControl? CardList() => this.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault(i => i.Name == "CardList");

    /// <summary>Đặt con trỏ vào ô nhập/ô chọn đầu tiên đang hiện của bảng chi tiết; không có ô thì vào nút chính.</summary>
    private void FocusCard(CardViewModel card) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        var container = this.GetVisualDescendants().OfType<ContentControl>().FirstOrDefault(c => c.Name == "CardDetails");
        if (container is null || !ReferenceEquals(container.Content, card)) return;
        var target = container.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(c => c.Classes.Contains("field") && c.IsEffectivelyVisible && c.IsEffectivelyEnabled)
            ?? container.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("accent") && b.IsEffectivelyVisible);
        target?.Focus(NavigationMethod.Tab);
    }, Avalonia.Threading.DispatcherPriority.Loaded);

    /// <summary>Bảng log nở lên 40% chiều cao cửa sổ (§5.6), tính theo px sau khi phóng.</summary>
    private void SizeLog() => LogPanel.Height = Math.Max(160, Bounds.Height / Scale * 0.4);

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var focused = FocusManager?.GetFocusedElement();
        // Ô tìm của Khám phá cư xử như omnibar: ↑↓ chọn hàng, Enter mở mục đầu.
        var inOmnibar = Omnibar.IsFocused || focused is TextBox { Name: "DiscoverSearch" };
        var inText = focused is TextBox or ComboBox;
        switch (e.Key)
        {
            case Key.K when ctrl:
                Omnibar.Focus();
                Omnibar.SelectAll();
                e.Handled = true;
                break;
            case Key.D1 or Key.NumPad1 when ctrl: vm.Lens = Lens.Discover; e.Handled = true; break;
            case Key.D2 or Key.NumPad2 when ctrl: vm.Lens = Lens.Mine; e.Handled = true; break;
            case Key.D3 or Key.NumPad3 when ctrl: vm.Lens = Lens.Project; e.Handled = true; break;
            case Key.J when ctrl: vm.Activity.TogglePanelCommand.Execute(null); e.Handled = true; break;
            case Key.Escape:
                e.Handled = vm.Escape();
                break;
            case Key.Up or Key.Down when inOmnibar || !inText:
                e.Handled = vm.Move(e.Key == Key.Down ? 1 : -1);
                if (vm.Lens == Lens.Discover && vm.Discover.SelectedCard is { } sel && CardList() is { } list)
                    list.ScrollIntoView(vm.Discover.Cards.IndexOf(sel));
                break;
            case Key.Enter when ctrl:
                e.Handled = true;
                await vm.PrimaryAsync();
                break;
            case Key.Enter when inOmnibar:
                e.Handled = true;
                await vm.EnterAsync();
                break;
            case Key.Space when !inText:
                e.Handled = vm.ToggleSelected();
                break;
        }
    }

    // ---------------- IUiHost ----------------

    public async Task CopyAsync(string text)
    {
        if (Clipboard is { } c) await c.SetTextAsync(text);
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    public async Task OpenAsync(string uriOrPath)
    {
        var uri = Uri.TryCreate(uriOrPath, UriKind.Absolute, out var u) ? u : new Uri(Path.GetFullPath(uriOrPath));
        await Launcher.LaunchUriAsync(uri);
    }
}
