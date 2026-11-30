using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Core.Workspaces
{
    /// <summary>Một bước của bộ chạy sau khi đối chiếu với workspace: chạy được (<see cref="Spec"/>) hoặc hỏng (<see cref="Problem"/>).</summary>
    public sealed class ResolvedStep
    {
        public int Index { get; internal set; }
        public StackStep Step { get; internal set; }
        /// <summary>Tên hiện trên giao diện; bước hỏng có tên dựa trên dữ liệu đã lưu.</summary>
        public string Label { get; internal set; }
        public TaskSpec Spec { get; internal set; }
        /// <summary>Lý do không chạy được; null nếu ổn.</summary>
        public string Problem { get; internal set; }
        public bool IsBroken => Problem != null;
        /// <summary>Kiểu chờ đã chuẩn hoá (<see cref="WaitKind"/>).</summary>
        public string Wait { get; internal set; }
        /// <summary>Nhóm chạy song song (<see cref="StackStep.Group"/>); 0 = không nhóm.</summary>
        public int Group { get; internal set; }
    }

    /// <summary>Đọc và kiểm dòng xuất biến của bước (ADR-009 D5).</summary>
    public static class StepExports
    {
        /// <summary>Đầu dòng output khai báo biến: <c>::toolbox-set-env::TÊN=GIÁ_TRỊ</c>.</summary>
        public const string Marker = "::toolbox-set-env::";

        public const int MaxValueLength = 1024;

        /// <summary>Ký tự mà cmd.exe hiểu là cú pháp khi mở rộng <c>%TÊN%</c> trong dòng lệnh, nên không cho xuất.</summary>
        internal const string ForbiddenChars = "&|<>^\"%";

        private static readonly System.Text.RegularExpressions.Regex NamePattern =
            new System.Text.RegularExpressions.Regex("^[A-Za-z_][A-Za-z0-9_]{0,63}$", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>Lỗi của tên biến xuất; null nếu hợp lệ.</summary>
        public static string CheckName(string name)
        {
            if (name == null || !NamePattern.IsMatch(name.Trim()))
                return $"Tên biến xuất \"{name}\" không hợp lệ (chữ không dấu, số và _, không bắt đầu bằng số, tối đa 64 ký tự).";
            return null;
        }

        /// <summary>Tách dòng thành tên và giá trị; false nếu dòng không phải dòng xuất biến.</summary>
        public static bool TryParse(string line, out string name, out string value)
        {
            name = value = null;
            if (line == null)
                return false;
            var text = line.TrimStart();
            if (!text.StartsWith(Marker, StringComparison.Ordinal))
                return false;
            var rest = text.Substring(Marker.Length);
            var eq = rest.IndexOf('=');
            if (eq <= 0)
                return false;
            name = rest.Substring(0, eq).Trim();
            value = rest.Substring(eq + 1).Trim();
            return true;
        }

        /// <summary>Lỗi của giá trị (quá dài, ký tự điều khiển, ký tự cú pháp cmd); null nếu dùng được.</summary>
        public static string CheckValue(string name, string value)
        {
            if (value.Length > MaxValueLength)
                return $"giá trị của {name} dài quá {MaxValueLength} ký tự.";
            foreach (var c in value)
            {
                if (char.IsControl(c))
                    return $"giá trị của {name} có ký tự điều khiển.";
                if (ForbiddenChars.IndexOf(c) >= 0)
                    return $"giá trị của {name} có ký tự \"{c}\" (cmd.exe hiểu là cú pháp nên không xuất được).";
            }
            return null;
        }
    }

    /// <summary>Gom các bước thành "đợt": bước không nhóm là một đợt riêng, các bước liên tiếp cùng Group &gt; 0 chung một đợt chạy song song.</summary>
    public static class StackPlan
    {
        /// <summary>Lỗi nhóm (Group &lt; 0, hoặc cùng số nhóm xuất hiện ở hai đoạn không liền nhau); null nếu hợp lệ.</summary>
        public static string Validate(IEnumerable<StackStep> steps)
        {
            var list = steps.ToList();
            var closed = new HashSet<int>();
            var previous = 0;
            for (var i = 0; i < list.Count; i++)
            {
                var group = list[i].Group;
                if (group < 0)
                    return $"Bước {i + 1}: Group phải >= 0 (đang là {group}).";
                if (group != previous)
                {
                    if (previous > 0)
                        closed.Add(previous);
                    if (group > 0 && closed.Contains(group))
                        return $"Bước {i + 1}: nhóm {group} bị tách (các bước cùng nhóm phải liền nhau).";
                }
                previous = group;
            }
            return null;
        }

        /// <summary>Danh sách đợt, mỗi đợt là các chỉ số bước (theo thứ tự). Nhóm không hợp lệ thì ném <see cref="ArgumentException"/>.</summary>
        public static List<List<int>> Batches(IEnumerable<StackStep> steps)
        {
            var list = steps.ToList();
            var problem = Validate(list);
            if (problem != null)
                throw new ArgumentException(problem);
            var batches = new List<List<int>>();
            for (var i = 0; i < list.Count; i++)
            {
                if (i > 0 && list[i].Group > 0 && list[i].Group == list[i - 1].Group)
                    batches[batches.Count - 1].Add(i);
                else
                    batches.Add(new List<int> { i });
            }
            return batches;
        }

        private static readonly System.Text.RegularExpressions.Regex IdPattern =
            new System.Text.RegularExpressions.Regex("^[a-z0-9][a-z0-9_-]{0,39}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>Workflow chạy theo phụ thuộc: cờ <see cref="StackDef.Graph"/> bật, hoặc có bước nào có <see cref="StackStep.Needs"/>.</summary>
        public static bool IsGraph(StackDef stack) =>
            stack != null && (stack.Graph || (stack.Steps ?? new List<StackStep>()).Any(s => s != null && s.Needs != null && s.Needs.Count > 0));

        /// <summary>
        /// Lỗi cấu hình của cả workflow (nhóm song song, id bước, phụ thuộc); null nếu hợp lệ. Chế độ đồ thị: không dùng
        /// <c>group</c>, id đúng dạng và duy nhất, mỗi <c>needs</c> trỏ tới id của một bước đứng TRƯỚC (nên không có chu trình).
        /// </summary>
        public static string Validate(StackDef stack)
        {
            if (!OnFailKind.IsValid(stack.OnFail))
                return $"onFail phải là \"{OnFailKind.Keep}\" hoặc \"{OnFailKind.Stop}\" (đang là \"{stack.OnFail}\").";
            var steps = stack.Steps ?? new List<StackStep>();
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < steps.Count; i++)
            {
                var id = steps[i].Id?.Trim();
                if (string.IsNullOrEmpty(id))
                    continue;
                if (!IdPattern.IsMatch(id))
                    return $"Bước {i + 1}: id \"{id}\" không hợp lệ (chỉ dùng chữ không dấu, số, _ và -, tối đa 40 ký tự).";
                if (index.TryGetValue(id, out var other))
                    return $"Bước {i + 1}: id \"{id}\" trùng với bước {other + 1}.";
                index[id] = i;
            }

            var presetProblem = ValidatePresets(stack, index);
            if (presetProblem != null)
                return presetProblem;
            var ruleProblem = ValidateRules(stack, index);
            if (ruleProblem != null)
                return ruleProblem;

            if (!IsGraph(stack))
                return Validate(steps);

            for (var i = 0; i < steps.Count; i++)
            {
                if (steps[i].Group != 0)
                    return $"Bước {i + 1}: workflow chạy theo phụ thuộc không dùng nhóm song song (group); bước nào không cần chờ ai thì để trống needs.";
                foreach (var raw in steps[i].Needs ?? new List<string>())
                {
                    var need = raw?.Trim();
                    if (string.IsNullOrEmpty(need))
                        return $"Bước {i + 1}: có phụ thuộc rỗng trong needs.";
                    if (!index.TryGetValue(need, out var target))
                        return $"Bước {i + 1}: chạy sau \"{need}\" nhưng không có bước nào có id đó.";
                    if (target >= i)
                        return $"Bước {i + 1}: chỉ được chạy sau bước đứng trước nó; \"{need}\" là bước {target + 1}. Hãy đưa bước đó lên trước.";
                }
            }
            return null;
        }

        private static string ValidateRules(StackDef stack, Dictionary<string, int> index)
        {
            var rules = stack.Rules ?? new List<StackRule>();
            if (rules.Count > StackRule.MaxRules)
                return $"Workflow có {rules.Count} quy tắc; tối đa {StackRule.MaxRules}.";
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in rules)
            {
                var name = rule?.Name?.Trim();
                if (string.IsNullOrEmpty(name))
                    return "Có quy tắc không có tên.";
                if (name.Length > StackRule.MaxNameLength)
                    return $"Tên quy tắc \"{name}\" dài quá {StackRule.MaxNameLength} ký tự.";
                if (!names.Add(name))
                    return $"Trùng tên quy tắc \"{name}\".";
                if (!RuleOn.IsValid(rule.On))
                    return $"Quy tắc \"{name}\": sự kiện \"{rule.On}\" không hợp lệ (chọn failed, slow, log hoặc exited).";
                if (!RuleDo.IsValid(rule.Do))
                    return $"Quy tắc \"{name}\": việc \"{rule.Do}\" không hợp lệ (chọn stop, note, stopdeps, run hoặc agent).";
                var step = rule.Step?.Trim();
                if (!string.IsNullOrEmpty(step) && !index.ContainsKey(step))
                    return $"Quy tắc \"{name}\": không có bước nào có id \"{step}\".";
                if (rule.Do == RuleDo.Run)
                {
                    var target = rule.Target?.Trim();
                    if (string.IsNullOrEmpty(target) || !index.ContainsKey(target))
                        return $"Quy tắc \"{name}\": chưa chọn bước cần chạy (target) hoặc không có bước nào có id \"{rule.Target}\".";
                }
                if (rule.On == RuleOn.Log)
                {
                    var match = rule.Match?.Trim();
                    if (string.IsNullOrEmpty(match))
                        return $"Quy tắc \"{name}\": thiếu chuỗi cần tìm trong log.";
                    if (match.Length > StackRule.MaxMatchLength)
                        return $"Quy tắc \"{name}\": chuỗi cần tìm dài quá {StackRule.MaxMatchLength} ký tự.";
                }
                if (rule.On == RuleOn.Slow && (rule.AfterSec < 1 || rule.AfterSec > StackRule.MaxAfterSec))
                    return $"Quy tắc \"{name}\": số giây phải từ 1 đến {StackRule.MaxAfterSec}.";
            }
            return null;
        }

        private static string ValidatePresets(StackDef stack, Dictionary<string, int> index)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var preset in stack.Presets ?? new List<StackPreset>())
            {
                var name = preset?.Name?.Trim();
                if (string.IsNullOrEmpty(name))
                    return "Có preset không có tên.";
                if (name.Length > StackPreset.MaxNameLength)
                    return $"Tên preset \"{name}\" dài quá {StackPreset.MaxNameLength} ký tự.";
                if (!names.Add(name))
                    return $"Trùng tên preset \"{name}\".";
                foreach (var id in preset.To ?? new List<string>())
                    if (string.IsNullOrWhiteSpace(id) || !index.ContainsKey(id.Trim()))
                        return $"Preset \"{name}\": không có bước nào có id \"{id}\".";
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var use in preset.Use ?? new List<StackUse>())
                {
                    var step = use?.Step?.Trim();
                    if (string.IsNullOrEmpty(step) || !index.ContainsKey(step))
                        return $"Preset \"{name}\": đổi profile cho bước \"{use?.Step}\" nhưng không có bước nào có id đó.";
                    if (string.IsNullOrWhiteSpace(use.Profile))
                        return $"Preset \"{name}\": bước \"{step}\" chưa chọn profile.";
                    if (!used.Add(step))
                        return $"Preset \"{name}\": bước \"{step}\" bị đổi profile hai lần.";
                }
            }
            return null;
        }

        /// <summary>
        /// Gỡ khỏi preset mọi tham chiếu tới bước không còn (id đã bị xoá). Preset mất hết đích hoặc không còn gì để làm thì bị bỏ.
        /// Dùng khi sửa bước bằng giao diện, để xoá một bước không làm cả workflow thành không lưu được.
        /// </summary>
        public static void PrunePresets(StackDef stack)
        {
            var ids = new HashSet<string>((stack.Steps ?? new List<StackStep>()).Select(s => s.Id?.Trim()).Where(i => !string.IsNullOrEmpty(i)), StringComparer.OrdinalIgnoreCase);
            var keep = new List<StackPreset>();
            foreach (var preset in stack.Presets ?? new List<StackPreset>())
            {
                var hadTarget = preset.To != null && preset.To.Count > 0;
                preset.To = (preset.To ?? new List<string>()).Where(i => ids.Contains(i?.Trim() ?? "")).ToList();
                preset.Use = (preset.Use ?? new List<StackUse>()).Where(u => ids.Contains(u?.Step?.Trim() ?? "")).ToList();
                if ((hadTarget && preset.To.Count == 0) || (preset.To.Count == 0 && preset.Use.Count == 0))
                    continue;
                keep.Add(preset);
            }
            stack.Presets = keep;
            PruneRules(stack);
        }

        /// <summary>Bỏ quy tắc theo dõi một bước đã bị xoá (id không còn). Quy tắc theo dõi mọi bước được giữ.</summary>
        public static void PruneRules(StackDef stack)
        {
            var ids = new HashSet<string>((stack.Steps ?? new List<StackStep>()).Select(s => s.Id?.Trim()).Where(i => !string.IsNullOrEmpty(i)), StringComparer.OrdinalIgnoreCase);
            stack.Rules = (stack.Rules ?? new List<StackRule>())
                .Where(r => (string.IsNullOrWhiteSpace(r?.Step) || ids.Contains(r.Step.Trim())) && (r.Do != RuleDo.Run || ids.Contains(r.Target?.Trim() ?? "")))
                .ToList();
        }

        public static StackPreset FindPreset(StackDef stack, string name) =>
            (stack.Presets ?? new List<StackPreset>()).FirstOrDefault(p => string.Equals(p.Name?.Trim(), name?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>Chỉ số các bước đích của preset (rỗng: chạy cả workflow). Chỉ gọi với workflow đã qua <see cref="Validate(StackDef)"/>.</summary>
        public static List<int> PresetTargets(StackDef stack, StackPreset preset) =>
            (preset.To ?? new List<string>()).Select(id => IndexOfId(stack, id)).Distinct().ToList();

        /// <summary>Bước nào đổi sang profile nào (chỉ số → id profile) theo preset.</summary>
        public static Dictionary<int, string> PresetUses(StackDef stack, StackPreset preset)
        {
            var map = new Dictionary<int, string>();
            foreach (var use in preset.Use ?? new List<StackUse>())
                map[IndexOfId(stack, use.Step)] = use.Profile.Trim();
            return map;
        }

        private static int IndexOfId(StackDef stack, string id) =>
            stack.Steps.FindIndex(s => string.Equals(s.Id?.Trim(), id?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Chỉ số các bước mỗi bước phải chờ, theo <see cref="StackStep.Needs"/> (chế độ đồ thị). Chỉ gọi với workflow đã qua
        /// <see cref="Validate(StackDef)"/>.
        /// </summary>
        public static List<int>[] GraphNeeds(StackDef stack)
        {
            var steps = stack.Steps ?? new List<StackStep>();
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < steps.Count; i++)
                if (!string.IsNullOrWhiteSpace(steps[i].Id))
                    index[steps[i].Id.Trim()] = i;
            return steps.Select(s => (s.Needs ?? new List<string>())
                .Select(n => index[n.Trim()]).Distinct().OrderBy(n => n).ToList()).ToArray();
        }

        /// <summary>Phụ thuộc của mọi bước: theo <see cref="StackStep.Needs"/> (chế độ đồ thị) hoặc ngầm theo đợt (chế độ cũ). Chỉ gọi khi <see cref="Validate(StackDef)"/> báo null.</summary>
        public static List<int>[] NeedsOf(StackDef stack) =>
            IsGraph(stack) ? GraphNeeds(stack) : LegacyNeeds(stack.Steps ?? new List<StackStep>());

        /// <summary>
        /// Phần chạy khi chỉ muốn tới các bước <paramref name="targets"/>: chính các bước đó cùng mọi bước chúng cần (ADR-010 D4), tăng dần.
        /// Chỉ số ngoài khoảng thì ném <see cref="ArgumentException"/>.
        /// </summary>
        public static SortedSet<int> RunTo(StackDef stack, IEnumerable<int> targets)
        {
            var count = (stack.Steps ?? new List<StackStep>()).Count;
            var needs = NeedsOf(stack);
            var result = new SortedSet<int>();
            foreach (var target in targets)
            {
                if (target < 0 || target >= count)
                    throw new ArgumentException($"Không có bước {target + 1} (workflow có {count} bước).");
                result.Add(target);
                foreach (var ancestor in Ancestors(needs, target))
                    result.Add(ancestor);
            }
            return result;
        }

        /// <summary>Mọi bước đứng trước (trực tiếp hoặc gián tiếp) của bước <paramref name="index"/>, theo <paramref name="needs"/>, tăng dần.</summary>
        internal static List<int> Ancestors(List<int>[] needs, int index)
        {
            var seen = new SortedSet<int>();
            var todo = new Stack<int>(needs[index]);
            while (todo.Count > 0)
            {
                var n = todo.Pop();
                if (seen.Add(n))
                    foreach (var m in needs[n])
                        todo.Push(m);
            }
            return seen.ToList();
        }

        /// <summary>
        /// Phụ thuộc ngầm của chế độ cũ: mỗi bước chờ mọi bước của đợt liền trước. Dùng khi chuyển workflow sang chạy theo phụ thuộc
        /// mà hành vi không đổi. Nhóm sai thì ném <see cref="ArgumentException"/>.
        /// </summary>
        public static List<int>[] LegacyNeeds(IEnumerable<StackStep> steps)
        {
            var list = steps.ToList();
            var result = list.Select(s => new List<int>()).ToArray();
            var batches = Batches(list);
            for (var b = 1; b < batches.Count; b++)
                foreach (var i in batches[b])
                    result[i].AddRange(batches[b - 1]);
            return result;
        }
    }

    /// <summary>Đổi <see cref="StackStep"/> (chỉ giữ id) thành lệnh cụ thể theo workspace hiện tại.</summary>
    public static class StackResolver
    {
        /// <summary>Nhãn của tác vụ chạy từ một action: "Angular · Chạy dev · :4200".</summary>
        public static string ActionLabel(ToolDef tool, ActionDef action, VariantDef variant, int? port)
        {
            var label = $"{tool.Name} · {action.Label}";
            if (action.Variants.Count > 1)
                label += " · " + variant.Label;
            if (port.HasValue)
                label += " · :" + port.Value;
            return label;
        }

        public static string NormalizeWait(string wait) =>
            string.IsNullOrWhiteSpace(wait) ? WaitKind.None : wait.Trim().ToLowerInvariant();

        /// <summary>Lỗi của riêng bước (kiểu chờ, chuỗi log, hạn chờ), không cần tra workspace; null nếu ổn.</summary>
        internal static string WaitProblem(StackStep step, string wait)
        {
            if (wait != WaitKind.None && wait != WaitKind.Port && wait != WaitKind.Exit && wait != WaitKind.Log)
                return $"Kiểu chờ \"{step.Wait}\" không hợp lệ.";
            if (wait == WaitKind.Log && string.IsNullOrWhiteSpace(step.WaitLog))
                return "Bước chờ dòng log nhưng chưa khai báo chuỗi cần chờ (waitLog).";
            if (step.TimeoutSec < 0 || step.TimeoutSec > StackStep.MaxTimeoutSec)
                return $"Hạn chờ phải từ 0 đến {StackStep.MaxTimeoutSec} giây (đang là {step.TimeoutSec}).";
            if (step.Retry < 0 || step.Retry > StackStep.MaxRetry)
                return $"Số lần thử lại phải từ 0 đến {StackStep.MaxRetry} (đang là {step.Retry}).";
            if (step.RetryDelaySec < 0 || step.RetryDelaySec > StackStep.MaxRetryDelaySec)
                return $"Thời gian chờ giữa các lần thử lại phải từ 0 đến {StackStep.MaxRetryDelaySec} giây (đang là {step.RetryDelaySec}).";
            foreach (var name in step.Exports ?? new List<string>())
            {
                var problem = StepExports.CheckName(name);
                if (problem != null)
                    return problem;
            }
            return null;
        }

        /// <summary>Kiểm sau khi đã có lệnh cụ thể: chờ log cần output, mà cửa sổ riêng không có output.</summary>
        private static ResolvedStep CheckSpec(ResolvedStep result)
        {
            if (!result.IsBroken && result.Spec != null && result.Spec.Window && result.Wait == WaitKind.Log)
                return Broken(result, "Lệnh chạy ở cửa sổ riêng nên không có log để chờ.");
            if (!result.IsBroken && result.Spec != null && result.Spec.Window && result.Step.Exports?.Count > 0)
                return Broken(result, "Lệnh chạy ở cửa sổ riêng nên không có output để xuất biến.");
            return result;
        }

        [ThreadStatic]
        private static ToolStore _ambientLibrary;

        /// <summary>
        /// Trong khối using, bước loại "library" tra thư viện trong <paramref name="store"/> (cho luồng hiện tại) thay vì
        /// file thư viện mặc định. Dùng khi người gọi đã có sẵn kho (MCP, thử nghiệm).
        /// </summary>
        public static IDisposable UseLibrary(ToolStore store)
        {
            var previous = _ambientLibrary;
            _ambientLibrary = store;
            return new Scope(() => _ambientLibrary = previous);
        }

        private sealed class Scope : IDisposable
        {
            private Action _onDispose;

            public Scope(Action onDispose)
            {
                _onDispose = onDispose;
            }

            public void Dispose()
            {
                _onDispose?.Invoke();
                _onDispose = null;
            }
        }

        internal static ToolStore LibraryStore(ToolStore explicitStore)
        {
            if (explicitStore != null)
                return explicitStore;
            if (_ambientLibrary != null)
                return _ambientLibrary;
            try
            {
                return ToolStore.Peek(ToolStore.DefaultPath);   // chỉ đọc, xem ToolStore.Peek
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException)
            {
                return null;
            }
        }

        /// <summary>
        /// <paramref name="library"/>: kho tool dùng cho bước loại "library"; null thì lấy kho của <see cref="UseLibrary"/>
        /// hoặc file thư viện mặc định.
        /// </summary>
        public static ResolvedStep Resolve(Workspace ws, StackStep step, int index, ToolStore library = null, IList<string> answers = null)
        {
            var result = new ResolvedStep { Index = index, Step = step, Wait = NormalizeWait(step.Wait), Group = step.Group };
            result.Label = FallbackLabel(ws, step);
            answers = answers ?? step.Answers;

            var waitProblem = WaitProblem(step, result.Wait);
            if (waitProblem != null)
                return Broken(result, waitProblem);

            // "custom" không kèm profile là bước lệnh riêng kiểu cũ (ActionId = id lệnh); có profile thì profile trỏ tới lệnh.
            // Mọi kind khác là toolId: một đường chạy chung (lệnh gốc + hậu tố + tham số).
            if (ProfileKind.IsCustom(step.Kind) && !string.IsNullOrEmpty(step.ProfileId))
                return CheckSpec(ResolveCustomProfile(ws, step, result, answers));
            return CheckSpec(string.Equals(step.Kind, TaskKey.Custom, StringComparison.OrdinalIgnoreCase)
                ? ResolveCustomStep(ws, step, result, step.RunGroupId)
                : ResolveAction(ws, step, result, library, null, answers));
        }

        public static IReadOnlyList<ResolvedStep> ResolveAll(Workspace ws, StackDef stack, ToolStore library = null) =>
            stack.Steps.Select((s, i) => Resolve(ws, s, i, library)).ToList();

        /// <summary>
        /// Tool <paramref name="toolId"/> trong kho <paramref name="library"/> / kho của <see cref="UseLibrary"/>; không có thì
        /// tra <see cref="ToolCatalog.Source"/>. null nếu không thấy ở đâu.
        /// </summary>
        public static ToolEntry FindTool(string toolId, ToolStore library = null)
        {
            if (string.IsNullOrWhiteSpace(toolId))
                return null;
            var store = library ?? _ambientLibrary;
            var found = store?.Find(toolId);
            if (found != null)
                return found;
            return (ToolCatalog.Source() ?? new ToolEntry[0])
                .FirstOrDefault(e => e != null && string.Equals(e.Id, toolId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Profile trỏ tới lệnh riêng (Kind "custom", RefId = id lệnh). Tham số thêm (Vals["args"]) nối sau dòng lệnh.</summary>
        private static ResolvedStep ResolveCustomProfile(Workspace ws, StackStep step, ResolvedStep result, IList<string> answers)
        {
            Profile profile = null;
            if (!string.IsNullOrEmpty(step.ProfileId))
            {
                profile = FindProfile(ws, step.ProfileId, answers);
                if (profile == null)
                    return Broken(result, "Profile đã bị xoá.");
                if (!string.Equals(profile.Kind, step.Kind, StringComparison.OrdinalIgnoreCase))
                    return Broken(result, $"Profile \"{profile.Label}\" không còn thuộc loại này.");
            }

            var refId = profile != null ? profile.RefId : step.ActionId;
            if (string.IsNullOrWhiteSpace(refId))
                return Broken(result, "Thiếu tham chiếu tới tool hoặc lệnh riêng (refId).");

            var extra = profile?.ExtraArgs ?? "";
            var argsError = profile != null ? profile.ArgsError : CommandBuilder.CheckExtraArgs(extra);
            if (argsError != null)
                return Broken(result, argsError);
            var pending = PendingMessage(profile);
            if (pending != null)
                return Broken(result, pending);

            var port = step.Port > 0 ? step.Port : (int?)null;
            if (result.Wait == WaitKind.Port && port == null)
                return Broken(result, "Bước chờ cổng nhưng chưa khai báo cổng.");

            var command = ws.Customs.Find(c => string.Equals(c.Id, refId, StringComparison.OrdinalIgnoreCase));
            if (command == null)
                return Broken(result, "Lệnh riêng đã bị xoá.");
            var customLabel = profile != null ? profile.Label : command.Label;
            result.Label = customLabel;
            result.Spec = new TaskSpec
            {
                WorkspaceId = ws.Id,
                Label = customLabel,
                CommandLine = CommandBuilder.CustomLine(command, extra),
                Cwd = ws.ResolveCwd(command.Cwd),
                Window = command.Window,
                Port = port,
                Key = profile != null ? TaskKey.ForProfile(ws.Id, profile) : TaskKey.ForCustom(ws.Id, command.Id),
            };
            return WithVariables(ws, result, profile?.VariableGroupId);
        }

        /// <summary>
        /// Lệnh một lần theo action + tham số, không cần profile (dùng cho agent gọi trực tiếp).
        /// Cùng luật kiểm tra như bước bộ chạy; sai tên action/biến thể hoặc tham số thì trả về bước hỏng kèm lý do.
        /// </summary>
        /// <param name="groupId">Nhóm biến (id) đưa vào môi trường của lệnh; null/rỗng = không. Nhóm lỗi thì bước hỏng (D5).</param>
        public static ResolvedStep ResolveAdHoc(Workspace ws, string kind, string actionId, string variantId, IDictionary<string, string> vals,
            string groupId = null)
        {
            var step = new StackStep { Kind = kind, ActionId = actionId ?? "", VariantId = variantId };
            var result = new ResolvedStep { Index = 0, Step = step, Wait = WaitKind.None, Label = kind + (string.IsNullOrEmpty(actionId) ? "" : " · " + actionId) };

            // Hậu tố rỗng: chạy lệnh gốc của tool; vals["args"] (nếu có) là tham số thêm.
            if (string.IsNullOrEmpty(actionId) && !ProfileKind.IsCustom(kind))
            {
                string extra = null;
                vals?.TryGetValue(ProfileKind.ArgsKey, out extra);
                return WithVariables(ws, ResolveAction(ws, step, result, null, extra), groupId);
            }

            var tool = ToolCatalog.Find(kind);
            if (tool == null)
                return Broken(result, $"Tool \"{kind}\" không có trong danh mục.");
            var binding = ws.Binding(kind);
            if (binding == null)
                return Broken(result, $"Tool {tool.Name} chưa được gắn vào workspace này.");
            var action = ToolCatalog.FindAction(ws, binding, actionId);
            if (action == null)
                return Broken(result, $"Không có lệnh \"{actionId}\" của {tool.Name}.");
            var variant = string.IsNullOrWhiteSpace(variantId)
                ? action.Default
                : action.Variants.FirstOrDefault(v => string.Equals(v.Id, variantId, StringComparison.OrdinalIgnoreCase));
            if (variant == null)
                return Broken(result, $"Không có biến thể \"{variantId}\" của lệnh \"{actionId}\".");

            var errors = CommandBuilder.Validate(variant, vals);
            if (errors.Count > 0)
                return Broken(result, string.Join(" ", errors.Values));

            var port = CommandBuilder.PortOf(variant, vals);
            result.Label = ActionLabel(tool, action, variant, port);
            result.Spec = new TaskSpec
            {
                WorkspaceId = ws.Id,
                Label = result.Label,
                CommandLine = CommandBuilder.Build(variant, vals),
                Cwd = CommandBuilder.ToolCwd(ws, binding, FindTool(kind)),
                Port = port,
                Key = TaskKey.ForAction(ws.Id, tool.Kind, action.Id, variant.Id),
            };
            return WithVariables(ws, result, groupId);
        }

        /// <summary>
        /// Bước lệnh riêng kiểu cũ (Kind "custom", ActionId = id lệnh) kèm nhóm biến tuỳ chọn (dùng khi agent chạy lệnh riêng
        /// trực tiếp). <paramref name="groupId"/> null/rỗng = không biến; nhóm lỗi thì bước hỏng (D5).
        /// </summary>
        public static ResolvedStep ResolveCustom(Workspace ws, StackStep step, string groupId = null)
        {
            var result = new ResolvedStep { Index = 0, Step = step, Wait = NormalizeWait(step.Wait), Group = step.Group };
            result.Label = FallbackLabel(ws, step);
            var waitProblem = WaitProblem(step, result.Wait);
            if (waitProblem != null)
                return Broken(result, waitProblem);
            return CheckSpec(ResolveCustomStep(ws, step, result, groupId));
        }

        /// <summary>
        /// Gắn biến của nhóm <paramref name="groupId"/> vào <paramref name="spec"/> (Env + Secrets để che log).
        /// Trả thông báo lỗi (D5, nhóm không còn...) nếu không chạy được; null nếu ổn hoặc không gắn nhóm.
        /// Dùng cho nơi tự dựng TaskSpec từ profile (giao diện) để cùng luật với bộ chạy.
        /// </summary>
        public static string ApplyVariables(Workspace ws, TaskSpec spec, string groupId)
        {
            if (spec == null || string.IsNullOrWhiteSpace(groupId))
                return null;
            var vars = VariableGroups.Resolve(ws, groupId);
            if (!vars.Ok)
                return vars.Error;
            spec.Env = vars.Env.Count > 0 ? new Dictionary<string, string>(vars.Env, StringComparer.OrdinalIgnoreCase) : null;
            spec.Secrets = vars.Secrets.Count > 0 ? new List<string>(vars.Secrets) : null;
            return null;
        }

        /// <summary>Bước đã có Spec: gắn biến nhóm; nhóm lỗi thì bỏ Spec và báo hỏng.</summary>
        private static ResolvedStep WithVariables(Workspace ws, ResolvedStep result, string groupId)
        {
            var error = ApplyVariables(ws, result.Spec, groupId);
            if (error == null)
                return result;
            result.Spec = null;
            return Broken(result, error);
        }

        private static ResolvedStep ResolveCustomStep(Workspace ws, StackStep step, ResolvedStep result, string groupId = null)
        {
            var command = ws.Customs.Find(c => string.Equals(c.Id, step.ActionId, StringComparison.OrdinalIgnoreCase));
            if (command == null)
                return Broken(result, "Lệnh riêng đã bị xoá.");

            result.Label = command.Label;
            var port = step.Port > 0 ? step.Port : (int?)null;
            if (result.Wait == WaitKind.Port && port == null)
                return Broken(result, "Bước chờ cổng nhưng chưa khai báo cổng.");

            result.Spec = new TaskSpec
            {
                WorkspaceId = ws.Id,
                Label = command.Label,
                CommandLine = command.CommandLine,
                Cwd = ws.ResolveCwd(command.Cwd),
                Window = command.Window,
                Port = port,
                Key = TaskKey.ForCustom(ws.Id, command.Id),
            };
            return WithVariables(ws, result, groupId);
        }

        /// <summary>
        /// Đường chạy chung của mọi tool (kind = toolId): ActionId rỗng chạy lệnh gốc
        /// (<see cref="CommandBuilder.ToolCommandLine"/>), ngược lại chạy hậu tố theo biến thể của action.
        /// <paramref name="adHocArgs"/>: tham số thêm khi gọi trực tiếp không qua profile.
        /// </summary>
        private static ResolvedStep ResolveAction(Workspace ws, StackStep step, ResolvedStep result, ToolStore library, string adHocArgs, IList<string> answers = null)
        {
            var entry = FindTool(step.Kind, library);
            var tool = ToolCatalog.Find(step.Kind) ?? (entry != null ? ToolDef.From(entry) : null);
            if (tool == null)
                return Broken(result, $"Máy này chưa có tool \"{step.Kind}\" trong thư viện.");
            var binding = ws.Binding(step.Kind);
            if (binding == null)
                return Broken(result, $"Tool {tool.Name} đã bị gỡ khỏi workspace.");
            // Bước chỉ ghi profile (không ghi hậu tố) thì lấy hậu tố của profile.
            var actionId = step.ActionId;
            if (string.IsNullOrEmpty(actionId) && !string.IsNullOrEmpty(step.ProfileId))
                actionId = ws.Profiles.Find(p => string.Equals(p.Id, step.ProfileId, StringComparison.OrdinalIgnoreCase))?.ActionId;
            if (string.IsNullOrEmpty(actionId))
                return ResolveBase(ws, step, result, binding, entry, tool, adHocArgs, answers);
            var action = ToolCatalog.FindAction(ws, binding, actionId);
            if (action == null)
                return Broken(result, $"Lệnh \"{actionId}\" của {tool.Name} không còn (script đã đổi hoặc bị xoá).");

            Profile profile = null;
            if (!string.IsNullOrEmpty(step.ProfileId))
            {
                profile = FindProfile(ws, step.ProfileId, answers);
                if (profile == null)
                    return Broken(result, "Profile đã bị xoá.");
                if (!string.Equals(profile.Kind, step.Kind, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(profile.ActionId, actionId, StringComparison.OrdinalIgnoreCase))
                    return Broken(result, $"Profile \"{profile.Label}\" không còn thuộc lệnh này.");
            }

            var variant = action.Variant(profile != null ? profile.VariantId : step.VariantId);
            var vals = profile?.Vals;
            var usePairs = profile != null && profile.HasPairs;
            if (usePairs)
            {
                // Cặp thay cho ô {args}: kiểm cặp riêng, còn các ô khác (cổng...) kiểm như thường.
                var pairError = profile.ArgsError ?? PendingMessage(profile);
                if (pairError != null)
                    return Broken(result, pairError);
                vals = new Dictionary<string, string>(vals ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase) { [ProfileKind.ArgsKey] = "" };
            }
            var errors = CommandBuilder.Validate(variant, vals);
            if (errors.Count > 0)
                return Broken(result, string.Join(" ", errors.Values));

            var port = CommandBuilder.PortOf(variant, vals) ?? (step.Port > 0 ? step.Port : (int?)null);
            if (result.Wait == WaitKind.Port && port == null)
                return Broken(result, "Bước chờ cổng nhưng lệnh không có cổng; hãy khai báo cổng.");

            var label = profile != null ? profile.Label : ActionLabel(tool, action, variant, port);
            result.Label = label;
            result.Spec = new TaskSpec
            {
                WorkspaceId = ws.Id,
                Label = label,
                CommandLine = usePairs ? CommandBuilder.BuildWithPairs(variant, vals, profile.Pairs) : CommandBuilder.Build(variant, vals),
                Cwd = CommandBuilder.ToolCwd(ws, binding, entry),
                Port = port,
                Key = profile != null ? TaskKey.ForProfile(ws.Id, profile) : TaskKey.ForAction(ws.Id, tool.Kind, action.Id, variant.Id),
            };
            return WithVariables(ws, result, profile?.VariableGroupId);
        }

        /// <summary>Chạy lệnh gốc của tool: lệnh/file + tham số hiệu lực (binding thay tool) + tham số thêm của profile.</summary>
        private static ResolvedStep ResolveBase(Workspace ws, StackStep step, ResolvedStep result, ToolBinding binding,
            ToolEntry entry, ToolDef tool, string adHocArgs, IList<string> answers = null)
        {
            Profile profile = null;
            if (!string.IsNullOrEmpty(step.ProfileId))
            {
                profile = FindProfile(ws, step.ProfileId, answers);
                if (profile == null)
                    return Broken(result, "Profile đã bị xoá.");
                if (!string.Equals(profile.Kind, step.Kind, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(profile.ActionId))
                    return Broken(result, $"Profile \"{profile.Label}\" không còn thuộc lệnh này.");
            }
            if (entry == null)
                return Broken(result, $"Máy này chưa có tool \"{tool.Name}\" trong thư viện.");
            var problem = CommandBuilder.CheckTool(entry);
            if (problem != null)
                return Broken(result, problem);

            var extra = profile != null ? profile.ExtraArgs : (adHocArgs ?? "").Trim();
            var argsError = profile != null ? profile.ArgsError : CommandBuilder.CheckExtraArgs(extra);
            if (argsError != null)
                return Broken(result, argsError);
            var pending = PendingMessage(profile);
            if (pending != null)
                return Broken(result, pending);

            var port = step.Port > 0 ? step.Port : (int?)null;
            if (result.Wait == WaitKind.Port && port == null)
                return Broken(result, "Bước chờ cổng nhưng chưa khai báo cổng.");

            string commandLine;
            try
            {
                commandLine = CommandBuilder.ToolCommandLine(entry, binding, extra);
            }
            catch (NotSupportedException ex)
            {
                return Broken(result, ex.Message);
            }

            var label = profile != null ? profile.Label : tool.Name;
            result.Label = label;
            result.Spec = new TaskSpec
            {
                WorkspaceId = ws.Id,
                Label = label,
                CommandLine = commandLine,
                Cwd = CommandBuilder.ToolCwd(ws, binding, entry),
                Port = port,
                Key = profile != null ? TaskKey.ForProfile(ws.Id, profile) : TaskKey.ForTool(ws.Id, tool.Kind),
            };
            return WithVariables(ws, result, profile?.VariableGroupId);
        }

        /// <summary>Profile theo id; có <paramref name="answers"/> thì trả bản đã điền các cặp hỏi lúc chạy (không ghi vào workspace).</summary>
        private static Profile FindProfile(Workspace ws, string id, IList<string> answers)
        {
            var profile = ws.Profiles.Find(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            return profile != null && answers != null && answers.Count > 0 ? profile.WithAnswers(answers) : profile;
        }

        /// <summary>Lý do chưa chạy được khi profile còn cặp hỏi lúc chạy chưa có giá trị; null nếu đủ. Nơi gọi điền bằng <see cref="Profile.WithAnswers"/>.</summary>
        private static string PendingMessage(Profile profile)
        {
            if (profile == null)
                return null;
            var pending = profile.PendingAsks;
            if (pending.Count == 0)
                return null;
            var names = string.Join(", ", pending.Select(p => string.IsNullOrWhiteSpace(p.Key) ? "đối số" : p.Key.Trim()));
            return $"Cần nhập giá trị trước khi chạy: {names}.";
        }

        private static ResolvedStep Broken(ResolvedStep result, string problem)
        {
            result.Problem = problem;
            return result;
        }

        /// <summary>Tên dùng khi chưa/không đối chiếu được: dựa trên id đã lưu.</summary>
        private static string FallbackLabel(Workspace ws, StackStep step)
        {
            if (!string.IsNullOrEmpty(step.ProfileId) && (ProfileKind.IsCustom(step.Kind) || string.IsNullOrEmpty(step.ActionId)))
            {
                var profile = ws.Profiles.Find(p => string.Equals(p.Id, step.ProfileId, StringComparison.OrdinalIgnoreCase));
                if (profile != null)
                    return profile.Label;
            }
            if (string.Equals(step.Kind, TaskKey.Custom, StringComparison.OrdinalIgnoreCase))
            {
                var command = ws.Customs.Find(c => string.Equals(c.Id, step.ActionId, StringComparison.OrdinalIgnoreCase));
                return "Lệnh riêng · " + (command?.Label ?? "(đã xoá)");
            }
            var name = ToolCatalog.Find(step.Kind)?.Name ?? FindTool(step.Kind)?.Name ?? step.Kind;
            return string.IsNullOrEmpty(step.ActionId) ? name : name + " · " + step.ActionId;
        }
    }

    public enum StepStatus
    {
        Pending,
        /// <summary>Đã bật (hoặc dùng lại tác vụ đang chạy), đang chờ điều kiện của bước.</summary>
        Running,
        Done,
        Failed,
        /// <summary>Chạy một phần (ADR-010): bước không thuộc phần được chạy, không bật và không kiểm.</summary>
        Skipped,
        /// <summary>Người dùng (hoặc quy tắc) dừng workflow khi bước này đang chạy.</summary>
        Stopped,
    }

    public enum RunState
    {
        Running,
        Succeeded,
        Failed,
        /// <summary>Người dùng dừng giữa chừng.</summary>
        Cancelled,
    }

    public sealed class StepProgress
    {
        internal StepProgress(ResolvedStep resolved)
        {
            Resolved = resolved;
        }

        public ResolvedStep Resolved { get; }
        public StepStatus Status { get; internal set; }
        /// <summary>Ghi chú ngắn: "đang chờ cổng 4200", lý do lỗi…</summary>
        public string Detail { get; internal set; }
        /// <summary>Bước này dùng lại tác vụ cùng khoá đang chạy thay vì bật mới.</summary>
        public bool Reused { get; internal set; }

        /// <summary>Lần chạy này đổi profile của bước (preset hoặc chọn lúc chạy), nên bước không chạy lệnh gốc trong workflow.</summary>
        public bool Overridden { get; internal set; }

        /// <summary>Tên các biến bước này đã xuất (không kèm giá trị); rỗng nếu không khai báo.</summary>
        public IReadOnlyList<string> Exported { get; internal set; } = new string[0];

        /// <summary>Id tác vụ của bước này (đã bật mới hoặc dùng lại); null nếu chưa bật. Dùng để mở log đúng bước.</summary>
        public string TaskId { get; internal set; }

        /// <summary>Lúc bước chuyển sang trạng thái hiện tại (UTC); giao diện dùng để hiện "đã chờ 45 giây".</summary>
        public DateTime Since { get; internal set; } = DateTime.UtcNow;

        /// <summary>Lúc bước bắt đầu chạy lần đầu (UTC); null nếu chưa chạy trong lần chạy này. Thử lại không đổi giá trị này.</summary>
        public DateTime? StartedAt { get; internal set; }

        /// <summary>Lúc bước xong hoặc lỗi (UTC); null khi chưa kết thúc.</summary>
        public DateTime? FinishedAt { get; internal set; }
    }

    /// <summary>Một lần chạy bộ chạy: tiến độ từng bước và kết quả. Đọc được từ mọi luồng; <see cref="Changed"/> bắn từ luồng nền.</summary>
    public sealed class StackRun
    {
        private readonly object _lock = new object();
        private readonly List<string> _started = new List<string>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly TaskHost _host;
        private RunState _state = RunState.Running;
        private string _message;

        internal StackRun(TaskHost host, string workspaceId, StackDef stack, IReadOnlyList<ResolvedStep> steps)
        {
            _host = host;
            WorkspaceId = workspaceId;
            StackId = stack.Id;
            Label = stack.Label;
            Def = stack;
            Steps = steps.Select(s => new StepProgress(s)).ToList();
        }

        public string WorkspaceId { get; }
        public string StackId { get; }

        /// <summary>Lúc bắt đầu lần chạy (UTC); mốc 0 của dòng thời gian.</summary>
        public DateTime StartedAtUtc { get; internal set; } = DateTime.UtcNow;

        /// <summary>Workflow lúc bắt đầu chạy (sửa workflow giữa chừng không đổi lần chạy này).</summary>
        internal StackDef Def { get; }

        /// <summary>Chạy theo phụ thuộc (<see cref="StackPlan.IsGraph(StackDef)"/>).</summary>
        internal bool IsGraph => StackPlan.IsGraph(Def);

        private readonly Dictionary<int, Dictionary<string, string>> _exports = new Dictionary<int, Dictionary<string, string>>();
        private List<int>[] _prerequisites;

        /// <summary>Có bước nào khai báo xuất biến.</summary>
        internal bool HasExports => Def.Steps.Any(s => s?.Exports != null && s.Exports.Count > 0);

        internal void SetExports(int index, Dictionary<string, string> values)
        {
            lock (_lock)
                _exports[index] = values;
        }

        /// <summary>
        /// Biến mà các bước đứng trước của bước <paramref name="index"/> đã xuất (bước sau ghi đè bước trước khi trùng tên).
        /// Chế độ đồ thị: tổ tiên theo needs; chế độ cũ: mọi bước ở các đợt trước.
        /// </summary>
        internal Dictionary<string, string> ExportsFor(int index)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                if (_exports.Count == 0)
                    return result;
                if (_prerequisites == null)
                    _prerequisites = StackPlan.NeedsOf(Def);
                foreach (var ancestor in StackPlan.Ancestors(_prerequisites, index))
                    if (_exports.TryGetValue(ancestor, out var values))
                        foreach (var pair in values)
                            result[pair.Key] = pair.Value;
            }
            return result;
        }

        /// <summary>Chạy một phần: các bước thuộc phần chạy; null nếu chạy cả workflow.</summary>
        internal SortedSet<int> Only { get; set; }

        /// <summary>Chạy một phần (<see cref="StackRunner.StartTo"/>).</summary>
        public bool IsPartial => Only != null;

        /// <summary>Bước <paramref name="index"/> thuộc phần chạy (luôn đúng khi chạy cả workflow).</summary>
        public bool Includes(int index) => Only == null || Only.Contains(index);

        /// <summary>Chỉ số bước đầu tiên được chạy (0 nếu chạy từ đầu). Các bước trước đó coi như đã xong ở lần chạy trước.</summary>
        public int StartedFrom { get; internal set; }

        /// <summary>Chỉ số bước lỗi đầu tiên, hoặc -1. Dùng cho "Chạy lại từ bước này" và "Mở log bước lỗi".</summary>
        public int FirstFailedIndex { get { lock (_lock) return Steps.Select((s, i) => new { s, i }).Where(x => x.s.Status == StepStatus.Failed).Select(x => x.i).DefaultIfEmpty(-1).First(); } }
        public string Label { get; }
        public IReadOnlyList<StepProgress> Steps { get; }
        public Task Completion { get; internal set; } = Task.FromResult(0);
        internal CancellationToken Token => _cts.Token;

        public event Action Changed;

        private readonly List<RunNote> _notes = new List<RunNote>();

        /// <summary>Ghi chú của lần chạy: quy tắc nào đã kích hoạt, kết quả agent phân tích (ADR-012).</summary>
        public IReadOnlyList<RunNote> Notes { get { lock (_lock) return _notes.ToArray(); } }

        internal void AddNote(string text)
        {
            lock (_lock)
                _notes.Add(new RunNote(DateTime.UtcNow, text));
            Changed?.Invoke();
        }

        public RunState State { get { lock (_lock) return _state; } }

        /// <summary>Kết quả cho người dùng: thành công, hoặc bước nào lỗi vì sao.</summary>
        public string Message { get { lock (_lock) return _message; } }

        public bool IsActive => State == RunState.Running;

        /// <summary>Id các tác vụ lần chạy này đã bật (không gồm tác vụ dùng lại).</summary>
        public IReadOnlyList<string> StartedTaskIds { get { lock (_lock) return _started.ToArray(); } }

        /// <summary>Còn tác vụ do lần chạy này bật đang chạy.</summary>
        public bool HasRunningTasks => StartedTaskIds.Any(id => _host.Find(id)?.IsRunning == true) || RemoteTasksRunning?.Invoke() == true;

        /// <summary>Lần chạy nền (ADR-012): dừng bằng cách xin tiến trình nền dừng, vì tác vụ nằm ở tiến trình khác.</summary>
        internal Action StopHook { get; set; }

        /// <summary>Lần chạy nền: còn tác vụ chạy ở tiến trình nền không.</summary>
        internal Func<bool> RemoteTasksRunning { get; set; }

        internal void RaiseChanged() => Changed?.Invoke();

        private int _pendingWork;

        /// <summary>Còn việc nền của lần chạy chưa xong (bộ theo dõi quy tắc, agent đang phân tích). Tiến trình nền chờ về 0 rồi mới thoát.</summary>
        public bool HasPendingWork => System.Threading.Volatile.Read(ref _pendingWork) > 0;

        internal void BeginWork() => System.Threading.Interlocked.Increment(ref _pendingWork);

        internal void EndWork() => System.Threading.Interlocked.Decrement(ref _pendingWork);

        /// <summary>Thôi chờ và dừng các tác vụ lần chạy này đã bật.</summary>
        public void Stop()
        {
            _cts.Cancel();
            StopHook?.Invoke();
            foreach (var id in StartedTaskIds)
                _host.Stop(id);
        }

        internal void AddStarted(string taskId)
        {
            lock (_lock)
                _started.Add(taskId);
        }

        internal void Set(int index, StepStatus status, string detail)
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                if (Steps[index].Status != status)
                    Steps[index].Since = now;
                if (status == StepStatus.Running && Steps[index].StartedAt == null)
                    Steps[index].StartedAt = now;
                if (status == StepStatus.Done || status == StepStatus.Failed)
                {
                    Steps[index].FinishedAt = now;
                    if (Steps[index].StartedAt == null)
                        Steps[index].StartedAt = now;
                }
                Steps[index].Status = status;
                Steps[index].Detail = detail;
            }
            Changed?.Invoke();
        }

        internal void Finish(RunState state, string message)
        {
            // onFail=stop (ADR-009 D6): chỉ khi lỗi, không khi người dùng tự dừng; chỉ tác vụ do lần chạy này bật.
            if (state == RunState.Failed && OnFailKind.IsStop(Def?.OnFail))
            {
                var ids = StartedTaskIds;
                var stopped = ids.Count(id => _host.Find(id)?.IsRunning == true);
                foreach (var id in ids)
                    _host.Stop(id);
                if (stopped > 0)
                    message += $" Đã dừng {stopped} tác vụ do workflow này bật (cấu hình: khi lỗi thì dừng).";
            }
            lock (_lock)
            {
                if (state == RunState.Cancelled)
                    foreach (var step in Steps)
                        if (step.Status == StepStatus.Running)
                        {
                            step.Status = StepStatus.Stopped;
                            step.Detail = "đã dừng";
                            step.Since = DateTime.UtcNow;
                        }
                _state = state;
                _message = message;
            }
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Chạy một bộ chạy: các bước tuần tự bằng <see cref="TaskHost"/>. Kiểm hết trước khi bật gì (bước hỏng, thư mục, trùng cổng),
    /// bước đã có tác vụ cùng khoá đang chạy thì dùng lại thay vì bật lần hai. Bước lỗi hoặc hết giờ chờ thì dừng và báo bước nào;
    /// tác vụ đã bật được giữ nguyên để người dùng xem log.
    /// </summary>
    public sealed class StackRunner
    {
        private const string ReusedText = "dùng lại tác vụ đang chạy";

        private readonly TaskHost _host;
        private readonly Func<int, bool> _isListening;
        private readonly object _startLock = new object();

        public StackRunner(TaskHost host, Func<int, bool> isListening = null)
        {
            _host = host;
            _isListening = isListening ?? IsListening;
        }

        public TimeSpan PortTimeout { get; set; } = TimeSpan.FromSeconds(120);

        public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250);

        /// <summary>Hàm phân tích log cho quy tắc agent: (lời nhắc, thư mục làm việc) → chữ trả lời. Test thay bằng bản giả.</summary>
        public Func<string, string, string> Analyzer { get; set; } = LogAnalysis.Analyze;

        /// <summary>Bắt đầu chạy. Lỗi kiểm trước trả về run đã ở trạng thái <see cref="RunState.Failed"/>, không bật tiến trình nào.</summary>
        public StackRun Start(Workspace ws, StackDef stack) => Start(ws, stack, 0);

        /// <summary>
        /// Chạy từ bước <paramref name="fromIndex"/> (chỉ số 0): các bước trước đó coi như đã xong (không chạy, không kiểm lại cổng).
        /// Bước rơi vào giữa một nhóm song song thì lùi về đầu nhóm.
        /// </summary>
        public StackRun Start(Workspace ws, StackDef stack, int fromIndex) => StartCore(ws, stack, fromIndex, null, null);

        /// <summary>
        /// Chạy tới các bước <paramref name="targets"/> (chỉ số 0): chỉ các bước đó và mọi bước chúng cần chạy, bước còn lại ở trạng thái
        /// <see cref="StepStatus.Skipped"/> (ADR-010 D4). Chỉ số ngoài khoảng thì ném <see cref="ArgumentException"/>.
        /// </summary>
        public StackRun StartTo(Workspace ws, StackDef stack, IEnumerable<int> targets)
        {
            if (targets == null)
                throw new ArgumentNullException(nameof(targets));
            var list = targets.ToList();
            if (list.Count == 0)
                throw new ArgumentException("Chưa chọn bước nào để chạy tới.");
            return StartCore(ws, stack, 0, list, null);
        }

        /// <summary>
        /// Chạy với đổi profile (ADR-011 D2): bước <c>uses[i]</c> chạy profile đó (cùng id, phụ thuộc, điều kiện chờ, hạn chờ, biến xuất của bước gốc);
        /// <paramref name="targets"/> null hoặc rỗng là chạy cả workflow. Profile không có thì ném <see cref="ArgumentException"/>; workflow đã lưu không đổi.
        /// </summary>
        public StackRun StartWith(Workspace ws, StackDef stack, IEnumerable<int> targets, IDictionary<int, string> uses)
        {
            var list = targets?.ToList();
            return StartCore(ws, stack, 0, list == null || list.Count == 0 ? null : list, uses);
        }

        /// <summary>Chạy theo preset đã đặt tên của workflow.</summary>
        public StackRun StartPreset(Workspace ws, StackDef stack, string name)
        {
            var problem = StackPlan.Validate(stack);
            if (problem != null)
                throw new ArgumentException(problem);
            var preset = StackPlan.FindPreset(stack, name);
            if (preset == null)
                throw new ArgumentException($"Workflow không có preset \"{name}\".");
            return StartWith(ws, stack, StackPlan.PresetTargets(stack, preset), StackPlan.PresetUses(stack, preset));
        }

        private static StackDef WithUses(Workspace ws, StackDef stack, IDictionary<int, string> uses)
        {
            var copy = stack.Clone();
            foreach (var pair in uses)
            {
                if (pair.Key < 0 || pair.Key >= copy.Steps.Count)
                    throw new ArgumentException($"Không có bước {pair.Key + 1} để đổi profile.");
                var profile = ws.Profiles.Find(p => string.Equals(p.Id, pair.Value, StringComparison.OrdinalIgnoreCase));
                if (profile == null)
                    throw new ArgumentException($"Bước {pair.Key + 1}: không có profile \"{pair.Value}\" trong workspace.");
                var old = copy.Steps[pair.Key];
                var step = StackGraphEditor.StepFor(profile);
                step.Id = old.Id;
                step.Needs = old.Needs;
                step.Group = old.Group;
                step.Wait = old.Wait;
                step.Port = old.Port;
                step.WaitLog = old.WaitLog;
                step.TimeoutSec = old.TimeoutSec;
                step.Exports = old.Exports;
                step.Retry = old.Retry;
                step.RetryDelaySec = old.RetryDelaySec;
                copy.Steps[pair.Key] = step;
            }
            return copy;
        }

        private StackRun StartCore(Workspace ws, StackDef stack, int fromIndex, List<int> targets, IDictionary<int, string> uses = null)
        {
            if (uses != null && uses.Count > 0)
                stack = WithUses(ws, stack, uses);
            var run = new StackRun(_host, ws.Id, stack, StackResolver.ResolveAll(ws, stack));
            if (uses != null)
                foreach (var key in uses.Keys)
                    run.Steps[key].Overridden = true;
            if (targets != null && StackPlan.Validate(stack) == null)
            {
                run.Only = StackPlan.RunTo(stack, targets);
                for (var i = 0; i < run.Steps.Count; i++)
                    if (!run.Only.Contains(i))
                    {
                        run.Steps[i].Status = StepStatus.Skipped;
                        run.Steps[i].Detail = "không thuộc phần chạy";
                    }
            }
            run.StartedFrom = StartIndex(run, fromIndex);
            for (var i = 0; i < run.StartedFrom; i++)
            {
                run.Steps[i].Status = StepStatus.Done;
                run.Steps[i].Detail = "xong ở lần chạy trước";
            }
            var problem = Precheck(ws, run);
            if (problem != null)
            {
                run.Finish(RunState.Failed, problem);
                return run;
            }
            run.Completion = Task.Run(() => Execute(run));
            if (RuleWatcher.Needed(run.Def))
                new RuleWatcher(_host, run, Analyzer, ws.Path, TimeSpan.FromMilliseconds(Math.Max(100, PollInterval.TotalMilliseconds))).Start();
            return run;
        }

        private static int StartIndex(StackRun run, int fromIndex)
        {
            if (fromIndex <= 0 || run.Steps.Count == 0)
                return 0;
            fromIndex = Math.Min(fromIndex, run.Steps.Count - 1);
            try
            {
                var batch = StackPlan.Batches(run.Steps.Select(s => s.Resolved.Step)).FirstOrDefault(b => b.Contains(fromIndex));
                return batch == null ? fromIndex : batch[0];
            }
            catch (ArgumentException)
            {
                return 0; // nhóm sai: Precheck sẽ báo lỗi
            }
        }

        private string Precheck(Workspace ws, StackRun run)
        {
            var steps = run.Steps;
            if (steps.Count == 0)
                return "Bộ chạy chưa có bước nào.";
            var groupProblem = StackPlan.Validate(run.Def);
            if (groupProblem != null)
                return groupProblem;
            if (!ws.PathExists)
                return "Không tìm thấy thư mục workspace: " + ws.Path + ". Hãy trỏ lại thư mục trước khi chạy.";

            var broken = steps.Where(s => s.Resolved.Index >= run.StartedFrom && run.Includes(s.Resolved.Index) && s.Resolved.IsBroken).ToList();
            if (broken.Count > 0)
            {
                foreach (var s in broken)
                {
                    s.Status = StepStatus.Failed;
                    s.Detail = s.Resolved.Problem;
                }
                var first = broken[0].Resolved;
                return $"Bước {first.Index + 1} \"{first.Label}\" hỏng: {first.Problem}" + (broken.Count > 1 ? $" (và {broken.Count - 1} bước khác)" : "");
            }

            var used = _host.UsedPorts();
            var claimed = new Dictionary<int, string>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in steps.Where(x => x.Resolved.Index >= run.StartedFrom && run.Includes(x.Resolved.Index)))
            {
                var spec = s.Resolved.Spec;
                var n = s.Resolved.Index + 1;
                if (!Directory.Exists(spec.Cwd))
                    return $"Bước {n} \"{s.Resolved.Label}\": không tìm thấy thư mục chạy {spec.Cwd}.";

                // Bước sẽ dùng lại tác vụ đang chạy (hoặc của bước trước cùng khoá) thì không đụng cổng.
                var reused = !seenKeys.Add(spec.Key) || FindRunning(spec.Key) != null;
                if (reused || !spec.Port.HasValue)
                    continue;
                var conflict = PortRules.Conflict(spec.Port.Value, used);
                if (conflict != null)
                    return $"Bước {n} \"{s.Resolved.Label}\": {conflict}";
                if (claimed.TryGetValue(spec.Port.Value, out var other))
                    return $"Bước {n} \"{s.Resolved.Label}\" trùng cổng {spec.Port.Value} với \"{other}\".";
                claimed[spec.Port.Value] = s.Resolved.Label;
            }
            return null;
        }

        /// <summary>Ghi chú của bước đã xong: dùng lại tác vụ cũ, và/hoặc các biến đã xuất.</summary>
        private static string DoneDetail(StepProgress step)
        {
            var parts = new List<string>();
            if (step.Reused)
                parts.Add(ReusedText);
            if (step.Exported.Count > 0)
                parts.Add("đã xuất " + string.Join(", ", step.Exported));
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }

        private TaskInfo FindRunning(string key) =>
            _host.Running().FirstOrDefault(t => string.Equals(t.Spec.Key, key, StringComparison.OrdinalIgnoreCase));

        private void Execute(StackRun run)
        {
            if (run.IsGraph || run.IsPartial)
            {
                ExecuteGraph(run);
                return;
            }
            var current = 0;
            try
            {
                foreach (var batch in StackPlan.Batches(run.Steps.Select(s => s.Resolved.Step)))
                {
                    if (batch[batch.Count - 1] < run.StartedFrom)
                        continue;
                    current = batch[0];
                    run.Token.ThrowIfCancellationRequested();
                    if (batch.Count > 1)
                    {
                        if (!RunGroup(run, batch))
                            return;
                        continue;
                    }
                    var step = run.Steps[current];
                    var failure = WithRetry(run, step, () => RunStep(run, step));
                    if (failure != null)
                    {
                        run.Set(current, StepStatus.Failed, failure);
                        run.Finish(RunState.Failed, $"Dừng ở bước {current + 1} \"{step.Resolved.Label}\": {failure}");
                        return;
                    }
                    run.Set(current, StepStatus.Done, DoneDetail(step));
                }
                run.Finish(RunState.Succeeded, "Đã chạy xong " + run.Steps.Count + " bước.");
            }
            catch (OperationCanceledException)
            {
                run.Finish(RunState.Cancelled, $"Đã dừng ở bước {current + 1}.");
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is ArgumentException || ex is IOException)
            {
                var label = run.Steps[current].Resolved.Label;
                run.Set(current, StepStatus.Failed, ex.Message);
                run.Finish(RunState.Failed, $"Dừng ở bước {current + 1} \"{label}\": không chạy được lệnh: {ex.Message}");
            }
        }

        /// <summary>
        /// Chạy theo phụ thuộc (ADR-009 D3): bước nào mọi <see cref="StackStep.Needs"/> đã đạt điều kiện chờ thì bắt đầu, các bước sẵn sàng
        /// cùng lúc chạy song song. Bước lỗi thì không bật thêm bước nào; các bước đã bật chờ nốt rồi workflow dừng (như ranh giới nhóm).
        /// </summary>
        private void ExecuteGraph(StackRun run)
        {
            var count = run.Steps.Count;
            var needs = StackPlan.NeedsOf(run.Def);
            var state = new GraphState[count];
            for (var i = 0; i < run.StartedFrom; i++)
                state[i] = GraphState.Done;
            for (var i = 0; i < count; i++)
                if (!run.Includes(i))
                    state[i] = GraphState.Done;   // không thuộc phần chạy: không bật, và không ai trong phần chạy chờ nó
            var running = new Dictionary<int, Task<string>>();
            var failures = new List<int>();
            try
            {
                while (true)
                {
                    run.Token.ThrowIfCancellationRequested();
                    if (failures.Count == 0)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            if (state[i] != GraphState.Pending || needs[i].Any(n => state[n] != GraphState.Done))
                                continue;
                            state[i] = GraphState.Running;
                            var step = run.Steps[i];
                            running[i] = Task.Run(() => RunStepGuarded(run, step));
                        }
                    }
                    if (running.Count == 0)
                        break;

                    Task.WaitAny(running.Values.Cast<Task>().ToArray(), run.Token);
                    foreach (var pair in running.Where(p => p.Value.IsCompleted).ToList())
                    {
                        running.Remove(pair.Key);
                        string failure;
                        try
                        {
                            failure = pair.Value.Result;
                        }
                        catch (AggregateException ex) when (ex.InnerException is OperationCanceledException)
                        {
                            throw new OperationCanceledException(run.Token);
                        }
                        if (failure == null)
                        {
                            state[pair.Key] = GraphState.Done;
                            run.Set(pair.Key, StepStatus.Done, DoneDetail(run.Steps[pair.Key]));
                        }
                        else
                        {
                            state[pair.Key] = GraphState.Failed;
                            failures.Add(pair.Key);
                            run.Set(pair.Key, StepStatus.Failed, failure);
                        }
                    }
                }

                if (failures.Count == 0)
                {
                    run.Finish(RunState.Succeeded, run.IsPartial
                        ? $"Đã chạy xong {run.Only.Count}/{count} bước (chỉ phần được chọn)."
                        : "Đã chạy xong " + count + " bước.");
                    return;
                }
                failures.Sort();
                var first = failures[0];
                var message = $"Dừng ở bước {first + 1} \"{run.Steps[first].Resolved.Label}\": {run.Steps[first].Detail}";
                if (failures.Count > 1)
                    message += $" (và {failures.Count - 1} bước khác cũng lỗi)";
                run.Finish(RunState.Failed, message);
            }
            catch (OperationCanceledException)
            {
                var active = running.Keys.OrderBy(k => k).Select(k => (k + 1).ToString()).ToList();
                run.Finish(RunState.Cancelled, active.Count == 0 ? "Đã dừng." : "Đã dừng khi đang chạy bước " + string.Join(", ", active) + ".");
            }
        }

        private enum GraphState
        {
            Pending,
            Running,
            Done,
            Failed,
        }

        /// <summary>
        /// Chạy một nhóm: mọi bước bắt đầu cùng lúc, mỗi bước theo Wait của riêng nó. Đợi tất cả xong; bước lỗi không kill bước cùng nhóm
        /// nhưng bộ chạy dừng tại ranh giới nhóm. Trả false nếu đã kết thúc bộ chạy (lỗi).
        /// </summary>
        private bool RunGroup(StackRun run, List<int> batch)
        {
            var tasks = batch.Select(i => Task.Run(() => RunStepGuarded(run, run.Steps[i]))).ToArray();
            try
            {
                Task.WaitAll(tasks);
            }
            catch (AggregateException) when (run.Token.IsCancellationRequested)
            {
                throw new OperationCanceledException(run.Token);
            }

            var failed = new List<int>();
            for (var k = 0; k < batch.Count; k++)
            {
                var index = batch[k];
                var failure = tasks[k].Result;
                if (failure != null)
                {
                    failed.Add(index);
                    run.Set(index, StepStatus.Failed, failure);
                }
                else
                {
                    run.Set(index, StepStatus.Done, DoneDetail(run.Steps[index]));
                }
            }
            if (failed.Count == 0)
                return true;

            var first = failed[0];
            var message = $"Dừng ở bước {first + 1} \"{run.Steps[first].Resolved.Label}\": {run.Steps[first].Detail}";
            if (failed.Count > 1)
                message += $" (và {failed.Count - 1} bước khác trong nhóm cũng lỗi)";
            run.Finish(RunState.Failed, message);
            return false;
        }

        private string RunStepGuarded(StackRun run, StepProgress step) => WithRetry(run, step, () =>
        {
            try
            {
                return RunStep(run, step);
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is ArgumentException || ex is IOException)
            {
                return "không chạy được lệnh: " + ex.Message;
            }
        });

        /// <summary>
        /// Thử lại bước lỗi (ADR-011 D3): tối đa <see cref="StackStep.Retry"/> lần, mỗi lần dừng tác vụ do chính bước này bật rồi chờ
        /// <see cref="StackStep.RetryDelaySec"/> giây. Người dùng dừng workflow thì ném <see cref="OperationCanceledException"/>, không thử lại.
        /// Bước không khai báo retry chạy đúng một lần như trước.
        /// </summary>
        private string WithRetry(StackRun run, StepProgress step, Func<string> attempt)
        {
            var step0 = step.Resolved.Step;
            var retries = Math.Max(0, step0.Retry);
            var failure = attempt();
            for (var n = 1; failure != null && n <= retries; n++)
            {
                run.Token.ThrowIfCancellationRequested();
                var delay = Math.Max(0, step0.RetryDelaySec);
                run.Set(step.Resolved.Index, StepStatus.Running, $"lần {n} lỗi: {failure}; thử lại sau {delay} giây (còn {retries - n + 1} lần)");
                StopOwnTask(step);
                if (run.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(delay)))
                    throw new OperationCanceledException(run.Token);
                step.Reused = false;
                step.TaskId = null;
                step.Exported = new string[0];
                failure = attempt();
            }
            return failure != null && retries > 0 ? failure + $" (đã thử {retries + 1} lần)" : failure;
        }

        /// <summary>Dừng tác vụ do chính bước này bật ở lần thử trước (không đụng tác vụ dùng lại) để lần thử lại bật mới.</summary>
        private void StopOwnTask(StepProgress step)
        {
            if (step.Reused || string.IsNullOrEmpty(step.TaskId))
                return;
            var id = step.TaskId;
            if (_host.Find(id)?.IsRunning != true)
                return;
            _host.Stop(id);
            var until = DateTime.UtcNow.AddSeconds(10);
            while (_host.Find(id)?.IsRunning == true && DateTime.UtcNow < until)
                Thread.Sleep(50);
        }

        /// <summary>Chạy một bước; trả lý do lỗi hoặc null nếu bước hoàn tất (đã qua điều kiện chờ).</summary>
        private string RunStep(StackRun run, StepProgress step)
        {
            var resolved = step.Resolved;
            TaskInfo task;
            // Đăng ký nghe log TRƯỚC khi bật tác vụ để không bỏ sót dòng in ra ngay lúc khởi động.
            var exports = (resolved.Step.Exports ?? new List<string>()).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            using (var watch = resolved.Wait == WaitKind.Log || exports.Count > 0 ? new LogWatch(_host, resolved.Wait == WaitKind.Log ? resolved.Step.WaitLog : null, exports) : null)
            {
                lock (_startLock)
                {
                    task = FindRunning(resolved.Spec.Key);
                    if (task == null)
                    {
                        var spec = resolved.Spec.Clone();
                        ApplyExports(run, resolved.Index, spec);
                        watch?.Target(spec);
                        task = _host.Start(spec);
                        run.AddStarted(task.Id);
                        // Stop() có thể đến đúng lúc đang bật: không để tác vụ vừa bật sót lại.
                        if (run.Token.IsCancellationRequested)
                            _host.Stop(task.Id);
                        run.Token.ThrowIfCancellationRequested();
                        run.Set(resolved.Index, StepStatus.Running, null);
                    }
                    else
                    {
                        step.Reused = true;
                        watch?.Reuse(task);
                        run.Set(resolved.Index, StepStatus.Running, ReusedText);
                    }
                }

                step.TaskId = task.Id;

                string failure = null;
                switch (resolved.Wait)
                {
                    case WaitKind.Port:
                        failure = WaitPort(run, step, task);
                        break;
                    case WaitKind.Exit:
                        failure = WaitExit(run, step, task);
                        break;
                    case WaitKind.Log:
                        failure = WaitLogLine(run, step, task, watch);
                        break;
                }
                return failure ?? CollectExports(run, step, task, watch, exports);
            }
        }

        /// <summary>Đưa biến mà các bước trước đã xuất vào môi trường của bước sắp bật; biến của nhóm biến thắng khi trùng tên (ADR-009 D5).</summary>
        private static void ApplyExports(StackRun run, int index, TaskSpec spec)
        {
            if (!run.HasExports)
                return;
            var values = run.ExportsFor(index);
            if (values.Count == 0)
                return;
            if (spec.Env == null)
                spec.Env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in values)
                if (!spec.Env.ContainsKey(pair.Key))
                    spec.Env[pair.Key] = pair.Value;
        }

        /// <summary>
        /// Bước có <c>exports</c> chỉ xong khi đã thấy đủ các dòng xuất biến (sau điều kiện chờ của nó). Lỗi nếu giá trị không hợp lệ,
        /// tác vụ thoát mà thiếu, hoặc hết hạn.
        /// </summary>
        private string CollectExports(StackRun run, StepProgress step, TaskInfo task, LogWatch watch, List<string> names)
        {
            if (names.Count == 0)
                return null;
            var resolved = step.Resolved;
            run.Set(resolved.Index, StepStatus.Running, "đang chờ xuất " + string.Join(", ", names));
            var limit = Limit(resolved.Step, PortTimeout).Value;
            var deadline = DateTime.UtcNow + limit;
            while (true)
            {
                // Đọc trạng thái chạy TRƯỚC khi xét giá trị: dòng output luôn được giao hết trước khi tác vụ chuyển sang đã thoát.
                var running = task.IsRunning;
                if (watch.ExportError != null)
                    return watch.ExportError;
                var captured = watch.Captured();
                var missing = names.Where(n => !captured.ContainsKey(n)).ToList();
                if (missing.Count == 0)
                {
                    run.SetExports(resolved.Index, captured);
                    step.Exported = names;
                    return null;
                }
                if (!running)
                    return task.State == TaskState.Stopped
                        ? $"tác vụ bị dừng trước khi xuất {string.Join(", ", missing)}."
                        : $"tác vụ đã thoát mà chưa xuất {string.Join(", ", missing)}.";
                if (DateTime.UtcNow >= deadline)
                    return $"hết {limit.TotalSeconds:0} giây chờ xuất {string.Join(", ", missing)}.";
                Pause(run.Token);
            }
        }

        /// <summary>Hạn chờ của bước: <see cref="StackStep.TimeoutSec"/> nếu có, không thì <paramref name="fallback"/> (null = không hạn).</summary>
        private static TimeSpan? Limit(StackStep step, TimeSpan? fallback) =>
            step.TimeoutSec > 0 ? TimeSpan.FromSeconds(step.TimeoutSec) : fallback;

        private string WaitPort(StackRun run, StepProgress step, TaskInfo task)
        {
            var resolved = step.Resolved;
            var port = task.Port ?? resolved.Spec.Port ?? 0;
            run.Set(resolved.Index, StepStatus.Running, "đang chờ cổng " + port);
            var limit = Limit(resolved.Step, PortTimeout).Value;
            var deadline = DateTime.UtcNow + limit;
            while (true)
            {
                if (_isListening(task.Port ?? port))
                    return null;
                if (!task.IsRunning)
                    return task.State == TaskState.Stopped
                        ? "tác vụ bị dừng trước khi mở cổng " + port + "."
                        : $"tác vụ đã thoát (mã {task.ExitCode?.ToString() ?? "?"}) trước khi mở cổng {port}.";
                if (DateTime.UtcNow >= deadline)
                    return $"hết {limit.TotalSeconds:0} giây chờ cổng {port} mở.";
                Pause(run.Token);
            }
        }

        private string WaitExit(StackRun run, StepProgress step, TaskInfo task)
        {
            run.Set(step.Resolved.Index, StepStatus.Running, "đang chờ lệnh kết thúc");
            var limit = Limit(step.Resolved.Step, null);
            var deadline = limit.HasValue ? DateTime.UtcNow + limit.Value : (DateTime?)null;
            while (task.IsRunning)
            {
                if (deadline.HasValue && DateTime.UtcNow >= deadline.Value)
                    return $"hết {limit.Value.TotalSeconds:0} giây chờ lệnh kết thúc.";
                Pause(run.Token);
            }
            switch (task.State)
            {
                case TaskState.Done:
                    return null;
                case TaskState.Stopped:
                    return "lệnh bị dừng trước khi kết thúc.";
                default:
                    return $"lệnh thoát với mã {task.ExitCode?.ToString() ?? "?"}.";
            }
        }

        private string WaitLogLine(StackRun run, StepProgress step, TaskInfo task, LogWatch watch)
        {
            var resolved = step.Resolved;
            var needle = resolved.Step.WaitLog.Trim();
            run.Set(resolved.Index, StepStatus.Running, $"đang chờ dòng log \"{needle}\"");
            var limit = Limit(resolved.Step, PortTimeout).Value;
            var deadline = DateTime.UtcNow + limit;
            while (true)
            {
                if (watch.Found)
                    return null;
                // Tác vụ dùng lại có bộ đệm log đã đầy: dòng cần tìm có thể đã trôi mất, coi như đã sẵn sàng.
                if (watch.BufferWasFull)
                    return null;
                if (!task.IsRunning)
                    return watch.Found
                        ? null
                        : task.State == TaskState.Stopped
                            ? $"tác vụ bị dừng trước khi thấy dòng log \"{needle}\"."
                            : $"tác vụ đã thoát (mã {task.ExitCode?.ToString() ?? "?"}) trước khi thấy dòng log \"{needle}\".";
                if (DateTime.UtcNow >= deadline)
                    return $"hết {limit.TotalSeconds:0} giây chờ dòng log \"{needle}\".";
                Pause(run.Token);
            }
        }

        /// <summary>
        /// Nghe output của một tác vụ để tìm chuỗi (<c>wait=log</c>) và các dòng xuất biến (<c>exports</c>). Phải tạo TRƯỚC khi bật
        /// tác vụ; với tác vụ dùng lại thì quét thêm bộ đệm đã có.
        /// </summary>
        private sealed class LogWatch : IDisposable
        {
            private readonly TaskHost _host;
            private readonly string _needle;
            private readonly HashSet<string> _exports;
            private readonly Dictionary<string, string> _captured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private readonly object _lock = new object();
            private volatile object _target;
            private volatile bool _found;
            private string _exportError;

            public LogWatch(TaskHost host, string needle, IEnumerable<string> exports)
            {
                _host = host;
                _needle = (needle ?? "").Trim();
                _exports = new HashSet<string>(exports ?? new string[0], StringComparer.OrdinalIgnoreCase);
                host.LineReceived += OnLine;
            }

            public bool Found => _found;

            /// <summary>Tác vụ dùng lại đã chạy lâu, bộ đệm đầy mà không thấy chuỗi.</summary>
            public bool BufferWasFull { get; private set; }

            /// <summary>Lỗi của dòng xuất biến đầu tiên có giá trị không hợp lệ; null nếu chưa có.</summary>
            public string ExportError { get { lock (_lock) return _exportError; } }

            /// <summary>Bản sao các biến đã thấy (dòng sau ghi đè dòng trước).</summary>
            public Dictionary<string, string> Captured()
            {
                lock (_lock)
                    return new Dictionary<string, string>(_captured, StringComparer.OrdinalIgnoreCase);
            }

            /// <summary>Tác vụ sắp bật bằng chính đối tượng <paramref name="spec"/> này.</summary>
            public void Target(TaskSpec spec) => _target = spec;

            public void Reuse(TaskInfo task)
            {
                _target = task.Spec;
                var lines = task.Lines();
                foreach (var line in lines)
                    Process(line);
                if (_needle.Length > 0 && !_found && lines.Length >= TaskHost.MaxLines)
                    BufferWasFull = true;
            }

            private void Process(string line)
            {
                if (line == null)
                    return;
                if (_needle.Length > 0 && line.IndexOf(_needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    _found = true;
                if (_exports.Count > 0 && StepExports.TryParse(line, out var name, out var value) && _exports.Contains(name))
                {
                    var problem = StepExports.CheckValue(name, value);
                    lock (_lock)
                    {
                        if (problem != null)
                            _exportError = _exportError ?? problem;
                        else
                            _captured[name] = value;
                    }
                }
            }

            private void OnLine(TaskInfo info, string line)
            {
                if (ReferenceEquals(info.Spec, _target))
                    Process(line);
            }

            public void Dispose() => _host.LineReceived -= OnLine;
        }

        private void Pause(CancellationToken token)
        {
            if (token.WaitHandle.WaitOne(PollInterval))
                token.ThrowIfCancellationRequested();
        }

        /// <summary>Có tiến trình nghe cổng trên máy này (IPv4 hoặc IPv6 loopback; dev server hay chỉ nghe ::1).</summary>
        internal static bool IsListening(int port) =>
            TryConnect(IPAddress.Loopback, port) || TryConnect(IPAddress.IPv6Loopback, port);

        private static bool TryConnect(IPAddress address, int port)
        {
            try
            {
                using (var client = new TcpClient(address.AddressFamily))
                {
                    var pending = client.BeginConnect(address, port, null, null);
                    if (!pending.AsyncWaitHandle.WaitOne(300))
                        return false;
                    client.EndConnect(pending);
                    return true;
                }
            }
            catch (SocketException)
            {
                return false;
            }
        }
    }
}
