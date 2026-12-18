using System.Text.Json.Nodes;
using Toolbox.Core.Clients;
using Toolbox.Core.Secrets;
using Toolbox.Core.Projects;

namespace Toolbox.Core.Install;

/// <summary>Thông tin cài skill lưu trong <c>installed.run_spec_json</c>.</summary>
public sealed record SkillInstallMeta(IReadOnlyList<string> Dirs, IReadOnlyList<string> Clients, string? ProjectDir)
{
    public string ToJson() => SpecJson.Write(new JsonObject
    {
        ["dirs"] = new JsonArray(Dirs.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()),
        ["clients"] = new JsonArray(Clients.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()),
        ["project"] = ProjectDir,
    });

    public static SkillInstallMeta FromJson(string json)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        return new(o["dirs"]!.AsArray().Select(x => (string)x!).ToList(), o["clients"]!.AsArray().Select(x => (string)x!).ToList(), (string?)o["project"]);
    }
}

/// <summary>Thông tin cài plugin Claude Code.</summary>
public sealed record PluginInstallMeta(string PluginId, string? ProjectDir)
{
    public string ToJson() => SpecJson.Write(new JsonObject { ["plugin"] = PluginId, ["project"] = ProjectDir });
    public static PluginInstallMeta FromJson(string json)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        return new((string)o["plugin"]!, (string?)o["project"]);
    }
}

/// <summary>
/// Cập nhật (R-17) và gỡ (R-18). Gỡ: bỏ khỏi mọi client đã nối TRƯỚC, rồi mới xoá file Toolbox quản lý; thư mục skill bị sửa tay,
/// đường dẫn ngoài thư mục gói của Toolbox, và mục <c>managed = 0</c> thì không xoá.
/// </summary>
public sealed class Lifecycle(InstalledStore installed, Connections connections, SecretStore? secrets,
    IReadOnlyDictionary<string, IClientAdapter> adapters, ToolboxPaths paths, ClaudePluginClient? plugins = null)
{
    /// <summary>Giá trị đầy đủ để giải mẫu: giá trị thường trong lock + bí mật (nếu máy hỗ trợ) + giá trị người dùng vừa nhập.</summary>
    private Dictionary<string, string> Values(InstalledItem item, McpInstallMeta meta, IReadOnlyDictionary<string, string>? extra)
    {
        var values = new Dictionary<string, string>(meta.Values);
        if (secrets is not null && SecretStore.IsSupported) foreach (var (k, v) in secrets.RevealAll(item.Id)) values[k] = v;
        if (extra is not null) foreach (var (k, v) in extra) values[k] = v;
        return values;
    }

    /// <summary>
    /// Áp bản mới cho một MCP server đã cài: giải lại cách chạy, ghi lại vào mọi client đã nối, cập nhật lock.
    /// Thiếu biến bắt buộc mới thì không đổi gì và trả danh sách thiếu.
    /// </summary>
    public async Task<IReadOnlyList<string>> ApplyMcpUpdateAsync(long installedId, RunSpecResult next, string? identifier,
        IReadOnlyDictionary<string, string>? newValues = null, CancellationToken ct = default)
    {
        var item = installed.Get(installedId) ?? throw new InvalidOperationException($"Không có mục {installedId}.");
        var meta = McpInstallMeta.FromJson(item.MetaJson!);
        var values = Values(item, meta, newValues);
        var (_, missing) = RunSpecBuilder.Resolve(next, values);
        if (missing.Count > 0) return missing;

        if (secrets is not null && SecretStore.IsSupported)
            foreach (var (k, v) in McpInstallMeta.SecretValues(next, newValues ?? new Dictionary<string, string>()))
                secrets.Set(item.Id, k, v);
        foreach (var row in connections.List().Where(r => r.InstalledId == installedId))
        {
            var adapter = Adapter(row.Client);
            var (spec, _) = RunSpecBuilder.Resolve(next with { Spec = next.Spec with { Name = row.Name } }, values);
            await connections.ConnectAsync(installedId, adapter, row.Scope, spec!, ct);
        }
        installed.Update(installedId, next.Version, item.Hash, McpInstallMeta.From(next, identifier ?? meta.Identifier, values).ToJson());
        return [];
    }

    /// <summary>
    /// Đổi bản cho đúng một nơi (ADR-016 D1, D2, D7). Dòng chỉ dùng ở nơi này thì cập nhật tại chỗ như <see cref="ApplyMcpUpdateAsync"/>;
    /// dòng còn dùng ở nơi khác thì tách: dòng mới cùng giá trị biến (cả bí mật) mang bản <paramref name="next"/>, các client của nơi này
    /// được ghi lại và trỏ vào dòng mới, nơi khác giữ dòng cũ. Thiếu biến bắt buộc thì không đổi gì và trả danh sách thiếu.
    /// </summary>
    public async Task<(long Id, IReadOnlyList<string> Missing)> MoveMcpPlaceAsync(long installedId, ClientScope scope, RunSpecResult next, string? identifier,
        IReadOnlyDictionary<string, string>? newValues = null, CancellationToken ct = default)
    {
        var item = installed.Get(installedId) ?? throw new InvalidOperationException($"Không có mục {installedId}.");
        var rows = connections.List().Where(r => r.InstalledId == installedId).ToList();
        var here = rows.Where(r => Places.Same(r.Scope, scope)).ToList();
        if (here.Count == 0) throw new InvalidOperationException($"{item.Name} chưa dùng ở {Places.Text(scope)}.");
        var meta = McpInstallMeta.FromJson(item.MetaJson!);
        var values = Values(item, meta, newValues);

        // Đã có dòng khác đúng bản này, cùng cách cài và cùng giá trị biến: nối nơi này vào dùng chung (như kho chung của pnpm), không thêm dòng.
        var twin = installed.FindAll("mcp", item.Name).FirstOrDefault(o => o.Id != installedId && o.Version == next.Version && o.MetaJson is not null
            && SameSetup(McpInstallMeta.FromJson(o.MetaJson), next, identifier ?? meta.Identifier) && SameValues(Values(o, McpInstallMeta.FromJson(o.MetaJson), null), values));
        if (twin is not null)
        {
            var tmeta = McpInstallMeta.FromJson(twin.MetaJson!);
            var tvalues = Values(twin, tmeta, null);
            foreach (var row in here)
            {
                var template = tmeta.AsResult(twin.Version);
                var (spec, _) = RunSpecBuilder.Resolve(template with { Spec = template.Spec with { Name = row.Name } }, tvalues);
                await connections.ConnectAsync(twin.Id, Adapter(row.Client), row.Scope, spec!, ct);
                connections.Forget(installedId, row.Client, row.Scope);
            }
            if (here.Count == rows.Count) installed.Delete(installedId); // dòng cũ không còn nơi nào dùng
            return (twin.Id, []);
        }
        if (here.Count == rows.Count) return (installedId, await ApplyMcpUpdateAsync(installedId, next, identifier, newValues, ct));

        var (_, missing) = RunSpecBuilder.Resolve(next, values);
        if (missing.Count > 0) return (installedId, missing);
        var id = installed.Add("mcp", item.Name, next.Version, item.Hash, null, McpInstallMeta.From(next, identifier ?? meta.Identifier, values).ToJson());
        if (secrets is not null && SecretStore.IsSupported)
            foreach (var (k, v) in McpInstallMeta.SecretValues(next, values)) secrets.Set(id, k, v);
        foreach (var row in here)
        {
            var (spec, _) = RunSpecBuilder.Resolve(next with { Spec = next.Spec with { Name = row.Name } }, values);
            await connections.ConnectAsync(id, Adapter(row.Client), row.Scope, spec!, ct);
            connections.Forget(installedId, row.Client, row.Scope);
        }
        return (id, []);
    }

    private static bool SameSetup(McpInstallMeta other, RunSpecResult next, string? identifier) =>
        other.RegistryType == next.Option.RegistryType && other.Identifier == identifier;

    private static bool SameValues(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    /// <summary>
    /// Gỡ một mục khỏi đúng một nơi (ADR-016 D2): bỏ khỏi client của nơi đó, bỏ khỏi lock/<c>project.toml</c> nếu là dự án. Dòng không còn
    /// nơi nào dùng thì gỡ hẳn như <see cref="RemoveAsync"/>; còn nơi khác thì giữ dòng (và file) cho nơi đó.
    /// </summary>
    public async Task<IReadOnlyList<string>> RemovePlaceAsync(long installedId, ClientScope scope, CancellationToken ct = default)
    {
        var item = installed.Get(installedId) ?? throw new InvalidOperationException($"Không có mục {installedId}.");
        var rows = connections.List().Where(r => r.InstalledId == installedId).ToList();
        var here = rows.Where(r => Places.Same(r.Scope, scope)).ToList();
        if (here.Count == rows.Count) return await RemoveAsync(installedId, ct);
        if (here.Count == 0) throw new InvalidOperationException($"{item.Name} {item.Version} không dùng ở {Places.Text(scope)}.");
        foreach (var row in here) await connections.DisconnectAsync(installedId, Adapter(row.Client), row.Scope, row.Name, ct);
        if (scope.ProjectDir is { } p)
        {
            ProjectLock.Remove(p, item.Kind, item.Name);
            if (item.Kind == "mcp" && ProjectFile.Load(p) is { } file && file.RemoveMcp(item.Name)) file.Save(p);
        }
        var others = rows.Where(r => !Places.Same(r.Scope, scope)).Select(r => Places.Text(r.Scope)).Distinct().ToList();
        return [$"Chỉ gỡ khỏi {Places.Text(scope)}; {string.Join(", ", others)} vẫn dùng bản {item.Version}."];
    }

    /// <summary>Gỡ một mục. Trả ghi chú (thứ không xoá và lý do).</summary>
    public async Task<IReadOnlyList<string>> RemoveAsync(long installedId, CancellationToken ct = default)
    {
        var item = installed.Get(installedId) ?? throw new InvalidOperationException($"Không có mục {installedId}.");
        var notes = new List<string>();

        // 1. Gỡ khỏi client trước; lỗi ở đây thì dừng, chưa xoá gì.
        var projects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in connections.List().Where(r => r.InstalledId == installedId))
        {
            await connections.DisconnectAsync(installedId, Adapter(row.Client), row.Scope, row.Name, ct);
            if (row.Scope.ProjectDir is { } p) projects.Add(p);
        }

        string? project = null;
        switch (item.Kind)
        {
            case "skill" when item.MetaJson is not null:
                var skill = SkillInstallMeta.FromJson(item.MetaJson);
                project = skill.ProjectDir;
                foreach (var dir in skill.Dirs)
                {
                    var state = SkillInstaller.State(dir, item.Hash);
                    if (state == SkillState.Modified) { notes.Add($"Giữ {dir}: đã bị sửa so với bản Toolbox cài."); continue; }
                    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                }
                if (project is not null && File.Exists(Path.Combine(project, SkillInstaller.LockFile)))
                    SkillInstaller.RemoveLockEntry(project, Path.GetFileName(skill.Dirs[0]));
                break;
            case "plugin" when item.MetaJson is not null:
                var plugin = PluginInstallMeta.FromJson(item.MetaJson);
                project = plugin.ProjectDir;
                var client = plugins ?? throw new InvalidOperationException("Thiếu client plugin Claude Code.");
                var r = await client.UninstallAsync(plugin.PluginId, project is null ? ClientScope.User : ClientScope.Project(project), ct);
                if (!r.Ok && r.FailureCode != "not_installed") throw new InvalidOperationException($"Gỡ plugin {plugin.PluginId}: {r.Message}");
                break;
        }

        if (item.InstallPath is { } path && Directory.Exists(path))
        {
            if (item.Managed && IsUnder(path, paths.Packages)) Directory.Delete(path, recursive: true);
            else notes.Add($"Giữ {path}: không nằm trong thư mục gói Toolbox quản lý.");
        }
        if (project is not null) projects.Add(project);
        foreach (var p in projects)
        {
            ProjectLock.Remove(p, item.Kind, item.Name);
            if (item.Kind == "mcp" && ProjectFile.Load(p) is { } file && file.RemoveMcp(item.Name)) file.Save(p);
        }
        installed.Delete(installedId); // bí mật và kết nối xoá theo (ON DELETE CASCADE)
        return notes;
    }

    private IClientAdapter Adapter(string id) =>
        adapters.TryGetValue(id, out var a) ? a : throw new InvalidOperationException($"Không có adapter cho client '{id}'.");

    internal static bool IsUnder(string path, string root)
    {
        var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return p.StartsWith(r, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && p != r;
    }
}
