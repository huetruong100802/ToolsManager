using Avalonia.Controls;
using Avalonia.Input;

namespace Toolbox.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Ctrl+K đưa con trỏ về omnibar (plan §5.3).
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                Omnibar.Focus();
                e.Handled = true;
            }
        };
    }
}
