using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Toolbox.App.Controls;

/// <summary>
/// Biểu tượng nét (tự vẽ, hệ toạ độ 24 × 24, không tô): co theo Width/Height nhưng nét luôn dày <see cref="StrokeThickness"/> px,
/// màu theo chữ của control cha (nút đang bật, rê chuột… tự đổi màu biểu tượng). Không dùng font biểu tượng (Inter không có).
/// </summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<double> StrokeThicknessProperty = AvaloniaProperty.Register<Icon, double>(nameof(StrokeThickness), 1.6);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();

    static Icon()
    {
        AffectsRender<Icon>(DataProperty, StrokeThicknessProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<Icon>(18);
        HeightProperty.OverrideDefaultValue<Icon>(18);
        VerticalAlignmentProperty.OverrideDefaultValue<Icon>(Avalonia.Layout.VerticalAlignment.Center);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Data is not { } data || Foreground is not { } brush) return;
        var s = Math.Min(Bounds.Width, Bounds.Height) / 24.0;
        if (s <= 0) return;
        var pen = new Pen(brush, StrokeThickness / s, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var dx = (Bounds.Width - 24 * s) / 2;
        var dy = (Bounds.Height - 24 * s) / 2;
        using (context.PushTransform(Matrix.CreateScale(s, s) * Matrix.CreateTranslation(dx, dy)))
            context.DrawGeometry(null, pen, data);
    }
}
