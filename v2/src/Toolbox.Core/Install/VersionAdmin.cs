using System.Text.Json;
using Microsoft.Data.Sqlite;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Projects;

namespace Toolbox.Core.Install;

/// <summary>
/// Một dòng của "outdated" (ADR-016 D5, như <c>pnpm outdated -r</c>, research §9): một nơi dùng một bản. <see cref="Wanted"/> là bản cao nhất
/// hợp khai báo của dự án (khoảng <c>^</c>/<c>~</c>/<c>latest</c>); bản chính xác thì bằng bản đang dùng. <see cref="Latest"/> là bản trong catalog.
/// </summary>
public sealed record OutdatedRow(string Name, string Place, ClientScope? Scope, long InstalledId, string? Current, string? Wanted, string? Latest, string? Declared)
{
    public bool IsOutdated => VersionOrder.IsNewer(Latest, Current) || VersionOrder.IsNewer(Wanted, Current);
}

/// <summary>Kết quả dọn kho (ADR-016 D9): dòng đã gỡ và ghi chú (thư mục giữ lại).</summary>
public sealed record PruneResult(IReadOnlyList<InstalledItem> Removed, IReadOnlyList<string> Notes);

/// <summary>Quản lý bản trên cả máy: liệt kê bản cũ, cập nhật mọi nơi, dọn bản không ai dùng (ADR-016 D5, D6, D9).</summary>
public static class VersionAdmin
{
    /// <summary>
    /// Mọi nơi dùng mọi MCP server, kèm bản đang dùng, bản hợp khai báo và bản mới nhất. <paramref name="versions"/> (tên → các bản trên
    /// registry) để giải khoảng; null thì chỉ biết bản trong catalog.
    /// </summary>
    public static IReadOnlyList<OutdatedRow> Outdated(SqliteConnection conn, IReadOnlyDictionary<string, IReadOnlyList<string>>? versions = null)
    {
        var rows = new List<OutdatedRow>();
        var connections = new Connections(conn).List();
        foreach (var g in new InstalledStore(conn).List().Where(i => i.Kind == "mcp").GroupBy(i => i.Name).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var latest = McpSetup.FindServer(conn, g.Key) is { } s && s.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var known = versions?.GetValueOrDefault(g.Key) ?? (latest is null ? [] : [latest]);
            var places = Places.From(g, connections);
            foreach (var p in places)
            {
                var declared = p.Scope.ProjectDir is { } dir ? Declared(dir, g.Key) : null;
                var spec = VersionSpec.Parse(declared);
                var wanted = spec is { IsRange: true } ? spec.Best(known.Append(p.Item.Version ?? "")) ?? p.Item.Version : p.Item.Version;
                rows.Add(new OutdatedRow(g.Key, p.Text, p.Scope, p.Item.Id, p.Item.Version, wanted, latest, declared));
            }
            foreach (var orphan in g.Where(i => places.All(p => p.Item.Id != i.Id)))
                rows.Add(new OutdatedRow(g.Key, "chưa nối ở đâu", null, orphan.Id, orphan.Version, orphan.Version, latest, null));
        }
        return rows;
    }

    /// <summary>
    /// Bản cao nhất trong <paramref name="all"/> hợp <paramref name="spec"/>, bỏ bản registry đã xoá. <c>latest</c> ưu tiên bản registry đánh
    /// <c>isLatest</c> (research §9) nếu bản đó không phải bản thử.
    /// </summary>
    public static ServerVersion? Pick(VersionSpec spec, IReadOnlyList<ServerVersion> all)
    {
        var usable = all.Where(v => v.Status is not "deleted").ToList();
        if (spec.Kind == VersionSpecKind.Latest && usable.FirstOrDefault(v => v.IsLatest) is { } latest && spec.Satisfies(latest.Version)) return latest;
        return spec.Best(usable.Select(v => v.Version)) is { } best ? usable.First(v => v.Version == best) : null;
    }

    /// <summary>
    /// Bản đích khi cập nhật một nơi (D6 "chỉ nơi này"): máy này hoặc dự án không khai bản thì bản mới nhất trong catalog; dự án khai
    /// khoảng thì bản cao nhất hợp khoảng (như <c>pnpm up</c>); ghim đúng bản hoặc theo bộ thì không tự vượt, trừ khi <paramref name="latest"/>
    /// (như <c>pnpm up --latest</c>, research §9). Trả server.json của bản đích, hoặc lý do không cập nhật.
    /// </summary>
    public static async Task<(JsonElement? Server, string? Reason)> TargetAsync(SqliteConnection conn, InstalledItem item, ClientScope scope, bool latest,
        Func<string, CancellationToken, Task<IReadOnlyList<ServerVersion>>>? listVersions, CancellationToken ct = default)
    {
        var catalog = McpSetup.FindServer(conn, item.Name);
        var declared = scope.ProjectDir is { } dir ? Declared(dir, item.Name) : null;
        var spec = VersionSpec.Parse(declared);
        if (latest || spec is null) return catalog is null ? (null, "Không còn trong catalog.") : (catalog, null);
        if (spec.BundleName is { } bundle)
            return (null, $"Dự án lấy bản theo bộ \"{bundle}\": đổi bản trong bộ, hoặc thêm --latest để ghi bản mới vào project.toml.");
        if (spec.IsExact)
            return (null, $"project.toml ghim đúng bản {spec.Text}: thêm --latest để lên bản mới nhất (ghi lại project.toml).");
        if (listVersions is null)
            return catalog is { } c && spec.Satisfies(c.TryGetProperty("version", out var v) ? v.GetString() : null)
                ? (catalog, null) : (null, $"Không giải được {spec.Text}: không có registry.");
        try
        {
            return Pick(spec, await listVersions(item.Name, ct)) is { } pick ? (pick.Server, null) : (null, $"Registry không có bản nào hợp {spec.Text}.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
        {
            return (null, $"Không tải được danh sách bản từ registry ({e.Message}).");
        }
    }

    private static string? Declared(string dir, string name)
    {
        try { return ProjectFile.Load(dir)?.Mcp.FirstOrDefault(m => m.Name == name)?.Version; }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>
    /// Cập nhật mọi nơi (D6 "mọi nơi"): từng dòng cùng tên đang ở bản cũ hơn <paramref name="server"/> (mặc định bản catalog) được áp như
    /// <see cref="Updates.ApplyAsync"/>; mỗi dòng giữ giá trị biến của mình. Trả các dòng không áp được kèm lý do và các dự án đã ghi lock.
    /// </summary>
    public static async Task<(IReadOnlyList<string> Problems, IReadOnlyList<string> ProjectsTouched, int Updated)> UpdateEverywhereAsync(
        SqliteConnection conn, Lifecycle lifecycle, string name, JsonElement? server = null, Func<string, string?>? env = null, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var projects = new List<string>();
        var updated = 0;
        foreach (var item in new InstalledStore(conn).FindAll("mcp", name))
        {
            var u = Updates.Plan(conn, item, server, env);
            if (u.To is null || !VersionOrder.IsNewer(u.To, item.Version)) continue;
            if (u.Error is not null) { problems.Add($"{Where(conn, item)}: {u.Error}"); continue; }
            if (u.MissingValues.Count > 0) { problems.Add($"{Where(conn, item)}: bản {u.To} cần {string.Join(", ", u.MissingValues)}."); continue; }
            var values = u.Plan!.Plan.Inputs.Where(i => env?.Invoke(i.Id) is { Length: > 0 }).ToDictionary(i => i.Id, i => env!(i.Id)!, StringComparer.Ordinal);
            var applied = await Updates.ApplyAsync(conn, lifecycle, u, values, ct);
            if (applied.Missing.Count > 0) { problems.Add($"{Where(conn, item)}: thiếu {string.Join(", ", applied.Missing)}."); continue; }
            projects.AddRange(applied.ProjectsTouched);
            updated++;
        }
        return (problems, projects, updated);
    }

    private static string Where(SqliteConnection conn, InstalledItem item)
    {
        var places = Places.Of(conn, item.Kind, item.Name).Where(p => p.Item.Id == item.Id).Select(p => p.Text).ToList();
        return $"{item.Name} {item.Version} ({(places.Count == 0 ? "chưa nối" : string.Join(", ", places))})";
    }

    /// <summary>
    /// Bản không còn ai dùng (D9, như <c>pnpm store prune</c>): dòng MCP không nối ở đâu, không nằm trong bộ nào, và không có trong
    /// <c>lock.json</c> của dự án nào máy này biết (dự án đã mở, dự án từng nối). Không đụng cache của npm, uv, dotnet, docker.
    /// </summary>
    public static IReadOnlyList<InstalledItem> Unused(SqliteConnection conn)
    {
        var connected = new Connections(conn).List();
        var inBundles = new BundleStore(conn).List().SelectMany(b => b.Items).ToHashSet();
        var dirs = new ProjectStore(conn).Recent(int.MaxValue).Select(p => p.Path)
            .Concat(connected.Where(c => c.Scope.ProjectDir is not null).Select(c => c.Scope.ProjectDir!))
            .Distinct(StringComparer.Ordinal).Where(Directory.Exists).ToList();
        var locked = new HashSet<(string, string?)>();
        foreach (var d in dirs)
        {
            try { foreach (var e in ProjectLock.Read(d).Where(e => e.Kind == "mcp")) locked.Add((e.Name, e.Version)); }
            catch (InvalidDataException) { /* lock hỏng: coi như không tham chiếu gì, nhưng vẫn không xoá dòng của dự án đó vì còn kết nối */ }
        }
        return new InstalledStore(conn).List()
            .Where(i => i.Kind == "mcp" && connected.All(c => c.InstalledId != i.Id) && !inBundles.Contains(i.Id) && !locked.Contains((i.Name, i.Version)))
            .ToList();
    }

    /// <summary>Gỡ các bản <see cref="Unused"/>; <paramref name="dryRun"/> thì chỉ liệt kê.</summary>
    public static async Task<PruneResult> PruneAsync(SqliteConnection conn, Lifecycle lifecycle, bool dryRun = false, CancellationToken ct = default)
    {
        var unused = Unused(conn);
        if (dryRun) return new PruneResult(unused, []);
        var notes = new List<string>();
        foreach (var item in unused) notes.AddRange(await lifecycle.RemoveAsync(item.Id, ct));
        return new PruneResult(unused, notes);
    }
}
