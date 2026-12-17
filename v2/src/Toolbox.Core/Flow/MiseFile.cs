using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Toolbox.Core.Flow;

/// <summary>Cách task được khai trong <c>mise.toml</c> (mise <c>docs/tasks/toml-tasks.md</c>).</summary>
public enum TaskForm
{
    /// <summary><c>[tasks.build]</c> với các khoá.</summary>
    Table,
    /// <summary>Dạng ngắn trong <c>[tasks]</c>: <c>build = "cargo build"</c> hoặc mảng lệnh.</summary>
    Short,
    /// <summary>Bảng nội tuyến trong <c>[tasks]</c>: <c>build = { run = "…", depends = […] }</c>.</summary>
    Inline,
}

/// <summary>
/// Một task đọc từ <c>mise.toml</c>. <see cref="Run"/> là các lệnh chuỗi; <see cref="RunHasTaskSteps"/> khi <c>run</c> có bước dạng bảng
/// (<c>{ task = … }</c>, <c>{ tasks = [...] }</c>) mà Toolbox chỉ hiển thị, không sửa. Thuộc tính theo <c>docs/tasks/task-configuration.md</c>.
/// </summary>
public sealed record MiseTask(string Name, TaskForm Form, IReadOnlyList<string> Run, bool RunHasTaskSteps, string? RunWindows,
    IReadOnlyList<string> Depends, string? Description, string? Dir, IReadOnlyList<string> Sources, IReadOnlyList<string> Outputs, string? Timeout);

/// <summary>
/// Đọc và sửa tasks trong <c>mise.toml</c> mà giữ nguyên định dạng, chú thích và mọi phần không sửa (R-40, T-403).
/// Dùng cây cú pháp không mất thông tin của Tomlyn (<see cref="SyntaxParser"/> → <see cref="DocumentSyntax"/>).
/// Đọc ba dạng khai task; sửa một task dạng ngắn/nội tuyến thì đổi nó sang dạng bảng <c>[tasks.x]</c> trước (cùng nghĩa với mise),
/// vì chỉ dạng bảng giữ được chú thích từng khoá. Task dạng file (<c>mise-tasks/</c>) và task khai bằng khoá chấm ở gốc không thuộc phạm vi này.
/// </summary>
public sealed class MiseFile
{
    private readonly DocumentSyntax _doc;

    private MiseFile(DocumentSyntax doc) => _doc = doc;

    public static MiseFile Parse(string text, string? path = null)
    {
        var doc = SyntaxParser.Parse(text, path ?? "mise.toml", validate: true);
        if (doc.HasErrors)
            throw new FormatException("mise.toml không hợp lệ: " + string.Join("; ", doc.Diagnostics.Select(d => d.ToString())));
        return new MiseFile(doc);
    }

    public static MiseFile Load(string path) => Parse(File.ReadAllText(path), path);

    public void Save(string path) => Clients.ConfigBackup.WriteAtomic(path, new System.Text.UTF8Encoding(false).GetBytes(ToString()));

    public override string ToString() => _doc.ToString();

    // ---------------- đọc ----------------

    /// <summary>Tên mọi task theo thứ tự trong file.</summary>
    public IReadOnlyList<string> TaskNames => Tasks.Select(t => t.Name).ToList();

    public IReadOnlyList<MiseTask> Tasks
    {
        get
        {
            var list = new List<MiseTask>();
            foreach (var t in _doc.Tables.OfType<TableSyntax>())
            {
                if (TaskName(t) is { } name) list.Add(FromItems(name, TaskForm.Table, t.Items));
                else if (KeyText(t.Name) == "tasks")
                    foreach (var kv in t.Items.OfType<KeyValueSyntax>())
                        if (KeyText(kv.Key) is { } n && !n.Contains('.'))
                            list.Add(kv.Value is InlineTableSyntax it
                                ? FromItems(n, TaskForm.Inline, it.Items.Select(i => i.KeyValue).OfType<KeyValueSyntax>())
                                : FromRun(n, kv.Value));
            }
            return list;
        }
    }

    public MiseTask? Get(string name) => Tasks.FirstOrDefault(t => t.Name == name);

    /// <summary>Giá trị <c>run</c> của task nếu là một chuỗi; null nếu không có task hoặc <c>run</c> không phải một chuỗi.</summary>
    public string? GetRun(string task) => Get(task) is { Run.Count: 1, RunHasTaskSteps: false } t ? t.Run[0] : null;

    // ---------------- sửa ----------------

    /// <summary>Thêm task mới dạng bảng ở cuối file. Trùng tên thì ném.</summary>
    public void AddTask(string name, string run, IReadOnlyList<string>? depends = null, string? description = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Tên task trống.", nameof(name));
        if (Get(name) is not null) throw new InvalidOperationException($"Đã có task \"{name}\".");
        var items = new List<string>();
        if (description is not null) items.Add("description = " + Str(description));
        if (depends is { Count: > 0 }) items.Add("depends = " + Arr(depends));
        items.Add("run = " + Str(run));
        AppendTable(name, items);
    }

    /// <summary>Xoá task; <paramref name="removeReferences"/> thì bỏ tên nó khỏi <c>depends</c> của task khác (giữ định dạng phần còn lại).</summary>
    public bool RemoveTask(string name, bool removeReferences = true)
    {
        var found = false;
        if (FindTable(name) is { } table) { _doc.Tables.RemoveChild(table); found = true; }
        else if (FindShort(name) is { } kv && TasksTable() is { } tasks) { tasks.Items.RemoveChild(kv); found = true; }
        if (found && removeReferences)
            foreach (var t in Tasks.Where(t => t.Depends.Contains(name)).ToList())
                SetDepends(t.Name, t.Depends.Where(d => d != name).ToList());
        return found;
    }

    /// <summary>Đặt <c>run</c> là một lệnh. Task chưa có thì thêm bảng mới ở cuối file.</summary>
    public void SetRun(string task, string command)
    {
        if (Get(task) is null) { AddTask(task, command); return; }
        SetValue(task, "run", Str(command));
    }

    /// <summary>Đặt <c>run</c> là mảng lệnh (chạy lần lượt, dừng ở lệnh lỗi đầu tiên).</summary>
    public void SetRun(string task, IReadOnlyList<string> commands)
    {
        if (commands.Count == 1) { SetRun(task, commands[0]); return; }
        if (Get(task) is null) AddTask(task, commands.FirstOrDefault() ?? "");
        SetValue(task, "run", Arr(commands));
    }

    /// <summary>Đặt <c>depends</c>; danh sách rỗng thì bỏ khoá.</summary>
    public void SetDepends(string task, IReadOnlyList<string> depends) => SetValue(task, "depends", depends.Count == 0 ? null : Arr(depends));

    public void SetSources(string task, IReadOnlyList<string> sources) => SetValue(task, "sources", sources.Count == 0 ? null : Arr(sources));

    public void SetOutputs(string task, IReadOnlyList<string> outputs) => SetValue(task, "outputs", outputs.Count == 0 ? null : Arr(outputs));

    /// <summary>Thời gian tối đa mỗi lệnh, dạng <c>30s</c>, <c>5m</c>, <c>1h</c>; null bỏ khoá.</summary>
    public void SetTimeout(string task, string? timeout)
    {
        if (timeout is not null && !IsDuration(timeout)) throw new ArgumentException($"Thời gian \"{timeout}\" không đúng dạng 30s, 5m, 1h.", nameof(timeout));
        SetValue(task, "timeout", timeout is null ? null : Str(timeout));
    }

    public void SetDescription(string task, string? description) => SetValue(task, "description", description is null ? null : Str(description));

    public void SetDir(string task, string? dir) => SetValue(task, "dir", dir is null ? null : Str(dir));

    /// <summary>Đặt (hoặc bỏ khi <paramref name="tomlValue"/> null) một khoá của task. Task dạng ngắn/nội tuyến được đổi sang dạng bảng trước.</summary>
    private void SetValue(string task, string key, string? tomlValue)
    {
        var table = EnsureTable(task);
        var kv = table.Items.OfType<KeyValueSyntax>().FirstOrDefault(k => KeyText(k.Key) == key);
        if (tomlValue is null)
        {
            if (kv is not null) table.Items.RemoveChild(kv);
            return;
        }
        var value = ParseValue(tomlValue);
        if (kv is not null)
        {
            kv.Value = KeepTrivia(kv.Value, value);
            return;
        }
        table.Items.Add(ParseKeyValue(key + " = " + tomlValue)); // khoá mới thêm cuối bảng
    }

    /// <summary>Bảng <c>[tasks.x]</c> của task; task dạng ngắn/nội tuyến được chuyển thành bảng ở cuối file.</summary>
    private TableSyntax EnsureTable(string task)
    {
        if (FindTable(task) is { } t) return t;
        if (FindShort(task) is not { } kv || TasksTable() is not { } tasks)
            throw new InvalidOperationException($"Không có task \"{task}\" trong mise.toml.");
        var items = kv.Value is InlineTableSyntax it
            ? it.Items.Select(i => i.KeyValue).OfType<KeyValueSyntax>().Select(k => KeyText(k.Key) + " = " + ValueText(k.Value)).ToList()
            : ["run = " + ValueText(kv.Value)];
        tasks.Items.RemoveChild(kv);
        return AppendTable(task, items);
    }

    private TableSyntax AppendTable(string name, IEnumerable<string> items)
    {
        var text = "[tasks." + Key(name) + "]\n" + string.Join("\n", items) + "\n";
        var snippet = SyntaxParser.Parse(text, "snippet.toml", validate: true);
        if (snippet.HasErrors) throw new FormatException("Không dựng được task: " + string.Join("; ", snippet.Diagnostics));
        var table = (TableSyntax)snippet.Tables.GetChild(0)!;
        snippet.Tables.RemoveChild(table);
        // Một dòng trống ngăn cách với phần trước, như cách người viết tay.
        var last = _doc.ToString();
        if (last.Length > 0)
            table.LeadingTrivia = last.EndsWith("\n\n", StringComparison.Ordinal) ? [] : last.EndsWith('\n') ? [SyntaxFactory.NewLineTrivia()] : [SyntaxFactory.NewLineTrivia(), SyntaxFactory.NewLineTrivia()];
        _doc.Tables.Add(table);
        return table;
    }

    // ---------------- cây cú pháp ----------------

    private TableSyntax? TasksTable() => _doc.Tables.OfType<TableSyntax>().FirstOrDefault(t => KeyText(t.Name) == "tasks");

    private TableSyntax? FindTable(string task) => _doc.Tables.OfType<TableSyntax>().FirstOrDefault(t => TaskName(t) == task);

    private KeyValueSyntax? FindShort(string task) =>
        TasksTable()?.Items.OfType<KeyValueSyntax>().FirstOrDefault(kv => KeyText(kv.Key) == task);

    private static MiseTask FromRun(string name, ValueSyntax? run)
    {
        var (cmds, steps) = Commands(run);
        return new MiseTask(name, TaskForm.Short, cmds, steps, null, [], null, null, [], [], null);
    }

    private static MiseTask FromItems(string name, TaskForm form, IEnumerable<KeyValueSyntax> items)
    {
        var d = items.Where(kv => KeyText(kv.Key) is not null).GroupBy(kv => KeyText(kv.Key)!).ToDictionary(g => g.Key, g => g.Last().Value);
        var (cmds, steps) = Commands(d.GetValueOrDefault("run"));
        return new MiseTask(name, form, cmds, steps, (d.GetValueOrDefault("run_windows") as StringValueSyntax)?.Value,
            Strings(d.GetValueOrDefault("depends")), (d.GetValueOrDefault("description") as StringValueSyntax)?.Value,
            (d.GetValueOrDefault("dir") as StringValueSyntax)?.Value, Strings(d.GetValueOrDefault("sources")),
            Strings(d.GetValueOrDefault("outputs")), (d.GetValueOrDefault("timeout") as StringValueSyntax)?.Value);
    }

    private static (IReadOnlyList<string>, bool) Commands(ValueSyntax? run) => run switch
    {
        StringValueSyntax s => ([s.Value ?? ""], false),
        ArraySyntax a => (a.Items.Select(i => (i.Value as StringValueSyntax)?.Value).OfType<string>().ToList(), a.Items.Any(i => i.Value is not StringValueSyntax)),
        null => ([], false),
        _ => ([], true),
    };

    /// <summary><c>string | string[]</c> (mise cho phép cả hai ở depends, sources, outputs).</summary>
    private static IReadOnlyList<string> Strings(ValueSyntax? v) => v switch
    {
        StringValueSyntax s => [s.Value ?? ""],
        ArraySyntax a => a.Items.Select(i => (i.Value as StringValueSyntax)?.Value).OfType<string>().ToList(),
        _ => [],
    };

    private static ValueSyntax ParseValue(string tomlValue)
    {
        var kv = ParseKeyValue("x = " + tomlValue);
        var v = kv.Value!;
        kv.Value = null; // tách khỏi nút cha để gắn vào cây chính
        return v;
    }

    private static KeyValueSyntax ParseKeyValue(string line)
    {
        var doc = SyntaxParser.Parse(line + "\n", "snippet.toml", validate: true);
        if (doc.HasErrors) throw new FormatException("Giá trị TOML không hợp lệ: " + line);
        var kv = (KeyValueSyntax)doc.KeyValues.GetChild(0)!;
        doc.KeyValues.RemoveChild(kv);
        return kv;
    }

    /// <summary>Văn bản của giá trị, bỏ khoảng trắng và chú thích quanh nó.</summary>
    private static string ValueText(ValueSyntax? v) => v?.ToString().Trim() is { } t ? StripComment(t) : "\"\"";

    private static string StripComment(string t)
    {
        // Chú thích cuối dòng chỉ có thể nằm sau giá trị (Tomlyn gắn vào token cuối); cắt khi '#' ở ngoài chuỗi.
        var inStr = '\0';
        for (var i = 0; i < t.Length; i++)
        {
            var c = t[i];
            if (inStr != '\0') { if (c == '\\' && inStr == '"') i++; else if (c == inStr) inStr = '\0'; }
            else if (c is '"' or '\'') inStr = c;
            else if (c == '#') return t[..i].TrimEnd();
        }
        return t;
    }

    /// <summary>Chuyển khoảng trắng và chú thích quanh giá trị cũ sang giá trị mới (Tomlyn gắn chú thích cuối dòng vào token cuối).</summary>
    private static ValueSyntax KeepTrivia(ValueSyntax? old, ValueSyntax value)
    {
        if (old is null) return value;
        value.LeadingTrivia = old.LeadingTrivia;
        value.TrailingTrivia = old.TrailingTrivia;
        if (LastToken(old) is { } o && LastToken(value) is { } n)
        {
            n.LeadingTrivia = o.LeadingTrivia;
            n.TrailingTrivia = o.TrailingTrivia;
        }
        return value;
    }

    private static SyntaxToken? LastToken(ValueSyntax v) => v switch
    {
        StringValueSyntax s => s.Token,
        ArraySyntax a => a.CloseBracket,
        _ => null,
    };

    private static string? TaskName(TableSyntax table)
    {
        if (table.Name is not { } key || key.DotKeys.ChildrenCount != 1 || BareKey(key.Key) != "tasks") return null;
        return BareKey(key.DotKeys.GetChild(0)!.Key);
    }

    private static string? KeyText(KeySyntax? key)
    {
        if (key is null) return null;
        var parts = new List<string?> { BareKey(key.Key) };
        parts.AddRange(key.DotKeys.Select(d => BareKey(d.Key)));
        return parts.Any(p => p is null) ? null : string.Join('.', parts);
    }

    private static string? BareKey(SyntaxNode? node) => node switch
    {
        BareKeySyntax b => b.Key?.Text,
        StringValueSyntax s => s.Value,
        _ => null,
    };

    /// <summary>Giá trị timeout mise hiểu (30s, 5m, 1h, 500ms) hoặc mẫu Tera.</summary>
    public static bool IsTimeout(string s) => IsDuration(s);

    private static bool IsDuration(string s) =>
        System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d+(\.\d+)?(ms|s|m|h)$") || s.Contains("{{", StringComparison.Ordinal);

    private static string Key(string name) => BareKeySyntax.IsBareKey(name) ? name : Str(name);

    private static string Arr(IEnumerable<string> items) => "[" + string.Join(", ", items.Select(Str)) + "]";

    /// <summary>Chuỗi TOML cơ bản (nháy kép; thoát <c>\</c>, <c>"</c> và ký tự điều khiển).</summary>
    internal static string Str(string s)
    {
        var sb = new System.Text.StringBuilder("\"");
        foreach (var c in s)
            sb.Append(c switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => $"\\u{(int)c:X4}",
                _ => c.ToString(),
            });
        return sb.Append('"').ToString();
    }
}
