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
            await Write(new JsonArray(hits.Select(h => (JsonNode)new JsonObject
            {
                ["kind"] = CatalogStore.KindText(h.Kind), ["name"] = h.Name, ["version"] = h.Version, ["title"] = h.Title,
                ["description"] = h.Description, ["source"] = h.SourceId, ["deprecated"] = h.Deprecated,
            }).ToArray()));
            return 0;
        }
        if (hits.Count == 0) await stdout.WriteLineAsync("Không có kết quả.");
        foreach (var h in hits)
            await stdout.WriteLineAsync($"{CatalogStore.KindText(h.Kind),-6} {h.Name}  {h.Version}{(h.Deprecated ? "  (ngừng)" : "")}\n       {Short(h.Description ?? h.Title ?? "")}");
        return 0;
    }

    // ---------------- show ----------------

    public async Task<int> ShowAsync(Args a)
    {
        if (a.Positional.Count != 1) return await Usage("toolbox show <tên> [--json]");
        using var conn = Open();
        if (Server(conn, a.Positional[0]) is not { } server) return await NotFound(a.Positional[0]);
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
            ["name"] = Str(server, "name"), ["version"] = Str(server, "version"), ["description"] = Str(server, "description"), ["options"] = plans,
        };
        if (a.Json) { await Write(result); return 0; }
        await stdout.WriteLineAsync($"{result["name"]}  {result["version"]}\n{result["description"]}\n");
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

    // ---------------- add ----------------

    public async Task<int> AddAsync(Args a, CancellationToken ct = default)
    {
        if (a.Positional.Count != 1)
            return await Usage("toolbox add <tên> [--client a,b] [--project <thư mục>] [--option N] [--set K=V]… [--no-check] [--json]\n  Bí mật: đặt biến môi trường cùng tên (vd. BRAVE_API_KEY=… toolbox add …) hoặc nhập khi được hỏi.");
        var name = a.Positional[0];
        using var conn = Open();
        if (Server(conn, name) is not { } server) return await NotFound(name);
        var options = RunSpecBuilder.Options(server);
        var option = a.Value("--option") is { } idx ? options.FirstOrDefault(o => o.Index.ToString() == idx)
            : options.FirstOrDefault(o => o.Supported && o.RegistryType != "mcpb");
        if (option is null || !option.Supported || option.RegistryType == "mcpb")
            return await Fail(a, "unsupported", option?.Reason ?? "Không có cách cài nào được hỗ trợ: " +
                string.Join(" ", options.Select(o => $"[{o.Index}] {o.RegistryType}: {o.Reason ?? (o.RegistryType == "mcpb" ? "gói .mcpb cài qua giao diện (P3)." : "")}")));

        // 1. Kiểm runtime (R-12).
        if (RunSpecBuilder.RuntimeFor(option.RegistryType) is { } runtime && RuntimeProbe.Probe(runtime, readVersion: false) is { Found: false } missingRt)
            return await Fail(a, HealthCode.MissingRuntime, $"Chưa có {runtime} trên máy.", missingRt.InstallHint);

        // 2. Dựng cách chạy, gom giá trị.
        var clientName = ClientNames.FromRegistry(name);
        var plan = RunSpecBuilder.Build(server, option, clientName);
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

        // 3. Ghi lock + bí mật.
        var store = new InstalledStore(conn);
        if (store.Find("mcp", name) is { } old)
            return await Fail(a, "already-installed", $"{name} đã cài (phiên bản {old.Version}). Gỡ trước bằng: toolbox remove {name}");
        var identifier = Identifier(server, option);
        var id = store.Add("mcp", name, plan.Version, null, null, McpInstallMeta.From(plan, identifier, values).ToJson());
        var notes = new List<string>(plan.Notices);
        if (SecretStore.IsSupported)
            foreach (var (k, v) in McpInstallMeta.SecretValues(plan, values)) new SecretStore(conn).Set(id, k, v);
        else if (McpInstallMeta.SecretValues(plan, values).Any())
            notes.Add("Máy này không có DPAPI (chỉ Windows): bí mật đã ghi vào client nhưng Toolbox không lưu, lần nối sau phải nhập lại.");

        // 4. Ghi vào client (R-20).
        var scope = a.Value("--project") is { } dir ? ClientScope.Project(dir) : ClientScope.User;
        var connections = new Connections(conn);
        var chosen = a.Value("--client") is { } list ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : Adapters.Values.Where(x => x.Detect().Installed && x.Supports(resolved.Type)).Select(x => x.Id).ToArray();
        var clientResults = new JsonArray();
        foreach (var cid in chosen)
            clientResults.Add((JsonNode)await ConnectOne(connections, id, cid, scope, resolved, ct));
        if (scope.Kind == ScopeKind.Project)
            ProjectLock.Put(scope.ProjectDir!, new("mcp", name, option.RegistryType, identifier, plan.Version, null, DateTime.UtcNow.ToString("O")));

        // 5. Kiểm sức khoẻ (R-25, R-27).
        HealthResult? health = null;
        if (!a.Has("--no-check"))
            health = await HealthChecker.CheckAsync(resolved, plan.Inputs.Where(i => i.IsRequired).Select(i => i.Id)
                .Where(i => resolved.Env.ContainsKey(i)), workingDirectory: scope.ProjectDir, ct: ct);

        var result = new JsonObject
        {
            ["name"] = name, ["clientName"] = clientName, ["version"] = plan.Version, ["registryType"] = option.RegistryType,
            ["command"] = Display(plan.Spec), ["scope"] = scope.Text, ["project"] = scope.ProjectDir, ["clients"] = clientResults,
            ["health"] = health is null ? null : Health(health), ["notes"] = new JsonArray(notes.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        };
        if (a.Json) await Write(result);
        else
        {
            await stdout.WriteLineAsync($"Đã cài {name} {plan.Version} ({option.RegistryType}) → tên trong client: {clientName}");
            await stdout.WriteLineAsync("  " + Display(plan.Spec));
            foreach (var c in clientResults.OfType<JsonObject>()) await stdout.WriteLineAsync(ClientLine(c));
            if (chosen.Length == 0) await stdout.WriteLineAsync("  Không thấy client nào trên máy; dùng --client để chọn.");
            foreach (var nte in notes) await stdout.WriteLineAsync("  Lưu ý: " + nte);
            if (health is not null) await stdout.WriteLineAsync(HealthLine(health));
        }
        return health is { Ok: false } || clientResults.OfType<JsonObject>().Any(c => !(bool)c["ok"]!) ? 1 : 0;
    }

    private async Task<JsonObject> ConnectOne(Connections connections, long id, string cid, ClientScope scope, ServerRunSpec spec, CancellationToken ct)
    {
        if (!Adapters.TryGetValue(cid, out var adapter)) return new JsonObject { ["client"] = cid, ["ok"] = false, ["error"] = $"Không có client '{cid}'." };
        if (!adapter.Supports(spec.Type))
            return new JsonObject { ["client"] = cid, ["ok"] = false, ["error"] = $"{adapter.DisplayName} không hỗ trợ kiểu {spec.Type}." };
        if (scope.Kind == ScopeKind.Project && !adapter.SupportsProject)
            return new JsonObject { ["client"] = cid, ["ok"] = false, ["error"] = $"{adapter.DisplayName} không có cấu hình theo dự án." };
        try
        {
            var note = await connections.ConnectAsync(id, adapter, scope, spec, ct);
            return new JsonObject { ["client"] = cid, ["ok"] = true, ["config"] = adapter.ConfigPath(scope), ["note"] = note };
        }
        catch (ClientUnavailableException e)
        {
            return new JsonObject { ["client"] = cid, ["ok"] = false, ["error"] = e.Message, ["manualStep"] = e.ManualStep };
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or NotSupportedException or ArgumentException)
        {
            return new JsonObject { ["client"] = cid, ["ok"] = false, ["error"] = e.Message };
        }
    }

    // ---------------- connect ----------------

    public async Task<int> ConnectAsync(Args a, CancellationToken ct = default)
    {
        if (a.Positional.Count != 1 || a.Value("--client") is not { } list)
            return await Usage("toolbox connect <tên> --client a,b [--project <thư mục>] [--json]");
        using var conn = Open();
        var store = new InstalledStore(conn);
        if (store.Find("mcp", a.Positional[0]) is not { } item) return await NotInstalled(a.Positional[0]);
        var meta = McpInstallMeta.FromJson(item.MetaJson!);
        var values = new Dictionary<string, string>(meta.Values);
        if (SecretStore.IsSupported) foreach (var (k, v) in new SecretStore(conn).RevealAll(item.Id)) values[k] = v;
        foreach (var i in meta.Inputs.Where(i => !values.ContainsKey(i.Id) && _env(i.Id) is { Length: > 0 })) values[i.Id] = _env(i.Id)!;
        var (spec, missing) = RunSpecBuilder.Resolve(meta.AsResult(item.Version), values);
        if (spec is null) return await Fail(a, HealthCode.MissingEnv, $"Thiếu giá trị: {string.Join(", ", missing)}.", $"Đặt biến môi trường {string.Join(", ", missing)} rồi chạy lại.");
        var scope = a.Value("--project") is { } dir ? ClientScope.Project(dir) : ClientScope.User;
        var results = new JsonArray();
        foreach (var cid in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            results.Add((JsonNode)await ConnectOne(new Connections(conn), item.Id, cid, scope, spec, ct));
        if (a.Json) await Write(results);
        else foreach (var c in results.OfType<JsonObject>()) await stdout.WriteLineAsync(ClientLine(c));
        return results.OfType<JsonObject>().All(c => (bool)c["ok"]!) ? 0 : 1;
    }

    // ---------------- remove ----------------

    public async Task<int> RemoveAsync(Args a, CancellationToken ct = default)
    {
        if (a.Positional.Count != 1) return await Usage("toolbox remove <tên> [--json]");
        using var conn = Open();
        var store = new InstalledStore(conn);
        if (store.List().FirstOrDefault(i => i.Name == a.Positional[0]) is not { } item) return await NotInstalled(a.Positional[0]);
        var life = new Lifecycle(store, new Connections(conn), SecretStore.IsSupported ? new SecretStore(conn) : null, Adapters, paths, new ClaudePluginClient());
        try
        {
            var notes = await life.RemoveAsync(item.Id, ct);
            if (a.Json) await Write(new JsonObject { ["name"] = item.Name, ["removed"] = true, ["notes"] = new JsonArray(notes.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()) });
            else
            {
                await stdout.WriteLineAsync($"Đã gỡ {item.Name}.");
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

    // ---------------- check ----------------

    public async Task<int> CheckInstalledAsync(Args a, CancellationToken ct = default)
    {
        using var conn = Open();
        if (new InstalledStore(conn).Find("mcp", a.Positional[0]) is not { } item) return await NotInstalled(a.Positional[0]);
        var meta = McpInstallMeta.FromJson(item.MetaJson!);
        var values = new Dictionary<string, string>(meta.Values);
        if (SecretStore.IsSupported) foreach (var (k, v) in new SecretStore(conn).RevealAll(item.Id)) values[k] = v;
        foreach (var i in meta.Inputs.Where(i => !values.ContainsKey(i.Id) && _env(i.Id) is { Length: > 0 })) values[i.Id] = _env(i.Id)!;
        var (spec, missing) = RunSpecBuilder.Resolve(meta.AsResult(item.Version), values);
        var health = spec is null
            ? new HealthResult(false, 0, [], 0, 0, $"Thiếu giá trị: {string.Join(", ", missing)}.", HealthCode.MissingEnv, $"Đặt biến môi trường {string.Join(", ", missing)}.")
            : await HealthChecker.CheckAsync(spec, ct: ct);
        if (a.Json) await Write(Health(health));
        else await stdout.WriteLineAsync(HealthLine(health));
        return health.Ok ? 0 : 1;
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
            await Write(new JsonObject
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
                ["clients"] = new JsonArray(Adapters.Values.Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["installed"] = c.Detect().Installed }).ToArray()),
                ["runtimes"] = new JsonArray(runtimes.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Runtime.ToString(), ["found"] = r.Found, ["version"] = r.Version, ["installHint"] = r.Found ? null : r.InstallHint }).ToArray()),
            });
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

    // ---------------- tiện ích ----------------

    private static JsonElement? Server(SqliteConnection conn, string name)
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

    private static string? Identifier(JsonElement server, InstallOption o) =>
        o.IsRemote || !server.TryGetProperty("packages", out var p) || p.GetArrayLength() <= o.Index ? null
            : p[o.Index].TryGetProperty("identifier", out var id) ? id.GetString() : null;

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Lệnh hiển thị lấy từ bản mẫu: biến (kể cả bí mật) vẫn là <c>${input:ID}</c>, header/env chỉ hiện tên.</summary>
    internal static string Display(ServerRunSpec s) => s.Type == SpecType.Stdio
        ? string.Join(' ', new[] { s.Command! }.Concat(s.Args.Select(x => x.Contains(' ') ? "\"" + x + "\"" : x)))
            + (s.Env.Count > 0 ? "  [env: " + string.Join(", ", s.Env.Keys.Order(StringComparer.Ordinal)) + "]" : "")
        : $"{s.Type} {s.Url}" + (s.Headers.Count > 0 ? "  [headers: " + string.Join(", ", s.Headers.Keys.Order(StringComparer.Ordinal)) + "]" : "");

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

    private static string Short(string s) => s.Length > 110 ? s[..107] + "…" : s;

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
    private static readonly HashSet<string> WithValue = ["--kind", "--limit", "--client", "--project", "--option", "--set"];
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
