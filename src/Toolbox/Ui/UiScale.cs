using System;
using System.Globalization;

namespace Toolbox.Ui
{
    /// <summary>
    /// Cỡ giao diện: phóng cả nội dung cửa sổ bằng một hệ số. Mặc định "Tự động" lớn dần theo bề rộng cửa sổ, để khi phóng to
    /// toàn màn hình chữ và nút không còn nhỏ lọt thỏm; người dùng chọn cố định bằng Ctrl+= / Ctrl+- / Ctrl+0 hoặc nút ở rail.
    /// Hàm thuần, không đụng WPF, để test được.
    /// </summary>
    public static class UiScale
    {
        /// <summary>Các mức cố định, theo thứ tự. 0 nghĩa là Tự động.</summary>
        public static readonly double[] Steps = { 1.0, 1.1, 1.2, 1.3, 1.4, 1.5 };

        public const double Auto = 0;

        /// <summary>Bề rộng (DIP) mặc định của cửa sổ, cỡ mà giao diện được thiết kế quanh đó; rộng hơn thì Tự động phóng theo.</summary>
        public const double DesignWidth = 1180;

        /// <summary>Hệ số Tự động cho bề rộng cửa sổ: 1 tới 1.4, làm tròn 0.05 để kéo cửa sổ không làm chữ nhảy liên tục.</summary>
        public static double ForWidth(double width)
        {
            if (double.IsNaN(width) || width <= 0)
                return 1.0;
            var raw = Math.Max(1.0, Math.Min(1.4, width / DesignWidth));
            return Math.Round(raw * 20) / 20;
        }

        /// <summary>Hệ số thật: mức đã chọn, hoặc theo bề rộng khi để Tự động.</summary>
        public static double Effective(double setting, double width) =>
            setting > 0 ? Clamp(setting) : ForWidth(width);

        /// <summary>Mức lớn hơn kế tiếp tính từ hệ số đang hiện (Tự động thì tính từ hệ số thật của nó).</summary>
        public static double Larger(double current)
        {
            foreach (var step in Steps)
                if (step > current + 0.001)
                    return step;
            return Steps[Steps.Length - 1];
        }

        public static double Smaller(double current)
        {
            for (var i = Steps.Length - 1; i >= 0; i--)
                if (Steps[i] < current - 0.001)
                    return Steps[i];
            return Steps[0];
        }

        /// <summary>Bấm nút ở rail: Tự động → 100% → 110% … → 150% → Tự động.</summary>
        public static double Cycle(double setting)
        {
            if (setting <= 0)
                return Steps[0];
            var index = Array.FindIndex(Steps, s => Math.Abs(s - setting) < 0.001);
            return index < 0 || index == Steps.Length - 1 ? Auto : Steps[index + 1];
        }

        /// <summary>Nhãn cho rail: "Cỡ chữ: Tự động (130%)" hoặc "Cỡ chữ: 110%".</summary>
        public static string Label(double setting, double width) =>
            setting > 0
                ? "Cỡ chữ: " + Percent(Clamp(setting))
                : "Cỡ chữ: Tự động (" + Percent(ForWidth(width)) + ")";

        public static string Percent(double scale) => Math.Round(scale * 100).ToString(CultureInfo.InvariantCulture) + "%";

        private static double Clamp(double scale) => Math.Max(Steps[0], Math.Min(Steps[Steps.Length - 1], scale));
    }
}
