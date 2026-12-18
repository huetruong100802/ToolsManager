using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Toolbox.Core;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Data;
using Toolbox.Core.Health;
using Toolbox.Core.Install;
using Toolbox.Core.Secrets;

namespace Toolbox.Cli;

/// <summary>
/// Lệnh <c>search/show/add/remove/connect/check/status</c> (T-215, R-50). Đầu ra người đọc mặc định, <c>--json</c> cho agent.
/// Không bao giờ in giá trị bí mật: lệnh hiển thị là bản mẫu (<c>${input:ID}</c>), bí mật chỉ đọc từ biến môi trường cùng tên
/// hoặc hỏi ẩn khi có terminal, không nhận qua tham số dòng lệnh (lộ trong lịch sử shell, danh sách tiến trình).
/// </summary>
internal sealed class Commands(TextWriter stdout, TextWriter stderr, ToolboxPaths paths, Func<string, string?>? env = null,
    Func<string, string?>? prompt = null, IReadOnlyDictionary<string, IClientAdapter>? adapters = null, HttpClient? http = null)
{
    private readonly Func<string, string?> _env = env ?? Environment.GetEnvironmentVariable;
    private IReadOnlyDictionary<string, IClientAdapter> Adapters => adapters ?? ClientRegistry.All(paths);

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(paths.DataDir);
        return Schema.OpenAndMigrate(paths.Database);
    }

    // ---------------- search ----------------

    public async Task<int> SearchAsync(Args a)
    {
        using var conn = Open();
        var store = new CatalogStore(conn);
        if (a.Has("--sync") || store.Count(RegistrySync.OfficialSourceId) == 0)
        {
            if (!a.Json) await stderr.WriteLineAsync("Đang đồng bộ registry MCP chính thức…");
            using var client = http ?? RegistryClient.CreateHttpClient();
            var s = await RegistrySync.RunAsync(store, new RegistryClient(client));
            if (!a.Json) await stderr.WriteLineAsync($"Đã đồng bộ {s.Upserted} mục trong {s.Elapsed.TotalSeconds:0.0} giây.");
        }
        CatalogKind? kind = a.Value("--kind") is { } k ? CatalogStore.ParseKind(k) : null;
        var hits = store.Search(string.Join(' ', a.Positional), kind, int.TryParse(a.Value("--limit"), out var n) ? n : 20);
        if (a.Json)
        {
            await Write(SearchJson(hits));
            return 0;
        }
        if (hits.Count == 0) await stdout.WriteLineAsync("Không có kết quả.");
        foreach (var h in hits)
            await stdout.WriteLineAsync($"{CatalogStore.KindText(h.Kind),-6} {h.Name}  {h.Version}{(h.Deprecated ? "  (ngừng)" : "")}\n       {Short(h.Description ?? h.Title ?? "")}");
        return 0;
    }

    /// <summary>JSON của <c>search --json</c> (dùng chung với MCP <c>search</c>).</summary>
    internal static JsonArray SearchJson(IReadOnlyList<CatalogHit> hits) => new(hits.Select(h => (JsonNode)new JsonObject
    {
        ["kind"] = CatalogStore.KindText(h.Kind), ["name"] = h.Name, ["version"] = h.Version, ["title"] = h.Title,
        ["description"] = h.Description, ["source"] = h.SourceId, ["deprecated"] = h.Deprecated,
    }).ToArray());

    // ---------------- show ----------------

    public async Task<int> ShowAsync(Args a)
    {
        if (a.Positional.Count != 1) return await Usage("toolbox show <tên> [--json]");
        using var conn = Open();
        if (ShowJson(conn, a.Positional[0]) is not { } result) return await NotFound(a.Positional[0]);
        var plans = (JsonArray)result["options"]!;
        if (a.Json) { await Write(result); return 0; }
        await stdout.WriteLineAsync($"{result["name"]}  {result["version"]}\n{result["description"]}\n");
        if (plans.Count == 0) await stdout.WriteLineAsync("Mục này chưa có cách cài (server.json không có packages/remotes).");
        foreach (var p in plans.OfType<JsonObject>())
        {
            await stdout.WriteLineAsync($"[{p["index"]}] {p["registryType"]} · {p["transport"]}{((bool)p["supported"]! ? "" : " · " + p["reason"])}");
            if (p["command"] is { } c) await stdout.WriteLineAsync("    " + (string?)c);
            foreach (var i in (p["inputs"] as JsonArray ?? []).OfType<JsonObject>())
                await stdout.WriteLineAsync($"    biến {i["id"]}{((bool)i["required"]! ? " (bắt buộc)" : "")}{((bool)i["secret"]! ? " (bí mật)" : "")}: {i["description"]}");
            if (p["runtime"] is JsonObject rt && !(bool)rt["found"]!) await stdout.WriteLineAsync($"    thiếu {rt["name"]}: {rt["installHint"]}");
        }
        return 0;
    }

    /// <summary>JSON của <c>show --json</c>: các cách cài, lệnh mẫu (không có giá trị bí mật), biến cần nhập, runtime. Null nếu không có.</summary>
    internal static JsonObject? ShowJson(SqliteConnection conn, string name)
    {
        if (McpSetup.FindServer(conn, name) is not { } server) return null;
        var hit = new CatalogStore(conn).Find(name);
        var options = RunSpecBuilder.Options(server);
        var plans = new JsonArray();
        foreach (var o in options)
        {
            var p = new JsonObject { ["index"] = o.Index, ["registryType"] = o.RegistryType, ["transport"] = o.Transport, ["supported"] = o.Supported, ["reason"] = o.Reason };
            if (o.Supported && o.RegistryType != "mcpb")
            {
                var r = RunSpecBuilder.Build(server, o);
                p["command"] = Display(r.Spec);
                p["inputs"] = Inputs(r.Inputs);
                if (RunSpecBuilder.RuntimeFor(o.RegistryType) is { } rt)
                {
                    var info = RuntimeProbe.Probe(rt, readVersion: false);
                    p["runtime"] = new JsonObject { ["name"] = rt.ToString(), ["found"] = info.Found, ["installHint"] = info.Found ? null : info.InstallHint };
                }
                p["notices"] = new JsonArray(r.Notices.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
            }
            plans.Add((JsonNode)p);
        }
        var result = new JsonObject
        {
            // server.json thiếu trường (catalog riêng ghi sơ sài) thì lấy từ dòng catalog, không trả null.
            ["name"] = Str(server, "name") ?? hit?.Name ?? name, ["version"] = Str(server, "version") ?? hit?.Version,
            ["description"] = Str(server, "description") ?? hit?.Description ?? hit?.Title, ["options"] = plans,
        };
        return result;
    }

    // ---------------- add ----------------

    public async Task<int> AddAsync(Args a, CancellationToken ct = default)
    {
        if (a.Positional.Count != 1)
            return await Usage("toolbox add <tên> [--client a,b] [--project <thư mục>] [--option N] [--set K=V]… [--no-check] [--json]\n  Bí mật: đặt biến môi trường cùng tên (vd. BRAVE_API_KEY=… toolbox add …) hoặc nhập khi được hỏi.");
        var name = a.Positional[0];
        using var conn = Open();
        if (McpSetup.FindServer(conn, name) is not { } server) return await NotFound(name);
        var options = RunSpecBuilder.Options(server);
        var option = a.Value("--option") is { } idx ? options.FirstOrDefault(o => o.Index.ToString() == idx) : McpSetup.DefaultOption(options);
        if (option is null || !option.Supported || option.RegistryType == "mcpb")
            return await Fail(a, "unsupported", McpSetup.UnsupportedReason(options, option));
        var (prepared, _) = McpSetup.Prepare(name, server, option.Index);
        var p = prepared!;

        // 1. Kiểm runtime (R-12).
        if (p.MissingRuntime is { } missingRt)
            return await Fail(a, HealthCode.MissingRuntime, $"Chưa có {missingRt.Runtime} trên máy.", missingRt.InstallHint);

        // 2. Gom giá trị: --set (không nhận bí mật), biến môi trường cùng tên, hỏi ẩn.
        var plan = p.Plan;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in a.Values("--set"))
        {
            var eq = kv.IndexOf('=');
            if (eq <= 0) return await Usage("--set cần dạng KHOÁ=GIÁ_TRỊ");
            var key = kv[..eq];
            if (plan.Inputs.Any(i => i.Id == key && i.Password))
                return await Fail(a, "secret-on-command-line", $"{key} là bí mật: đặt biến môi trường {key} thay vì --set (tham số dòng lệnh lộ trong lịch sử shell).");
            values[key] = kv[(eq + 1)..];
        }
        foreach (var input in plan.Inputs.Where(i => !values.ContainsKey(i.Id)))
        {
            if (_env(input.Id) is { Length: > 0 } fromEnv) values[input.Id] = fromEnv;
            else if (input.IsRequired && input.Default is null && prompt?.Invoke($"{input.Id} ({input.Description})") is { Length: > 0 } typed) values[input.Id] = typed;
        }
        var (resolved, missing) = RunSpecBuilder.Resolve(plan, values);
        if (resolved is null)
            return await Fail(a, HealthCode.MissingEnv, $"Thiếu giá trị bắt buộc: {string.Join(", ", missing)}.",
                $"Đặt biến môi trường {string.Join(", ", missing)} rồi chạy lại.");
        // Mỗi nơi một bản (ADR-016 D1): chỉ chặn khi chính nơi này (máy hoặc --project) đã có tên này.
        var scope = a.Value("--project") is { } dir ? ClientScope.Project(dir) : ClientScope.User;
        if (Places.At(conn, "mcp", name, scope) is { } old)
            return await Fail(a, "already-installed", $"{name} đã cài cho {Places.Text(scope)} (phiên bản {old.Version}). Gỡ trước bằng: toolbox remove {name}");

        // 3–5. Ghi lock + bí mật, ghi vào client, kiểm sức khoẻ (Core.McpSetup, dùng chung với giao diện).
        var setup = new McpSetup(conn, Adapters);
        var chosen = a.Value("--client") is { } list ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : setup.DefaultClients(resolved.Type).ToArray();
        var r = await setup.InstallAsync(p, values, chosen, scope, !a.Has("--no-check"), ct);
        if (r.Code is not null) return await Fail(a, r.Code, r.Error!, r.Fix);

        var clientResults = new JsonArray(r.Clients.Select(c => (JsonNode)Client(c)).ToArray());
        var result = new JsonObject
        {
            ["name"] = name, ["clientName"] = r.ClientName, ["version"] = r.Version, ["registryType"] = r.RegistryType,
            ["command"] = r.Command, ["scope"] = scope.Text, ["project"] = scope.ProjectDir, ["clients"] = clientResults,
            ["health"] = r.Health is null ? null : Health(r.Health), ["notes"] = new JsonArray(r.Notes.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        };
        if (a.Json) await Write(result);
        else
        {
            await stdout.WriteLineAsync($"Đã cài {name} {r.Version} ({r.RegistryType}) → tên trong client: {r.ClientName}");
            await stdout.WriteLineAsync("  " + r.Command);
            foreach (var c in clientResults.OfType<JsonObject>()) await stdout.WriteLineAsync(ClientLine(c));
            if (chosen.Length == 0) await stdout.WriteLineAsync("  Không thấy client nào trên máy; dùng --client để chọn.");
            foreach (var nte in r.Notes) await stdout.WriteLineAsync("  Lưu ý: " + nte);
            if (r.Health is not null) await stdout.WriteLineAsync(HealthLine(r.Health));
        }
        return r.Ok ? 0 : 1;
    }

    private static JsonObject Client(ClientOutcome c) => c.Ok
        ? new JsonObject { ["client"] = c.Client, ["ok"] = true, ["config"] = c.Config, ["note"] = c.Note }
        : new JsonObject { ["client"] = c.Client, ["ok"] = false, ["error"] = c.Error, ["manualStep"] = c.ManualStep };

    // ---------------- connect ----------------

    public async Task<int> ConnectAsync(Args a, CancellationToken ct = default)
    {
        if (a.Positional.Count != 1 || a.Value("--client") is not { } list)
            return await Usage("toolbox connect <tên> --client a,b [--project <thư mục>] [--json]");
        using var conn = Open();
        var store = new InstalledStore(conn);
        var scope = a.Value("--project") is { } dir ? ClientScope.Project(dir) : ClientScope.User;
        // Mỗi nơi một bản (ADR-016 D2): nơi đó đã có dòng thì nối dòng đó, chưa có thì dòng đầu tiên (dùng chung).
        if ((Places.At(conn, "mcp", a.Positional[0], scope) ?? store.Find("mcp", a.Positional[0])) is not { } item) return await NotInstalled(a.Positional[0]);
        var setup = new McpSetup(conn, Adapters);
        var (spec, missing) = setup.ResolveInstalled(item, _env);
        if (spec is null) return await Fail(a, HealthCode.MissingEnv, $"Thiếu giá trị: {string.Join(", ", missing)}.", $"Đặt biến môi trường {string.Join(", ", missing)} rồi chạy lại.");
        var results = new JsonArray();
        foreach (var cid in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            results.Add((JsonNode)Client(await setup.ConnectOneAsync(new Connections(conn), item.Id, cid, scope, spec, ct)));
        if (a.Json) await Write(results);
        else foreach (var c in results.OfType<JsonObject>()) await stdout.WriteLineAsync(ClientLine(c));
        return results.OfType<JsonObject>().All(c => (bool)c["ok"]!) ? 0 : 1;
    }

    // ---------------- remove ----------------

    /// <summary>
    /// Gỡ theo nơi (ADR-016 D2): <c>--project</c> gỡ khỏi dự án đó, không cờ thì gỡ khỏi máy này; nơi khác dùng chung bản đó giữ nguyên.
    /// <c>--all</c> gỡ mọi bản của tên này ở mọi nơi. Tên chưa nối ở đâu thì gỡ luôn (không có nơi nào để chọn).
    /// </summary>
    public async Task<int> RemoveAsync(Args a, CancellationToken ct = default)
    {
        if (a.Positional.Count != 1) return await Usage("toolbox remove <tên> [--project <thư mục> | --all] [--json]");
        var name = a.Positional[0];
        using var conn = Open();
        var store = new InstalledStore(conn);
        var rows = store.List().Where(i => i.Name == name).ToList();
        if (rows.Count == 0) return await NotInstalled(name);
        var life = NewLifecycle(conn, store);
        var scope = a.Value("--project") is { } dir ? ClientScope.Project(Path.GetFullPath(dir)) : ClientScope.User;
        try
        {
            var notes = new List<string>();
            string what;
            if (a.Has("--all"))
            {
                foreach (var row in rows) notes.AddRange(await life.RemoveAsync(row.Id, ct));
                what = rows.Count == 1 ? $"Đã gỡ {name}." : $"Đã gỡ {rows.Count} bản của {name}.";
            }
            else if (Places.At(conn, rows[0].Kind, name, scope) is { } at)
            {
                notes.AddRange(await life.RemovePlaceAsync(at.Id, scope, ct));
                what = $"Đã gỡ {name} khỏi {Places.Text(scope)}.";
            }
            else if (a.Value("--project") is null && Places.Of(conn, rows[0].Kind, name).Count == 0)
            {
                foreach (var row in rows) notes.AddRange(await life.RemoveAsync(row.Id, ct));
                what = $"Đã gỡ {name}.";
            }
            else
            {
                var places = Places.Of(conn, rows[0].Kind, name).Select(p => p.Text).Distinct().ToList();
                return await Fail(a, "not-here", $"{name} không có ở {Places.Text(scope)}" + (places.Count > 0 ? $" (đang dùng ở {string.Join(", ", places)})." : "."),
                    "Thêm --project <thư mục> để gỡ khỏi một dự án, hoặc --all để gỡ mọi bản.");
            }
            if (a.Json) await Write(new JsonObject { ["name"] = name, ["removed"] = true, ["scope"] = a.Has("--all") ? "all" : scope.Text,
                ["project"] = a.Has("--all") ? null : scope.ProjectDir, ["notes"] = Strings(notes) });
            else
            {
                await stdout.WriteLineAsync(what);
                foreach (var n in notes) await stdout.WriteLineAsync("  " + n);
            }
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or ClientUnavailableException or IOException)
        {
            return await Fail(a, "remove-failed", "Chưa gỡ xong (chưa xoá gì sau bước lỗi): " + e.Message,
                (e as ClientUnavailableException)?.ManualStep);
        }
    }

    private Lifecycle NewLifecycle(SqliteConnection conn, InstalledStore? store = null) =>
        new(store ?? new InstalledStore(conn), new Connections(conn), SecretStore.IsSupported ? new SecretStore(conn) : null, Adapters, paths, new ClaudePluginClient());

    // ---------------- check ----------------

    /// <summary>Kiểm bản đang dùng ở một nơi (<c>--project</c> hoặc máy này); nơi đó chưa có thì bản đầu tiên như trước.</summary>
    public async Task<int> CheckInstalledAsync(Args a, CancellationToken ct = default)
    {
        using var conn = Open();
        var scope = a.Value("--project") is { } dir ? ClientScope.Project(Path.GetFullPath(dir)) : ClientScope.User;
        var store = new InstalledStore(conn);
        var item = Places.At(conn, "mcp", a.Positional[0], scope) ?? (a.Value("--project") is null ? store.Find("mcp", a.Positional[0]) : null);
        if (item is null) return await NotInstalled(a.Positional[0]);
        var health = await new McpSetup(conn, Adapters).CheckInstalledAsync(item, _env, ct);
        if (a.Json) await Write(Health(health));
        else await stdout.WriteLineAsync(HealthLine(health));
        return health.Ok ? 0 : 1;
    }

    // ---------------- outdated ----------------

    /// <summary>
    /// Mọi nơi dùng mọi MCP server cùng bản đang dùng, bản hợp khai báo và bản mới nhất (ADR-016 D5, như <c>pnpm outdated -r</c>, research §9).
    /// Thoát 1 khi có nơi cũ hơn (như pnpm). Chỉ hỏi registry danh sách bản cho tên mà dự án khai bằng khoảng; <c>--offline</c> thì không hỏi.
    /// </summary>
    public async Task<int> OutdatedAsync(Args a, CancellationToken ct = default)
    {
        using var conn = Open();
        var rows = VersionAdmin.Outdated(conn);
        if (!a.Has("--offline") && rows.Where(r => VersionSpec.Parse(r.Declared) is { IsRange: true }).Select(r => r.Name).Distinct().ToList() is { Count: > 0 } ranged)
        {
            var versions = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            using var own = http is null ? RegistryClient.CreateHttpClient() : null;
            var client = new RegistryClient(http ?? own!);
            foreach (var n in ranged)
            {
                try { versions[n] = (await client.ListVersionsAsync(n, ct)).Where(v => v.Status is not "deleted").Select(v => v.Version).ToList(); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
                {
                    if (!a.Json) await stderr.WriteLineAsync($"Không tải được danh sách bản của {n} ({e.Message}); cột \"hợp khai báo\" chỉ theo catalog.");
                }
            }
            rows = VersionAdmin.Outdated(conn, versions);
        }
        var outdated = rows.Where(r => r.IsOutdated).ToList();
        var shown = a.Has("--all-rows") ? rows : outdated;
        if (a.Json)
            await Write(new JsonArray(shown.Select(r => (JsonNode)new JsonObject
            {
                ["name"] = r.Name, ["place"] = r.Place, ["scope"] = r.Scope?.Text, ["project"] = r.Scope?.ProjectDir, ["current"] = r.Current,
                ["wanted"] = r.Wanted, ["latest"] = r.Latest, ["declared"] = r.Declared, ["outdated"] = r.IsOutdated,
            }).ToArray()));
        else if (shown.Count == 0) await stdout.WriteLineAsync(rows.Count == 0 ? "Chưa cài MCP server nào." : "Mọi nơi đều đang dùng bản mới nhất.");
        else
        {
            await stdout.WriteLineAsync($"{"Tên",-32} {"Nơi",-24} {"Đang dùng",-10} {"Hợp khai báo",-12} {"Mới nhất",-10}");
            foreach (var r in shown)
                await stdout.WriteLineAsync($"{Short(r.Name, 32),-32} {Short(r.Place, 24),-24} {r.Current,-10} {r.Wanted + (r.Declared is { } d && d != r.Current ? $" ({d})" : ""),-12} {r.Latest,-10}");
            await stdout.WriteLineAsync("Cập nhật: toolbox update <tên> [--project <thư mục> | --all] [--latest]");
        }
        return outdated.Count > 0 ? 1 : 0;
    }

    // ---------------- update ----------------

    /// <summary>
    /// Cập nhật theo phạm vi (ADR-016 D6): mặc định chỉ máy này, <c>--project</c> chỉ dự án đó (khai khoảng thì bản cao nhất hợp khoảng, ghim
    /// đúng bản thì cần <c>--latest</c>), <c>--all</c> mọi nơi lên bản mới nhất. Nơi khác dùng chung bản cũ giữ nguyên trừ khi <c>--all</c>.
    /// Biến mới bản sau cần: đặt biến môi trường cùng tên.
    /// </summary>
    public async Task<int> UpdateAsync(Args a, CancellationToken ct = default)
    {
        if (a.Positional.Count != 1) return await Usage("toolbox update <tên> [--project <thư mục> | --all] [--latest] [--json]");
        var name = a.Positional[0];
        using var conn = Open();
        var store = new InstalledStore(conn);
        if (store.FindAll("mcp", name).Count == 0) return await NotInstalled(name);
        var life = NewLifecycle(conn, store);
        try
        {
            if (a.Has("--all"))
            {
                var (problems, projects, updated) = await VersionAdmin.UpdateEverywhereAsync(conn, life, name, null, _env, ct);
                if (a.Json) await Write(new JsonObject { ["name"] = name, ["updated"] = updated, ["projects"] = Strings(projects), ["problems"] = Strings(problems) });
                else
                {
                    await stdout.WriteLineAsync(updated == 0 && problems.Count == 0 ? $"{name} đã ở bản mới nhất mọi nơi." : $"Đã cập nhật {updated} bản của {name}.");
                    foreach (var p in projects.Distinct()) await stdout.WriteLineAsync("  Đã ghi bản mới vào lock của " + p);
                    foreach (var p in problems) await stderr.WriteLineAsync("  Chưa cập nhật: " + p);
                }
                return problems.Count == 0 ? 0 : 1;
            }
            var scope = a.Value("--project") is { } dir ? ClientScope.Project(Path.GetFullPath(dir)) : ClientScope.User;
            if (Places.At(conn, "mcp", name, scope) is not { } item)
                return await Fail(a, "not-here", $"{name} không có ở {Places.Text(scope)}.", "Xem nơi đang dùng: toolbox outdated --all-rows");
            using var own = http is null ? RegistryClient.CreateHttpClient() : null;
            var registry = new RegistryClient(http ?? own!);
            var (server, reason) = await VersionAdmin.TargetAsync(conn, item, scope, a.Has("--latest"), registry.ListVersionsAsync, ct);
            if (server is null) return await Fail(a, "no-target", reason!);
            var u = Updates.Plan(conn, item, server, _env);
            if (u.Error is not null) return await Fail(a, "update-failed", u.Error);
            if (u.To == item.Version)
            {
                if (a.Json) await Write(new JsonObject { ["name"] = name, ["from"] = item.Version, ["to"] = u.To, ["updated"] = false });
                else await stdout.WriteLineAsync($"{name} ở {Places.Text(scope)} đã là bản {item.Version}.");
                return 0;
            }
            if (u.MissingValues.Count > 0)
                return await Fail(a, HealthCode.MissingEnv, $"Bản {u.To} cần {string.Join(", ", u.MissingValues)}.", $"Đặt biến môi trường {string.Join(", ", u.MissingValues)} rồi chạy lại.");
            var values = u.Plan!.Plan.Inputs.Where(i => _env(i.Id) is { Length: > 0 }).ToDictionary(i => i.Id, i => _env(i.Id)!, StringComparer.Ordinal);
            var others = Places.SharingWith(conn, item, scope).Select(p => p.Text).Distinct().ToList();
            var applied = await Updates.MovePlaceAsync(life, u, scope, values, ct);
            if (applied.Missing.Count > 0) return await Fail(a, HealthCode.MissingEnv, $"Thiếu {string.Join(", ", applied.Missing)}.");
            if (a.Json)
                await Write(new JsonObject { ["name"] = name, ["from"] = item.Version, ["to"] = u.To, ["updated"] = true, ["scope"] = scope.Text,
                    ["project"] = scope.ProjectDir, ["changes"] = Strings(u.Changes), ["keptElsewhere"] = Strings(others) });
            else
            {
                await stdout.WriteLineAsync($"Đã đổi {name} ở {Places.Text(scope)}: {item.Version} → {u.To}.");
                foreach (var c in u.Changes) await stdout.WriteLineAsync("  " + c);
                if (others.Count > 0) await stdout.WriteLineAsync($"  {string.Join(", ", others)} vẫn dùng bản {item.Version}.");
            }
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or ClientUnavailableException or IOException)
        {
            return await Fail(a, "update-failed", "Chưa cập nhật xong: " + e.Message, (e as ClientUnavailableException)?.ManualStep);
        }
    }

    // ---------------- prune ----------------

    /// <summary>Gỡ các bản không còn nơi nào dùng (ADR-016 D9, như <c>pnpm store prune</c>); <c>--dry-run</c> chỉ liệt kê.</summary>
    public async Task<int> PruneAsync(Args a, CancellationToken ct = default)
    {
        using var conn = Open();
        try
        {
            var r = await VersionAdmin.PruneAsync(conn, NewLifecycle(conn), a.Has("--dry-run"), ct);
            if (a.Json)
                await Write(new JsonObject { ["dryRun"] = a.Has("--dry-run"), ["removed"] = new JsonArray(r.Removed.Select(i => (JsonNode)new JsonObject
                    { ["name"] = i.Name, ["version"] = i.Version }).ToArray()), ["notes"] = Strings(r.Notes) });
            else if (r.Removed.Count == 0) await stdout.WriteLineAsync("Không có bản nào thừa.");
            else
            {
                await stdout.WriteLineAsync(a.Has("--dry-run") ? "Sẽ gỡ:" : "Đã gỡ:");
                foreach (var i in r.Removed) await stdout.WriteLineAsync($"  {i.Name} {i.Version}");
                foreach (var n in r.Notes) await stdout.WriteLineAsync("  " + n);
            }
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or ClientUnavailableException or IOException)
        {
            return await Fail(a, "prune-failed", "Chưa dọn xong: " + e.Message);
        }
    }

    // ---------------- status ----------------

    public async Task<int> StatusAsync(Args a)
    {
        using var conn = Open();
        var items = new InstalledStore(conn).List();
        var drift = Connections.Check(new Connections(conn).List(), Adapters);
        var runtimes = RuntimeProbe.ProbeAll();
        if (a.Json)
        {
            await Write(StatusJson(paths, items, drift, runtimes, Adapters));
            return 0;
        }
        await stdout.WriteLineAsync($"Thư mục dữ liệu: {paths.DataDir}");
        await stdout.WriteLineAsync(items.Count == 0 ? "Chưa cài gì." : "Đã cài:");
        foreach (var i in items)
        {
            await stdout.WriteLineAsync($"  {i.Kind,-6} {i.Name}  {i.Version}");
            foreach (var d in drift.Where(d => d.Connection.InstalledId == i.Id))
                await stdout.WriteLineAsync($"         {d.Connection.Client} ({d.Connection.Scope.Text}{(d.Connection.Scope.ProjectDir is { } p ? " " + p : "")}): " +
                    d.State switch { DriftState.Khop => "khớp", DriftState.Mat => "mất (bị xoá khỏi cấu hình)", _ => "lệch (bị sửa tay)" });
        }
        await stdout.WriteLineAsync("Client: " + string.Join(", ", Adapters.Values.Select(c => c.DisplayName + (c.Detect().Installed ? " ✓" : " –"))));
        await stdout.WriteLineAsync("Runtime: " + string.Join(", ", runtimes.Select(r => $"{r.Runtime} {(r.Found ? r.Version ?? "✓" : "–")}")));
        return 0;
    }

    /// <summary>JSON của <c>status --json</c> (dùng chung với MCP <c>status</c>).</summary>
    internal static JsonObject StatusJson(ToolboxPaths paths, IReadOnlyList<InstalledItem> items, IReadOnlyList<DriftReport> drift,
        IReadOnlyList<RuntimeInfo> runtimes, IReadOnlyDictionary<string, IClientAdapter> adapters)
    {
        return new JsonObject
            {
                ["dataDir"] = paths.DataDir,
                ["installed"] = new JsonArray(items.Select(i => (JsonNode)new JsonObject
                {
                    ["kind"] = i.Kind, ["name"] = i.Name, ["version"] = i.Version, ["installedAt"] = i.InstalledAt,
                    ["connections"] = new JsonArray(drift.Where(d => d.Connection.InstalledId == i.Id).Select(d => (JsonNode)new JsonObject
                    {
                        ["client"] = d.Connection.Client, ["scope"] = d.Connection.Scope.Text, ["project"] = d.Connection.Scope.ProjectDir,
                        ["state"] = d.State switch { DriftState.Khop => "ok", DriftState.Mat => "missing", _ => "drifted" },
                    }).ToArray()),
                }).ToArray()),
                ["clients"] = new JsonArray(adapters.Values.Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["installed"] = c.Detect().Installed }).ToArray()),
                ["runtimes"] = new JsonArray(runtimes.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Runtime.ToString(), ["found"] = r.Found, ["version"] = r.Version, ["installHint"] = r.Found ? null : r.InstallHint }).ToArray()),
            };
    }

    // ---------------- tiện ích ----------------

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static string Display(ServerRunSpec s) => McpSetup.Display(s);

    private static JsonArray Inputs(IReadOnlyList<InputVariable> inputs) => new(inputs.Select(i => (JsonNode)new JsonObject
    {
        ["id"] = i.Id, ["description"] = i.Description, ["required"] = i.IsRequired, ["secret"] = i.Password,
        ["default"] = i.Password ? null : i.Default,
    }).ToArray());

    private static JsonObject Health(HealthResult h) => new()
    {
        ["ok"] = h.Ok, ["code"] = h.Code, ["toolCount"] = h.ToolCount,
        ["tools"] = new JsonArray(h.ToolNames.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ["startupMs"] = h.StartupMs, ["tokenEstimate"] = h.TokenEstimate, ["error"] = h.Error, ["fix"] = h.Fix,
    };

    private static string HealthLine(HealthResult h) => h.Ok
        ? $"Kiểm: chạy được · {h.ToolCount} tool · ~{h.TokenEstimate} token · khởi động {h.StartupMs} ms" + (h.Code != HealthCode.Ok ? $"\n  Cảnh báo [{h.Code}]: {h.Error}" : "")
        : $"Kiểm: lỗi [{h.Code}] sau {h.StartupMs} ms: {h.Error}" + (h.Fix is null ? "" : "\n  Cách sửa: " + h.Fix);

    private static string ClientLine(JsonObject c) => (bool)c["ok"]!
        ? $"  ✓ {c["client"]}: {c["config"]}" + (c["note"] is { } n ? $" ({n})" : "")
        : $"  ✗ {c["client"]}: {c["error"]}" + (c["manualStep"] is { } m ? $"\n    Tự làm: {m}" : "");

    private static string Short(string s, int max = 110) => s.Length > max ? s[..(max - 3)] + "…" : s;

    private static JsonArray Strings(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

    private async Task<int> Usage(string text) { await stderr.WriteLineAsync("Cách dùng: " + text); return 2; }

    private async Task<int> NotFound(string name)
    {
        await stderr.WriteLineAsync($"Không thấy '{name}' trong danh mục. Thử: toolbox search {name} --sync");
        return 3;
    }

    private async Task<int> NotInstalled(string name)
    {
        await stderr.WriteLineAsync($"'{name}' chưa cài. Xem: toolbox status");
        return 3;
    }

    private async Task<int> Fail(Args a, string code, string message, string? fix = null)
    {
        if (a.Json) await Write(new JsonObject { ["ok"] = false, ["code"] = code, ["error"] = message, ["fix"] = fix });
        else
        {
            await stderr.WriteLineAsync($"Lỗi [{code}]: {message}");
            if (fix is not null) await stderr.WriteLineAsync("Cách sửa: " + fix);
        }
        return 1;
    }

    private async Task Write(JsonNode node)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            node.WriteTo(w);
        await stdout.WriteLineAsync(Encoding.UTF8.GetString(ms.ToArray()));
    }
}

/// <summary>Tham số dòng lệnh: cờ <c>--x</c>, cờ có giá trị <c>--x v</c> (lặp được), còn lại là vị trí.</summary>
internal sealed class Args
{
    private static readonly HashSet<string> WithValue = ["--kind", "--limit", "--client", "--project", "--option", "--set", "--agent", "--reason", "--wait", "--tail", "--pin"];
    private readonly List<(string Key, string? Value)> _flags = [];
    public List<string> Positional { get; } = [];

    public Args(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.StartsWith("--", StringComparison.Ordinal) && a.Length > 2)
            {
                if (WithValue.Contains(a) && i + 1 < args.Count) _flags.Add((a, args[++i]));
                else _flags.Add((a, null));
            }
            else Positional.Add(a);
        }
    }

    public bool Json => Has("--json");
    public bool Has(string flag) => _flags.Any(f => f.Key == flag);
    public string? Value(string flag) => _flags.LastOrDefault(f => f.Key == flag).Value;
    public IEnumerable<string> Values(string flag) => _flags.Where(f => f.Key == flag && f.Value is not null).Select(f => f.Value!);
}
