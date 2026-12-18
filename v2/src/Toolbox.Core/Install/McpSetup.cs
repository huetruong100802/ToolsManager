using System.Text.Json;
using Microsoft.Data.Sqlite;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Health;
using Toolbox.Core.Secrets;
using Toolbox.Core.Projects;

namespace Toolbox.Core.Install;

/// <summary>Kết quả ghi vào một client.</summary>
public sealed record ClientOutcome(string Client, bool Ok, string? Config, string? Note, string? Error, string? ManualStep);

/// <summary>Bản chuẩn bị cài một MCP server: cách chạy đã chọn, biến cần nhập, runtime còn thiếu (nếu có).</summary>
public sealed record SetupPlan(string Name, JsonElement Server, InstallOption Option, RunSpecResult Plan, string ClientName,
    string? Identifier, RuntimeInfo? MissingRuntime)
{
    public string Command => McpSetup.Display(Plan.Spec);
}

/// <summary>Kết quả "Cài &amp; Nối". <see cref="Code"/> khác null nghĩa là dừng trước khi ghi gì (trừ khi <see cref="InstalledId"/> &gt; 0).</summary>
public sealed record SetupResult(string Name, string? Code, string? Error, string? Fix, long InstalledId, string? ClientName,
    string? Version, string? RegistryType, string? Command, ClientScope Scope, IReadOnlyList<ClientOutcome> Clients,
    HealthResult? Health, IReadOnlyList<string> Notes)
{
    public bool Ok => Code is null && Clients.All(c => c.Ok) && Health is not { Ok: false };

    public static SetupResult Fail(string name, ClientScope scope, string code, string error, string? fix = null) =>
        new(name, code, error, fix, 0, null, null, null, null, scope, [], null, []);
}

/// <summary>
/// Luồng "Cài &amp; Nối" một MCP server (plan §4.5, J1), dùng chung cho CLI (T-215) và giao diện (T-302).
/// Thứ tự: kiểm runtime (R-12) → dựng cách chạy và gom giá trị (R-10, R-13) → ghi lock + bí mật (R-16, R-13)
/// → ghi vào từng client (R-20, R-21) → kiểm sức khoẻ (R-25, R-27). Chuyển từ <c>Toolbox.Cli.Commands.AddAsync</c>, không đổi hành vi.
/// </summary>
public sealed class McpSetup(SqliteConnection conn, IReadOnlyDictionary<string, IClientAdapter> adapters)
{
    public IReadOnlyDictionary<string, IClientAdapter> Adapters => adapters;

    /// <summary>Payload <c>server.json</c> của một server trong catalog (nguồn đầu tiên có nó).</summary>
    public static JsonElement? FindServer(SqliteConnection conn, string name)
    {
        var store = new CatalogStore(conn);
        foreach (var src in store.Sources())
            if (store.GetPayload(src.Id, CatalogKind.Mcp, name) is { } payload)
            {
                using var doc = JsonDocument.Parse(payload);
                return doc.RootElement.Clone();
            }
        return null;
    }

    /// <summary>Cách cài mặc định: cách đầu tiên được hỗ trợ, trừ <c>mcpb</c> (cài bằng luồng riêng).</summary>
    public static InstallOption? DefaultOption(IReadOnlyList<InstallOption> options) =>
        options.FirstOrDefault(o => o.Supported && o.RegistryType != "mcpb");

    /// <summary>Lý do không cài được khi không có cách nào được hỗ trợ.</summary>
    public static string UnsupportedReason(IReadOnlyList<InstallOption> options, InstallOption? chosen) =>
        chosen?.Reason ?? "Không có cách cài nào được hỗ trợ: " +
            string.Join(" ", options.Select(o => $"[{o.Index}] {o.RegistryType}: {o.Reason ?? (o.RegistryType == "mcpb" ? "gói .mcpb cài qua giao diện (P3)." : "")}"));

    /// <summary>Chuẩn bị: chọn cách cài, dựng bản mẫu, dò runtime. Trả <c>null</c> kèm lỗi khi không cài được.</summary>
    public static (SetupPlan? Plan, SetupResult? Error) Prepare(string name, JsonElement server, int? optionIndex = null)
    {
        var options = RunSpecBuilder.Options(server);
        var option = optionIndex is { } idx ? options.FirstOrDefault(o => o.Index == idx) : DefaultOption(options);
        if (option is null || !option.Supported || option.RegistryType == "mcpb")
            return (null, SetupResult.Fail(name, ClientScope.User, "unsupported", UnsupportedReason(options, option)));
        var clientName = ClientNames.FromRegistry(name);
        var plan = RunSpecBuilder.Build(server, option, clientName);
        RuntimeInfo? missing = null;
        if (RunSpecBuilder.RuntimeFor(option.RegistryType) is { } runtime && RuntimeProbe.Probe(runtime, readVersion: false) is { Found: false } info)
            missing = info;
        return (new SetupPlan(name, server, option, plan, clientName, Identifier(server, option), missing), null);
    }

    /// <summary>Client mặc định: client đã cài trên máy và hỗ trợ kiểu kết nối này.</summary>
    public IReadOnlyList<string> DefaultClients(SpecType type) =>
        adapters.Values.Where(x => x.Detect().Installed && x.Supports(type)).Select(x => x.Id).ToList();

    /// <summary>
    /// Cài và nối. <paramref name="values"/> là giá trị biến người dùng nhập (cả bí mật); bí mật chỉ đi vào client và DPAPI,
    /// không vào lock, không vào kết quả trả về.
    /// </summary>
    /// <para><paramref name="recordProject"/>: phạm vi dự án thì ghi <c>.toolbox/lock.json</c> và <c>project.toml</c>. "Cài đủ" (T-401) tắt
    /// để máy thứ hai không làm đổi file của repo.</para>
    public async Task<SetupResult> InstallAsync(SetupPlan p, IReadOnlyDictionary<string, string> values, IReadOnlyList<string> clients,
        ClientScope scope, bool check = true, CancellationToken ct = default, bool recordProject = true)
    {
        if (p.MissingRuntime is { } rt)
            return SetupResult.Fail(p.Name, scope, HealthCode.MissingRuntime, $"Chưa có {rt.Runtime} trên máy.", rt.InstallHint);

        // Mỗi nơi một bản (ADR-016 D1): chỉ chặn khi chính nơi này đã có tên này; nơi khác có rồi thì cài thêm một dòng cho nơi này.
        if (Places.At(conn, "mcp", p.Name, scope) is { } old)
            return SetupResult.Fail(p.Name, scope, "already-installed",
                $"{p.Name} đã cài cho {Places.Text(scope)} (phiên bản {old.Version}). Đổi bản ở thẻ, hoặc gỡ trước rồi cài lại.");
        values = WithValuesFromOtherPlaces(p, values);

        var (resolved, missing) = RunSpecBuilder.Resolve(p.Plan, values);
        if (resolved is null)
            return SetupResult.Fail(p.Name, scope, HealthCode.MissingEnv, $"Thiếu giá trị bắt buộc: {string.Join(", ", missing)}.",
                $"Nhập {string.Join(", ", missing)} rồi thử lại.");

        var store = new InstalledStore(conn);

        var id = store.Add("mcp", p.Name, p.Plan.Version, null, null, McpInstallMeta.From(p.Plan, p.Identifier, values).ToJson());
        var notes = new List<string>(p.Plan.Notices);
        if (SecretStore.IsSupported)
            foreach (var (k, v) in McpInstallMeta.SecretValues(p.Plan, values)) new SecretStore(conn).Set(id, k, v);
        else if (McpInstallMeta.SecretValues(p.Plan, values).Any())
            notes.Add("Máy này không có DPAPI (chỉ Windows): bí mật đã ghi vào client nhưng Toolbox không lưu, lần nối sau phải nhập lại.");

        var connections = new Connections(conn);
        var outcomes = new List<ClientOutcome>();
        foreach (var cid in clients) outcomes.Add(await ConnectOneAsync(connections, id, cid, scope, resolved, ct));
        if (scope.Kind == ScopeKind.Project && recordProject)
        {
            ProjectLock.Put(scope.ProjectDir!, new("mcp", p.Name, p.Option.RegistryType, p.Identifier, p.Plan.Version, null, DateTime.UtcNow.ToString("O")));
            RecordProject(scope.ProjectDir!, outcomes.Where(o => o.Ok).Select(o => o.Client), new ProjectMcp(p.Name, p.Plan.Version, InputNames(p.Plan)));
        }

        HealthResult? health = null;
        if (check)
            health = await HealthChecker.CheckAsync(resolved, p.Plan.Inputs.Where(i => i.IsRequired).Select(i => i.Id)
                .Where(i => resolved.Env.ContainsKey(i)), workingDirectory: scope.ProjectDir, ct: ct);
        if (health is not null) new HealthStore(conn).Record(id, health);

        return new SetupResult(p.Name, null, null, null, id, p.ClientName, p.Plan.Version, p.Option.RegistryType, p.Command, scope,
            outcomes, health, notes);
    }

    /// <summary>
    /// Giá trị chưa nhập lấy từ dòng cùng tên đã cài ở nơi khác (giá trị thường trong lock, bí mật từ DPAPI): cài thêm bản cho dự án
    /// không phải gõ lại token. Giá trị người dùng vừa nhập luôn thắng.
    /// </summary>
    private IReadOnlyDictionary<string, string> WithValuesFromOtherPlaces(SetupPlan p, IReadOnlyDictionary<string, string> values)
    {
        var sibling = new InstalledStore(conn).FindAll("mcp", p.Name).LastOrDefault(i => i.MetaJson is not null);
        if (sibling is null) return values;
        var meta = McpInstallMeta.FromJson(sibling.MetaJson!);
        var merged = new Dictionary<string, string>(meta.Values, StringComparer.Ordinal);
        if (SecretStore.IsSupported) foreach (var (k, v) in new SecretStore(conn).RevealAll(sibling.Id)) merged[k] = v;
        foreach (var (k, v) in values) merged[k] = v;
        return merged.Where(kv => p.Plan.Inputs.Any(i => i.Id == kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    /// <summary>Ghi một server đã cài vào một client; lỗi được gói thành <see cref="ClientOutcome"/>, không ném.</summary>
    public async Task<ClientOutcome> ConnectOneAsync(Connections connections, long id, string cid, ClientScope scope, ServerRunSpec spec, CancellationToken ct)
    {
        if (!adapters.TryGetValue(cid, out var adapter)) return new(cid, false, null, null, $"Không có client '{cid}'.", null);
        if (!adapter.Supports(spec.Type)) return new(cid, false, null, null, $"{adapter.DisplayName} không hỗ trợ kiểu {spec.Type}.", null);
        if (scope.Kind == ScopeKind.Project && !adapter.SupportsProject)
            return new(cid, false, null, null, $"{adapter.DisplayName} không có cấu hình theo dự án.", null);
        try
        {
            var note = await connections.ConnectAsync(id, adapter, scope, spec, ct);
            return new(cid, true, adapter.ConfigPath(scope), note, null, null);
        }
        catch (ClientUnavailableException e)
        {
            return new(cid, false, null, null, e.Message, e.ManualStep);
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or NotSupportedException or ArgumentException)
        {
            return new(cid, false, null, null, e.Message, null);
        }
    }

    /// <summary>Dựng lại cách chạy của một server đã cài: giá trị thường từ lock, bí mật từ DPAPI, còn thiếu thì hỏi <paramref name="env"/>.</summary>
    public (ServerRunSpec? Spec, IReadOnlyList<string> Missing) ResolveInstalled(InstalledItem item, Func<string, string?>? env = null)
    {
        var meta = McpInstallMeta.FromJson(item.MetaJson!);
        var values = new Dictionary<string, string>(meta.Values);
        if (SecretStore.IsSupported) foreach (var (k, v) in new SecretStore(conn).RevealAll(item.Id)) values[k] = v;
        if (env is not null)
            foreach (var i in meta.Inputs.Where(i => !values.ContainsKey(i.Id) && env(i.Id) is { Length: > 0 })) values[i.Id] = env(i.Id)!;
        return RunSpecBuilder.Resolve(meta.AsResult(item.Version), values);
    }

    /// <summary>
    /// Áp một bộ (R-30): nối mọi MCP server trong bộ vào các client đã chọn, toàn máy hoặc cho một dự án (ghi cả lock dự án).
    /// Mục không phải MCP được báo "chưa hỗ trợ", không bỏ qua im lặng.
    /// </summary>
    /// <para><paramref name="bundle"/>: tên bộ đang áp; phạm vi dự án thì ghi vào <c>bundles</c> của <c>project.toml</c> thay vì từng <c>[[mcp]]</c>.</para>
    public async Task<IReadOnlyList<(string Item, ClientOutcome Outcome)>> ApplyAsync(IEnumerable<InstalledItem> items, IReadOnlyList<string> clients,
        ClientScope scope, Func<string, string?>? env = null, CancellationToken ct = default, string? bundle = null, bool recordProject = true)
    {
        var okClients = new HashSet<string>(StringComparer.Ordinal);
        var mcps = new List<ProjectMcp>();
        var result = new List<(string, ClientOutcome)>();
        var connections = new Connections(conn);
        foreach (var item in items)
        {
            if (item.Kind != "mcp" || item.MetaJson is null)
            {
                result.Add((item.Name, new ClientOutcome("*", false, null, null, $"Áp bộ cho {item.Kind} chưa hỗ trợ (chỉ MCP server).", null)));
                continue;
            }
            var (spec, missing) = ResolveInstalled(item, env);
            if (spec is null)
            {
                result.Add((item.Name, new ClientOutcome("*", false, null, null, $"Thiếu giá trị: {string.Join(", ", missing)}.", null)));
                continue;
            }
            foreach (var c in clients)
            {
                var o = await ConnectOneAsync(connections, item.Id, c, scope, spec, ct);
                if (o.Ok) okClients.Add(c);
                result.Add((item.Name, o));
            }
            if (scope.Kind == ScopeKind.Project && recordProject)
            {
                var meta = McpInstallMeta.FromJson(item.MetaJson);
                ProjectLock.Put(scope.ProjectDir!, new("mcp", item.Name, meta.RegistryType, meta.Identifier, item.Version, null, DateTime.UtcNow.ToString("O")));
                if (bundle is null) mcps.Add(new ProjectMcp(item.Name, item.Version, meta.Inputs.Select(i => i.Id).ToList()));
            }
        }
        if (scope.Kind == ScopeKind.Project && recordProject && okClients.Count > 0)
        {
            var file = ProjectFile.LoadOrNew(scope.ProjectDir!);
            if (bundle is not null) file.AddBundle(bundle);
            foreach (var m in mcps) file.PutMcp(m);
            file.AddClients(okClients);
            file.Save(scope.ProjectDir!);
        }
        return result;
    }

    /// <summary>Kiểm sức khoẻ một server đã cài (R-27 kiểm thủ công).</summary>
    public async Task<HealthResult> CheckInstalledAsync(InstalledItem item, Func<string, string?>? env = null, CancellationToken ct = default)
    {
        var (spec, missing) = ResolveInstalled(item, env);
        var h = spec is null
            ? new HealthResult(false, 0, [], 0, 0, $"Thiếu giá trị: {string.Join(", ", missing)}.", HealthCode.MissingEnv, $"Đặt biến môi trường {string.Join(", ", missing)}.")
            : await HealthChecker.CheckAsync(spec, ct: ct);
        new HealthStore(conn).Record(item.Id, h);
        return h;
    }

    private static IReadOnlyList<string> InputNames(RunSpecResult plan) => plan.Inputs.Select(i => i.Id).ToList();

    private static void RecordProject(string dir, IEnumerable<string> clients, ProjectMcp mcp)
    {
        var file = ProjectFile.LoadOrNew(dir);
        file.PutMcp(mcp);
        file.AddClients(clients);
        file.Save(dir);
    }

    public static string? Identifier(JsonElement server, InstallOption o) =>
        o.IsRemote || !server.TryGetProperty("packages", out var p) || p.GetArrayLength() <= o.Index ? null
            : p[o.Index].TryGetProperty("identifier", out var id) ? id.GetString() : null;

    /// <summary>Lệnh hiển thị lấy từ bản mẫu: biến (kể cả bí mật) vẫn là <c>${input:ID}</c>, header/env chỉ hiện tên.</summary>
    public static string Display(ServerRunSpec s) => s.Type == SpecType.Stdio
        ? string.Join(' ', new[] { s.Command! }.Concat(s.Args.Select(x => x.Contains(' ') ? "\"" + x + "\"" : x)))
            + (s.Env.Count > 0 ? "  [env: " + string.Join(", ", s.Env.Keys.Order(StringComparer.Ordinal)) + "]" : "")
        : $"{s.Type} {s.Url}" + (s.Headers.Count > 0 ? "  [headers: " + string.Join(", ", s.Headers.Keys.Order(StringComparer.Ordinal)) + "]" : "");
}
