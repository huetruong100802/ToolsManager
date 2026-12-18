using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Toolbox.App.Controls;

/// <summary>Một cạnh của sơ đồ workflow (toạ độ đã tính ở view model): từ cạnh phải nút được chờ tới cạnh trái nút chờ.</summary>
public sealed record FlowEdgeLine(Point From, Point To, bool Highlight);

/// <summary>Vẽ cạnh <c>depends</c> của sơ đồ workflow (§5.5) bằng đường cong Bézier và mũi tên nhỏ. Không bắt chuột.</summary>
public sealed class FlowEdges : Control
{
    public static readonly StyledProperty<IReadOnlyList<FlowEdgeLine>?> EdgesProperty =
        AvaloniaProperty.Register<FlowEdges, IReadOnlyList<FlowEdgeLine>?>(nameof(Edges));
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<FlowEdges, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<IBrush?> HighlightProperty = AvaloniaProperty.Register<FlowEdges, IBrush?>(nameof(Highlight));

    static FlowEdges()
    {
        AffectsRender<FlowEdges>(EdgesProperty, StrokeProperty, HighlightProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<FlowEdges>(false);
    }

    public IReadOnlyList<FlowEdgeLine>? Edges { get => GetValue(EdgesProperty); set => SetValue(EdgesProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush? Highlight { get => GetValue(HighlightProperty); set => SetValue(HighlightProperty, value); }

    /// <summary>Bề rộng khe giữa hai cột nút (bằng WorkflowViewModel.ColumnGap).</summary>
    public double Gap { get; set; } = 64;

    public override void Render(DrawingContext context)
    {
        if (Edges is not { Count: > 0 } edges) return;
        var normal = new Pen(Stroke ?? Brushes.Gray, 1.25);
        var strong = new Pen(Highlight ?? Stroke ?? Brushes.Gray, 2);
        // Cạnh thường vẽ trước để cạnh nổi bật nằm trên.
        foreach (var e in edges.OrderBy(e => e.Highlight))
        {
            var pen = e.Highlight ? strong : normal;
            // Cạnh vượt nhiều cột đi thẳng theo làn của nút được chờ (bố cục thường để làn đó trống ở cột giữa),
            // chỉ uốn trong khe cuối trước nút chờ, để không cắt ngang nút khác.
            var start = new Point(Math.Max(e.From.X, e.To.X - Gap), e.From.Y);
            var bend = Math.Max(12, (e.To.X - start.X) / 2);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(e.From, false);
                if (start.X > e.From.X) g.LineTo(start);
                g.CubicBezierTo(new Point(start.X + bend, start.Y), new Point(e.To.X - bend, e.To.Y), e.To);
                g.EndFigure(false);
            }
            context.DrawGeometry(null, pen, geo);
            var arrow = new StreamGeometry();
            using (var g = arrow.Open())
            {
                g.BeginFigure(e.To, true);
                g.LineTo(new Point(e.To.X - 7, e.To.Y - 4));
                g.LineTo(new Point(e.To.X - 7, e.To.Y + 4));
                g.EndFigure(true);
            }
            context.DrawGeometry(pen.Brush, null, arrow);
        }
    }
}
