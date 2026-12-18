using System.Text.RegularExpressions;

namespace Toolbox.Core.Flow;

/// <summary>Vị trí một task trên sơ đồ: cột (độ sâu theo phụ thuộc) và làn (hàng).</summary>
public readonly record struct GraphCell(int Column, int Lane);

/// <summary>Một nút của sơ đồ workflow: task mise, các task nó chờ (đã giải mẫu như <c>build:*</c>) và vị trí.</summary>
public sealed record FlowNode(MiseTask Task, IReadOnlyList<string> Needs, IReadOnlyList<string> Unknown, GraphCell Cell)
{
    public string Name => Task.Name;
}

/// <summary>
/// Đồ thị <c>depends</c> của <c>mise.toml</c> (R-41, §5.5). Thuần dữ liệu nên test được; bố cục chuyển từ
/// <c>StackGraphLayout</c> v1 (cột = độ sâu dài nhất, làn ưu tiên làn của bước cha sâu nhất).
/// </summary>
public sealed class FlowGraph
{
    private FlowGraph(IReadOnlyList<FlowNode> nodes, IReadOnlyList<string> cycle)
    {
        Nodes = nodes;
        Cycle = cycle;
    }

    /// <summary>Nút theo thứ tự topo (task không chờ ai trước).</summary>
    public IReadOnlyList<FlowNode> Nodes { get; }

    /// <summary>Các task nằm trong vòng phụ thuộc (mise sẽ báo lỗi khi chạy); rỗng nếu đồ thị hợp lệ.</summary>
    public IReadOnlyList<string> Cycle { get; }

    public int Columns => Nodes.Count == 0 ? 0 : Nodes.Max(n => n.Cell.Column) + 1;
    public int Lanes => Nodes.Count == 0 ? 0 : Nodes.Max(n => n.Cell.Lane) + 1;

    public FlowNode? this[string name] => Nodes.FirstOrDefault(n => n.Name == name);

    /// <summary>Các cạnh (từ task được chờ → task chờ).</summary>
    public IEnumerable<(string From, string To)> Edges => Nodes.SelectMany(n => n.Needs.Select(d => (d, n.Name)));

    public static FlowGraph Build(MiseFile file) => Build(file.Tasks);

    public static FlowGraph Build(IReadOnlyList<MiseTask> tasks)
    {
        var names = tasks.Select(t => t.Name).ToList();
        var needs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var unknown = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in tasks)
        {
            var resolved = new List<string>();
            var missing = new List<string>();
            foreach (var raw in t.Depends)
            {
                var matched = Resolve(raw, names).Where(n => n != t.Name).ToList();
                if (matched.Count == 0) missing.Add(raw);
                resolved.AddRange(matched);
            }
            needs[t.Name] = resolved.Distinct(StringComparer.Ordinal).ToList();
            unknown[t.Name] = missing;
        }

        // Thứ tự topo ổn định (Kahn, giữ thứ tự trong file khi hoà). Task trong vòng được xếp sau, ghi vào Cycle.
        var order = new List<string>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (order.Count < names.Count)
        {
            var next = names.FirstOrDefault(n => !done.Contains(n) && needs[n].All(done.Contains));
            if (next is null) break;
            order.Add(next);
            done.Add(next);
        }
        var cycle = names.Where(n => !done.Contains(n)).ToList();
        order.AddRange(cycle);

        var index = order.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);
        var cells = Layout(order.Select(n => needs[n].Select(d => index[d]).ToList()).ToList());
        var byName = tasks.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var nodes = order.Select((n, i) => new FlowNode(byName[n], needs[n], unknown[n], cells[i])).ToList();
        return new FlowGraph(nodes, cycle);
    }

    /// <summary>
    /// Giải một mục <c>depends</c> thành tên task. mise cho phép tham số sau tên (<c>"build --release"</c>) và mẫu
    /// glob (<c>"build:*"</c>); ở đây chỉ lấy tên (từ đầu) và mẫu <c>*</c>/<c>?</c>.
    /// </summary>
    public static IEnumerable<string> Resolve(string raw, IReadOnlyList<string> names)
    {
        var name = NameOf(raw);
        if (name.Length == 0) return [];
        if (!name.Contains('*') && !name.Contains('?')) return names.Contains(name) ? [name] : [];
        var re = new Regex("^" + Regex.Escape(name).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.CultureInvariant);
        return names.Where(n => re.IsMatch(n));
    }

    /// <summary>Tên task của một mục <c>depends</c> (bỏ tham số).</summary>
    public static string NameOf(string raw) => raw.Trim().Split(' ', '\t')[0];

    /// <summary>Bố cục theo chỉ số cha (mỗi phần tử trỏ tới chỉ số nhỏ hơn; trỏ sai thì bỏ qua). Chuyển từ v1.</summary>
    public static GraphCell[] Layout(IReadOnlyList<List<int>> needs)
    {
        var count = needs.Count;
        var column = new int[count];
        var lane = new int[count];
        var taken = new HashSet<(int, int)>();
        var result = new GraphCell[count];
        for (var i = 0; i < count; i++)
        {
            var parents = needs[i].Where(n => n >= 0 && n < i).Distinct().ToList();
            column[i] = parents.Count == 0 ? 0 : parents.Max(p => column[p]) + 1;
            var preferred = parents.Count == 0 ? 0 : lane[parents.OrderByDescending(p => column[p]).ThenBy(p => p).First()];
            lane[i] = Nearest(taken, column[i], preferred);
            taken.Add((column[i], lane[i]));
            result[i] = new GraphCell(column[i], lane[i]);
        }
        return result;
    }

    private static int Nearest(HashSet<(int, int)> taken, int column, int preferred)
    {
        for (var distance = 0; ; distance++)
        {
            if (!taken.Contains((column, preferred + distance))) return preferred + distance;
            if (preferred - distance >= 0 && !taken.Contains((column, preferred - distance))) return preferred - distance;
        }
    }

    /// <summary>Task <paramref name="from"/> có (trực tiếp hay gián tiếp) chờ <paramref name="target"/> không.</summary>
    public bool DependsOn(string from, string target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([from]);
        while (stack.TryPop(out var n))
        {
            if (!seen.Add(n) || this[n] is not { } node) continue;
            foreach (var d in node.Needs)
            {
                if (d == target) return true;
                stack.Push(d);
            }
        }
        return false;
    }
}

/// <summary>
/// Phép sửa sơ đồ workflow (R-41), ý tưởng từ <c>StackGraphEditor</c> v1: mọi phép trả thông báo lỗi (null nếu ổn) và để
/// nguyên file khi sai. Ghi qua <see cref="MiseFile"/> nên phần không sửa giữ nguyên định dạng (R-40).
/// </summary>
public static class FlowEditor
{
    private static readonly Regex TaskName = new(@"^[A-Za-z0-9_][A-Za-z0-9_:.\-]*$", RegexOptions.CultureInvariant);

    /// <summary>Thêm task mới (chưa chờ ai).</summary>
    public static string? Add(MiseFile file, string name, string run)
    {
        name = name.Trim();
        if (!TaskName.IsMatch(name)) return "Tên task chỉ gồm chữ, số, '_', '-', '.', ':' (ví dụ build:web).";
        if (file.Get(name) is not null) return $"Đã có task \"{name}\".";
        if (string.IsNullOrWhiteSpace(run)) return "Task cần một lệnh chạy.";
        file.AddTask(name, run.Trim());
        return null;
    }

    /// <summary>Cho <paramref name="task"/> chờ <paramref name="need"/>. Từ chối nếu tạo vòng.</summary>
    public static string? Link(MiseFile file, string task, string need)
    {
        if (file.Get(task) is not { } t) return $"Không có task \"{task}\".";
        if (file.Get(need) is null) return $"Không có task \"{need}\".";
        if (task == need) return "Task không chờ chính nó được.";
        var graph = FlowGraph.Build(file);
        if (graph[task]?.Needs.Contains(need) == true) return null;
        if (graph.DependsOn(need, task)) return $"\"{need}\" đang chờ \"{task}\" (trực tiếp hay gián tiếp); nối thêm sẽ thành vòng.";
        file.SetDepends(task, [.. t.Depends, need]);
        return null;
    }

    /// <summary>Bỏ phụ thuộc trực tiếp của <paramref name="task"/> vào <paramref name="need"/>. Mục mẫu (<c>build:*</c>) không bỏ lẻ được.</summary>
    public static string? Unlink(MiseFile file, string task, string need)
    {
        if (file.Get(task) is not { } t) return $"Không có task \"{task}\".";
        var kept = t.Depends.Where(d => FlowGraph.NameOf(d) != need).ToList();
        if (kept.Count == t.Depends.Count)
            return t.Depends.Any(d => FlowGraph.Resolve(d, file.TaskNames).Contains(need))
                ? $"\"{task}\" chờ \"{need}\" qua một mẫu (như build:*); sửa mẫu trong danh sách chờ."
                : null;
        file.SetDepends(task, kept);
        return null;
    }

    /// <summary>Đặt cả danh sách chờ (giữ nguyên chữ của từng mục). Từ chối mục không giải được hoặc tạo vòng.</summary>
    public static string? SetNeeds(MiseFile file, string task, IReadOnlyList<string> depends)
    {
        if (file.Get(task) is null) return $"Không có task \"{task}\".";
        var names = file.TaskNames;
        var list = depends.Select(d => d.Trim()).Where(d => d.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        foreach (var d in list)
            if (!FlowGraph.Resolve(d, names).Any()) return $"Không có task nào khớp \"{d}\".";
        var before = file.Get(task)!.Depends;
        file.SetDepends(task, list);
        if (FlowGraph.Build(file).Cycle.Count > 0)
        {
            file.SetDepends(task, before);
            return "Danh sách chờ này tạo vòng phụ thuộc.";
        }
        return null;
    }

    /// <summary>Lưu phần sửa ở bảng dưới sơ đồ: lệnh (mỗi dòng một lệnh), mô tả, sources, outputs, timeout.</summary>
    public static string? Save(MiseFile file, string task, TaskEdit edit)
    {
        if (file.Get(task) is not { } t) return $"Không có task \"{task}\".";
        var run = Lines(edit.Run);
        if (run.Count == 0 && !t.RunHasTaskSteps) return "Task cần ít nhất một lệnh.";
        var timeout = string.IsNullOrWhiteSpace(edit.Timeout) ? null : edit.Timeout.Trim();
        if (timeout is not null && !MiseFile.IsTimeout(timeout)) return "Timeout dạng 30s, 5m, 1h hoặc 500ms.";
        if (t.RunHasTaskSteps)
        {
            if (!run.SequenceEqual(t.Run)) return "Lệnh của task này có bước gọi task khác ({ task = … }); sửa trong mise.toml.";
        }
        else if (!run.SequenceEqual(t.Run))
        {
            if (run.Count == 1) file.SetRun(task, run[0]);
            else file.SetRun(task, run);
        }
        var desc = string.IsNullOrWhiteSpace(edit.Description) ? null : edit.Description.Trim();
        if (desc != t.Description) file.SetDescription(task, desc);
        var sources = Lines(edit.Sources);
        if (!sources.SequenceEqual(t.Sources)) file.SetSources(task, sources);
        var outputs = Lines(edit.Outputs);
        if (!outputs.SequenceEqual(t.Outputs)) file.SetOutputs(task, outputs);
        if (timeout != t.Timeout) file.SetTimeout(task, timeout);
        return null;
    }

    /// <summary>Xoá task và bỏ nó khỏi danh sách chờ của task khác.</summary>
    public static string? Remove(MiseFile file, string task) =>
        file.RemoveTask(task, removeReferences: true) ? null : $"Không có task \"{task}\".";

    /// <summary>Tách văn bản nhiều dòng (hoặc phân cách bằng dấu phẩy với sources/outputs) thành danh sách.</summary>
    public static IReadOnlyList<string> Lines(string? text) =>
        (text ?? "").Split('\n').Select(l => l.TrimEnd('\r').Trim()).Where(l => l.Length > 0).ToList();
}

/// <summary>Giá trị bảng sửa task (văn bản nhiều dòng như người dùng nhập).</summary>
public sealed record TaskEdit(string Run, string? Description, string? Sources, string? Outputs, string? Timeout);
