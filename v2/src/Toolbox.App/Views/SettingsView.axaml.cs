using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia;
using Avalonia.VisualTree;

namespace Toolbox.App.Views;

public sealed partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    /// <summary>Cột mục bên trái: cuộn tới tiêu đề mục cùng Tag và đánh dấu mục đang chọn.</summary>
    private void OnSection(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } button) return;
        foreach (var b in SectionNav.Children.OfType<Button>()) b.Classes.Set("on", b == button);
        var target = SettingsScroll.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("caps") && Equals(t.Tag, tag));
        if (target is null) return;
        var y = target.TranslatePoint(new Point(0, 0), (Visual)SettingsScroll.Content!)?.Y ?? 0;
        SettingsScroll.Offset = new Avalonia.Vector(0, System.Math.Max(0, y - 4));
    }
}
