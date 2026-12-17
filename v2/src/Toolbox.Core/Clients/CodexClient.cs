using System.Text;
using Tomlyn.Parsing;
using Tomlyn.Syntax;
using Toolbox.Core.Install;

namespace Toolbox.Core.Clients;

/// <summary>
/// Codex CLI (T-208). Chuyển từ v1 <c>CodexClient.cs</c> (chỉ thay đúng bảng <c>[mcp_servers.&lt;tên&gt;]</c> và bảng con, giữ phần còn lại)
/// và mở rộng theo mã nguồn Codex (research §6.6, <c>openai/codex</c> 88157066):
/// <list type="bullet">
/// <item><c>RawMcpServerConfig</c>: stdio là <c>command/args/env</c>, HTTP là <c>url/http_headers</c>; không có SSE, không có khoá <c>type</c>.</item>
/// <item><c>serialize_mcp_server_table</c>: <c>env</c> và <c>http_headers</c> ghi thành bảng con, khoá sắp xếp.</item>
/// <item>Lớp cấu hình <c>Project</c>: <c>&lt;dự án&gt;/.codex/config.toml</c>, <c>mcp_servers</c> không nằm trong danh sách cấm của lớp dự án.</item>
/// </list>
/// Đọc/sửa bằng cây cú pháp không mất thông tin của Tomlyn; khoá khác trong bảng (enabled, startup_timeout_sec, tools…) được giữ.
/// </summary>
public sealed class CodexClient(string backupRoot, Func<string>? userPath = null, Func<string?>? findCli = null) : IClientAdapter
{
    public const string ProjectFile = ".codex/config.toml";

    /// <summary>Khoá Toolbox sở hữu trong bảng server; <c>type</c> không có trong Codex nhưng add-mcp có ghi, nên bỏ khi ghi đè.</summary>
    private static readonly HashSet<string> Owned = ["command", "args", "env", "url", "http_headers", "type"];
    private static readonly string[] OwnedSubtables = ["env", "http_headers"];

    public string Id => "codex";
    public string DisplayName => "Codex CLI";
    public bool SupportsProject => true;
    public bool Supports(SpecType type) => type is SpecType.Stdio or SpecType.Http;

    public static string DefaultConfigPath()
    {
        var home = Environment.GetEnvironmentVariable("CODEX_HOME");
        return Path.Combine(string.IsNullOrWhiteSpace(home)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
            : home, "config.toml");
    }

    private string User => userPath is not null ? userPath() : DefaultConfigPath();
    private string? Cli() => findCli is not null ? findCli() : RuntimeProbe.Probe(Runtime.Codex, readVersion: false).Path;

    public ClientPresence Detect() => new(Cli() is not null || Directory.Exists(Path.GetDirectoryName(User)), User);

    public string? ConfigPath(ClientScope scope) =>
        scope.Kind == ScopeKind.User ? User : Path.Combine(scope.ProjectDir!, ".codex", "config.toml");

    public IReadOnlyList<ClientEntry> Read(ClientScope scope)
    {
        var path = ConfigPath(scope)!;
        if (!File.Exists(path)) return [];
        var doc = Parse(File.ReadAllText(path), path);
        var root = Flatten(doc, out _);
        if (root.GetValueOrDefault("mcp_servers") is not Dictionary<string, object> servers) return [];
        var list = new List<ClientEntry>();
        foreach (var (name, value) in servers)
            if (value is Dictionary<string, object> s && ToSpec(name, s) is { } spec) list.Add(new ClientEntry(name, spec));
        return list;
    }

    public Task<string?> WriteAsync(ClientScope scope, ServerRunSpec spec, CancellationToken ct = default)
    {
        if (!Supports(spec.Type))
            throw new NotSupportedException("Codex không hỗ trợ server SSE; chỉ stdio và streamable HTTP.");
        var path = ConfigPath(scope)!;
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        var updated = Replace(text, path, spec.Name, spec);
        Save(path, updated);
        return Task.FromResult(scope.Kind == ScopeKind.Project ? GitExclude.Add(scope.ProjectDir!, ProjectFile) : null);
    }

    public Task RemoveAsync(ClientScope scope, string name, CancellationToken ct = default)
    {
        var path = ConfigPath(scope)!;
        if (!File.Exists(path)) return Task.CompletedTask;
        var text = File.ReadAllText(path);
        var updated = Replace(text, path, name, null);
        if (updated != text) Save(path, updated);
        return Task.CompletedTask;
    }

    private void Save(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (File.Exists(path)) ConfigBackup.Save(backupRoot, Id, path);
        ConfigBackup.WriteAtomic(path, new UTF8Encoding(false).GetBytes(text));
    }

    /// <summary>
    /// Thay (hoặc gỡ khi <paramref name="spec"/> là null) server <paramref name="name"/> trong văn bản TOML.
    /// Bảng chính được viết lại tại chỗ; bảng con <c>env</c>/<c>http_headers</c> bị bỏ và viết lại ngay sau; bảng con khác giữ nguyên.
    /// </summary>
    internal static string Replace(string text, string path, string name, ServerRunSpec? spec)
    {
        var doc = Parse(text, path);
        Flatten(doc, out var definedOutsideTables);
        if (definedOutsideTables.Contains(name))
            throw new ClientUnavailableException(
                $"Server '{name}' trong {path} được khai báo dạng bảng nội tuyến hoặc khoá chấm; Toolbox không sửa dạng này để tránh làm hỏng file.",
                $"Sửa tay {path}: chuyển [mcp_servers] {name} = {{…}} thành bảng [mcp_servers.{name}].");

        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        TableSyntax? main = null;
        var remove = new List<TableSyntaxBase>();
        foreach (var t in doc.Tables)
        {
            if (t is not TableSyntax table || KeyParts(table.Name) is not { } parts) continue;
            if (parts.Count < 2 || parts[0] != "mcp_servers" || parts[1] != name) continue;
            if (parts.Count == 2) { main = table; remove.Add(table); }
            else if (parts.Count == 3 && OwnedSubtables.Contains(parts[2])) remove.Add(table);
        }

        var kept = new StringBuilder();
        if (main is not null)
            foreach (var kv in main.Items.OfType<KeyValueSyntax>())
                if (KeyParts(kv.Key) is not { Count: > 0 } k || !Owned.Contains(k[0]))
                    kept.Append(kv.ToString().TrimEnd('\r', '\n')).Append(nl);

        var section = spec is null ? "" : Section(name, spec, kept.ToString(), nl);
        // Gỡ từ cuối lên để offset phía trước không đổi; chèn bản mới vào chỗ bảng chính cũ.
        var sb = new StringBuilder(text);
        int? insertAt = null;
        foreach (var t in remove.OrderByDescending(t => t.Span.Start.Offset))
        {
            var start = t.Span.Start.Offset;
            var end = t.Span.End.Offset + 1;
            while (end < sb.Length && (sb[end] == '\n' || sb[end] == '\r')) end++;
            sb.Remove(start, end - start);
            if (t == main) insertAt = start;
            else if (insertAt is { } at && start < at) insertAt = at - (end - start);
        }
        if (section.Length == 0) return sb.ToString();
        if (insertAt is { } pos)
        {
            var tail = pos < sb.Length ? nl : "";
            sb.Insert(pos, section + tail);
            return sb.ToString();
        }
        var body = sb.ToString();
        if (body.Length > 0)
        {
            var trimmed = body.TrimEnd('\r', '\n');
            body = trimmed + nl + nl;
            if (trimmed.Length == 0) body = "";
        }
        return body + section;
    }

    /// <summary>Bảng của một server theo thứ tự Codex tự ghi: khoá chính, khoá giữ lại, rồi bảng con (khoá sắp xếp).</summary>
    internal static string Section(string name, ServerRunSpec spec, string keptLines, string nl)
    {
        var sb = new StringBuilder();
        sb.Append("[mcp_servers.").Append(Key(name)).Append(']').Append(nl);
        IReadOnlyDictionary<string, string> sub;
        string subName;
        if (spec.Type == SpecType.Stdio)
        {
            sb.Append("command = ").Append(Str(spec.Command ?? "")).Append(nl);
            if (spec.Args.Count > 0) sb.Append("args = [").Append(string.Join(", ", spec.Args.Select(Str))).Append(']').Append(nl);
            (sub, subName) = (spec.Env, "env");
        }
        else
        {
            sb.Append("url = ").Append(Str(spec.Url ?? "")).Append(nl);
            (sub, subName) = (spec.Headers, "http_headers");
        }
        sb.Append(keptLines);
        if (sub.Count > 0)
        {
            sb.Append(nl).Append("[mcp_servers.").Append(Key(name)).Append('.').Append(subName).Append(']').Append(nl);
            foreach (var (k, v) in sub.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                sb.Append(Key(k)).Append(" = ").Append(Str(v)).Append(nl);
        }
        return sb.ToString();
    }

    private static string Key(string name) => BareKeySyntax.IsBareKey(name) ? name : Str(name);

    /// <summary>Chuỗi TOML cơ bản (toml.io v1.0.0 "Basic strings"): escape <c>\</c>, <c>"</c> và ký tự điều khiển.</summary>
    internal static string Str(string value)
    {
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (char.IsControl(c)) sb.Append("\\u").Append(((int)c).ToString("X4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    private static DocumentSyntax Parse(string text, string path)
    {
        var doc = SyntaxParser.Parse(text, path, validate: true);
        if (doc.HasErrors)
            throw new InvalidDataException($"File cấu hình Codex {path} không hợp lệ: " + string.Join("; ", doc.Diagnostics.Select(d => d.ToString())));
        return doc;
    }

    private static ServerRunSpec? ToSpec(string name, Dictionary<string, object> s)
    {
        if (s.GetValueOrDefault("url") is string url)
            return new ServerRunSpec(name, SpecType.Http, null, [], new Dictionary<string, string>(), url, Strings(s.GetValueOrDefault("http_headers")));
        if (s.GetValueOrDefault("command") is not string command) return null;
        var args = s.GetValueOrDefault("args") is List<string> a ? a : [];
        return ServerRunSpec.Stdio(name, command, args, Strings(s.GetValueOrDefault("env")));
    }

    private static Dictionary<string, string> Strings(object? o) =>
        o is Dictionary<string, object> d ? d.Where(kv => kv.Value is string).ToDictionary(kv => kv.Key, kv => (string)kv.Value) : [];

    /// <summary>
    /// Dựng cây giá trị (chuỗi, mảng chuỗi, bảng) từ cú pháp: khoá gốc, bảng <c>[a.b]</c>, khoá chấm, bảng nội tuyến.
    /// <paramref name="definedOutsideTables"/>: tên server có khoá nằm ngoài bảng <c>[mcp_servers.&lt;tên&gt;…]</c>.
    /// </summary>
    private static Dictionary<string, object> Flatten(DocumentSyntax doc, out HashSet<string> definedOutsideTables)
    {
        var root = new Dictionary<string, object>(StringComparer.Ordinal);
        var outside = new HashSet<string>(StringComparer.Ordinal);
        void Put(List<string> prefix, SyntaxList<KeyValueSyntax> items)
        {
            foreach (var kv in items)
            {
                if (KeyParts(kv.Key) is not { } k) continue;
                var full = prefix.Concat(k).ToList();
                if (full.Count >= 3 && full[0] == "mcp_servers" && prefix.Count < 2) outside.Add(full[1]);
                else if (full.Count == 2 && full[0] == "mcp_servers") outside.Add(full[1]);
                Set(root, full, Value(kv.Value));
            }
        }
        Put([], doc.KeyValues);
        foreach (var t in doc.Tables)
            if (t is TableSyntax table && KeyParts(table.Name) is { } prefix)
            {
                Ensure(root, prefix);
                Put(prefix, table.Items);
            }
        definedOutsideTables = outside;
        return root;
    }

    private static Dictionary<string, object> Ensure(Dictionary<string, object> root, List<string> path)
    {
        var cur = root;
        foreach (var p in path)
        {
            if (cur.GetValueOrDefault(p) is not Dictionary<string, object> next)
                cur[p] = next = new Dictionary<string, object>(StringComparer.Ordinal);
            cur = next;
        }
        return cur;
    }

    private static void Set(Dictionary<string, object> root, List<string> path, object? value)
    {
        if (value is null) return;
        var parent = Ensure(root, path[..^1]);
        if (value is Dictionary<string, object> inline && parent.GetValueOrDefault(path[^1]) is Dictionary<string, object> existing)
            foreach (var (k, v) in inline) existing[k] = v;
        else parent[path[^1]] = value;
    }

    private static object? Value(ValueSyntax? v) => v switch
    {
        StringValueSyntax s => s.Value,
        ArraySyntax a => a.Items.Select(i => (i.Value as StringValueSyntax)?.Value).OfType<string>().ToList(),
        InlineTableSyntax t => InlineTable(t),
        _ => null,
    };

    private static Dictionary<string, object> InlineTable(InlineTableSyntax t)
    {
        var d = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var item in t.Items)
            if (item.KeyValue is { } kv && KeyParts(kv.Key) is { } k && Value(kv.Value) is { } val)
                Set(d, k, val);
        return d;
    }

    private static List<string>? KeyParts(KeySyntax? key)
    {
        if (key is null) return null;
        var parts = new List<string?> { BareKey(key.Key) };
        parts.AddRange(key.DotKeys.Select(d => BareKey(d.Key)));
        return parts.Any(p => p is null) ? null : parts.Select(p => p!).ToList();
    }

    private static string? BareKey(SyntaxNode? node) => node switch
    {
        BareKeySyntax b => b.Key?.Text,
        StringValueSyntax s => s.Value,
        _ => null,
    };
}
