using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Toolbox.App.Views;

/// <summary>Bộ chuyển đổi nhỏ dùng trong XAML (AOT: không phản chiếu).</summary>
public static class Conv
{
    public static readonly IValueConverter Bold = new FuncValueConverter<bool, FontWeight>(b => b ? FontWeight.SemiBold : FontWeight.Normal);
}
