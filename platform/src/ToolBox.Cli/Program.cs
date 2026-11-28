// tbx: CLI cho Control Plane (plan §7). Không package ngoài. Env: TOOLBOX_API, TOOLBOX_KEY.
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

return await Tbx.RunAsync(args);

/// <summary>Lỗi người dùng/HTTP: in message ra stderr, exit 2.</summary>
sealed class CliException(string message) : Exception(message);

sealed class Opts
{
    public List<string> Pos { get; } = new();
    public Dictionary<string, string> Named { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> BoolFlags = new(StringComparer.OrdinalIgnoreCase) { "json", "wait", "help" };

    public static Opts Parse(IEnumerable<string> args)
    {
        var o = new Opts();
        using var it = args.GetEnumerator();
        while (it.MoveNext())
        {
            var a = it.Current;
            if (a.StartsWith("--", StringComparison.Ordinal) && a.Length > 2)
            {
                var name = a[2..];
                if (BoolFlags.Contains(name)) o.Flags.Add(name);
                else if (it.MoveNext()) o.Named[name] = it.Current;
                else throw new CliException($"option --{name} needs a value.");
            }
            else o.Pos.Add(a);
        }
        return o;
    }

    public bool Has(string flag) => Flags.Contains(flag);

    public int Int(string name, int fallback) =>
        Named.TryGetValue(name, out var v) ? (int.TryParse(v, out var n) ? n : throw new CliException($"--{name} must be an integer.")) : fallback;

    public string? Str(string name) => Named.GetValueOrDefault(name);
}

static class Tbx
{
    private static readonly string[] Terminal = { "Denied", "Expired", "Rejected", "Succeeded", "Failed", "TimedOut", "Cancelled", "ManualReview" };
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private const string Usage = """
        tbx - ToolBox Control Plane CLI   (env: TOOLBOX_API=http://127.0.0.1:7820, TOOLBOX_KEY)

          tbx me | health
          tbx token create [--ttl 15] [--uses 1]
          tbx enrollments [--status pending]
          tbx enrollment approve|reject <id>
          tbx workers | tbx worker show|revoke <id>
          tbx actions
          tbx run <workerId> <action>@<ver> [k=v ...] [--timeout s] [--key idem] [--wait]
          tbx exec list [--limit 20] | exec show|events|approve|deny|cancel <id>
          tbx audit [--limit 50]
          tbx wf validate|publish <file.json>
          tbx wf list | wf show <id> [--version n]
          tbx wf run <id> [k=v ...] [--version n] [--key idem] [--wait]
          tbx runs list [--state s] [--workflow id] [--limit 20] | runs show|cancel <runId>
        All commands accept --json (raw output). HTTP errors exit with code 2.
        wf run --wait exits 0 when the run Succeeded, 1 when Failed or Cancelled, 5 when it Needs attention.
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                Console.WriteLine(Usage);
                return args.Length == 0 ? 2 : 0;
            }
            var opts = Opts.Parse(args.Skip(1));
            using var http = Connect(args[0] != "health");
            return await DispatchAsync(http, args[0], opts);
        }
        catch (CliException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (HttpRequestException ex)
        {
            Console.Error.WriteLine($"cannot reach Control Plane: {ex.Message}");
            return 2;
        }
    }

    private static HttpClient Connect(bool needKey)
    {
        var api = Environment.GetEnvironmentVariable("TOOLBOX_API") ?? "http://127.0.0.1:7820";
        var http = new HttpClient { BaseAddress = new Uri(api.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        var key = Environment.GetEnvironmentVariable("TOOLBOX_KEY");
        if (!string.IsNullOrWhiteSpace(key)) http.DefaultRequestHeaders.Add("X-Api-Key", key);
        else if (needKey) throw new CliException("TOOLBOX_KEY is not set (see <DataDir>/dev-keys.txt).");
        return http;
    }

    private static async Task<int> DispatchAsync(HttpClient http, string cmd, Opts o)
    {
        switch (cmd)
        {
            case "me": return Show(o, await GetAsync(http, "api/v1/me"), n => $"{n["name"]} ({n["kind"]})");
            case "health": return Show(o, await GetAsync(http, "api/v1/health"), n => $"{n["status"]} v{n["version"]} pid {n["pid"]}");
            case "token":
                Need(o, 1, "tbx token create");
                if (o.Pos[0] != "create") throw new CliException("usage: tbx token create [--ttl 15] [--uses 1]");
                return Show(o, await SendAsync(http, HttpMethod.Post, "api/v1/enrollment-tokens",
                    new { ttlMinutes = o.Int("ttl", 15), maxUses = o.Int("uses", 1) }), n => $"{n["token"]}  (expires {Time(n["expiresAt"])})");
            case "enrollments":
                return Table(o, await GetAsync(http, "api/v1/enrollments" + (o.Str("status") is { } s ? $"?status={Uri.EscapeDataString(s)}" : "")),
                    "id", "status", "context", "hostname", "hostId", "workerId");
            case "enrollment":
                Need(o, 2, "tbx enrollment approve|reject <id>");
                if (o.Pos[0] is not ("approve" or "reject")) throw new CliException("usage: tbx enrollment approve|reject <id>");
                return Show(o, await SendAsync(http, HttpMethod.Post, $"api/v1/enrollments/{Id(o.Pos[1])}/{o.Pos[0]}"),
                    n => $"{n["id"]}: {n["status"]}");
            case "workers":
                return Table(o, await GetAsync(http, "api/v1/workers"), "id", "context", "online", "hostname", "workerVersion", "lastSeenAt");
            case "worker":
                Need(o, 2, "tbx worker show|revoke <id>");
                return o.Pos[0] switch
                {
                    "show" => Json(await GetAsync(http, $"api/v1/workers/{Id(o.Pos[1])}")),
                    "revoke" => Show(o, await SendAsync(http, HttpMethod.Post, $"api/v1/workers/{Id(o.Pos[1])}/revoke"), n => $"{n["id"]}: {n["status"]}"),
                    _ => throw new CliException("usage: tbx worker show|revoke <id>"),
                };
            case "actions":
                return Table(o, await GetAsync(http, "api/v1/actions"), "actionId", "version", "risk", "requiresApproval");
            case "run": return await RunAction(http, o);
            case "exec": return await Exec(http, o);
            case "wf": return await Workflow(http, o);
            case "runs": return await Runs(http, o);
            case "audit":
                return Table(o, await GetAsync(http, $"api/v1/audit?limit={o.Int("limit", 50)}"), "id", "at", "principal", "kind", "action", "target");
            default:
                throw new CliException($"unknown command '{cmd}'. Run 'tbx help'.");
        }
    }

    // ---------------------------------------------------------------- run / exec

    private static async Task<int> RunAction(HttpClient http, Opts o)
    {
        if (o.Pos.Count < 2) throw new CliException("usage: tbx run <workerId> <action>@<ver> [k=v ...] [--timeout s] [--key idem] [--wait]");
        var at = o.Pos[1].LastIndexOf('@');
        if (at <= 0 || !int.TryParse(o.Pos[1][(at + 1)..], out var version))
            throw new CliException("action must look like <actionId>@<version>, e.g. probe.exit@1");
        var values = new Dictionary<string, string>();
        foreach (var kv in o.Pos.Skip(2))
        {
            var eq = kv.IndexOf('=');
            if (eq <= 0) throw new CliException($"param '{kv}' must be k=v.");
            values[kv[..eq]] = kv[(eq + 1)..];
        }
        var body = new
        {
            workerId = Id(o.Pos[0]), actionId = o.Pos[1][..at], actionVersion = version, @params = values,
            idempotencyKey = o.Str("key"), timeoutSeconds = o.Named.ContainsKey("timeout") ? o.Int("timeout", 0) : (int?)null,
        };
        var created = await SendAsync(http, HttpMethod.Post, "api/v1/executions", body);
        var id = created!["id"]!.GetValue<string>();
        if (!o.Has("wait"))
            return Show(o, created, n => $"{n["id"]}  {n["state"]}");

        Console.Error.WriteLine($"execution {id} ({created["state"]})");
        return await WaitAsync(http, id);
    }

    /// <summary>Theo dõi events live đến state terminal; exit = exit code của process (không có thì 1).</summary>
    private static async Task<int> WaitAsync(HttpClient http, string id)
    {
        long after = 0;
        var announcedApproval = false;
        using var stdout = Console.OpenStandardOutput();
        using var stderr = Console.OpenStandardError();
        while (true)
        {
            var events = (await GetAsync(http, $"api/v1/executions/{id}/events?afterSeq={after}&limit=200"))!.AsArray();
            foreach (var ev in events)
            {
                after = Math.Max(after, ev!["seq"]!.GetValue<long>());
                var data = Convert.FromBase64String(ev["data"]!.GetValue<string>());
                switch (ev["kind"]!.GetValue<string>())
                {
                    case "STDOUT": stdout.Write(data); stdout.Flush(); break;
                    case "STDERR": stderr.Write(data); stderr.Flush(); break;
                }
            }
            if (events.Count == 200) continue;

            var e = (await GetAsync(http, $"api/v1/executions/{id}"))!;
            var state = e["state"]!.GetValue<string>();
            if (state == "AwaitingApproval" && !announcedApproval)
            {
                Console.Error.WriteLine("waiting for approval (tbx exec approve <id> as a Human principal)...");
                announcedApproval = true;
            }
            if (Terminal.Contains(state))
            {
                // Lấy nốt event cuối rồi mới kết thúc.
                var tail = (await GetAsync(http, $"api/v1/executions/{id}/events?afterSeq={after}&limit=200"))!.AsArray();
                if (tail.Count > 0) continue;
                Console.Error.WriteLine($"[{state}] {e["stateReason"]}");
                return e["exitCode"] is { } code && code.GetValueKind() == JsonValueKind.Number ? code.GetValue<int>() : 1;
            }
            await Task.Delay(300);
        }
    }

    private static async Task<int> Exec(HttpClient http, Opts o)
    {
        if (o.Pos.Count == 0) throw new CliException("usage: tbx exec list|show|events|approve|deny|cancel [<id>]");
        var sub = o.Pos[0];
        if (sub == "list")
            return Table(o, await GetAsync(http, $"api/v1/executions?limit={o.Int("limit", 20)}"),
                "id", "createdAt", "actionId", "workerId", "state", "exitCode");
        if (o.Pos.Count < 2) throw new CliException($"usage: tbx exec {sub} <id>");
        var id = Id(o.Pos[1]);
        switch (sub)
        {
            case "show":
                var e = (await GetAsync(http, $"api/v1/executions/{id}"))!;
                if (o.Has("json")) return Json(e);
                foreach (var (k, v) in e.AsObject().Where(p => p.Key is not ("stdoutTail" or "stderrTail")))
                    Console.WriteLine($"{k,-18} {Cell(k, v)}");
                Console.WriteLine("--- stdout (tail) ---");
                Console.WriteLine(e["stdoutTail"]);
                Console.WriteLine("--- stderr (tail) ---");
                Console.WriteLine(e["stderrTail"]);
                return 0;
            case "events":
                return Table(o, await GetAsync(http, $"api/v1/executions/{id}/events?limit=200"), "seq", "kind", "at", "data");
            case "approve" or "deny" or "cancel":
                return Show(o, await SendAsync(http, HttpMethod.Post, $"api/v1/executions/{id}/{sub}"), n => $"{n["id"]}: {n["state"]}");
            default:
                throw new CliException("usage: tbx exec list|show|events|approve|deny|cancel [<id>]");
        }
    }

    // ---------------------------------------------------------------- workflows (G3)

    private static readonly string[] RunTerminal = { "Succeeded", "Failed", "Cancelled", "NeedsAttention" };

    private static async Task<int> Workflow(HttpClient http, Opts o)
    {
        const string usage = "usage: tbx wf validate|publish <file.json> | wf list | wf show <id> [--version n] | wf run <id> [k=v ...] [--wait]";
        if (o.Pos.Count == 0) throw new CliException(usage);
        switch (o.Pos[0])
        {
            case "list":
                var list = await GetAsync(http, "api/v1/workflows");
                if (o.Has("json")) return Json(list);
                foreach (var w in list!.AsArray().Select(x => x!.AsObject())) w["lastRunState"] = w["lastRun"]?["state"]?.DeepClone();
                return Table(o, list, "id", "name", "latestVersion", "lastRunState", "createdBy");
            case "show":
                Need(o, 2, "tbx wf show <id> [--version n]");
                return Json(await GetAsync(http, o.Named.ContainsKey("version")
                    ? $"api/v1/workflows/{Id(o.Pos[1])}/versions/{o.Int("version", 1)}"
                    : $"api/v1/workflows/{Id(o.Pos[1])}"));
            case "validate":
            {
                Need(o, 2, "tbx wf validate <file.json>");
                var r = (await SendAsync(http, HttpMethod.Post, "api/v1/workflows/validate", raw: ReadFile(o.Pos[1])))!;
                if (o.Has("json")) { Json(r); return r["ok"]!.GetValue<bool>() ? 0 : 1; }
                var errors = r["errors"]!.AsArray();
                if (errors.Count == 0) { Console.WriteLine("ok"); return 0; }
                Console.WriteLine($"invalid: {errors.Count} problem(s)" + Problems(errors));
                return 1;
            }
            case "publish":
            {
                Need(o, 2, "tbx wf publish <file.json>");
                var json = ReadFile(o.Pos[1]);
                JsonNode? r;
                try
                {
                    r = await SendAsync(http, HttpMethod.Post, "api/v1/workflows", raw: json);
                }
                catch (CliException ex) when (ex.Message.StartsWith("HTTP 409", StringComparison.Ordinal)
                                              && JsonNode.Parse(json)?["metadata"]?["id"]?.GetValue<string>() is { } id)
                {
                    // Workflow đã có: publish thành version mới.
                    r = await SendAsync(http, HttpMethod.Post, $"api/v1/workflows/{Id(id)}/versions", raw: json);
                }
                return Show(o, r, n => $"{n["workflowId"]} v{n["version"]}  sha256 {n["sha256"]!.GetValue<string>()[..12]}");
            }
            case "run":
            {
                Need(o, 2, "tbx wf run <id> [k=v ...] [--version n] [--key idem] [--wait]");
                var inputs = new Dictionary<string, string>();
                foreach (var kv in o.Pos.Skip(2))
                {
                    var eq = kv.IndexOf('=');
                    if (eq <= 0) throw new CliException($"input '{kv}' must be k=v.");
                    inputs[kv[..eq]] = kv[(eq + 1)..];
                }
                var created = (await SendAsync(http, HttpMethod.Post, "api/v1/runs", new
                {
                    workflowId = o.Pos[1], version = o.Named.ContainsKey("version") ? o.Int("version", 1) : (int?)null,
                    inputs, idempotencyKey = o.Str("key"),
                }))!;
                if (!o.Has("wait")) return Show(o, created, n => $"{n["id"]}  {n["workflowId"]} v{n["workflowVersion"]}  {n["state"]}");
                Console.WriteLine($"run {created["id"]}  {created["workflowId"]} v{created["workflowVersion"]}");
                return await WaitRunAsync(http, created["id"]!.GetValue<string>());
            }
            default:
                throw new CliException(usage);
        }
    }

    private static async Task<int> Runs(HttpClient http, Opts o)
    {
        if (o.Pos.Count == 0) throw new CliException("usage: tbx runs list|show|cancel [<runId>]");
        if (o.Pos[0] == "list")
        {
            var q = $"api/v1/runs?limit={o.Int("limit", 20)}" +
                    (o.Str("state") is { } s ? $"&state={Uri.EscapeDataString(s)}" : "") +
                    (o.Str("workflow") is { } w ? $"&workflowId={Uri.EscapeDataString(w)}" : "");
            return Table(o, await GetAsync(http, q), "id", "createdAt", "workflowId", "workflowVersion", "state", "stepsDone", "stepCount");
        }
        Need(o, 2, $"tbx runs {o.Pos[0]} <runId>");
        var id = Id(o.Pos[1]);
        switch (o.Pos[0])
        {
            case "show":
                var run = (await GetAsync(http, $"api/v1/runs/{id}"))!;
                if (o.Has("json")) return Json(run);
                Console.WriteLine($"run {run["id"]}  {run["workflowId"]} v{run["workflowVersion"]}  {run["state"]}  by {run["requestedBy"]}");
                if (run["stateReason"] is { } why) Console.WriteLine($"  {why}");
                Console.WriteLine();
                var steps = new JsonArray(run["steps"]!.AsArray().Select(x =>
                {
                    var s = x!.AsObject();
                    var e = s["execution"] as JsonObject;
                    return (JsonNode)new JsonObject
                    {
                        ["step"] = s["id"]!.DeepClone(), ["action"] = s["action"]?.DeepClone(), ["state"] = s["state"]!.DeepClone(),
                        ["try"] = $"{s["attempt"]}/{s["maxAttempts"]}", ["worker"] = e?["workerId"]?.DeepClone(),
                        ["execution"] = e?["id"]?.DeepClone(), ["execState"] = e?["state"]?.DeepClone(), ["exitCode"] = e?["exitCode"]?.DeepClone(),
                    };
                }).ToArray());
                return Table(o, steps, "step", "action", "state", "try", "worker", "execState", "exitCode", "execution");
            case "cancel":
                return Show(o, await SendAsync(http, HttpMethod.Post, $"api/v1/runs/{id}/cancel"), n => $"{n["id"]}: {n["state"]}");
            default:
                throw new CliException("usage: tbx runs list|show|cancel [<runId>]");
        }
    }

    /// <summary>In mỗi lần một bước đổi trạng thái; exit 0 Succeeded, 1 Failed/Cancelled, 5 NeedsAttention.</summary>
    private static async Task<int> WaitRunAsync(HttpClient http, string runId)
    {
        var seen = new Dictionary<string, string>();
        while (true)
        {
            var run = (await GetAsync(http, $"api/v1/runs/{Id(runId)}"))!;
            foreach (var s in run["steps"]!.AsArray().Select(x => x!.AsObject()))
            {
                var e = s["execution"] as JsonObject;
                var state = s["state"]!.GetValue<string>();
                var detail = state switch
                {
                    "Submitted" => e?["state"]?.GetValue<string>() ?? "Submitted",
                    _ => state,
                };
                var key = s["id"]!.GetValue<string>();
                if (seen.TryGetValue(key, out var prev) && prev == detail) continue;
                if (!seen.ContainsKey(key) && detail == "Waiting") { seen[key] = detail; continue; }
                seen[key] = detail;
                var extra = detail switch
                {
                    "AwaitingApproval" => $"  approve: tbx exec approve {e?["id"]}",
                    "Succeeded" or "Failed" when e?["exitCode"] is JsonValue c => $"  exit {c}",
                    "Skipped" or "NeedsAttention" or "Cancelled" => $"  {s["stateReason"]}",
                    "Failed" => $"  {s["stateReason"]}",
                    _ => "",
                };
                Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {key,-12} {detail,-18} {e?["workerId"]?.GetValue<string>() ?? ""}{extra}");
            }
            var runState = run["state"]!.GetValue<string>();
            if (RunTerminal.Contains(runState))
            {
                Console.WriteLine($"run {runState}" + (run["stateReason"] is { } r ? $": {r}" : ""));
                return runState switch { "Succeeded" => 0, "NeedsAttention" => 5, _ => 1 };
            }
            await Task.Delay(500);
        }
    }

    private static string ReadFile(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new CliException($"cannot read {path}: {ex.Message}"); }
    }

    /// <summary>Danh sách lỗi validate (mảng {path, code, message}) thành các dòng thụt lề.</summary>
    private static string Problems(JsonNode? errors) =>
        errors is JsonArray a && a.Count > 0
            ? Environment.NewLine + string.Join(Environment.NewLine, a.Select(e => $"  {e?["path"],-28} {e?["message"]}"))
            : "";

    // ---------------------------------------------------------------- http

    private static Task<JsonNode?> GetAsync(HttpClient http, string path) => SendAsync(http, HttpMethod.Get, path);

    private static async Task<JsonNode?> SendAsync(HttpClient http, HttpMethod method, string path, object? body = null, string? raw = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (raw is not null) req.Content = new StringContent(raw, Encoding.UTF8, "application/json");
        else if (body is not null) req.Content = JsonContent.Create(body);
        using var resp = await http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (resp.IsSuccessStatusCode) return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);

        var detail = text;
        try
        {
            if (JsonNode.Parse(text) is JsonObject p)
                detail = $"{p["title"]}: {p["detail"]}" + (p["executionId"] is { } x ? $" (executionId {x})" : "") + Problems(p["errors"]);
        }
        catch (JsonException) { }
        throw new CliException($"HTTP {(int)resp.StatusCode} {detail}".TrimEnd());
    }

    // ---------------------------------------------------------------- output

    private static string Id(string s) => Uri.EscapeDataString(s);

    private static void Need(Opts o, int n, string usage)
    {
        if (o.Pos.Count < n) throw new CliException($"usage: {usage}");
    }

    private static int Json(JsonNode? n)
    {
        Console.WriteLine(n?.ToJsonString(Pretty) ?? "null");
        return 0;
    }

    private static int Show(Opts o, JsonNode? n, Func<JsonNode, string> line)
    {
        if (o.Has("json") || n is null) return Json(n);
        Console.WriteLine(line(n));
        return 0;
    }

    private static int Table(Opts o, JsonNode? n, params string[] cols)
    {
        if (o.Has("json")) return Json(n);
        var rows = (n as JsonArray)?.Select(r => r!.AsObject()).ToList() ?? new List<JsonObject>();
        var cells = rows.Select(r => cols.Select(c => Cell(c, r[c])).ToArray()).ToList();
        var widths = cols.Select((c, i) => Math.Max(c.Length, cells.Count == 0 ? 0 : cells.Max(r => r[i].Length))).ToArray();
        string Line(IEnumerable<string> parts) => string.Join("  ", parts.Select((p, i) => p.PadRight(widths[i]))).TrimEnd();
        Console.WriteLine(Line(cols.Select(c => c.ToUpperInvariant())));
        foreach (var r in cells) Console.WriteLine(Line(r));
        if (rows.Count == 0) Console.WriteLine("(none)");
        return 0;
    }

    private static string Cell(string col, JsonNode? v)
    {
        if (v is null) return "-";
        if (v is JsonValue jv && jv.TryGetValue<long>(out var l) && (col.EndsWith("At", StringComparison.Ordinal) || col == "at")) return Time(v);
        if (col == "data" && v is JsonValue d && d.TryGetValue<string>(out var b64))
        {
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)).ReplaceLineEndings("\\n").Trim(); }
            catch (FormatException) { return b64; }
        }
        return v is JsonValue ? v.ToString() : v.ToJsonString();
    }

    private static string Time(JsonNode? v) =>
        v is JsonValue jv && jv.TryGetValue<long>(out var ms) && ms > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : "-";
}
