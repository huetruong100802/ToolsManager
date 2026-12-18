using System.Text.Json.Nodes;
using Toolbox.Cli.Agent;
using Toolbox.Core;
using Toolbox.Core.Clients;
using Toolbox.Core.Data;
using Toolbox.Core.Flow;
using Toolbox.Core.Projects;

namespace Toolbox.Cli;

/// <summary>
/// Lệnh <c>run</c>, <c>logs</c>, <c>project [init|sync]</c>, <c>propose</c> (T-503, R-50). Dùng chung <see cref="AgentTasks"/> với
/// MCP: có <c>--agent</c> thì qua quản trị agent; không có thì là người dùng (vẫn bắt dự án đã tin). Lệnh cài/ghi không nhận
/// <c>--agent</c> (R-51). Mã thoát: 0 xong, 1 lỗi/task hỏng, 2 sai cách dùng, 3 bị từ chối, 4 chờ người duyệt, 124 hết giờ, 130 Ctrl+C.
/// </summary>
internal sealed class AgentCommands(TextWriter stdout, TextWriter stderr, ToolboxPaths paths, FlowLauncher? launcher = null,
    string? workingDir = null, IReadOnlyDictionary<string, IClientAdapter>? adapters = null, Func<string, string?>? env = null)
{
    private readonly TextWriter _out = TextWriter.Synchronized(stdout);
    private readonly string _cwd = Path.GetFullPath(workingDir ?? Environment.CurrentDirectory);

    private AgentTasks Tasks(Args a) => new(paths, a.Value("--agent"), launcher, _cwd, asUser: !a.Has("--agent"));

    /// <summary>Lệnh ghi/cài từ chối khi có <c>--agent</c>: agent chỉ đề xuất (R-51).</summary>
    public static string AgentCannotInstall(string command) =>
        $"`toolbox {command}` cài/ghi thay người dùng nên agent không gọi được (R-51). Agent dùng `toolbox propose <tên> --agent <tên agent> --reason \"…\"` để đề xuất; người dùng duyệt ở Toolbox.";

    // ---------------- run ----------------

    public async Task<int> RunAsync(Args a, CancellationToken ct)
    {
        if (a.Positional.Count != 1) return await Usage("toolbox run <task> [--project <thư mục>] [--agent <tên>] [--wait <giây>] [--hold] [--json]");
        var wait = Timeout.InfiniteTimeSpan;
        if (a.Value("--wait") is { } w)
        {
            if (!int.TryParse(w, out var sec) || sec < 1) return await Usage("--wait nhận số giây ≥ 1");
            wait = TimeSpan.FromSeconds(sec);
        }
        var tasks = Tasks(a);
        Action<FlowRun>? attach = a.Json ? null : run =>
        {
            run.LineReceived += (step, line) => _out.WriteLine($"[{step.Task}] {line}");
        };
        var (reply, run) = await tasks.RunAsync(a.Positional[0], a.Value("--project"), wait, attach, ct);
        if (run is null) return await Refused(a, reply);

        var code = 0;
        if (!run.IsFinished)
        {
            code = ct.IsCancellationRequested ? 130 : 124;
            await stderr.WriteLineAsync(code == 124 ? $"Hết {wait.TotalSeconds:0} giây, dừng lần chạy." : "Đã nhận Ctrl+C, dừng lần chạy.");
            tasks.StopAndWait(run);
        }
        else if (run.HasRunningProcesses)
        {
            var ports = run.Steps.SelectMany(s => s.Ports).Distinct().ToList();
            if (a.Has("--hold") && !ct.IsCancellationRequested)
            {
                await stderr.WriteLineAsync($"Dịch vụ đang chạy{(ports.Count > 0 ? " · cổng " + string.Join(", ", ports) : "")}. Ctrl+C để dừng.");
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { }
            }
            else await stderr.WriteLineAsync("Dịch vụ vẫn chạy: dừng khi lệnh thoát (thêm --hold để giữ đến Ctrl+C).");
            tasks.StopAndWait(run);
        }
        if (code == 0) code = run.State == RunState.Succeeded ? 0 : run.State == RunState.Cancelled ? 130 : 1;

        if (a.Json) await _out.WriteLineAsync(AgentTasks.Describe(run).Text);
        else
        {
            foreach (var s in run.Steps)
                await _out.WriteLineAsync($"  {Mark(s.State)} {s.Task}{(s.ExitCode is { } x ? $" (mã {x})" : "")}{(s.Detail is { Length: > 0 } d ? " · " + d : "")}");
            foreach (var n in run.Notes) await _out.WriteLineAsync("  ghi chú: " + n);
            await _out.WriteLineAsync($"Lần chạy {run.Id}: {StateText(run.State)}{(run.Message is { Length: > 0 } m ? " · " + m : "")}");
        }
        return code;
    }

    private static string Mark(StepState s) => s switch
    {
        StepState.Done or StepState.Ready or StepState.Exited => "✓",
        StepState.Failed => "✗",
        StepState.Skipped or StepState.Stopped => "–",
        _ => "·",
    };

    private static string StateText(RunState s) => s switch
    {
        RunState.Succeeded => "xong",
        RunState.Failed => "lỗi",
        RunState.Cancelled => "đã dừng",
        _ => "đang chạy",
    };

    // ---------------- logs ----------------

    public async Task<int> LogsAsync(Args a)
    {
        long? id = null;
        if (a.Positional.Count > 1) return await Usage("toolbox logs [id] [--project <thư mục>] [--tail <số dòng>] [--agent <tên>] [--json]");
        if (a.Positional.Count == 1)
        {
            if (!long.TryParse(a.Positional[0], out var n)) return await Usage("id lần chạy là số (xem `toolbox project`)");
            id = n;
        }
        var tail = int.TryParse(a.Value("--tail"), out var t) ? t : 200;
        var reply = Tasks(a).Logs(id, a.Value("--project"), tail);
        if (!reply.Ok) return await Refused(a, reply);
        if (a.Json) { await _out.WriteLineAsync(reply.Text); return 0; }
        var o = JsonNode.Parse(reply.Text)!.AsObject();
        await _out.WriteLineAsync($"Lần chạy {o["id"]} · {o["title"]} · {o["state"]} · bật bởi {o["startedBy"]}");
        foreach (var line in o["log"]!.AsArray()) await _out.WriteLineAsync(line?.GetValue<string>());
        return 0;
    }

    // ---------------- project ----------------

    public async Task<int> ProjectAsync(Args a, CancellationToken ct)
    {
        var sub = a.Positional.FirstOrDefault();
        if (sub is "init" or "sync")
        {
            if (a.Has("--agent")) return await Refused(a, AgentReply.Fail(AgentCannotInstall("project " + sub), "denied"));
            if (a.Positional.Count > 2) return await Usage($"toolbox project {sub} [thư mục]");
            var dir = Path.GetFullPath(Path.Combine(_cwd, a.Positional.Count == 2 ? a.Positional[1] : "."));
            if (!Directory.Exists(dir)) return await Refused(a, AgentReply.Fail($"Không có thư mục {dir}."));
            return sub == "init" ? await InitAsync(a, dir) : await SyncAsync(a, dir, ct);
        }
        if (a.Positional.Count > 1) return await Usage("toolbox project [thư mục] | project init [thư mục] | project sync [thư mục]");
        var reply = Tasks(a).Project(a.Positional.FirstOrDefault() ?? a.Value("--project"));
        if (!reply.Ok) return await Refused(a, reply);
        if (a.Json) { await _out.WriteLineAsync(reply.Text); return 0; }
        var o = JsonNode.Parse(reply.Text)!.AsObject();
        await _out.WriteLineAsync($"{o["path"]} · {((bool)o["trusted"]! ? "đã tin" : "chưa tin (mở trong Toolbox để tin)")}");
        var stacks = o["stacks"]!.AsArray();
        if (stacks.Count > 0) await _out.WriteLineAsync("Stack: " + string.Join(", ", stacks.Select(s => s!["dir"]?.GetValue<string>() is { Length: > 0 } d ? $"{s["name"]} ({d})" : $"{s["name"]}")));
        if (o["tasks"] is JsonArray tasks)
        {
            await _out.WriteLineAsync("Task mise:");
            foreach (var t in tasks)
            {
                var deps = t!["depends"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
                await _out.WriteLineAsync($"  {t["name"]}{(deps.Count > 0 ? " ← " + string.Join(", ", deps) : "")}{(t["description"] is { } d ? "  " + d : "")}{(t["readyLog"] is not null ? "  [dịch vụ]" : "")}");
            }
        }
        else if (o["miseError"] is { } err) await _out.WriteLineAsync("mise.toml lỗi: " + err);
        else await _out.WriteLineAsync("Chưa có mise.toml (toolbox project init để tạo theo stack).");
        if (o["tools"] is JsonArray tools && tools.Count > 0)
            await _out.WriteLineAsync("Công cụ (project.toml): " + string.Join(", ", tools.Select(t => $"{t!["name"]}")));
        foreach (var r in o["runs"]!.AsArray())
            await _out.WriteLineAsync($"  lần chạy {r!["id"]} · {r["title"]} · {r["state"]} · {r["startedAt"]}");
        return 0;
    }

    private async Task<int> InitAsync(Args a, string dir)
    {
        var done = new List<string>();
        var detections = StackDetector.Detect(dir).Detections;
        if (detections.Count > 0 && StackTemplates.WriteIfMissing(dir, detections))
            done.Add($"Tạo mise.toml cho {string.Join(", ", detections.Select(d => StackDetector.DisplayName(d.Stack)))}");
        else if (File.Exists(Path.Combine(dir, StackTemplates.FileName))) done.Add("Đã có mise.toml, không ghi đè");
        else done.Add("Không nhận ra stack nào: chưa tạo mise.toml");
        if (!File.Exists(ProjectFile.PathOf(dir)))
        {
            ProjectFile.LoadOrNew(dir).Save(dir);
            done.Add("Tạo .toolbox/project.toml");
        }
        else done.Add("Đã có .toolbox/project.toml");
        if (a.Json) await _out.WriteLineAsync(AgentTasks.Serialize(new JsonObject { ["path"] = dir, ["done"] = new JsonArray(done.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()) }));
        else foreach (var d in done) await _out.WriteLineAsync(d);
        return 0;
    }

    private async Task<int> SyncAsync(Args a, string dir, CancellationToken ct)
    {
        Directory.CreateDirectory(paths.DataDir);
        using var conn = Schema.OpenAndMigrate(paths.Database);
        using var http = Toolbox.Core.Catalog.RegistryClient.CreateHttpClient();
        // Lock ghim bản khác catalog: lấy đúng bản đó từ registry (ADR-016 bước 2, như pnpm install --frozen-lockfile).
        var sync = new ProjectSync(conn, adapters ?? ClientRegistry.All(paths), env ?? Environment.GetEnvironmentVariable,
            (name, version, c) => new Toolbox.Core.Catalog.RegistryClient(http).GetVersionAsync(name, version, c), paths,
            (name, c) => new Toolbox.Core.Catalog.RegistryClient(http).ListVersionsAsync(name, c));
        if (!new ProjectStore(conn).IsTrusted(dir))
            return await Refused(a, AgentReply.Fail($"Dự án {dir} chưa được tin: mở dự án trong Toolbox, xem project.toml rồi bấm \"Tin dự án này\" trước khi cài.", "denied"));
        var results = await sync.InstallAllAsync(dir, true, null, ct);
        if (a.Json)
            await _out.WriteLineAsync(AgentTasks.Serialize(new JsonArray(results.Select(r => (JsonNode)new JsonObject
                { ["kind"] = r.Need.Kind, ["name"] = r.Need.Name, ["ok"] = r.Ok, ["message"] = r.Message }).ToArray())));
        else
        {
            if (results.Count == 0) await _out.WriteLineAsync("Dự án đã đủ, không cần cài gì.");
            foreach (var r in results) await _out.WriteLineAsync($"  {(r.Ok ? "✓" : "✗")} {r.Need.Name}: {r.Message}");
        }
        return results.All(r => r.Ok) ? 0 : 1;
    }

    // ---------------- propose ----------------

    public async Task<int> ProposeAsync(Args a)
    {
        if (a.Positional.Count != 1 || !a.Has("--agent"))
            return await Usage("toolbox propose <tên trong catalog> --agent <tên agent> [--reason \"…\"] [--project <thư mục>] [--pin <bản>]");
        var reply = Tasks(a).ProposeInstall(a.Positional[0], a.Value("--reason"), a.Value("--project"), a.Value("--pin"));
        if (!reply.Ok) return await Refused(a, reply);
        if (a.Json) await _out.WriteLineAsync(reply.Text);
        else await _out.WriteLineAsync(JsonNode.Parse(reply.Text)!["message"]!.GetValue<string>());
        return 4;
    }

    // ---------------- tiện ích ----------------

    private async Task<int> Refused(Args a, AgentReply reply)
    {
        var code = reply.Status switch { "pending" => 4, "denied" => 3, _ => 1 };
        if (a.Json)
            await _out.WriteLineAsync(AgentTasks.Serialize(new JsonObject { ["ok"] = false, ["status"] = reply.Status ?? "error", ["error"] = reply.Text }));
        else await stderr.WriteLineAsync((code == 4 ? "Chờ duyệt: " : "Lỗi: ") + reply.Text);
        return code;
    }

    private async Task<int> Usage(string text) { await stderr.WriteLineAsync("Cách dùng: " + text); return 2; }
}
