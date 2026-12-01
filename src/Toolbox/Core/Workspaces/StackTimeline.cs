using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Core.Workspaces
{
    /// <summary>Một thanh trên dòng thời gian: từ <see cref="From"/> đến <see cref="To"/> (0–1 của khoảng thời gian), hoặc không vẽ.</summary>
    public struct TimelineBar
    {
        public TimelineBar(double from, double to, bool drawn)
        {
            From = from;
            To = to;
            Drawn = drawn;
        }

        public double From { get; }
        public double To { get; }
        public bool Drawn { get; }
    }

    /// <summary>
    /// Dòng thời gian của một lần chạy (ADR-011 D5): thuần tính toán. Khoảng thời gian co giãn theo lần chạy nên vài giây hay nhiều giờ
    /// đều vừa một bề rộng; bước đang chạy kéo dài tới "bây giờ".
    /// </summary>
    public static class StackTimeline
    {
        private static readonly TimeSpan[] Steps =
        {
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30),
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30),
            TimeSpan.FromHours(1), TimeSpan.FromHours(2), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromHours(24),
        };

        /// <summary>
        /// Thanh của từng bước so với mốc <paramref name="start"/>. Bước chưa bắt đầu không vẽ. <paramref name="span"/> là tổng khoảng
        /// (ít nhất 1 giây) tính tới lúc kết thúc muộn nhất hoặc <paramref name="now"/> nếu còn bước đang chạy.
        /// </summary>
        public static TimelineBar[] Compute(IReadOnlyList<DateTime?> starts, IReadOnlyList<DateTime?> ends, DateTime start, DateTime now, out TimeSpan span)
        {
            var last = start;
            for (var i = 0; i < starts.Count; i++)
                if (starts[i].HasValue)
                    last = Max(last, ends[i] ?? now);
            span = last - start;
            if (span < TimeSpan.FromSeconds(1))
                span = TimeSpan.FromSeconds(1);
            var bars = new TimelineBar[starts.Count];
            for (var i = 0; i < starts.Count; i++)
            {
                if (!starts[i].HasValue)
                    continue;
                var from = Clamp((starts[i].Value - start).TotalSeconds / span.TotalSeconds);
                var to = Clamp(((ends[i] ?? now) - start).TotalSeconds / span.TotalSeconds);
                bars[i] = new TimelineBar(from, Math.Max(to, from), true);
            }
            return bars;
        }

        /// <summary>Khoảng cách giữa các vạch trục sao cho có khoảng 8 vạch hoặc ít hơn.</summary>
        public static TimeSpan TickStep(TimeSpan span)
        {
            foreach (var step in Steps)
                if (span.TotalSeconds / step.TotalSeconds <= 8)
                    return step;
            return Steps.Last();
        }

        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

        private static double Clamp(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
    }
}
