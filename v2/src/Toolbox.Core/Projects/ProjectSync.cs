using System.Text.Json;
using Microsoft.Data.Sqlite;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Health;
using Toolbox.Core.Install;

namespace Toolbox.Core.Projects;

/// <summary>Trạng thái một mục của dự án so với máy này (R-32).</summary>
public enum NeedState
{
    /// <summary>Đã cài và đã nối vào mọi client của dự án.</summary>
    Ok,
    /// <summary>Chưa cài trên máy này; "Cài đủ" cài được.</summary>
    Install,
    /// <summary>Đã cài nhưng chưa nối vào một số client của dự án.</summary>
    Connect,
    /// <summary>Thiếu giá trị bắt buộc (biến môi trường, khoá API): phải nhập ở thẻ rồi mới cài.</summary>
    NeedsValues,
    /// <summary>Thiếu runtime (Node, uv, .NET, Docker).</summary>
    NeedsRuntime,
    /// <summary>Không cài được tự động (không có trong catalog, cách cài không hỗ trợ, nguồn skill không khôi phục được).</summary>
    Unavailable,
    /// <summary>Skill trong repo bị sửa so với <c>skills-lock.json</c>: không ghi đè.</summary>
    Modified,
    /// <summary>Đã cài nhưng khác bản repo ghi (ví dụ vừa <c>git pull</c> commit đổi bản). "Cài đủ" đổi sang bản của repo nếu không dùng chung.</summary>
    Version,
}

/// <summary>Một mục cần có của dự án. <see cref="Fix"/> là lệnh/bước gợi ý khi không tự cài được.</summary>
/// <para><see cref="SharedWith"/>: nơi khác cũng dùng bản đang cài (máy này, dự án khác); đổi bản ở đây đổi cả ở đó, nên "Cài đủ" không tự làm.</para>
public sealed record ProjectNeed(string Kind, string Name, string? Version, NeedState State, string Detail,
    IReadOnlyList<string> MissingClients, IReadOnlyList<string> MissingValues, string? Fix = null, IReadOnlyList<string>? SharedWith = null)
{
    public bool Shared => SharedWith is { Count: > 0 };
    /// <summary>"Cài đủ" tự làm được mục này.</summary>
    public bool AutoInstallable => State is NeedState.Install or NeedState.Connect || State == NeedState.Version && !Shared;
}

/// <summary>Kết quả so dự án với máy (R-32).</summary>
public sealed record ProjectStatus(string Dir, bool HasProjectFile, bool Trusted, IReadOnlyList<string> Clients,
    IReadOnlyList<ProjectNeed> Needs, IReadOnlyList<string> Notes)
{
    public int MissingCount => Needs.Count(n => n.State != NeedState.Ok);
    public bool Complete => MissingCount == 0;
}

/// <summary>Kết quả "Cài đủ" cho một mục.</summary>
public sealed record SyncOutcome(ProjectNeed Need, bool Ok, string Message);

/// <summary>
/// "Cài đủ cho dự án này" (R-32, J4). Mục cần có = lock dự án <c>.toolbox/lock.json</c> (bản đã giải, phiên bản chính xác) hợp với
/// <c>[[mcp]]</c> của <c>project.toml</c> và mục của các bộ có trên máy, cộng skill trong <c>skills-lock.json</c>.
/// Client đích = <c>clients</c> của <c>project.toml</c> mà máy này có và có cấu hình theo dự án; không khai thì dùng client đã cài.
/// Dự án chưa tin (R-33) thì chỉ liệt kê, không cài.
/// </summary>
/// <para><paramref name="fetchVersion"/>: lấy <c>server.json</c> của đúng một bản (registry <c>/versions/{v}</c>) khi lock ghim bản khác bản
/// trong catalog — "Cài đủ" như <c>pnpm install --frozen-lockfile</c>: cài đúng bản lock, không đổi file của repo. Null thì không tải được bản cũ.</para>
public sealed class ProjectSync(SqliteConnection conn, IReadOnlyDictionary<string, IClientAdapter> adapters, Func<string, string?> env,
    Func<string, string, CancellationToken, Task<JsonElement?>>? fetchVersion = null, ToolboxPaths? paths = null)
{
    public ProjectStatus Inspect(string projectDir)
    {
        var dir = Path.GetFullPath(projectDir);
        var notes = new List<string>();
        ProjectFile? file = null;
        try { file = ProjectFile.Load(dir); }
        catch (InvalidDataException e) { notes.Add(e.Message); }

        var clients = ProjectClients(file, notes);
        var needs = new List<ProjectNeed>();
        foreach (var (name, entry, tomlVersion) in McpItems(dir, file, notes))
            needs.Add(InspectMcp(dir, name, entry, tomlVersion, clients));
        foreach (var e in SafeSkillLock(dir, notes))
            needs.Add(InspectSkill(dir, e));
        if (file is not null)
            foreach (var s in file.Skills.Where(s => needs.All(n => n.Kind != "skill" || n.Name != SkillInstaller.SanitizeName(s.Name))))
                needs.Add(new ProjectNeed("skill", s.Name, null, NeedState.Unavailable,
                    $"Khai trong project.toml ({s.Source}) nhưng chưa có trong skills-lock.json.", [], [],
                    $"npx skills add {SkillSourceArg(s.Source)} --skill {s.Name}"));

        return new ProjectStatus(dir, file is not null, new ProjectStore(conn).IsTrusted(dir), clients, needs, notes);
    }

    /// <summary>Cài và nối mọi mục còn thiếu mà cài tự động được. Dự án chưa tin thì ném.</summary>
    public async Task<IReadOnlyList<SyncOutcome>> InstallAllAsync(string projectDir, bool check = true, IProgress<string>? log = null,
        CancellationToken ct = default)
    {
        var status = Inspect(projectDir);
        if (!status.Trusted)
            throw new InvalidOperationException("Dự án chưa được tin. Xem project.toml và lock rồi bấm \"Tin dự án này\" trước khi cài.");
        var scope = ClientScope.Project(status.Dir);
        var setup = new McpSetup(conn, adapters);
        var results = new List<SyncOutcome>();
        foreach (var need in status.Needs.Where(n => n.State != NeedState.Ok))
        {
            ct.ThrowIfCancellationRequested();
            log?.Report($"{need.Name}: {need.Detail}");
            SyncOutcome r;
            try
            {
                r = need switch
                {
                    { Kind: "mcp", State: NeedState.Install } => await InstallMcpAsync(setup, need, status.Clients, scope, check, ct),
                    { Kind: "mcp", State: NeedState.Connect } => await ConnectMcpAsync(setup, need, scope, ct),
                    { Kind: "mcp", State: NeedState.Version, Shared: false } => await ChangeVersionAsync(setup, need, scope, ct),
                    { Kind: "skill", State: NeedState.Install } => await RestoreSkillAsync(status.Dir, need, status.Clients, ct),
                    _ => new SyncOutcome(need, false, need.Detail + (need.Fix is null ? "" : $" Cách làm: {need.Fix}")),
                };
            }
            catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or NotSupportedException)
            {
                r = new SyncOutcome(need, false, e.Message);
            }
            log?.Report((r.Ok ? "Xong " : "Chưa xong ") + $"{need.Name}: {r.Message}");
            results.Add(r);
        }
        return results;
    }

    // ---------------- MCP ----------------

    private List<(string Name, ProjectLockEntry? Lock, string? TomlVersion)> McpItems(string dir, ProjectFile? file, List<string> notes)
    {
        var items = new List<(string, ProjectLockEntry?, string?)>();
        IReadOnlyList<ProjectLockEntry> locked = [];
        try { locked = ProjectLock.Read(dir); }
        catch (InvalidDataException e) { notes.Add(e.Message); }
        foreach (var e in locked.Where(e => e.Kind == "mcp")) items.Add((e.Name, e, null));
        foreach (var m in file?.Mcp ?? [])
        {
            var i = items.FindIndex(x => x.Item1 == m.Name);
            if (i >= 0) items[i] = (m.Name, items[i].Item2, m.Version);
            else items.Add((m.Name, null, m.Version));
        }
        var bundles = new BundleStore(conn).List();
        foreach (var b in file?.Bundles ?? [])
        {
            if (bundles.FirstOrDefault(x => x.Name == b) is not { } bundle)
            {
                notes.Add($"Bộ \"{b}\" không có trên máy này; các mục của bộ đã cài cho dự án nằm trong lock.json nên vẫn cài được.");
                continue;
            }
            var installed = new InstalledStore(conn);
            foreach (var id in bundle.Items)
                if (installed.Get(id) is { Kind: "mcp" } it && items.All(x => x.Item1 != it.Name)) items.Add((it.Name, null, it.Version));
        }
        return items;
    }

    private ProjectNeed InspectMcp(string dir, string name, ProjectLockEntry? locked, string? tomlVersion, IReadOnlyList<string> clients)
    {
        var version = locked?.Version ?? tomlVersion;
        if (new InstalledStore(conn).Find("mcp", name) is { } item)
        {
            var connected = new Connections(conn).List()
                .Where(r => r.InstalledId == item.Id && r.Scope.Kind == ScopeKind.Project && SamePath(r.Scope.ProjectDir!, dir))
                .Select(r => r.Client).ToHashSet(StringComparer.Ordinal);
            var missing = clients.Where(c => !connected.Contains(c)).ToList();
            if (version is not null && item.Version is not null && version != item.Version)
            {
                var shared = SharedWith(item.Id, dir);
                return new ProjectNeed("mcp", name, version, NeedState.Version,
                    $"Máy đang có bản {item.Version}, repo ghi {version}." + (shared.Count > 0
                        ? $" Bản {item.Version} dùng chung với {string.Join(", ", shared)}: đổi bản sẽ đổi cả ở đó (Toolbox giữ một bản mỗi công cụ trên máy)."
                        : ""), missing, [], null, shared);
            }
            var versionNote = "";
            return missing.Count == 0
                ? new ProjectNeed("mcp", name, version, NeedState.Ok, "Đã cài và đã nối." + versionNote, [], [])
                : new ProjectNeed("mcp", name, version, NeedState.Connect, $"Đã cài, chưa nối vào {string.Join(", ", missing.Select(Display))}." + versionNote, missing, []);
        }

        if (McpSetup.FindServer(conn, name) is not { } server)
            return new ProjectNeed("mcp", name, version, NeedState.Unavailable, "Không có trong catalog trên máy này.", clients, [],
                "Đồng bộ catalog, hoặc thêm nguồn catalog riêng chứa mục này ở Cài đặt.");

        var options = RunSpecBuilder.Options(server);
        var option = locked?.Source is { } rt ? options.FirstOrDefault(o => o.RegistryType == rt && (locked.Identifier is null || McpSetup.Identifier(server, o) == locked.Identifier)) : null;
        var (plan, error) = McpSetup.Prepare(name, server, option?.Index);
        if (plan is null)
            return new ProjectNeed("mcp", name, version, NeedState.Unavailable, error!.Error ?? "Không cài được.", clients, []);
        if (plan.MissingRuntime is { } runtime)
            return new ProjectNeed("mcp", name, version, NeedState.NeedsRuntime, $"Chưa có {runtime.Runtime} trên máy.", clients, [], runtime.InstallHint);

        var (_, missingValues) = RunSpecBuilder.Resolve(plan.Plan, Values(plan.Plan));
        var catalogNote = version is not null && plan.Plan.Version is not null && version != plan.Plan.Version
            ? fetchVersion is null ? $" Dự án ghi bản {version}, catalog có {plan.Plan.Version}: sẽ cài bản catalog."
              : $" Repo ghi bản {version} (catalog mới nhất {plan.Plan.Version}): Cài đủ tải đúng bản {version} từ registry." : "";
        return missingValues.Count > 0
            ? new ProjectNeed("mcp", name, version, NeedState.NeedsValues, $"Cần nhập {string.Join(", ", missingValues)}." + catalogNote, clients, missingValues,
                $"Đặt biến môi trường {string.Join(", ", missingValues)} rồi bấm Cài đủ, hoặc mở thẻ để nhập.")
            : new ProjectNeed("mcp", name, version, NeedState.Install, "Chưa cài trên máy này." + catalogNote, clients, []);
    }

    private async Task<SyncOutcome> InstallMcpAsync(McpSetup setup, ProjectNeed need, IReadOnlyList<string> clients, ClientScope scope,
        bool check, CancellationToken ct)
    {
        if (clients.Count == 0) return new SyncOutcome(need, false, "Không có client nào trên máy này nhận cấu hình theo dự án.");
        var locked = ProjectLock.Read(scope.ProjectDir!).FirstOrDefault(e => e.Kind == "mcp" && e.Name == need.Name);
        var (found, fetchError) = await ServerAtAsync(need.Name, need.Version, ct);
        if (found is not { } server) return new SyncOutcome(need, false, fetchError!);
        var option = locked?.Source is { } rt ? RunSpecBuilder.Options(server).FirstOrDefault(o => o.RegistryType == rt) : null;
        var (plan, error) = McpSetup.Prepare(need.Name, server, option?.Index);
        if (plan is null) return new SyncOutcome(need, false, error!.Error ?? "Không cài được.");
        var r = await setup.InstallAsync(plan, Values(plan.Plan), clients, scope, check, ct, recordProject: false);
        if (r.Code is not null) return new SyncOutcome(need, false, r.Error + (r.Fix is null ? "" : $" Cách sửa: {r.Fix}"));
        var failed = r.Clients.Where(c => !c.Ok).Select(c => $"{c.Client}: {c.Error}").ToList();
        var health = r.Health is { Ok: false } h ? $" Kiểm: {h.Error}" : r.Health is { } ok ? $" Chạy được, {ok.ToolCount} tool." : "";
        return new SyncOutcome(need, failed.Count == 0 && r.Health is not { Ok: false },
            $"Đã cài, nối {r.Clients.Count(c => c.Ok)}/{r.Clients.Count} client." + (failed.Count > 0 ? " Lỗi: " + string.Join("; ", failed) : "") + health);
    }

    private async Task<SyncOutcome> ConnectMcpAsync(McpSetup setup, ProjectNeed need, ClientScope scope, CancellationToken ct)
    {
        var item = new InstalledStore(conn).Find("mcp", need.Name)!;
        var outcomes = await setup.ApplyAsync([item], need.MissingClients, scope, env, ct, recordProject: false);
        var failed = outcomes.Where(o => !o.Outcome.Ok).Select(o => o.Outcome.Error).ToList();
        return new SyncOutcome(need, failed.Count == 0, failed.Count == 0
            ? $"Đã nối vào {string.Join(", ", need.MissingClients.Select(Display))}."
            : string.Join("; ", failed));
    }

    /// <summary>Nơi khác (máy này, dự án khác) cũng nối bản đang cài của mục.</summary>
    private List<string> SharedWith(long installedId, string dir) => new Connections(conn).List()
        .Where(r => r.InstalledId == installedId && !(r.Scope.Kind == ScopeKind.Project && SamePath(r.Scope.ProjectDir!, dir)))
        .Select(r => r.Scope.Kind == ScopeKind.User ? "máy này" : "dự án " + Path.GetFileName(r.Scope.ProjectDir!.TrimEnd('/', '\\')))
        .Distinct(StringComparer.Ordinal).ToList();

    /// <summary><c>server.json</c> đúng bản <paramref name="version"/>: bản trong catalog nếu trùng, không thì hỏi registry.</summary>
    private async Task<(JsonElement? Server, string? Error)> ServerAtAsync(string name, string? version, CancellationToken ct)
    {
        var catalog = McpSetup.FindServer(conn, name);
        var catalogVersion = catalog is { } c && c.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (version is null || catalogVersion == version) return catalog is null ? (null, "Không có trong catalog trên máy này.") : (catalog, null);
        if (fetchVersion is null) return catalog is null ? (null, "Không có trong catalog trên máy này.") : (catalog, null);
        try
        {
            return await fetchVersion(name, version, ct) is { } s
                ? (s, null)
                : (null, $"Registry không có bản {version} của {name}" + (catalogVersion is null ? "." : $" (catalog có {catalogVersion})."));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
        {
            return (null, $"Không tải được bản {version} từ registry ({e.Message}). Kiểm mạng rồi bấm Cài đủ lại.");
        }
    }

    /// <summary>Đổi bản đang cài sang bản repo ghi (lock), rồi nối client còn thiếu. Gọi từ "Cài đủ" (không dùng chung) hoặc nút "Đổi bản".</summary>
    private async Task<SyncOutcome> ChangeVersionAsync(McpSetup setup, ProjectNeed need, ClientScope scope, CancellationToken ct)
    {
        var item = new InstalledStore(conn).Find("mcp", need.Name)!;
        var (found, error) = await ServerAtAsync(need.Name, need.Version, ct);
        if (found is not { } server) return new SyncOutcome(need, false, error!);
        var u = Updates.Plan(conn, item, server, env);
        if (u.Error is not null) return new SyncOutcome(need, false, u.Error);
        if (u.To != need.Version) return new SyncOutcome(need, false, $"Không lấy được bản {need.Version} (catalog chỉ có {u.To}).");
        if (u.MissingValues.Count > 0) return new SyncOutcome(need, false, $"Bản {need.Version} cần nhập {string.Join(", ", u.MissingValues)}: mở thẻ để nhập.");
        var lifecycle = new Lifecycle(new InstalledStore(conn), new Connections(conn), Secrets.SecretStore.IsSupported ? new Secrets.SecretStore(conn) : null,
            adapters, paths ?? ToolboxPaths.Default());
        var applied = await Updates.ApplyAsync(conn, lifecycle, u, Values(u.Plan!.Plan), ct);
        if (applied.Missing.Count > 0) return new SyncOutcome(need, false, $"Thiếu giá trị: {string.Join(", ", applied.Missing)}.");
        var msg = $"Đã đổi {u.From} → {u.To}" + (need.Shared ? $" (cả ở {string.Join(", ", need.SharedWith!)})" : "") + ".";
        if (need.MissingClients.Count > 0)
        {
            var connect = await ConnectMcpAsync(setup, need, scope, ct);
            return new SyncOutcome(need, connect.Ok, msg + " " + connect.Message);
        }
        return new SyncOutcome(need, true, msg);
    }

    /// <summary>Nút "Đổi bản" ở một dòng (người dùng bấm, chấp nhận đổi cả nơi dùng chung). Dự án chưa tin thì ném.</summary>
    public async Task<SyncOutcome> ChangeVersionAsync(string projectDir, string name, CancellationToken ct = default)
    {
        var status = Inspect(projectDir);
        if (!status.Trusted) throw new InvalidOperationException("Dự án chưa được tin.");
        var need = status.Needs.FirstOrDefault(n => n.Kind == "mcp" && n.Name == name && n.State == NeedState.Version)
            ?? throw new InvalidOperationException($"{name} không khác bản với repo.");
        return await ChangeVersionAsync(new McpSetup(conn, adapters), need, ClientScope.Project(status.Dir), ct);
    }

    /// <summary>Giá trị biến lấy từ biến môi trường cùng tên (như CLI, R-50); bí mật không bao giờ đọc từ file của dự án.</summary>
    private Dictionary<string, string> Values(RunSpecResult plan)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var i in plan.Inputs)
            if (env(i.Id) is { Length: > 0 } v) values[i.Id] = v;
        return values;
    }

    // ---------------- Skill ----------------

    private IReadOnlyList<SkillInstaller.LockEntry> SafeSkillLock(string dir, List<string> notes)
    {
        try { return SkillInstaller.ReadLockEntries(dir); }
        catch (InvalidDataException e) { notes.Add(e.Message); return []; }
    }

    private static ProjectNeed InspectSkill(string dir, SkillInstaller.LockEntry e)
    {
        var path = Path.Combine(dir, SkillInstaller.CanonicalProjectDir, e.DirName);
        return SkillInstaller.State(path, e.Hash) switch
        {
            SkillState.Tracked => new ProjectNeed("skill", e.DirName, null, NeedState.Ok, "Có trong repo, khớp skills-lock.json.", [], []),
            SkillState.Modified => new ProjectNeed("skill", e.DirName, null, NeedState.Modified,
                "Có trong repo nhưng khác skills-lock.json (đã sửa tay hoặc chưa cập nhật lock). Toolbox không ghi đè.", [], []),
            _ when e.SourceType is "github" or "local" && e.Source is not null =>
                new ProjectNeed("skill", e.DirName, null, NeedState.Install, $"Thiếu {SkillInstaller.CanonicalProjectDir}/{e.DirName}; khôi phục từ {e.Source}.", [], []),
            _ => new ProjectNeed("skill", e.DirName, null, NeedState.Unavailable, $"Thiếu {SkillInstaller.CanonicalProjectDir}/{e.DirName}, nguồn {e.SourceType ?? "?"} không khôi phục tự động được.", [], [],
                "npx skills install"),
        };
    }

    /// <summary>
    /// Khôi phục skill thiếu theo <c>skills-lock.json</c>: nguồn <c>github</c> (<c>owner/repo</c>) clone nông repo rồi chép skill cùng tên;
    /// nguồn <c>local</c> chép từ đường dẫn (tương đối với dự án). Hash khác lock thì báo (nguồn đã đổi), lock được cập nhật như <c>npx skills</c>.
    /// </summary>
    private async Task<SyncOutcome> RestoreSkillAsync(string dir, ProjectNeed need, IReadOnlyList<string> clients, CancellationToken ct)
    {
        var entry = SkillInstaller.ReadLockEntries(dir).First(e => e.DirName == need.Name);
        var skillClients = clients.Where(SkillInstaller.Targets.ContainsKey).ToList();
        var scope = ClientScope.Project(dir);
        string? temp = null;
        try
        {
            string root;
            if (entry.SourceType == "local")
                root = Path.GetFullPath(Path.Combine(dir, entry.Source!));
            else
            {
                temp = Path.Combine(Path.GetTempPath(), "toolbox-skill-" + Guid.NewGuid().ToString("N")[..8]);
                await GitSkillSource.Git(Path.GetTempPath(), ct, "clone", "--depth", "1", "--quiet", "--no-tags", "--", $"https://github.com/{entry.Source}.git", temp);
                root = temp;
            }
            var found = SkillDiscovery.Find(root).FirstOrDefault(s => SkillInstaller.SanitizeName(s.Meta.Name) == entry.DirName);
            if (found is null) return new SyncOutcome(need, false, $"Không tìm thấy skill {entry.DirName} trong {entry.Source}.");
            var r = SkillInstaller.Install(Path.Combine(root, found.RelativePath), found.Meta.Name, skillClients, scope, entry.Source!, entry.SourceType!);
            return new SyncOutcome(need, true, r.Hash == entry.Hash
                ? $"Đã khôi phục vào {r.Dirs.Count} thư mục, hash khớp lock."
                : $"Đã khôi phục vào {r.Dirs.Count} thư mục, nhưng nguồn đã đổi so với lock (hash khác); xem diff skills-lock.json trước khi commit.");
        }
        finally
        {
            if (temp is not null && Directory.Exists(temp)) GitSkillSource.DeleteDir(temp);
        }
    }

    // ---------------- chung ----------------

    private IReadOnlyList<string> ProjectClients(ProjectFile? file, List<string> notes)
    {
        bool Usable(IClientAdapter a) => a.SupportsProject && a.Detect().Installed;
        if (file is null || file.Clients.Count == 0)
            return adapters.Values.Where(Usable).Select(a => a.Id).ToList();
        var list = new List<string>();
        foreach (var id in file.Clients)
        {
            if (!adapters.TryGetValue(id, out var a)) notes.Add($"Client \"{id}\" trong project.toml không được Toolbox hỗ trợ.");
            else if (!a.SupportsProject) notes.Add($"{a.DisplayName} không có cấu hình theo dự án; nối toàn máy ở Của tôi nếu cần.");
            else if (!a.Detect().Installed) notes.Add($"{a.DisplayName} chưa cài trên máy này; bỏ qua.");
            else list.Add(id);
        }
        return list;
    }

    private string Display(string client) => adapters.TryGetValue(client, out var a) ? a.DisplayName : client;

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string SkillSourceArg(string source) => source.StartsWith("github:", StringComparison.Ordinal) ? source["github:".Length..] : source;
}
