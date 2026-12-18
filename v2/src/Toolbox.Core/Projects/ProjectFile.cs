using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Toolbox.Core.Projects;

/// <summary>Một MCP server riêng của dự án trong <c>project.toml</c> (§4.4). <see cref="Env"/> chỉ là tên biến, không bao giờ có giá trị.</summary>
public sealed record ProjectMcp(string Name, string? Version, IReadOnlyList<string> Env);

/// <summary>Một skill khai báo trong <c>project.toml</c> (§4.4): nguồn kiểu <c>github:owner/repo</c> và tên skill.</summary>
public sealed record ProjectSkill(string Source, string Name);

/// <summary>
/// File <c>.toolbox/project.toml</c> (R-31, schema §4.4): commit được, không chứa bí mật. Đọc và sửa bằng cây cú pháp không mất
/// thông tin của Tomlyn (như <see cref="Flow.MiseFile"/>): chú thích và phần người dùng tự viết được giữ nguyên khi Toolbox thêm mục.
/// </summary>
public sealed class ProjectFile
{
    public const int SchemaVersion = 1;
    private const string Template = "schema = 1\nbundles = []\nclients = []\n";

    private readonly DocumentSyntax _doc;

    private ProjectFile(DocumentSyntax doc) => _doc = doc;

    public static string PathOf(string projectDir) => Path.Combine(projectDir, ".toolbox", "project.toml");

    public static ProjectFile Parse(string text, string? path = null)
    {
        var doc = SyntaxParser.Parse(text, path ?? "project.toml", validate: true);
        if (doc.HasErrors)
            throw new InvalidDataException($"{path ?? "project.toml"} không hợp lệ: " + string.Join("; ", doc.Diagnostics.Select(d => d.ToString())));
        var file = new ProjectFile(doc);
        if (file.Schema is { } s && s > SchemaVersion)
            throw new InvalidDataException($"{path ?? "project.toml"} dùng schema {s}, Toolbox này chỉ hiểu tới {SchemaVersion}. Cập nhật Toolbox.");
        return file;
    }

    /// <summary>Đọc file của dự án; chưa có thì trả null.</summary>
    public static ProjectFile? Load(string projectDir)
    {
        var path = PathOf(projectDir);
        return File.Exists(path) ? Parse(File.ReadAllText(path), path) : null;
    }

    /// <summary>Đọc file của dự án; chưa có thì tạo bản trống (chưa ghi xuống đĩa).</summary>
    public static ProjectFile LoadOrNew(string projectDir) => Load(projectDir) ?? Parse(Template);

    public void Save(string projectDir)
    {
        var path = PathOf(projectDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Toolbox.Core.Clients.ConfigBackup.WriteAtomic(path, System.Text.Encoding.UTF8.GetBytes(ToString()));
    }

    public int? Schema => (Root("schema")?.Value as IntegerValueSyntax)?.Value is { } v ? (int)v : null;
    public IReadOnlyList<string> Bundles => Strings(Root("bundles")?.Value);
    public IReadOnlyList<string> Clients => Strings(Root("clients")?.Value);

    public IReadOnlyList<ProjectMcp> Mcp => Entries("mcp")
        .Select(t => (Name: Str(t, "name"), t))
        .Where(x => !string.IsNullOrWhiteSpace(x.Name))
        .Select(x => new ProjectMcp(x.Name!, Str(x.t, "version"), Strings(Key(x.t, "env")?.Value)))
        .ToList();

    public IReadOnlyList<ProjectSkill> Skills => Entries("skill")
        .Select(t => (Source: Str(t, "source"), Name: Str(t, "name")))
        .Where(x => !string.IsNullOrWhiteSpace(x.Source) && !string.IsNullOrWhiteSpace(x.Name))
        .Select(x => new ProjectSkill(x.Source!, x.Name!))
        .ToList();

    /// <summary>Thêm tên bộ vào <c>bundles</c> (không trùng).</summary>
    public void AddBundle(string name) => SetRootArray("bundles", Bundles.Append(name).Distinct(StringComparer.Ordinal));

    /// <summary>Thêm client vào <c>clients</c> (không trùng, giữ thứ tự cũ).</summary>
    public void AddClients(IEnumerable<string> ids) => SetRootArray("clients", Clients.Concat(ids).Distinct(StringComparer.Ordinal));

    /// <summary>Thêm hoặc cập nhật một <c>[[mcp]]</c> theo tên.</summary>
    public void PutMcp(ProjectMcp m)
    {
        if (m.Env.Any(e => e.Contains('=')))
            throw new ArgumentException("env trong project.toml chỉ là tên biến, không có giá trị.", nameof(m));
        var table = Entries("mcp").FirstOrDefault(t => Str(t, "name") == m.Name);
        if (table is null)
        {
            table = new TableArraySyntax("mcp") { LeadingTrivia = [SyntaxFactory.NewLineTrivia()] };
            table.Items.Add(new KeyValueSyntax("name", new StringValueSyntax(m.Name)));
            _doc.Tables.Add(table);
        }
        SetKey(table, "version", m.Version is null ? null : new StringValueSyntax(m.Version));
        SetKey(table, "env", m.Env.Count == 0 ? null : new ArraySyntax(m.Env.ToArray()));
    }

    /// <summary>Bỏ <c>[[mcp]]</c> theo tên; trả true nếu có bỏ.</summary>
    public bool RemoveMcp(string name)
    {
        var table = Entries("mcp").FirstOrDefault(t => Str(t, "name") == name);
        if (table is null) return false;
        _doc.Tables.RemoveChild(table);
        return true;
    }

    public override string ToString() => _doc.ToString();

    private IEnumerable<TableArraySyntax> Entries(string name) =>
        _doc.Tables.OfType<TableArraySyntax>().Where(t => KeyText(t.Name) == name);

    private KeyValueSyntax? Root(string key) => _doc.KeyValues.FirstOrDefault(kv => KeyText(kv.Key) == key);

    private static KeyValueSyntax? Key(TableSyntaxBase table, string key) =>
        table.Items.OfType<KeyValueSyntax>().FirstOrDefault(kv => KeyText(kv.Key) == key);

    private static string? Str(TableSyntaxBase table, string key) => (Key(table, key)?.Value as StringValueSyntax)?.Value;

    private static IReadOnlyList<string> Strings(ValueSyntax? v) =>
        v is ArraySyntax a ? a.Items.Select(i => (i.Value as StringValueSyntax)?.Value).OfType<string>().ToList() : [];

    private void SetRootArray(string key, IEnumerable<string> values)
    {
        var arr = new ArraySyntax(values.ToArray());
        if (Root(key) is { } kv) kv.Value = KeepTrivia(kv.Value, arr);
        else _doc.KeyValues.Add(new KeyValueSyntax(key, arr));
    }

    private static void SetKey(TableSyntaxBase table, string key, ValueSyntax? value)
    {
        var kv = Key(table, key);
        if (value is null) { if (kv is not null) table.Items.RemoveChild(kv); return; }
        if (kv is not null) kv.Value = KeepTrivia(kv.Value, value);
        else table.Items.Add(new KeyValueSyntax(key, value));
    }

    /// <summary>Giữ khoảng trắng và chú thích cuối dòng của giá trị cũ (Tomlyn gắn chú thích vào token cuối của giá trị).</summary>
    private static ValueSyntax KeepTrivia(ValueSyntax? old, ValueSyntax value)
    {
        if (old is null) return value;
        value.LeadingTrivia = old.LeadingTrivia;
        value.TrailingTrivia = old.TrailingTrivia;
        var oldLast = LastToken(old);
        var newLast = LastToken(value);
        if (oldLast is not null && newLast is not null) newLast.TrailingTrivia = oldLast.TrailingTrivia;
        return value;
    }

    private static SyntaxToken? LastToken(ValueSyntax v) => v switch
    {
        ArraySyntax a => a.CloseBracket,
        StringValueSyntax s => s.Token,
        _ => null,
    };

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
}
