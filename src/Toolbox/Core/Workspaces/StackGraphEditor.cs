using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Core.Workspaces
{
    /// <summary>
    /// Phép sửa workflow dạng đồ thị cho cửa sổ sơ đồ (ADR-011 D1): thuần dữ liệu, không giao diện nên test được.
    /// Mọi phép giữ luật của <see cref="StackPlan.Validate(StackDef)"/>: <c>needs</c> chỉ trỏ tới bước đứng trước.
    /// </summary>
    public static class StackGraphEditor
    {
        /// <summary>
        /// Bản sao ở chế độ đồ thị, mỗi bước có id. Workflow theo đợt cũ được đổi sang <c>needs</c> tương đương
        /// (mỗi bước chờ các bước của đợt liền trước) nên hành vi không đổi. Nhóm sai thì ném <see cref="ArgumentException"/>.
        /// </summary>
        public static StackDef ToGraph(StackDef stack)
        {
            var copy = stack.Clone();
            var wasGraph = StackPlan.IsGraph(stack);
            var legacy = wasGraph ? null : StackPlan.LegacyNeeds(copy.Steps);
            EnsureIds(copy);
            if (!wasGraph)
            {
                for (var i = 0; i < copy.Steps.Count; i++)
                {
                    copy.Steps[i].Needs = legacy[i].Select(n => copy.Steps[n].Id).ToList();
                    copy.Steps[i].Group = 0;
                }
            }
            copy.Graph = true;
            return copy;
        }

        /// <summary>Cấp id (s1, s2…) cho bước chưa có, không trùng id đã dùng.</summary>
        public static void EnsureIds(StackDef stack)
        {
            var taken = new HashSet<string>(stack.Steps.Select(s => s.Id).Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
            var next = 1;
            foreach (var step in stack.Steps.Where(s => string.IsNullOrWhiteSpace(s.Id)))
            {
                while (taken.Contains("s" + next))
                    next++;
                step.Id = "s" + next;
                taken.Add(step.Id);
            }
        }

        /// <summary>Thêm bước vào cuối (không chờ ai) và cấp id; trả về bước đó.</summary>
        public static StackStep Add(StackDef stack, StackStep step)
        {
            step.Id = null;
            step.Needs = new List<string>();
            stack.Steps.Add(step);
            EnsureIds(stack);
            return step;
        }

        /// <summary>Bước chạy một profile của workspace.</summary>
        public static StackStep StepFor(Profile profile)
        {
            var step = new StackStep { Kind = profile.Kind, ProfileId = profile.Id, Wait = null };
            if (!ProfileKind.IsCustom(profile.Kind))
            {
                step.ActionId = profile.ActionId;
                step.VariantId = profile.VariantId;
            }
            return step;
        }

        /// <summary>Bước chạy một lệnh riêng của workspace.</summary>
        public static StackStep StepFor(CustomCommand command) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = command.Id };

        /// <summary>Gỡ bước và gỡ nó khỏi <c>needs</c> của mọi bước khác (bước phía sau nó không mất các phụ thuộc còn lại).</summary>
        public static void Remove(StackDef stack, int index)
        {
            if (index < 0 || index >= stack.Steps.Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            var id = stack.Steps[index].Id;
            stack.Steps.RemoveAt(index);
            if (string.IsNullOrWhiteSpace(id))
                return;
            foreach (var step in stack.Steps)
                step.Needs = (step.Needs ?? new List<string>()).Where(n => !string.Equals(n?.Trim(), id, StringComparison.OrdinalIgnoreCase)).ToList();
            StackPlan.PrunePresets(stack);
        }

        /// <summary>
        /// Dời bước lên hoặc xuống một chỗ. Lỗi (ví dụ dời lên trước bước nó phải chờ) thì trả thông báo và để nguyên workflow; null nếu ổn.
        /// </summary>
        public static string Move(StackDef stack, int index, int delta)
        {
            var to = index + delta;
            if (index < 0 || index >= stack.Steps.Count || to < 0 || to >= stack.Steps.Count)
                return "Không dời được ra ngoài danh sách.";
            var step = stack.Steps[index];
            stack.Steps.RemoveAt(index);
            stack.Steps.Insert(to, step);
            var problem = StackPlan.Validate(stack);
            if (problem == null)
                return null;
            stack.Steps.RemoveAt(to);
            stack.Steps.Insert(index, step);
            return delta < 0
                ? "Không dời lên được: bước này phải chờ bước đứng ngay trên nó. Bỏ phụ thuộc đó trước."
                : "Không dời xuống được: có bước phía dưới đang chờ bước này. Bỏ phụ thuộc đó trước.";
        }

        /// <summary>
        /// Đặt các bước mà bước <paramref name="index"/> phải chờ. Chỉ nhận id của bước đứng TRƯỚC nó; sai thì trả thông báo và để nguyên.
        /// </summary>
        public static string SetNeeds(StackDef stack, int index, IEnumerable<string> ids)
        {
            if (index < 0 || index >= stack.Steps.Count)
                return "Không có bước này.";
            var list = ids.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var id in list)
            {
                var at = stack.Steps.FindIndex(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
                if (at < 0)
                    return $"Không có bước nào có id \"{id}\".";
                if (at >= index)
                    return $"Bước {index + 1} chỉ được chờ bước đứng trước nó; \"{id}\" là bước {at + 1}.";
            }
            stack.Steps[index].Needs = list;
            return null;
        }

        /// <summary>Tách chuỗi "A, B  C" thành danh sách tên biến.</summary>
        public static List<string> ParseNames(string text) =>
            (text ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
