using System.Text.RegularExpressions;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Toolbox.Core.Flow;

/// <summary>Sự kiện của quy tắc (R-42, chuyển từ <c>RuleOn</c> v1).</summary>
public enum RuleOn { Failed, Slow, Log, Exited }

/// <summary>Việc quy tắc làm: dừng lần chạy, ghi chú, hoặc nhờ agent đọc log (kết quả chỉ là ghi chú).</summary>
public enum RuleDo { Stop, Note, Agent }

/// <summary>Một quy tắc <c>[[task.x.rule]]</c>.</summary>
public sealed record FlowRule(RuleOn On, RuleDo Do, string? Match, TimeSpan? After);

/// <summary>Phần chạy riêng của Toolbox cho một task mise (khoá theo tên task, §4.4).</summary>
public sealed record FlowTaskConfig(string Task, string? ReadyLog, TimeSpan? ReadyTimeout, IReadOnlyList<FlowRule> Rules)
{
    /// <summary>Task có phần chỉ chạy trong Toolbox (đánh dấu trên sơ đồ, R-42).</summary>
    public bool HasToolboxPart => ReadyLog is not null || Rules.Count > 0;
}

/// <summary>
/// <c>.toolbox/flow.toml</c> (R-42, §4.4): phần mise không có (chờ dòng log báo sẵn sàng, quy tắc lỗi/chậm/log/thoát).
/// Ví dụ:
/// <code>
/// [task.api]
/// ready_log = "Now listening on"
/// ready_timeout = "2m"
///
/// [[task.api.rule]]
/// on = "failed"
/// do = "stop"
/// </code>
/// Đọc/ghi bằng cây cú pháp Tomlyn như <see cref="MiseFile"/> nên chú thích và phần không sửa giữ nguyên.
/// </summary>
public sealed class FlowFile
{
    public const string RelativePath = ".toolbox/flow.toml";
    public static readonly TimeSpan DefaultReadyTimeout = TimeSpan.FromSeconds(120); // như PortTimeout của v1

    private DocumentSyntax _doc;

    private FlowFile(DocumentSyntax doc) => _doc = doc;

    public static string PathOf(string projectDir) => Path.Combine(projectDir, ".toolbox", "flow.toml");

    public static FlowFile Parse(string text)
    {
        var doc = SyntaxParser.Parse(text, "flow.toml", validate: true);
        if (doc.HasErrors) throw new FormatException("flow.toml lỗi cú pháp: " + string.Join("; ", doc.Diagnostics));
        return new FlowFile(doc);
    }

    /// <summary>Đọc file của dự án; chưa có thì trả file rỗng.</summary>
    public static FlowFile Load(string projectDir)
    {
        var path = PathOf(projectDir);
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : Parse("");
    }

    public void Save(string projectDir)
    {
        var path = PathOf(projectDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Clients.ConfigBackup.WriteAtomic(path, new System.Text.UTF8Encoding(false).GetBytes(ToString()));
    }

    public override string ToString() => _doc.ToString();

    /// <summary>Cấu hình theo tên task; lỗi (giá trị sai) gom vào <see cref="Problems"/>, mục sai bị bỏ.</summary>
    public IReadOnlyDictionary<string, FlowTaskConfig> Tasks => Read().Tasks;

    public IReadOnlyList<string> Problems => Read().Problems;

    public FlowTaskConfig? Get(string task) => Tasks.GetValueOrDefault(task);

    private (Dictionary<string, FlowTaskConfig> Tasks, List<string> Problems) Read()
    {
        var problems = new List<string>();
        var ready = new Dictionary<string, (string? Log, TimeSpan? Timeout)>(StringComparer.Ordinal);
        var rules = new Dictionary<string, List<FlowRule>>(StringComparer.Ordinal);
        foreach (var table in _doc.Tables)
        {
            var path = KeyPath(table.Name);
            if (table is TableSyntax t && path.Count == 2 && path[0] == "task")
            {
                string? log = null;
                TimeSpan? timeout = null;
                foreach (var kv in t.Items.OfType<KeyValueSyntax>())
                {
                    var key = string.Join(".", KeyPath(kv.Key));
                    var s = (kv.Value as StringValueSyntax)?.Value;
                    switch (key)
                    {
                        case "ready_log" when !string.IsNullOrWhiteSpace(s): log = s; break;
                        case "ready_timeout" when s is not null && ParseDuration(s) is { } d: timeout = d; break;
                        default: problems.Add($"[task.{path[1]}] {key}: không hiểu khoá hoặc giá trị."); break;
                    }
                }
                ready[path[1]] = (log, timeout);
            }
            else if (table is TableArraySyntax a && path.Count == 3 && path[0] == "task" && path[2] == "rule")
            {
                var rule = ReadRule(path[1], a.Items.OfType<KeyValueSyntax>(), problems);
                if (rule is not null) (rules.TryGetValue(path[1], out var list) ? list : rules[path[1]] = []).Add(rule);
            }
            else problems.Add($"Bảng [{string.Join(".", path)}] không thuộc flow.toml (chỉ có [task.<tên>] và [[task.<tên>.rule]]).");
        }
        var result = new Dictionary<string, FlowTaskConfig>(StringComparer.Ordinal);
        foreach (var name in ready.Keys.Union(rules.Keys))
        {
            var (log, timeout) = ready.GetValueOrDefault(name);
            result[name] = new FlowTaskConfig(name, log, timeout, rules.GetValueOrDefault(name) ?? []);
        }
        return (result, problems);
    }

    private static FlowRule? ReadRule(string task, IEnumerable<KeyValueSyntax> items, List<string> problems)
    {
        var values = items.ToDictionary(kv => string.Join(".", KeyPath(kv.Key)), kv => (kv.Value as StringValueSyntax)?.Value);
        var where = $"[[task.{task}.rule]]";
        if (!Enum.TryParse<RuleOn>(values.GetValueOrDefault("on"), true, out var on) || !Enum.IsDefined(on))
        {
            problems.Add($"{where}: on phải là failed, slow, log hoặc exited.");
            return null;
        }
        if (!Enum.TryParse<RuleDo>(values.GetValueOrDefault("do"), true, out var @do) || !Enum.IsDefined(@do))
        {
            problems.Add($"{where}: do phải là stop, note hoặc agent.");
            return null;
        }
        var match = values.GetValueOrDefault("match");
        if (on == RuleOn.Log && string.IsNullOrWhiteSpace(match))
        {
            problems.Add($"{where}: on = \"log\" cần match (chuỗi cần tìm).");
            return null;
        }
        TimeSpan? after = null;
        if (on == RuleOn.Slow)
        {
            after = values.GetValueOrDefault("after") is { } a ? ParseDuration(a) : null;
            if (after is null)
            {
                problems.Add($"{where}: on = \"slow\" cần after (ví dụ \"5m\").");
                return null;
            }
        }
        foreach (var k in values.Keys.Except(["on", "do", "match", "after"]))
            problems.Add($"{where}: không hiểu khoá {k}.");
        return new FlowRule(on, @do, string.IsNullOrWhiteSpace(match) ? null : match, after);
    }

    /// <summary>Đặt hoặc bỏ (null) dòng log báo sẵn sàng của task. Bảng <c>[task.x]</c> rỗng thì bỏ luôn bảng.</summary>
    public void SetReadyLog(string task, string? readyLog)
    {
        readyLog = string.IsNullOrWhiteSpace(readyLog) ? null : readyLog.Trim();
        var table = _doc.Tables.OfType<TableSyntax>().FirstOrDefault(t => KeyPath(t.Name) is [ "task", var n ] && n == task);
        if (table is null)
        {
            if (readyLog is null) return;
            var snippet = SyntaxParser.Parse($"[task.{Key(task)}]\nready_log = {Str(readyLog)}\n", "snippet.toml", validate: true);
            var created = (TableSyntax)snippet.Tables.GetChild(0)!;
            snippet.Tables.RemoveChild(created);
            var text = _doc.ToString();
            if (text.Length > 0)
                created.LeadingTrivia = text.EndsWith("\n\n", StringComparison.Ordinal) ? [] : text.EndsWith('\n') ? [SyntaxFactory.NewLineTrivia()] : [SyntaxFactory.NewLineTrivia(), SyntaxFactory.NewLineTrivia()];
            _doc.Tables.Add(created);
            return;
        }
        var kv = table.Items.OfType<KeyValueSyntax>().FirstOrDefault(k => string.Join(".", KeyPath(k.Key)) == "ready_log");
        if (readyLog is null)
        {
            if (kv is not null) table.Items.RemoveChild(kv);
            if (table.Items.ChildrenCount == 0) _doc.Tables.RemoveChild(table);
            return;
        }
        var line = SyntaxParser.Parse("ready_log = " + Str(readyLog) + "\n", "snippet.toml", validate: true);
        var fresh = (KeyValueSyntax)line.KeyValues.GetChild(0)!;
        line.KeyValues.RemoveChild(fresh);
        if (kv is null) { table.Items.Add(fresh); return; }
        var value = (StringValueSyntax)fresh.Value!;
        fresh.Value = null;
        // Giữ chú thích cuối dòng: Tomlyn gắn nó vào token cuối của giá trị cũ (như MiseFile.KeepTrivia).
        if (kv.Value is StringValueSyntax old && old.Token is { } o && value.Token is { } n)
        {
            n.LeadingTrivia = o.LeadingTrivia;
            n.TrailingTrivia = o.TrailingTrivia;
        }
        value.LeadingTrivia = kv.Value?.LeadingTrivia;
        value.TrailingTrivia = kv.Value?.TrailingTrivia;
        kv.Value = value;
    }

    /// <summary>Bỏ mọi phần của task (khi task bị xoá khỏi mise.toml).</summary>
    public bool RemoveTask(string task)
    {
        var all = _doc.Tables.ToList();
        var tables = all.Where(t => KeyPath(t.Name) is { } p && p.Count >= 2 && p[0] == "task" && p[1] == task).ToList();
        if (tables.Count == 0) return false;
        // Chú thích đầu file gắn vào bảng đầu tiên: bảng đó bị xoá thì chuyển chú thích sang bảng còn lại kế tiếp.
        if (all[0] is { } first && tables.Contains(first) && first.LeadingTrivia is { Count: > 0 } lead
            && lead.Any(t => t.Kind == TokenKind.Comment))
        {
            var keep = lead.Where(t => t.Kind is TokenKind.Comment or TokenKind.NewLine).ToList();
            if (all.FirstOrDefault(t => !tables.Contains(t)) is { } next)
                next.LeadingTrivia = [.. keep, .. next.LeadingTrivia ?? []];
            else if (_doc.KeyValues.ChildrenCount == 0)
            {
                // Không còn bảng nào: file chỉ còn chú thích.
                _doc = SyntaxParser.Parse(string.Concat(keep.Select(t => t.Text)), "flow.toml");
                return true;
            }
        }
        foreach (var t in tables) _doc.Tables.RemoveChild(t);
        return true;
    }

    /// <summary>Thời lượng kiểu mise (<c>500ms</c>, <c>30s</c>, <c>5m</c>, <c>1h</c>).</summary>
    public static TimeSpan? ParseDuration(string text)
    {
        var m = Regex.Match(text.Trim(), @"^(\d+(?:\.\d+)?)(ms|s|m|h)$", RegexOptions.CultureInvariant);
        if (!m.Success) return null;
        var n = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return m.Groups[2].Value switch
        {
            "ms" => TimeSpan.FromMilliseconds(n),
            "s" => TimeSpan.FromSeconds(n),
            "m" => TimeSpan.FromMinutes(n),
            _ => TimeSpan.FromHours(n),
        };
    }

    private static List<string> KeyPath(KeySyntax? key)
    {
        var parts = new List<string>();
        if (key is null) return parts;
        parts.Add(Part(key.Key));
        foreach (var d in key.DotKeys) parts.Add(Part(d.Key));
        return parts;

        static string Part(BareKeyOrStringValueSyntax? p) => p switch
        {
            BareKeySyntax b => b.Key?.Text ?? "",
            StringValueSyntax s => s.Value ?? "",
            _ => "",
        };
    }

    private static string Key(string name) => BareKeySyntax.IsBareKey(name) ? name : Str(name);

    private static string Str(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
