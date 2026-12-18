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
    /// <summary>Dự án đang dùng bản khác bản repo ghi (ví dụ vừa <c>git pull</c> commit đổi bản). "Cài đủ" chuyển riêng dự án này sang bản của repo.</summary>
    Version,
}

/// <summary>Một mục cần có của dự án. <see cref="Fix"/> là lệnh/bước gợi ý khi không tự cài được.</summary>
/// <para><see cref="SharedWith"/>: nơi khác cũng dùng dòng đang cài (máy này, dự án khác). Đổi bản cho dự án thì tách dự án sang dòng mới,
/// nơi khác giữ bản cũ (ADR-016 D2). <see cref="InstalledId"/>: dòng đã cài mà mục này nói tới (đang dùng ở dự án, hoặc dòng sẽ nối dùng chung).
/// <see cref="Wanted"/>: khoảng repo khai (<c>^2.1</c>, <c>latest</c>, ADR-016 D3) khi chưa biết bản cụ thể (<see cref="Version"/> null):
/// "Cài đủ" chọn bản cao nhất hợp khoảng từ registry.</para>
public sealed record ProjectNeed(string Kind, string Name, string? Version, NeedState State, string Detail,
    IReadOnlyList<string> MissingClients, IReadOnlyList<string> MissingValues, string? Fix = null, IReadOnlyList<string>? SharedWith = null,
    long? InstalledId = null, string? Wanted = null)
{
    public bool Shared => SharedWith is { Count: > 0 };
    /// <summary>"Cài đủ" tự làm được mục này.</summary>
    public bool AutoInstallable => State is NeedState.Install or NeedState.Connect or NeedState.Version;
}

/// <summary>Kết quả so dự án với máy (R-32).</summary>
public sealed record ProjectStatus(string Dir, bool HasProjectFile, bool Trusted, IReadOnlyList<string> Clients,
    IReadOnlyList<ProjectNeed> Needs, IReadOnlyList<string> Notes)
{
    public int MissingCount => Needs.Count(n => n.State != NeedState.Ok);
    public bool Complete => MissingCount == 0;
}

/// <summary>Kết quả kiểm cập nhật một skill của dự án (ADR-016 D10).</summary>
public sealed record SkillUpdate(string DirName, string? Source, SkillUpdateState State, string Detail);

public enum SkillUpdateState { UpToDate, HasUpdate, Modified, Unchecked }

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
/// <para><paramref name="listVersions"/>: mọi bản trên registry (<c>/versions</c>), để giải khoảng <c>^</c>/<c>~</c>/<c>latest</c> (ADR-016 D3) khi
/// lock không có hay không còn hợp khoảng. Null thì chỉ dùng bản trong catalog.</para>
public sealed class ProjectSync(SqliteConnection conn, IReadOnlyDictionary<string, IClientAdapter> adapters, Func<string, string?> env,
    Func<string, string, CancellationToken, Task<JsonElement?>>? fetchVersion = null, ToolboxPaths? paths = null,
    Func<string, CancellationToken, Task<IReadOnlyList<ServerVersion>>>? listVersions = null)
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
                    { Kind: "mcp", State: NeedState.Version } => await ChangeVersionAsync(setup, need, scope, ct),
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

    /// <summary>Bản mà bộ <paramref name="bundle"/> trên máy này ghim cho <paramref name="name"/> (ADR-016 D8); null nếu không có.</summary>
    private string? BundleVersion(string bundle, string name)
    {
        if (new BundleStore(conn).List().FirstOrDefault(b => b.Name == bundle) is not { } b) return null;
        var store = new InstalledStore(conn);
        return b.Items.Select(store.Get).FirstOrDefault(i => i is { Kind: "mcp" } && i.Name == name)?.Version;
    }

    private ProjectNeed InspectMcp(string dir, string name, ProjectLockEntry? locked, string? tomlVersion, IReadOnlyList<string> clients)
    {
        var scope = ClientScope.Project(dir);
        var places = Places.Of(conn, "mcp", name);
        var here = places.FirstOrDefault(p => Places.Same(p.Scope, scope));
        var catalogServer = McpSetup.FindServer(conn, name);
        var catalogVersion = catalogServer is { } cs && cs.TryGetProperty("version", out var cv) && cv.ValueKind == JsonValueKind.String ? cv.GetString() : null;

        // Bản cần có (ADR-016 D3, D8): bộ → bản bộ ghim; lock còn hợp khai báo → bản lock (như --frozen-lockfile); bản chính xác → bản đó;
        // khoảng → bản dự án đang dùng nếu hợp, không thì để "Cài đủ" hỏi registry (không có registry thì bản catalog nếu hợp).
        var spec = VersionSpec.Parse(tomlVersion);
        var specNote = "";
        if (spec?.BundleName is { } bundle)
        {
            var pinned = BundleVersion(bundle, name);
            specNote = pinned is null ? $" Repo khai theo bộ \"{bundle}\" nhưng bộ này không có trên máy (hoặc không có mục này): dùng bản trong lock." : $" Theo bộ \"{bundle}\".";
            spec = VersionSpec.Parse(pinned);
        }
        string? version;
        if (spec is null || spec.IsExact) version = locked?.Version ?? spec?.Text;
        else if (spec.Satisfies(locked?.Version)) version = locked!.Version;
        else if (spec.Satisfies(here?.Item.Version)) version = here!.Item.Version;
        // Có registry thì "Cài đủ" giải khoảng theo danh sách bản (catalog có thể cũ hơn registry); không có thì dùng bản catalog nếu hợp.
        else version = listVersions is null && spec.Satisfies(catalogVersion) ? catalogVersion : null;
        var wanted = version is null && spec is { IsRange: true } ? spec.Text : null;
        bool Fits(string? v) => version is not null ? v == version : wanted is null || spec!.Satisfies(v);
        var target = version ?? wanted;

        if (here is not null)
        {
            var item = here.Item;
            var missing = clients.Where(c => !here.Clients.Contains(c)).ToList();
            if (target is not null && item.Version is not null && !Fits(item.Version))
            {
                var shared = places.Where(p => p.Item.Id == item.Id && !Places.Same(p.Scope, scope)).Select(p => p.Text).ToList();
                return new ProjectNeed("mcp", name, version, NeedState.Version,
                    $"Dự án đang dùng bản {item.Version}, repo ghi {target}: Cài đủ chuyển riêng dự án này sang {(version ?? $"bản cao nhất hợp {wanted}")}" +
                    (shared.Count > 0 ? $", {string.Join(", ", shared)} vẫn giữ {item.Version}." : ".") + specNote, missing, [], null, shared, item.Id, wanted);
            }
            return missing.Count == 0
                ? new ProjectNeed("mcp", name, version, NeedState.Ok, "Đã cài và đã nối." + specNote, [], [], InstalledId: item.Id, Wanted: wanted)
                : new ProjectNeed("mcp", name, version, NeedState.Connect, $"Đã cài, chưa nối vào {string.Join(", ", missing.Select(Display))}.", missing, [], InstalledId: item.Id, Wanted: wanted);
        }
        // Nơi khác đã có đúng bản repo ghi (hoặc một bản hợp khoảng): nối dự án vào dùng chung dòng đó (không tải gì thêm).
        if (places.Where(p => Fits(p.Item.Version)).OrderByDescending(p => p.Item.Version, Comparer<string?>.Create(VersionOrder.Compare)).FirstOrDefault() is { } same)
            return new ProjectNeed("mcp", name, same.Item.Version, NeedState.Connect,
                $"Đã cài bản {same.Item.Version} ở {same.Text}; nối dự án vào dùng chung bản đó." + specNote, clients, [], InstalledId: same.Item.Id);
        var used = string.Join(", ", places.Select(p => $"{p.Text} dùng {p.Item.Version}"));
        var elsewhere = places.Count == 0 ? "" : $" {char.ToUpperInvariant(used[0])}{used[1..]}; dự án sẽ có bản riêng.";

        if (catalogServer is not { } server)
            return new ProjectNeed("mcp", name, version, NeedState.Unavailable, "Không có trong catalog trên máy này.", clients, [],
                "Đồng bộ catalog, hoặc thêm nguồn catalog riêng chứa mục này ở Cài đặt.");

        var options = RunSpecBuilder.Options(server);
        var option = locked?.Source is { } rt ? options.FirstOrDefault(o => o.RegistryType == rt && (locked.Identifier is null || McpSetup.Identifier(server, o) == locked.Identifier)) : null;
        var (plan, error) = McpSetup.Prepare(name, server, option?.Index);
        if (plan is null)
            return new ProjectNeed("mcp", name, version, NeedState.Unavailable, error!.Error ?? "Không cài được.", clients, []);
        if (plan.MissingRuntime is { } runtime)
            return new ProjectNeed("mcp", name, version, NeedState.NeedsRuntime, $"Chưa có {runtime.Runtime} trên máy.", clients, [], runtime.InstallHint);

        var known = Values(plan.Plan);
        foreach (var (k, v) in ValuesFromOtherPlaces(name)) known.TryAdd(k, v);
        var (_, missingValues) = RunSpecBuilder.Resolve(plan.Plan, known);
        var catalogNote = (wanted is not null
            ? listVersions is null ? $" Repo khai {wanted}, catalog có {plan.Plan.Version} không hợp: không giải được khi không có registry."
              : $" Repo khai {wanted}: Cài đủ chọn bản cao nhất hợp khoảng từ registry."
            : version is not null && plan.Plan.Version is not null && version != plan.Plan.Version
            ? fetchVersion is null ? $" Dự án ghi bản {version}, catalog có {plan.Plan.Version}: sẽ cài bản catalog."
              : $" Repo ghi bản {version} (catalog mới nhất {plan.Plan.Version}): Cài đủ tải đúng bản {version} từ registry." : "") + specNote;
        return missingValues.Count > 0
            ? new ProjectNeed("mcp", name, version, NeedState.NeedsValues, $"Cần nhập {string.Join(", ", missingValues)}." + elsewhere + catalogNote, clients, missingValues,
                $"Đặt biến môi trường {string.Join(", ", missingValues)} rồi bấm Cài đủ, hoặc mở thẻ để nhập.", Wanted: wanted)
            : new ProjectNeed("mcp", name, version, NeedState.Install, (places.Count == 0 ? "Chưa cài trên máy này." : "Chưa có cho dự án này.") + elsewhere + catalogNote, clients, [], Wanted: wanted);
    }

    private async Task<SyncOutcome> InstallMcpAsync(McpSetup setup, ProjectNeed need, IReadOnlyList<string> clients, ClientScope scope,
        bool check, CancellationToken ct)
    {
        if (clients.Count == 0) return new SyncOutcome(need, false, "Không có client nào trên máy này nhận cấu hình theo dự án.");
        var locked = ProjectLock.Read(scope.ProjectDir!).FirstOrDefault(e => e.Kind == "mcp" && e.Name == need.Name);
        var (found, fetchError) = await ServerForAsync(need, ct);
        if (found is not { } server) return new SyncOutcome(need, false, fetchError!);
        // Khoảng vừa giải ra một bản đã cài ở nơi khác: nối dùng chung thay vì cài thêm.
        if (need.Wanted is not null && VersionOf(server) is { } resolved
            && Places.Of(conn, "mcp", need.Name).FirstOrDefault(p => p.Item.Version == resolved) is { } same)
            return await ConnectMcpAsync(setup, need with { InstalledId = same.Item.Id, MissingClients = clients }, scope, ct);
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
        var item = new InstalledStore(conn).Get(need.InstalledId!.Value)!;
        var outcomes = await setup.ApplyAsync([item], need.MissingClients, scope, env, ct, recordProject: false);
        var failed = outcomes.Where(o => !o.Outcome.Ok).Select(o => o.Outcome.Error).ToList();
        return new SyncOutcome(need, failed.Count == 0, failed.Count == 0
            ? $"Đã nối vào {string.Join(", ", need.MissingClients.Select(Display))}."
            : string.Join("; ", failed));
    }

    private static string? VersionOf(JsonElement server) =>
        server.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary><c>server.json</c> cho mục cần có: đúng bản nếu đã biết, không thì bản cao nhất hợp khoảng <see cref="ProjectNeed.Wanted"/>.</summary>
    private async Task<(JsonElement? Server, string? Error)> ServerForAsync(ProjectNeed need, CancellationToken ct)
    {
        if (need.Version is not null || need.Wanted is null) return await ServerAtAsync(need.Name, need.Version, ct);
        var spec = VersionSpec.Parse(need.Wanted)!;
        var catalog = McpSetup.FindServer(conn, need.Name);
        if (listVersions is null)
            return catalog is { } c && spec.Satisfies(VersionOf(c)) ? (c, null) : (null, $"Không giải được {need.Wanted} cho {need.Name}: không có registry.");
        try
        {
            return VersionAdmin.Pick(spec, await listVersions(need.Name, ct)) is { } pick ? (pick.Server, null)
                : (null, $"Registry không có bản nào của {need.Name} hợp {need.Wanted}.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
        {
            return (null, $"Không tải được danh sách bản từ registry ({e.Message}). Kiểm mạng rồi bấm Cài đủ lại.");
        }
    }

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

    /// <summary>
    /// Chuyển riêng dự án này sang bản repo ghi (lock), rồi nối client còn thiếu. Dòng đang dùng chung với nơi khác thì tách dự án sang dòng
    /// mới (ADR-016 D2): máy này và dự án khác giữ bản cũ.
    /// </summary>
    private async Task<SyncOutcome> ChangeVersionAsync(McpSetup setup, ProjectNeed need, ClientScope scope, CancellationToken ct)
    {
        var item = new InstalledStore(conn).Get(need.InstalledId!.Value)!;
        var (found, error) = await ServerForAsync(need, ct);
        if (found is not { } server) return new SyncOutcome(need, false, error!);
        var u = Updates.Plan(conn, item, server, env);
        if (u.Error is not null) return new SyncOutcome(need, false, u.Error);
        if (need.Version is not null && u.To != need.Version) return new SyncOutcome(need, false, $"Không lấy được bản {need.Version} (catalog chỉ có {u.To}).");
        if (u.MissingValues.Count > 0) return new SyncOutcome(need, false, $"Bản {u.To} cần nhập {string.Join(", ", u.MissingValues)}: mở thẻ để nhập.");
        var lifecycle = new Lifecycle(new InstalledStore(conn), new Connections(conn), Secrets.SecretStore.IsSupported ? new Secrets.SecretStore(conn) : null,
            adapters, paths ?? ToolboxPaths.Default());
        // Cài đủ không ghi file của repo (như --frozen-lockfile): chỉ đổi dòng của nơi này, không gọi RecordVersion.
        var (_, missing) = await lifecycle.MoveMcpPlaceAsync(item.Id, scope, u.Plan!.Plan, u.Plan.Identifier, Values(u.Plan.Plan), ct);
        if (missing.Count > 0) return new SyncOutcome(need, false, $"Thiếu giá trị: {string.Join(", ", missing)}.");
        var msg = $"Dự án đổi {u.From} → {u.To}" + (need.Shared ? $"; {string.Join(", ", need.SharedWith!)} vẫn dùng {u.From}." : ".");
        if (need.MissingClients.Count > 0)
        {
            var connect = await ConnectMcpAsync(setup, need with { InstalledId = Places.At(conn, "mcp", need.Name, scope)!.Id }, scope, ct);
            return new SyncOutcome(need, connect.Ok, msg + " " + connect.Message);
        }
        return new SyncOutcome(need, true, msg);
    }

    /// <summary>Giá trị đã nhập ở dòng cùng tên nơi khác (giá trị thường + bí mật DPAPI): cài cho dự án không phải nhập lại (như <see cref="McpSetup"/>).</summary>
    private Dictionary<string, string> ValuesFromOtherPlaces(string name)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (new InstalledStore(conn).FindAll("mcp", name).LastOrDefault(i => i.MetaJson is not null) is not { } sibling) return values;
        foreach (var (k, v) in McpInstallMeta.FromJson(sibling.MetaJson!).Values) values[k] = v;
        if (Secrets.SecretStore.IsSupported) foreach (var (k, v) in new Secrets.SecretStore(conn).RevealAll(sibling.Id)) values[k] = v;
        return values;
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

    // ---------------- cập nhật skill (ADR-016 D10, như npx skills check/update) ----------------

    /// <summary>
    /// So từng skill trong <c>skills-lock.json</c> với nguồn hiện tại (như <c>npx skills check</c>, research §11): lấy nguồn (clone nông repo
    /// GitHub, hoặc đường dẫn cục bộ), tính hash của skill cùng tên rồi so với hash trong lock. Không sửa gì trên đĩa.
    /// </summary>
    public async Task<IReadOnlyList<SkillUpdate>> CheckSkillsAsync(string projectDir, CancellationToken ct = default)
    {
        var dir = Path.GetFullPath(projectDir);
        var result = new List<SkillUpdate>();
        foreach (var group in SkillInstaller.ReadLockEntries(dir).GroupBy(e => (e.SourceType, e.Source)))
        {
            if (group.Key.SourceType is not ("github" or "local") || group.Key.Source is null)
            {
                result.AddRange(group.Select(e => new SkillUpdate(e.DirName, e.Source, SkillUpdateState.Unchecked, $"Nguồn {e.SourceType ?? "?"} không kiểm tự động được.")));
                continue;
            }
            try
            {
                await WithSkillSourceAsync(dir, group.Key.SourceType!, group.Key.Source, root =>
                {
                    var found = SkillDiscovery.Find(root);
                    foreach (var e in group)
                    {
                        var installed = Path.Combine(dir, SkillInstaller.CanonicalProjectDir, e.DirName);
                        var local = SkillInstaller.State(installed, e.Hash);
                        var src = found.FirstOrDefault(s => SkillInstaller.SanitizeName(s.Meta.Name) == e.DirName);
                        result.Add(src is null
                            ? new SkillUpdate(e.DirName, e.Source, SkillUpdateState.Unchecked, $"Nguồn {e.Source} không còn skill {e.DirName}.")
                            : local == SkillState.Modified
                            ? new SkillUpdate(e.DirName, e.Source, SkillUpdateState.Modified, "Đã sửa tay so với skills-lock.json: không cập nhật để khỏi mất thay đổi.")
                            : SkillInstaller.ComputeHash(Path.Combine(root, src.RelativePath)) == e.Hash
                            ? new SkillUpdate(e.DirName, e.Source, SkillUpdateState.UpToDate, "Khớp nguồn.")
                            : new SkillUpdate(e.DirName, e.Source, SkillUpdateState.HasUpdate, $"Nguồn {e.Source} có bản mới (nội dung khác skills-lock.json)."));
                    }
                    return Task.CompletedTask;
                }, ct);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException)
            {
                result.AddRange(group.Select(e => new SkillUpdate(e.DirName, e.Source, SkillUpdateState.Unchecked, $"Không lấy được nguồn {e.Source}: {ex.Message}")));
            }
        }
        return result;
    }

    /// <summary>
    /// Cập nhật một skill theo nguồn (như <c>npx skills update</c>): chép bản mới vào mọi thư mục client của dự án và ghi hash mới vào
    /// <c>skills-lock.json</c> (file của repo: người dùng xem diff rồi commit). Skill đã sửa tay thì không ghi đè.
    /// </summary>
    public async Task<SyncOutcome> UpdateSkillAsync(string projectDir, string dirName, CancellationToken ct = default)
    {
        var dir = Path.GetFullPath(projectDir);
        var need = new ProjectNeed("skill", dirName, null, NeedState.Ok, "", [], []);
        var entry = SkillInstaller.ReadLockEntries(dir).FirstOrDefault(e => e.DirName == dirName);
        if (entry is null) return new SyncOutcome(need, false, $"{dirName} không có trong skills-lock.json.");
        if (SkillInstaller.State(Path.Combine(dir, SkillInstaller.CanonicalProjectDir, dirName), entry.Hash) == SkillState.Modified)
            return new SyncOutcome(need, false, "Đã sửa tay so với skills-lock.json: không ghi đè.");
        if (entry.SourceType is not ("github" or "local") || entry.Source is null)
            return new SyncOutcome(need, false, $"Nguồn {entry.SourceType ?? "?"} không cập nhật tự động được.");
        var clients = ProjectClients(ProjectFile.Load(dir), []).Where(SkillInstaller.Targets.ContainsKey).ToList();
        SyncOutcome? outcome = null;
        await WithSkillSourceAsync(dir, entry.SourceType, entry.Source, root =>
        {
            var found = SkillDiscovery.Find(root).FirstOrDefault(s => SkillInstaller.SanitizeName(s.Meta.Name) == dirName);
            if (found is null) { outcome = new SyncOutcome(need, false, $"Nguồn {entry.Source} không còn skill {dirName}."); return Task.CompletedTask; }
            var r = SkillInstaller.Install(Path.Combine(root, found.RelativePath), found.Meta.Name, clients, ClientScope.Project(dir), entry.Source, entry.SourceType);
            outcome = new SyncOutcome(need, true, r.Hash == entry.Hash ? "Đã là bản mới nhất." : $"Đã cập nhật {r.Dirs.Count} thư mục; xem diff skills-lock.json rồi commit.");
            return Task.CompletedTask;
        }, ct);
        return outcome!;
    }

    /// <summary>Chạy <paramref name="work"/> trên thư mục gốc của nguồn skill: <c>local</c> thì đường dẫn (tương đối với dự án), <c>github</c> thì clone nông tạm.</summary>
    private static async Task WithSkillSourceAsync(string dir, string sourceType, string source, Func<string, Task> work, CancellationToken ct)
    {
        if (sourceType == "local") { await work(Path.GetFullPath(Path.Combine(dir, source))); return; }
        var temp = Path.Combine(Path.GetTempPath(), "toolbox-skill-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await GitSkillSource.Git(Path.GetTempPath(), ct, "clone", "--depth", "1", "--quiet", "--no-tags", "--", $"https://github.com/{source}.git", temp);
            await work(temp);
        }
        finally
        {
            if (Directory.Exists(temp)) GitSkillSource.DeleteDir(temp);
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

    private static string SkillSourceArg(string source) => source.StartsWith("github:", StringComparison.Ordinal) ? source["github:".Length..] : source;
}
