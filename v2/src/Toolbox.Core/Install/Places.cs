using Microsoft.Data.Sqlite;
using Toolbox.Core.Clients;

namespace Toolbox.Core.Install;

/// <summary>Một nơi dùng một công cụ (máy này hoặc một dự án), dòng đã cài mà nơi đó đang nối, và các client đã nối ở nơi đó.</summary>
public sealed record Place(ClientScope Scope, InstalledItem Item, IReadOnlyList<string> Clients)
{
    public string Text => Places.Text(Scope);
}

/// <summary>
/// Phiên bản theo nơi dùng (ADR-016 D1, D2). Một dòng <c>installed</c> là một bản đã cài kèm giá trị biến; nó dùng ở một hay nhiều nơi qua
/// các kết nối. Mỗi nơi (máy này, từng dự án) có nhiều nhất một dòng cho mỗi tên, vì client ghi một mục mỗi tên trong một file cấu hình.
/// Đổi bản cho một nơi đang dùng chung thì tách nơi đó sang dòng mới (<see cref="Lifecycle.MoveMcpPlaceAsync"/>), nơi khác giữ nguyên.
/// </summary>
public static class Places
{
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool Same(ClientScope a, ClientScope b) =>
        a.Kind == b.Kind && (a.Kind == ScopeKind.User || string.Equals(Path.GetFullPath(a.ProjectDir!).TrimEnd('/', '\\'), Path.GetFullPath(b.ProjectDir!).TrimEnd('/', '\\'), PathComparison));

    public static string Text(ClientScope s) => s.Kind == ScopeKind.User ? "máy này" : "dự án " + Path.GetFileName(s.ProjectDir!.TrimEnd('/', '\\'));

    /// <summary>Mọi nơi đang dùng tên này, máy này trước rồi tới dự án theo tên.</summary>
    public static IReadOnlyList<Place> Of(SqliteConnection conn, string kind, string name)
    {
        var items = new InstalledStore(conn).FindAll(kind, name);
        return items.Count == 0 ? [] : From(items, new Connections(conn).List());
    }

    /// <summary>Như <see cref="Of"/> nhưng từ các dòng và kết nối đã đọc sẵn (giao diện giữ trong bộ nhớ).</summary>
    public static IReadOnlyList<Place> From(IEnumerable<InstalledItem> items, IReadOnlyList<ConnectionRow> connections)
    {
        var list = new List<Place>();
        foreach (var item in items)
            foreach (var g in connections.Where(r => r.InstalledId == item.Id).GroupBy(r => r.Scope.Kind == ScopeKind.User ? "" : r.Scope.ProjectDir!))
                list.Add(new Place(g.First().Scope, item, g.Select(r => r.Client).Distinct(StringComparer.Ordinal).ToList()));
        return list.OrderBy(p => p.Scope.Kind == ScopeKind.User ? 0 : 1).ThenBy(p => p.Text, StringComparer.Ordinal).ToList();
    }

    /// <summary>Dòng mà <paramref name="scope"/> đang nối (null nếu nơi đó chưa dùng tên này).</summary>
    public static InstalledItem? At(SqliteConnection conn, string kind, string name, ClientScope scope) =>
        Of(conn, kind, name).FirstOrDefault(p => Same(p.Scope, scope))?.Item;

    /// <summary>Các nơi khác cùng dùng dòng <paramref name="itemId"/> (đổi bản dòng đó thì đổi cả ở đây).</summary>
    public static IReadOnlyList<Place> SharingWith(SqliteConnection conn, InstalledItem item, ClientScope except) =>
        Of(conn, item.Kind, item.Name).Where(p => p.Item.Id == item.Id && !Same(p.Scope, except)).ToList();

    /// <summary>
    /// Máy này và một dự án cùng có tên này nhưng khác bản: client nào dùng bản nào. Claude Code: phạm vi dự án thắng phạm vi người dùng
    /// (tài liệu Claude Code "Scope hierarchy and precedence", research §10). Client khác: chưa có nguồn, chỉ cảnh báo.
    /// </summary>
    public static string? PrecedenceNote(IReadOnlyList<Place> places)
    {
        var user = places.FirstOrDefault(p => p.Scope.Kind == ScopeKind.User);
        if (user is null) return null;
        var differ = places.Where(p => p.Scope.Kind == ScopeKind.Project && p.Item.Version != user.Item.Version).ToList();
        if (differ.Count == 0) return null;
        return $"Máy này dùng bản {user.Item.Version}, {string.Join(", ", differ.Select(p => $"{p.Text} dùng {p.Item.Version}"))}. " +
               "Claude Code mở dự án thì dùng bản của dự án (phạm vi dự án ưu tiên hơn người dùng); Codex, Cursor và client khác chưa có tài liệu nói bản nào thắng.";
    }
}
