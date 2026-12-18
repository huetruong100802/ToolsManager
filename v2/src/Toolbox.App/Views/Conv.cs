using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Toolbox.App.Views;

/// <summary>Bộ chuyển đổi nhỏ dùng trong XAML (AOT: không phản chiếu).</summary>
public static class Conv
{
    public static readonly IValueConverter Bold = new FuncValueConverter<bool, FontWeight>(b => b ? FontWeight.SemiBold : FontWeight.Normal);

    /// <summary>Chữ cái đầu làm biểu tượng hàng ("github-mcp" → "GM", "Playwright" → "P").</summary>
    public static readonly IValueConverter Monogram = new FuncValueConverter<string?, string>(Initials);

    public static string Initials(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var parts = name.Split([' ', '-', '_', '.', '/', '@', ':'], System.StringSplitOptions.RemoveEmptyEntries);
        var letters = new System.Text.StringBuilder(2);
        foreach (var p in parts)
        {
            var ch = System.Array.Find(p.ToCharArray(), char.IsLetterOrDigit);
            if (ch == '\0') continue;
            letters.Append(char.ToUpperInvariant(ch));
            if (letters.Length == 2) break;
        }
        return letters.Length == 0 ? "?" : letters.ToString();
    }
}
