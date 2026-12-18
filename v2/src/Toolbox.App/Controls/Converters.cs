using System.Globalization;
using Avalonia.Data.Converters;

namespace Toolbox.App.Controls;

/// <summary>So chuỗi với <c>ConverterParameter</c> (dùng cho lớp trạng thái ok/warn/bad).</summary>
public sealed class Eq : IValueConverter
{
    public static readonly Eq Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value?.ToString(), parameter?.ToString());
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>bool → độ mờ 0/1, để thẻ mở hiện dần theo Transitions (§5.7a).</summary>
public sealed class Conv01 : IValueConverter
{
    public static readonly Conv01 Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? 1.0 : 0.0;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
