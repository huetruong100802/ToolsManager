using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Projects;

namespace Toolbox.Core.Install;

/// <summary>So hai chuỗi phiên bản kiểu semver (số theo từng phần; bản thử <c>-rc</c> thấp hơn bản chính thức). Chuỗi lạ so theo chữ.</summary>
public static class VersionOrder
{
    public static int Compare(string? a, string? b)
    {
        if (a == b) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        static (string Core, string? Pre) Split(string v)
        {
            v = v.Trim().TrimStart('v', 'V');
            var plus = v.IndexOf('+');
            if (plus >= 0) v = v[..plus];
            var dash = v.IndexOf('-');
            return dash < 0 ? (v, null) : (v[..dash], v[(dash + 1)..]);
        }
        var (ca, pa) = Split(a);
        var (cb, pb) = Split(b);
        var xa = ca.Split('.');
        var xb = cb.Split('.');
        for (var i = 0; i < Math.Max(xa.Length, xb.Length); i++)
        {
            var sa = i < xa.Length ? xa[i] : "0";
            var sb = i < xb.Length ? xb[i] : "0";
            var c = long.TryParse(sa, NumberStyles.None, CultureInfo.InvariantCulture, out var na) &&
                    long.TryParse(sb, NumberStyles.None, CultureInfo.InvariantCulture, out var nb)
                ? na.CompareTo(nb) : string.CompareOrdinal(sa, sb);
            if (c != 0) return Math.Sign(c);
        }
        if (pa is null) return pb is null ? 0 : 1;
        if (pb is null) return -1;
        return Math.Sign(string.CompareOrdinal(pa, pb));
    }

    public static bool IsNewer(string? candidate, string? current) => candidate is not null && current is not null && Compare(candidate, current) > 0;
}

/// <summary>Một bản mới cho mục đã cài (R-17): bản đang dùng, bản mới, khác biệt và kế hoạch áp.</summary>
public sealed record UpdateInfo(InstalledItem Item, string? From, string? To, IReadOnlyList<string> Changes, SetupPlan? Plan,
    IReadOnlyList<string> MissingValues, string? Error);

/// <summary>Đã áp cập nhật: các dự án có lock/project.toml được ghi lại bản mới (người dùng commit).</summary>
public sealed record UpdateApplied(IReadOnlyList<string> Missing, IReadOnlyList<string> ProjectsTouched);

/// <summary>
/// Kiểm và áp cập nhật MCP server (R-17, ADR-016 bước 1). Bản mới nhất là bản trong catalog (registry đồng bộ giữ bản <c>isLatest</c>).
/// Cùng cách cài (<c>registryType</c> + <c>identifier</c>) với bản đang dùng; mất cách đó ở bản mới thì báo, không tự đổi cách cài.
/// Áp (<see cref="ApplyAsync"/>): ghi lại mọi client đã nối vào dòng này (mọi nơi đang dùng chung bản này) rồi ghi bản mới vào
/// <c>.toolbox/lock.json</c> và <c>project.toml</c> của các dự án đang nối mục này. Đổi riêng một nơi: <see cref="MovePlaceAsync"/> (ADR-016 D2).
/// </summary>
public static class Updates
{
    /// <summary>Bản mới nhất trong catalog nếu mới hơn bản đã cài; null nếu không có.</summary>
    public static string? LatestFor(SqliteConnection conn, InstalledItem item)
    {
        if (item.Kind != "mcp" || item.Version is null) return null;
        var latest = McpSetup.FindServer(conn, item.Name) is { } s && s.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return VersionOrder.IsNewer(latest, item.Version) ? latest : null;
    }

    /// <summary>Kế hoạch lên bản <paramref name="server"/> (mặc định bản catalog): khác biệt, biến mới còn thiếu.</summary>
    public static UpdateInfo Plan(SqliteConnection conn, InstalledItem item, JsonElement? server = null, Func<string, string?>? env = null)
    {
        var target = server ?? McpSetup.FindServer(conn, item.Name);
        if (target is not { } srv) return new UpdateInfo(item, item.Version, null, [], null, [], "Không còn trong catalog.");
        if (item.MetaJson is null) return new UpdateInfo(item, item.Version, null, [], null, [], "Mục này không do Toolbox cài.");
        var meta = McpInstallMeta.FromJson(item.MetaJson);
        var option = RunSpecBuilder.Options(srv).FirstOrDefault(o => o.RegistryType == meta.RegistryType &&
            (meta.Identifier is null || McpSetup.Identifier(srv, o) == meta.Identifier));
        var to = srv.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (option is null)
            return new UpdateInfo(item, item.Version, to, [], null, [], $"Bản {to} không còn cách cài {meta.RegistryType}{(meta.Identifier is null ? "" : " " + meta.Identifier)}: gỡ rồi cài lại để chọn cách khác.");
        var (plan, err) = McpSetup.Prepare(item.Name, srv, option.Index);
        if (plan is null) return new UpdateInfo(item, item.Version, to, [], null, [], err!.Error);
        var changes = UpdateDiff.Compare(meta.AsResult(item.Version), plan.Plan);
        var known = new HashSet<string>(meta.Values.Keys, StringComparer.Ordinal);
        foreach (var i in meta.Inputs.Where(i => i.Password)) known.Add(i.Id); // bí mật đã lưu DPAPI
        var missing = plan.Plan.Inputs.Where(i => i.IsRequired && i.Default is null && !known.Contains(i.Id) && string.IsNullOrEmpty(env?.Invoke(i.Id)))
            .Select(i => i.Id).ToList();
        return new UpdateInfo(item, item.Version, to, changes, plan, missing, null);
    }

    /// <summary>Áp: ghi lại client, lock máy, rồi lock/project.toml của các dự án đang nối (để repo mang bản mới cho máy khác).</summary>
    public static async Task<UpdateApplied> ApplyAsync(SqliteConnection conn, Lifecycle lifecycle, UpdateInfo u,
        IReadOnlyDictionary<string, string>? values = null, CancellationToken ct = default)
    {
        if (u.Plan is not { } plan) throw new InvalidOperationException(u.Error ?? "Không có kế hoạch cập nhật.");
        var missing = await lifecycle.ApplyMcpUpdateAsync(u.Item.Id, plan.Plan, plan.Identifier, values, ct);
        if (missing.Count > 0) return new UpdateApplied(missing, []);
        var projects = new Connections(conn).List()
            .Where(r => r.InstalledId == u.Item.Id && r.Scope.Kind == ScopeKind.Project)
            .Select(r => r.Scope.ProjectDir!).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).ToList();
        foreach (var dir in projects) RecordVersion(dir, plan);
        return new UpdateApplied([], projects);
    }

    /// <summary>
    /// Đổi bản cho đúng một nơi (chọn bản ở thẻ, hoặc "Cài đủ" khi repo ghi bản khác): nơi khác đang dùng chung dòng cũ giữ nguyên bản cũ.
    /// Nơi là dự án thì ghi bản mới vào lock/<c>project.toml</c> của dự án đó.
    /// </summary>
    public static async Task<UpdateApplied> MovePlaceAsync(Lifecycle lifecycle, UpdateInfo u, ClientScope scope,
        IReadOnlyDictionary<string, string>? values = null, CancellationToken ct = default)
    {
        if (u.Plan is not { } plan) throw new InvalidOperationException(u.Error ?? "Không có kế hoạch đổi bản.");
        var (_, missing) = await lifecycle.MoveMcpPlaceAsync(u.Item.Id, scope, plan.Plan, plan.Identifier, values, ct);
        if (missing.Count > 0) return new UpdateApplied(missing, []);
        if (scope.ProjectDir is not { } dir) return new UpdateApplied([], []);
        RecordVersion(dir, plan);
        return new UpdateApplied([], [dir]);
    }

    /// <summary>Ghi bản mới vào lock dự án; <c>project.toml</c> chỉ đổi khi đã khai mục này với một bản (không thêm mục mới).</summary>
    public static void RecordVersion(string dir, SetupPlan plan)
    {
        var old = ProjectLock.Read(dir).FirstOrDefault(e => e.Kind == "mcp" && e.Name == plan.Name);
        if (old is not null)
            ProjectLock.Put(dir, old with { Version = plan.Plan.Version, Source = plan.Option.RegistryType, Identifier = plan.Identifier ?? old.Identifier,
                InstalledAt = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) });
        if (ProjectFile.Load(dir) is { } file && file.Mcp.FirstOrDefault(m => m.Name == plan.Name) is { Version: not null } m)
        {
            file.PutMcp(m with { Version = plan.Plan.Version });
            file.Save(dir);
        }
    }
}
