using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Core.Workspaces
{
    /// <summary>Vị trí một bước trên sơ đồ: cột (độ sâu theo phụ thuộc) và làn (hàng).</summary>
    public struct GraphCell
    {
        public GraphCell(int column, int lane)
        {
            Column = column;
            Lane = lane;
        }

        public int Column { get; }
        public int Lane { get; }
    }

    /// <summary>
    /// Bố cục sơ đồ workflow (ADR-010 D2). Thuần tính toán, không phụ thuộc giao diện nên test được.
    /// Cột = độ sâu dài nhất theo phụ thuộc (bước không chờ ai ở cột 0). Làn = hàng: mỗi bước ưu tiên làn của bước nó chờ nên một nhánh
    /// nằm trên một đường ngang; không có làn trống thì lấy làn gần nhất còn trống trong cột.
    /// </summary>
    public static class StackGraphLayout
    {
        /// <summary>Bố cục theo phụ thuộc <paramref name="needs"/> (mỗi phần tử trỏ tới các chỉ số nhỏ hơn). Phụ thuộc trỏ sai thì bỏ qua.</summary>
        public static GraphCell[] Compute(IReadOnlyList<List<int>> needs)
        {
            var count = needs.Count;
            var column = new int[count];
            var lane = new int[count];
            var taken = new HashSet<long>();
            var result = new GraphCell[count];
            for (var i = 0; i < count; i++)
            {
                var parents = needs[i].Where(n => n >= 0 && n < i).Distinct().ToList();
                column[i] = parents.Count == 0 ? 0 : parents.Max(p => column[p]) + 1;
                // Bước chờ nhiều bước: ưu tiên làn của bước cha sâu nhất (đường chính), hoà thì cha đứng trước (làn trên cùng giữ là đường chính).
                var preferred = parents.Count == 0
                    ? 0
                    : lane[parents.OrderByDescending(p => column[p]).ThenBy(p => p).First()];
                lane[i] = Nearest(taken, column[i], preferred);
                taken.Add(Key(column[i], lane[i]));
                result[i] = new GraphCell(column[i], lane[i]);
            }
            return result;
        }

        /// <summary>Bố cục của cả workflow (đồ thị hoặc theo đợt). Workflow sai cấu hình thì xếp tuần tự một hàng.</summary>
        public static GraphCell[] Compute(StackDef stack)
        {
            var steps = stack.Steps ?? new List<StackStep>();
            try
            {
                if (StackPlan.Validate(stack) == null)
                    return Compute(StackPlan.NeedsOf(stack));
            }
            catch (ArgumentException)
            {
            }
            return steps.Select((s, i) => new GraphCell(i, 0)).ToArray();
        }

        private static int Nearest(HashSet<long> taken, int column, int preferred)
        {
            for (var distance = 0; ; distance++)
            {
                if (!taken.Contains(Key(column, preferred + distance)))
                    return preferred + distance;
                if (preferred - distance >= 0 && !taken.Contains(Key(column, preferred - distance)))
                    return preferred - distance;
            }
        }

        private static long Key(int column, int lane) => ((long)column << 32) | (uint)lane;
    }
}
