using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Toolbox.Core.Flow;

/// <summary>
/// Đọc và sửa tasks trong <c>mise.toml</c> mà giữ nguyên định dạng, chú thích và mọi phần không sửa (R-40).
/// Dùng cây cú pháp không mất thông tin của Tomlyn (<see cref="SyntaxParser"/> → <see cref="DocumentSyntax"/>).
/// Hiện chỉ hiểu task khai báo dạng bảng <c>[tasks.&lt;tên&gt;]</c>; dạng khác để T-403.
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

    /// <summary>Tên các task khai báo bằng bảng <c>[tasks.x]</c>, theo thứ tự trong file.</summary>
    public IReadOnlyList<string> TaskNames =>
        _doc.Tables.OfType<TableSyntax>().Select(TaskName).OfType<string>().ToList();

    /// <summary>Giá trị <c>run</c> của task nếu là một chuỗi; null nếu không có task hoặc <c>run</c> không phải chuỗi.</summary>
    public string? GetRun(string task)
    {
        var table = FindTask(task);
        var kv = table is null ? null : FindKey(table, "run");
        return (kv?.Value as StringValueSyntax)?.Value;
    }

    /// <summary>Đặt <c>run</c> của task. Task chưa có thì thêm bảng mới ở cuối file.</summary>
    public void SetRun(string task, string command)
    {
        var table = FindTask(task);
        if (table is null)
        {
            table = new TableSyntax(new KeySyntax("tasks", task));
            table.LeadingTrivia = [SyntaxFactory.NewLineTrivia()];
            table.Items.Add(new KeyValueSyntax("run", new StringValueSyntax(command)));
            _doc.Tables.Add(table);
            return;
        }

        var kv = FindKey(table, "run");
        if (kv is null)
            table.Items.Add(new KeyValueSyntax("run", new StringValueSyntax(command)));
        else
            kv.Value = CopyTrivia(kv.Value, new StringValueSyntax(command));
    }

    public override string ToString() => _doc.ToString();

    private TableSyntax? FindTask(string task) =>
        _doc.Tables.OfType<TableSyntax>().FirstOrDefault(t => TaskName(t) == task);

    private static KeyValueSyntax? FindKey(TableSyntax table, string key) =>
        table.Items.OfType<KeyValueSyntax>().FirstOrDefault(kv => KeyText(kv.Key) == key);

    private static string? TaskName(TableSyntax table)
    {
        var name = KeyText(table.Name);
        return name is not null && name.StartsWith("tasks.", StringComparison.Ordinal) ? name["tasks.".Length..].Trim('"') : null;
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

    /// <summary>Chuyển khoảng trắng và chú thích quanh giá trị cũ sang giá trị mới (Tomlyn gắn chú thích cuối dòng vào token).</summary>
    private static ValueSyntax CopyTrivia(ValueSyntax? old, StringValueSyntax value)
    {
        if (old is null) return value;
        value.LeadingTrivia = old.LeadingTrivia;
        value.TrailingTrivia = old.TrailingTrivia;
        if (old is StringValueSyntax { Token: { } oldToken } && value.Token is { } token)
        {
            token.LeadingTrivia = oldToken.LeadingTrivia;
            token.TrailingTrivia = oldToken.TrailingTrivia;
        }
        return value;
    }
}
