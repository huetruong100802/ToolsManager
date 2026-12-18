namespace Toolbox.App.Controls;

/// <summary>
/// Cỡ giao diện tự động (nguyên tắc từ StellarHub DESIGN.md "Interface size Automatic", research §7; tự viết, không chép mã):
/// bố cục thiết kế cho 1100 × 700 px logic. Cửa sổ dư chỗ (còn ≥ 1440 × 820 sau khi phóng) thì phóng to 110–125 %;
/// vừa thì 100 %; nhỏ hơn thì 90 % hoặc 80 % để vẫn vừa; không bao giờ dưới 80 % (khi đó bố cục tự gộp một cột).
/// Kích thước mở mặc định: 1600 × 960, không vượt vùng làm việc của màn hình.
/// </summary>
public static class InterfaceScale
{
    public static readonly double[] Steps = [1.25, 1.15, 1.1, 1, 0.9, 0.8];
    public const double FitW = 1100, FitH = 700, ComfortW = 1440, ComfortH = 820;
    public const double DefaultW = 1600, DefaultH = 960, MinW = 720, MinH = 480;

    private static bool Fits(double w, double h, double z, double W, double H) => w / z >= W - 0.5 && h / z >= H - 0.5;

    /// <summary>Hệ số phóng cho cửa sổ <paramref name="w"/> × <paramref name="h"/> px logic.</summary>
    public static double Auto(double w, double h)
    {
        foreach (var z in Steps) if (z > 1 && Fits(w, h, z, ComfortW, ComfortH)) return z;
        if (Fits(w, h, 1, FitW, FitH)) return 1;
        foreach (var z in Steps) if (z < 1 && Fits(w, h, z, FitW, FitH)) return z;
        return Steps[^1];
    }

    /// <summary>Kích thước mở và kích thước tối thiểu trong vùng làm việc (px logic) của màn hình.</summary>
    public static (double w, double h, double minW, double minH) WindowSize(double workW, double workH) =>
        workW <= 0 || workH <= 0 ? (FitW, FitH + 20, MinW, MinH)
            : (Math.Min(DefaultW, workW), Math.Min(DefaultH, workH), Math.Min(MinW, workW), Math.Min(MinH, workH));
}
