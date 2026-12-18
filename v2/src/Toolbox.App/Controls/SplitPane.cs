using Avalonia;
using Avalonia.Controls;

namespace Toolbox.App.Controls;

/// <summary>
/// Hai cột: con thứ nhất là nội dung chính, con thứ hai là bảng phải rộng <see cref="PaneWidth"/>.
/// Hẹp hơn <see cref="Breakpoint"/> thì gộp một cột (§5.1, chỉnh 2026-12-18): bảng đang "mở" (<see cref="IsPaneActive"/>, ví dụ chi tiết
/// mục đang chọn) chiếm cả chỗ và che nội dung chính; không mở thì ẩn (<see cref="NarrowPane"/> = Hide) hoặc xếp dưới nội dung
/// chính, cao tối đa 45 % (Below). Không đo lại ViewModel; chỉ là bố cục.
/// </summary>
public sealed class SplitPane : Panel
{
    public enum Narrow { Hide, Below }

    public static readonly StyledProperty<double> PaneWidthProperty = AvaloniaProperty.Register<SplitPane, double>(nameof(PaneWidth), 360);
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<SplitPane, double>(nameof(Gap), 20);
    public static readonly StyledProperty<double> BreakpointProperty = AvaloniaProperty.Register<SplitPane, double>(nameof(Breakpoint), 860);
    public static readonly StyledProperty<bool> IsPaneActiveProperty = AvaloniaProperty.Register<SplitPane, bool>(nameof(IsPaneActive));
    public static readonly StyledProperty<Narrow> NarrowPaneProperty = AvaloniaProperty.Register<SplitPane, Narrow>(nameof(NarrowPane));

    static SplitPane()
    {
        AffectsMeasure<SplitPane>(PaneWidthProperty, GapProperty, BreakpointProperty, IsPaneActiveProperty, NarrowPaneProperty);
        ClipToBoundsProperty.OverrideDefaultValue<SplitPane>(true);
    }

    public double PaneWidth { get => GetValue(PaneWidthProperty); set => SetValue(PaneWidthProperty, value); }
    public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public double Breakpoint { get => GetValue(BreakpointProperty); set => SetValue(BreakpointProperty, value); }
    public bool IsPaneActive { get => GetValue(IsPaneActiveProperty); set => SetValue(IsPaneActiveProperty, value); }
    public Narrow NarrowPane { get => GetValue(NarrowPaneProperty); set => SetValue(NarrowPaneProperty, value); }

    /// <summary>Đang ở bố cục một cột.</summary>
    public bool IsNarrow { get; private set; }

    private (Control? main, Control? pane) Parts() => (Children.Count > 0 ? Children[0] : null, Children.Count > 1 ? Children[1] : null);

    protected override Size MeasureOverride(Size available)
    {
        var (main, pane) = Parts();
        IsNarrow = !double.IsInfinity(available.Width) && available.Width < Breakpoint;
        var h = available.Height;
        if (!IsNarrow)
        {
            var mainW = Math.Max(0, available.Width - PaneWidth - Gap);
            main?.Measure(new Size(mainW, h));
            pane?.Measure(new Size(PaneWidth, h));
            return new Size(double.IsInfinity(available.Width) ? (main?.DesiredSize.Width ?? 0) + PaneWidth + Gap : available.Width,
                double.IsInfinity(h) ? Math.Max(main?.DesiredSize.Height ?? 0, pane?.DesiredSize.Height ?? 0) : h);
        }
        if (IsPaneActive || NarrowPane == Narrow.Below)
            pane?.Measure(new Size(available.Width, IsPaneActive ? h : (double.IsInfinity(h) ? h : h * 0.45)));
        var paneH = IsPaneActive ? 0 : NarrowPane == Narrow.Below ? (pane?.DesiredSize.Height ?? 0) + Gap : 0;
        main?.Measure(new Size(available.Width, Math.Max(0, h - paneH)));
        if (!IsPaneActive && NarrowPane == Narrow.Hide) pane?.Measure(new Size(available.Width, h));
        return new Size(available.Width, double.IsInfinity(h) ? (main?.DesiredSize.Height ?? 0) + paneH : h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (main, pane) = Parts();
        // Phần không hiện được xếp ra ngoài khung (bị cắt), không đổi IsVisible trong lúc xếp.
        var hidden = new Rect(final.Width + 4000, 0, final.Width, final.Height);
        if (!IsNarrow)
        {
            var mainW = Math.Max(0, final.Width - PaneWidth - Gap);
            main?.Arrange(new Rect(0, 0, mainW, final.Height));
            pane?.Arrange(new Rect(final.Width - PaneWidth, 0, PaneWidth, final.Height));
            return final;
        }
        if (IsPaneActive)
        {
            pane?.Arrange(new Rect(final));
            main?.Arrange(hidden);
        }
        else if (NarrowPane == Narrow.Below && pane is not null)
        {
            var ph = Math.Min(pane.DesiredSize.Height, final.Height * 0.45);
            main?.Arrange(new Rect(0, 0, final.Width, Math.Max(0, final.Height - ph - Gap)));
            pane.Arrange(new Rect(0, final.Height - ph, final.Width, ph));
        }
        else
        {
            main?.Arrange(new Rect(final));
            pane?.Arrange(hidden);
        }
        return final;
    }
}
