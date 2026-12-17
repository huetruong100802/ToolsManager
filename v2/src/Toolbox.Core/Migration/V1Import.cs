using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Toolbox.Core.Agents;
using Toolbox.Core.Catalog;
using Toolbox.Core.Flow;
using Toolbox.Core.Projects;

namespace Toolbox.Core.Migration;

/// <summary>Một dòng của báo cáo nhập: loại (tool, dự án, workflow, bước, agent, biến), tên, đã chuyển hay bỏ qua, chi tiết hoặc lý do.</summary>
public sealed record V1ImportItem(string Kind, string Name, bool Imported, string Detail);

/// <summary>Kết quả một lần nhập dữ liệu v1 (R-61).</summary>
public sealed class V1ImportReport
{
    public required string SourceDir { get; init; }
    /// <summary>Thư mục của lần nhập này trong dữ liệu v2: bản chép v1 (<c>v1/</c>), file workflow không ghi được vào dự án, <c>report.md</c>.</summary>
    public required string ImportDir { get; init; }
    public List<V1ImportItem> Items { get; } = [];
    public string ReportPath => Path.Combine(ImportDir, "report.md");
    public int Imported => Items.Count(i => i.Imported);
    public int Skipped => Items.Count(i => !i.Imported);

    internal void Add(string kind, string name, bool imported, string detail) => Items.Add(new V1ImportItem(kind, name, imported, detail));

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.Append("# Báo cáo nhập dữ liệu Toolbox v1\n\n");
        sb.Append("- Nguồn: `").Append(SourceDir).Append("` (chỉ đọc bản chép trong `v1/`, không sửa dữ liệu v1)\n");
        sb.Append("- Đã chuyển: ").Append(Imported).Append(" · Bỏ qua: ").Append(Skipped).Append("\n");
        foreach (var group in Items.GroupBy(i => i.Kind))
        {
            sb.Append("\n## ").Append(group.Key).Append("\n\n| | Tên | Chi tiết |\n|---|---|---|\n");
            foreach (var i in group)
                sb.Append(i.Imported ? "| ✓ | " : "| – | ").Append(Cell(i.Name)).Append(" | ").Append(Cell(i.Detail)).Append(" |\n");
        }
        return sb.ToString();
    }

    private static string Cell(string s) => s.Replace("|", "\\|").Replace("\r", "").Replace("\n", "<br>");
}

/// <summary>
/// Nhập dữ liệu Toolbox v1 (T-601, R-60, R-61). Chép <c>tools.json</c>, <c>workspaces.json</c>, <c>agents.json</c> vào thư mục nhập
/// rồi chỉ đọc bản chép (không mở khoá, không sửa file của v1). Chuyển:
/// <list type="bullet">
/// <item>thư viện tool → mục <c>tool</c> của nguồn catalog <c>v1</c> (ghi lại lệnh, đường dẫn, mô tả; v2 không chạy tool thư viện);</item>
/// <item>workspace → dự án gần đây, <b>chưa tin</b> (R-33: chỉ người dùng tin ở giao diện);</item>
/// <item>workflow → <c>mise.toml</c> + <c>.toolbox/flow.toml</c> (khi dự án chưa có hai file đó; có rồi thì ghi vào thư mục nhập);</item>
/// <item>agent → quản trị agent v2 (chế độ <c>none</c> → <c>deny</c>), không chép "luôn cho".</item>
/// </list>
/// Biến nhóm không chuyển (v2 chưa có chỗ dùng); báo cáo chỉ ghi tên biến. Bước nào không dựng lại chắc chắn được lệnh thì bỏ qua kèm lý do.
/// </summary>
public static partial class V1Import
{
    public static readonly string[] Files = ["tools.json", "workspaces.json", "agents.json"];
    public const string SourceId = "v1";

    /// <summary>Thư mục dữ liệu v1 mặc định: <c>TOOLBOX_DATA</c> nếu có, ngược lại <c>%APPDATA%\Toolbox</c> (như <c>DataDir.cs</c> của v1).</summary>
    public static string DefaultDir()
    {
        var env = Environment.GetEnvironmentVariable("TOOLBOX_DATA");
        return !string.IsNullOrWhiteSpace(env)
            ? Path.GetFullPath(env)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Toolbox");
    }

    /// <summary>Thư mục có ít nhất một file dữ liệu v1.</summary>
    public static bool LooksLikeV1(string dir) => Directory.Exists(dir) && Files.Any(f => File.Exists(Path.Combine(dir, f)));

    public static V1ImportReport Run(SqliteConnection conn, string v1Dir, string dataDir, DateTime? now = null)
    {
        v1Dir = Path.GetFullPath(v1Dir);
        if (!LooksLikeV1(v1Dir))
            throw new DirectoryNotFoundException($"Không thấy dữ liệu Toolbox v1 ({string.Join(", ", Files)}) trong {v1Dir}.");
        var stamp = (now ?? DateTime.Now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var importDir = Path.Combine(Path.GetFullPath(dataDir), "import-v1", stamp);
        for (var n = 2; Directory.Exists(importDir); n++) importDir = Path.Combine(Path.GetFullPath(dataDir), "import-v1", $"{stamp}-{n}");
        var copy = Path.Combine(importDir, "v1");
        Directory.CreateDirectory(copy);
        foreach (var f in Files)
        {
            var src = Path.Combine(v1Dir, f);
            if (File.Exists(src)) File.Copy(src, Path.Combine(copy, f));
        }

        var report = new V1ImportReport { SourceDir = v1Dir, ImportDir = importDir };
        var tools = ImportTools(conn, copy, v1Dir, report);
        var workspaces = ImportWorkspaces(conn, copy, importDir, tools, report);
        ImportAgents(conn, copy, workspaces, report);
        File.WriteAllText(report.ReportPath, report.ToMarkdown(), new UTF8Encoding(false));
        return report;
    }

    // ---------------- tool ----------------

    private static Dictionary<string, JsonElement> ImportTools(SqliteConnection conn, string copy, string v1Dir, V1ImportReport report)
    {
        var byId = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var root = Load(Path.Combine(copy, "tools.json"), report);
        if (root is not { } r) return byId;
        var records = new List<CatalogRecord>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in Array(r, "tools"))
        {
            var id = Text(t, "id");
            var name = Text(t, "name") ?? id;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            {
                report.Add("Tool", name ?? "(không tên)", false, "Thiếu id hoặc tên.");
                continue;
            }
            byId[id] = t;
            var key = names.Add(name) ? name : $"{name} ({id})";
            names.Add(key);
            var command = Text(t, "command");
            var path = Text(t, "path");
            var payload = new Dictionary<string, string?>
            {
                ["name"] = key,
                ["description"] = Text(t, "description"),
                ["v1_id"] = id,
                ["command"] = command,
                ["path"] = path,
                ["args"] = Text(t, "args"),
            };
            var json = JsonSerializer.Serialize(payload.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!),
                MigrationJson.Default.DictionaryStringString);
            records.Add(new CatalogRecord(CatalogKind.Tool, key, null, name, Text(t, "description"), json, null));
            report.Add("Tool", key, true, command is not null ? $"lệnh `{command}`" : path is not null ? $"file `{path}`" : "chỉ có nguồn lệnh");
        }
        var store = new CatalogStore(conn);
        store.SaveSource(new CatalogSource(SourceId, SourceKind.Custom, v1Dir, DateTimeOffset.UtcNow, null));
        store.ReplaceAll(SourceId, records);
        return byId;
    }

    // ---------------- workspace ----------------

    private static Dictionary<string, string> ImportWorkspaces(SqliteConnection conn, string copy, string importDir,
        Dictionary<string, JsonElement> tools, V1ImportReport report)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal); // id workspace → thư mục dự án
        var root = Load(Path.Combine(copy, "workspaces.json"), report);
        if (root is not { } r) return paths;
        var projects = new ProjectStore(conn);
        foreach (var ws in Array(r, "workspaces"))
        {
            var id = Text(ws, "id") ?? "";
            var name = Text(ws, "name") ?? id;
            var raw = Text(ws, "path");
            var dir = string.IsNullOrWhiteSpace(raw) ? null : Environment.ExpandEnvironmentVariables(raw.Trim());
            if (dir is null || !Path.IsPathRooted(dir) || !Directory.Exists(dir))
            {
                report.Add("Dự án", name, false, dir is null ? "Workspace không có thư mục." : $"Thư mục không còn trên máy này: `{dir}`.");
                continue;
            }
            dir = Path.GetFullPath(dir);
            projects.Touch(dir);
            paths[id] = dir;
            var archived = Bool(ws, "archived");
            report.Add("Dự án", name, true, $"`{dir}`, chưa tin: mở dự án rồi bấm Tin để chạy task." + (archived ? " Ở v1 workspace này đã lưu trữ." : ""));

            foreach (var g in Array(ws, "variableGroups"))
            {
                var vars = Array(g, "variables").Select(v => Text(v, "name")).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
                report.Add("Biến nhóm", $"{name} › {Text(g, "label") ?? Text(g, "id")}", false,
                    $"Không chuyển: v2 chưa có chỗ dùng biến nhóm; giá trị vẫn nằm (mã hoá) trong dữ liệu v1. Biến: {(vars.Count == 0 ? "(không có)" : string.Join(", ", vars))}.");
            }

            var stacks = Array(ws, "stacks").ToList();
            if (stacks.Count > 0) ImportStacks(dir, name, ws, stacks, tools, importDir, report);
        }
        return paths;
    }

    // ---------------- workflow ----------------

    private sealed class StepPlan
    {
        public required string Task;
        public required string Key;          // id bước v1 (hoặc tên sinh ra cho bước cũ không có id)
        public required JsonElement Step;
        public int Group;
        public string? Run;                  // null = bỏ qua
        public string? Dir;
        public string? ReadyLog;
        public int TimeoutSec;
        public bool Gates;                   // v1 chờ bước này (exit/log) trước khi chạy bước sau
        public List<string> Depends = [];
    }

    private static void ImportStacks(string dir, string wsName, JsonElement ws, List<JsonElement> stacks,
        Dictionary<string, JsonElement> tools, string importDir, V1ImportReport report)
    {
        var mise = new StringBuilder();
        var flow = new StringBuilder();
        mise.Append("# Nhập từ Toolbox v1 (workspace \"").Append(Comment(wsName)).Append("\"). Chạy: mise run <tên workflow>.\n");
        flow.Append("# Nhập từ Toolbox v1: phần mise không có (chờ dòng log, quy tắc).\n");
        var taskNames = new HashSet<string>(StringComparer.Ordinal);
        var any = false;
        foreach (var s in stacks)
        {
            var label = Text(s, "label") ?? Text(s, "id") ?? "workflow";
            var stackTask = Unique(Slug(label, "workflow"), taskNames);
            var steps = Array(s, "steps").ToList();
            var plans = new List<StepPlan>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < steps.Count; i++)
            {
                var st = steps[i];
                var key = Text(st, "id") ?? Unique(Slug(Text(st, "action") ?? Text(st, "kind") ?? "", $"b{i + 1}"), keys);
                keys.Add(key);
                var plan = new StepPlan { Task = Unique(stackTask + "-" + Slug(key, $"b{i + 1}"), taskNames), Key = key, Step = st, Group = Int(st, "group") };
                taskNames.Add(plan.Task);
                var where = $"{wsName} › {label} › {key}";
                var (run, cwd, why, notes) = Resolve(ws, st, tools, dir);
                if (run is null)
                {
                    report.Add("Bước", where, false, why!);
                    plans.Add(plan);
                    continue;
                }
                plan.Run = run;
                plan.Dir = cwd;
                var wait = (Text(st, "wait") ?? "none").Trim().ToLowerInvariant();
                plan.TimeoutSec = Int(st, "timeout");
                switch (wait)
                {
                    case "log" when !string.IsNullOrWhiteSpace(Text(st, "waitLog")):
                        plan.ReadyLog = Text(st, "waitLog")!.Trim();
                        plan.Gates = true;
                        break;
                    case "exit":
                        plan.Gates = true;
                        break;
                    case "port":
                        notes.Add($"v1 chờ cổng {(Int(st, "port") is > 0 and var p ? p.ToString(CultureInfo.InvariantCulture) : "của lệnh")}; v2 chưa chờ cổng, bước sau chạy ngay. Thêm ready_log trong flow.toml nếu cần chờ");
                        break;
                    default:
                        notes.Add("v1 không chờ bước này nên bước sau chạy ngay; v2 cũng không cho bước sau phụ thuộc nó");
                        break;
                }
                if (Int(st, "retry") > 0) notes.Add($"v1 thử lại {Int(st, "retry")} lần; mise task không có thử lại ổn định, chưa chuyển");
                if (Array(st, "exports").Any()) notes.Add("v1 xuất biến (::toolbox-set-env::); v2 chưa có, chưa chuyển");
                report.Add("Bước", where, true, $"task `{plan.Task}`: `{run}`" + (notes.Count > 0 ? ". " + string.Join(". ", notes) + "." : ""));
                plans.Add(plan);
            }

            var graph = Bool(s, "graph") || steps.Any(st => Array(st, "needs").Any());
            if (graph) GraphDepends(plans, report, wsName, label);
            else BatchDepends(plans);

            var done = plans.Where(p => p.Run is not null).ToList();
            if (done.Count == 0)
            {
                report.Add("Workflow", $"{wsName} › {label}", false, "Không bước nào dựng lại được lệnh.");
                continue;
            }
            any = true;
            foreach (var p in done)
            {
                mise.Append("\n[tasks.").Append(p.Task).Append("]\n");
                mise.Append("description = ").Append(Str($"{label} › {p.Key} (v1)")).Append('\n');
                if (p.Depends.Count > 0) mise.Append("depends = [").Append(string.Join(", ", p.Depends.Select(Str))).Append("]\n");
                if (p.Dir is not null) mise.Append("dir = ").Append(Str(p.Dir)).Append('\n');
                if (p.TimeoutSec > 0 && p.ReadyLog is null) mise.Append("timeout = ").Append(Str(p.TimeoutSec + "s")).Append('\n');
                mise.Append("run = ").Append(Str(p.Run!)).Append('\n');
                if (p.ReadyLog is not null)
                {
                    flow.Append("\n[task.").Append(p.Task).Append("]\nready_log = ").Append(Str(p.ReadyLog)).Append('\n');
                    if (p.TimeoutSec > 0) flow.Append("ready_timeout = ").Append(Str(p.TimeoutSec + "s")).Append('\n');
                }
            }
            mise.Append("\n[tasks.").Append(stackTask).Append("]\n");
            mise.Append("description = ").Append(Str($"Workflow \"{label}\" (v1)")).Append('\n');
            mise.Append("depends = [").Append(string.Join(", ", done.Select(p => Str(p.Task)))).Append("]\n");
            Rules(s, done, flow, report, wsName, label);

            var extra = new List<string>();
            if (Array(s, "presets").Any()) extra.Add("bộ chạy sẵn (preset) chưa chuyển: v2 chạy tới một task bằng \"Chạy tới\"");
            if (Bool(s, "resumeOnLogon")) extra.Add("tự chạy lại khi đăng nhập chưa chuyển");
            if (string.Equals(Text(s, "onFail")?.Trim(), "stop", StringComparison.OrdinalIgnoreCase))
            {
                // v1 onFail=stop: bước lỗi thì dừng mọi tác vụ lần chạy bật. v2 mặc định giữ dịch vụ đang chạy, nên thêm quy tắc failed → stop.
                foreach (var p in done)
                    flow.Append("\n[[task.").Append(p.Task).Append(".rule]]\non = \"failed\"\ndo = \"stop\"\n");
                extra.Add("\"dừng khi lỗi\" chuyển thành quy tắc failed → stop trên từng task");
            }
            report.Add("Workflow", $"{wsName} › {label}", true,
                $"task `{stackTask}` ({done.Count}/{plans.Count} bước, {(graph ? "theo needs" : "theo lô")})" + (extra.Count > 0 ? ". " + string.Join(". ", extra) + "." : ""));
        }
        if (!any) return;

        var miseText = mise.ToString();
        var flowText = flow.ToString();
        var check = MiseFile.Parse(miseText); // ném nếu TOML hỏng: lỗi của bộ nhập, không ghi file nửa vời
        _ = check.Tasks;
        var flowCheck = FlowFile.Parse(flowText);
        if (flowCheck.Problems.Count > 0) throw new InvalidDataException("flow.toml sinh ra có lỗi: " + string.Join("; ", flowCheck.Problems));

        var misePath = Path.Combine(dir, StackTemplates.FileName);
        var flowPath = FlowFile.PathOf(dir);
        var hasMise = new[] { "mise.toml", ".mise.toml", "mise.local.toml", Path.Combine(".mise", "config.toml"), Path.Combine(".config", "mise.toml"), Path.Combine("mise", "config.toml") }
            .Any(f => File.Exists(Path.Combine(dir, f)));
        if (hasMise || File.Exists(flowPath))
        {
            var target = Path.Combine(importDir, "projects", Slug(wsName, "du-an") + "-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(dir)))[..6]);
            Directory.CreateDirectory(Path.Combine(target, ".toolbox"));
            File.WriteAllText(Path.Combine(target, "mise.toml"), miseText, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(target, ".toolbox", "flow.toml"), flowText, new UTF8Encoding(false));
            report.Add("File workflow", wsName, false,
                $"Dự án đã có cấu hình mise hoặc flow.toml nên không ghi đè; bản dựng từ v1 ở `{target}`, chép tay phần cần dùng.");
            return;
        }
        Clients.ConfigBackup.WriteAtomic(misePath, new UTF8Encoding(false).GetBytes(miseText));
        if (flowCheck.Tasks.Count > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(flowPath)!);
            Clients.ConfigBackup.WriteAtomic(flowPath, new UTF8Encoding(false).GetBytes(flowText));
        }
        report.Add("File workflow", wsName, true, $"Đã ghi `{misePath}`" + (flowCheck.Tasks.Count > 0 ? $" và `{flowPath}`" : "") + ".");
    }

    /// <summary>Lô kiểu cũ: bước liền nhau cùng <c>group &gt; 0</c> chạy song song; lô sau chờ các bước v1 có chờ (exit/log) của lô trước.</summary>
    private static void BatchDepends(List<StepPlan> plans)
    {
        var gate = new List<string>();
        var i = 0;
        while (i < plans.Count)
        {
            var j = i + 1;
            if (plans[i].Group > 0)
                while (j < plans.Count && plans[j].Group == plans[i].Group) j++;
            var batch = plans.GetRange(i, j - i).Where(p => p.Run is not null).ToList();
            foreach (var p in batch) p.Depends = [.. gate];
            var waited = batch.Where(p => p.Gates).Select(p => p.Task).ToList();
            if (batch.Count > 0)
                gate = batch.All(p => p.Gates) ? waited : [.. gate.Concat(waited).Distinct()];
            i = j;
        }
    }

    /// <summary>Đồ thị: bước chờ đúng các bước nó <c>needs</c>; cần một bước v1 không chờ thì thay bằng những gì bước đó cần.</summary>
    private static void GraphDepends(List<StepPlan> plans, V1ImportReport report, string wsName, string label)
    {
        var byKey = plans.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
        var memo = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string> Gate(StepPlan p, HashSet<string> seen)
        {
            if (memo.TryGetValue(p.Key, out var g)) return g;
            if (!seen.Add(p.Key)) return [];
            g = p.Run is not null && p.Gates ? [p.Task] : [.. Needs(p, seen)];
            memo[p.Key] = g;
            return g;
        }
        IEnumerable<string> Needs(StepPlan p, HashSet<string> seen) =>
            Array(p.Step, "needs").Select(n => n.GetString()).Where(n => n is not null && byKey.ContainsKey(n)).SelectMany(n => Gate(byKey[n!], seen)).Distinct();
        foreach (var p in plans.Where(p => p.Run is not null))
        {
            var needs = Array(p.Step, "needs").Select(n => n.GetString() ?? "").ToList();
            foreach (var n in needs.Where(n => !byKey.TryGetValue(n, out var q) || q.Run is null))
                report.Add("Bước", $"{wsName} › {label} › {p.Key}", false, $"Cần bước \"{n}\" nhưng bước đó không chuyển được; task `{p.Task}` không chờ nó.");
            p.Depends = [.. Needs(p, [p.Key]).Where(t => t != p.Task)];
        }
    }

    private static void Rules(JsonElement s, List<StepPlan> done, StringBuilder flow, V1ImportReport report, string wsName, string label)
    {
        foreach (var rule in Array(s, "rules"))
        {
            var name = Text(rule, "name") ?? "(quy tắc)";
            var on = Text(rule, "on")?.Trim().ToLowerInvariant();
            var @do = Text(rule, "do")?.Trim().ToLowerInvariant();
            var where = $"{wsName} › {label} › {name}";
            if (on is not ("failed" or "slow" or "log" or "exited"))
            {
                report.Add("Quy tắc", where, false, $"Sự kiện \"{on}\" lạ.");
                continue;
            }
            if (@do is not ("stop" or "note" or "agent"))
            {
                report.Add("Quy tắc", where, false, $"Việc \"{@do}\" (dừng bước phụ thuộc / chạy bước khác) v2 chưa có.");
                continue;
            }
            var step = Text(rule, "step");
            var targets = string.IsNullOrWhiteSpace(step) ? done : done.Where(p => string.Equals(p.Key, step, StringComparison.OrdinalIgnoreCase)).ToList();
            if (targets.Count == 0)
            {
                report.Add("Quy tắc", where, false, $"Bước \"{step}\" không chuyển được.");
                continue;
            }
            if (on == "log" && string.IsNullOrWhiteSpace(Text(rule, "match")))
            {
                report.Add("Quy tắc", where, false, "Quy tắc log thiếu chuỗi cần khớp.");
                continue;
            }
            if (on == "slow" && Int(rule, "after") <= 0)
            {
                report.Add("Quy tắc", where, false, "Quy tắc chậm thiếu số giây.");
                continue;
            }
            foreach (var p in targets)
            {
                flow.Append("\n[[task.").Append(p.Task).Append(".rule]]\non = ").Append(Str(on)).Append("\ndo = ").Append(Str(@do)).Append('\n');
                if (on == "log") flow.Append("match = ").Append(Str(Text(rule, "match")!)).Append('\n');
                if (on == "slow") flow.Append("after = ").Append(Str(Int(rule, "after") + "s")).Append('\n');
            }
            report.Add("Quy tắc", where, true, $"{on} → {@do} trên {string.Join(", ", targets.Select(t => "`" + t.Task + "`"))}");
        }
    }

    /// <summary>
    /// Dựng lại dòng lệnh của một bước như v1 (<c>StackResolver</c>): lệnh riêng = <c>commandLine</c> + tham số thêm của profile;
    /// tool thư viện = lệnh/file (+ tham số binding hoặc tool) hoặc mẫu hậu tố <c>{id}</c>. Trả lý do khi không dựng chắc chắn được.
    /// </summary>
    private static (string? Run, string? Dir, string? Why, List<string> Notes) Resolve(JsonElement ws, JsonElement st,
        Dictionary<string, JsonElement> tools, string root)
    {
        var notes = new List<string>();
        var kind = Text(st, "kind")?.Trim() ?? "";
        var action = Text(st, "action")?.Trim();
        JsonElement? profile = null;
        if (Text(st, "profile") is { } pid)
        {
            profile = Array(ws, "profiles").FirstOrDefault(p => string.Equals(Text(p, "id"), pid, StringComparison.OrdinalIgnoreCase));
            if (profile is null) return (null, null, "Profile của bước đã bị xoá ở v1.", notes);
            if (Text(profile.Value, "variableGroup") is not null) notes.Add("profile dùng biến nhóm, v2 chưa có: đặt biến môi trường trong mise.toml nếu cần");
        }
        string extra = "";
        if (profile is { } pr)
        {
            var pairs = Array(pr, "pairs").ToList();
            if (pairs.Any(p => Bool(p, "ask") && string.IsNullOrWhiteSpace(Text(p, "value"))))
                return (null, null, "Profile có tham số hỏi lúc chạy; v2 không hỏi, cần sửa tay.", notes);
            extra = pairs.Count > 0 ? RenderPairs(pairs) : Map(pr, "vals").GetValueOrDefault("args")?.Trim() ?? "";
        }

        if (kind.Equals("custom", StringComparison.OrdinalIgnoreCase))
        {
            var cid = profile is { } p2 ? Text(p2, "refId") : action;
            var custom = Array(ws, "customs").FirstOrDefault(c => string.Equals(Text(c, "id"), cid, StringComparison.OrdinalIgnoreCase));
            if (custom.ValueKind != JsonValueKind.Object) return (null, null, "Lệnh riêng của bước đã bị xoá ở v1.", notes);
            var line = Text(custom, "commandLine")?.Trim();
            if (string.IsNullOrEmpty(line)) return (null, null, "Lệnh riêng trống.", notes);
            if (Bool(custom, "window")) notes.Add("v1 mở cửa sổ riêng; v2 chạy trong log");
            return (Join(line, extra), DirOf(Text(custom, "cwd"), root), null, notes);
        }
        if (kind.Equals("library", StringComparison.OrdinalIgnoreCase))
            return (null, null, "Bước dạng \"library\" cũ của v1; mở workflow ở v1 một lần để v1 đổi sang dạng mới rồi nhập lại.", notes);
        if (!tools.TryGetValue(kind, out var tool))
            return (null, null, $"\"{kind}\" là tool dựng sẵn của v1 hoặc đã xoá khỏi thư viện; v2 không có bảng lệnh dựng sẵn của v1, cần viết lệnh tay.", notes);
        var binding = Array(ws, "bindings").FirstOrDefault(b => string.Equals(Text(b, "kind"), kind, StringComparison.OrdinalIgnoreCase));
        if (binding.ValueKind != JsonValueKind.Object) return (null, null, $"Tool \"{Text(tool, "name")}\" đã bị gỡ khỏi workspace.", notes);
        if (string.IsNullOrEmpty(action) && profile is { } p3) action = Text(p3, "action");
        var variant = profile is { } p4 ? Text(p4, "variant") : Text(st, "variant");
        if (profile is { } p5 && Map(p5, "vals").Keys.Any(k => k != "args"))
            return (null, null, "Profile điền ô của mẫu lệnh (cổng, tên…); mẫu lệnh lấy từ bảng khả năng của v1, chưa dựng lại được.", notes);
        if (!string.IsNullOrEmpty(variant) && variant != "run")
            return (null, null, $"Biến thể \"{variant}\" lấy từ bảng khả năng của v1, chưa dựng lại được.", notes);

        var command = Text(tool, "command")?.Trim();
        var path = Text(tool, "path") is { } rawPath ? Environment.ExpandEnvironmentVariables(rawPath.Trim()) : null;
        string? dir = !string.IsNullOrWhiteSpace(Text(binding, "cwd")) && Text(binding, "cwd")!.Trim() != "."
            ? DirOf(Text(binding, "cwd"), root)
            : !string.IsNullOrWhiteSpace(path) ? (string.IsNullOrWhiteSpace(command) ? Path.GetDirectoryName(Path.GetFullPath(path)) : Path.GetFullPath(path)) : null;
        string? run;
        if (string.IsNullOrEmpty(action))
        {
            var args = Join(!string.IsNullOrWhiteSpace(Text(binding, "args")) ? Text(binding, "args")! : Text(tool, "args") ?? "", extra);
            if (!string.IsNullOrWhiteSpace(command)) run = Join(command, args);
            else if (string.IsNullOrWhiteSpace(path)) return (null, null, "Tool không có lệnh hoặc đường dẫn.", notes);
            else
            {
                var q = "\"" + Path.GetFullPath(path) + "\"";
                run = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".exe" or ".com" or ".bat" or ".cmd" => Join(q, args),
                    ".ps1" => Join("powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + q, args),
                    ".py" => Join("python.exe " + q, args),
                    _ => null,
                };
                if (run is null) return (null, null, $"v1 không chạy ngầm được file {Path.GetExtension(path)}.", notes);
            }
        }
        else
        {
            if (!SafeId().IsMatch(action)) return (null, null, $"Tên lệnh \"{action}\" có ký tự không an toàn.", notes);
            var src = tool.TryGetProperty("suffixSource", out var s) && s.ValueKind == JsonValueKind.Object ? s : (JsonElement?)null;
            if (src is not { } source)
                return (null, null, "Hậu tố lấy từ bảng khả năng (quét trợ giúp) của v1, chưa dựng lại được.", notes);
            if (!string.IsNullOrWhiteSpace(Text(source, "reader")) || Array(source, "glob").Any())
                return (null, null, "Lệnh đọc từ repo (script, task VS Code…) mỗi mục có lệnh riêng, chưa dựng lại được.", notes);
            var baseCommand = !string.IsNullOrWhiteSpace(command) ? command : !string.IsNullOrWhiteSpace(path) ? "\"" + path + "\"" : null;
            var template = Text(source, "template")?.Trim() is { Length: > 0 } t ? t : baseCommand is null ? null : baseCommand + " {id}";
            if (template is null || !template.Contains("{id}", StringComparison.Ordinal))
                return (null, null, "Mẫu hậu tố thiếu {id}.", notes);
            run = Join(template.Replace("{id}", action, StringComparison.Ordinal), extra);
        }
        return (run, dir, null, notes);
    }

    /// <summary>Thư mục chạy cho khoá <c>dir</c> của mise: trống hoặc "." là gốc dự án (mặc định của mise); tương đối thì theo gốc dự án.</summary>
    private static string? DirOf(string? cwd, string root)
    {
        if (string.IsNullOrWhiteSpace(cwd) || cwd.Trim() == ".") return null;
        cwd = Environment.ExpandEnvironmentVariables(cwd.Trim());
        if (!Path.IsPathRooted(cwd)) return "{{config_root}}/" + cwd.Replace('\\', '/').TrimStart('.', '/');
        var full = Path.GetFullPath(cwd);
        var rel = Path.GetRelativePath(root, full);
        return rel == "." ? null : rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? full : "{{config_root}}/" + rel.Replace('\\', '/');
    }

    /// <summary>Như <c>PairLine.Render</c> của v1: <c>key value</c>, key kết thúc bằng <c>=</c> thì dính liền, giá trị có khoảng trắng/&amp;|&lt;&gt; thì trong ngoặc kép.</summary>
    private static string RenderPairs(IEnumerable<JsonElement> pairs)
    {
        static string Quote(string v) => v.IndexOfAny([' ', '\t', '&', '|', '<', '>']) >= 0 ? "\"" + v + "\"" : v;
        var parts = new List<string>();
        foreach (var p in pairs)
        {
            var key = (Text(p, "key") ?? "").Trim();
            var value = (Text(p, "value") ?? "").Trim();
            if (Bool(p, "ask") && value.Length == 0) continue;
            if (key.Length == 0 && value.Length == 0) continue;
            parts.Add(key.Length == 0 ? Quote(value) : value.Length == 0 ? key : key.EndsWith('=') ? key + Quote(value) : key + " " + Quote(value));
        }
        return string.Join(" ", parts);
    }

    // ---------------- agent ----------------

    private static void ImportAgents(SqliteConnection conn, string copy, Dictionary<string, string> workspaces, V1ImportReport report)
    {
        var root = Load(Path.Combine(copy, "agents.json"), report);
        if (root is not { } r) return;
        var store = new AgentStore(conn);
        foreach (var a in Array(r, "items"))
        {
            var name = Text(a, "name")?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                report.Add("Agent", "(không tên)", false, "Agent không có tên.");
                continue;
            }
            if (store.Find(name) is not null)
            {
                report.Add("Agent", name, false, "v2 đã có agent cùng tên; giữ bản v2.");
                continue;
            }
            var wsId = Text(a, "workspaceId");
            string? dir = null;
            if (!string.IsNullOrWhiteSpace(wsId) && !workspaces.TryGetValue(wsId, out dir))
            {
                report.Add("Agent", name, false, "Workspace của agent không chuyển được; không nới phạm vi thành cả máy.");
                continue;
            }
            var mode = AgentStore.ParseMode(Text(a, "runMode"));
            store.Add(name, dir, mode);
            var allow = Array(a, "allowRuns").Count();
            report.Add("Agent", name, true, $"{(dir is null ? "cả máy" : $"dự án `{dir}`")}, chế độ {AgentStore.ModeText(mode)}"
                + (allow > 0 ? $". {allow} lệnh \"luôn cho\" của v1 không chuyển (khác dạng lệnh), sẽ hỏi lại." : "")
                + ". Cấu hình MCP của client vẫn gọi Toolbox v1: đổi sang `toolbox mcp --agent " + name + "`.");
        }
    }

    // ---------------- JSON v1 ----------------

    private static JsonElement? Load(string path, V1ImportReport report)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var span = bytes.AsSpan();
            if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
            using var doc = JsonDocument.Parse(span.ToArray());
            return doc.RootElement.Clone();
        }
        catch (JsonException e)
        {
            report.Add("File", Path.GetFileName(path), false, "JSON hỏng: " + e.Message);
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    /// <summary>Từ điển của DataContractJsonSerializer: mặc định là mảng <c>[{"Key":…,"Value":…}]</c>; nhận cả dạng object.</summary>
    private static Dictionary<string, string> Map(JsonElement e, string name)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return map;
        if (v.ValueKind == JsonValueKind.Object)
            foreach (var p in v.EnumerateObject()) { if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString()!; }
        else if (v.ValueKind == JsonValueKind.Array)
            foreach (var kv in v.EnumerateArray())
                if (Text(kv, "Key") is { } k) map[k] = kv.TryGetProperty("Value", out var val) && val.ValueKind == JsonValueKind.String ? val.GetString()! : "";
        return map;
    }

    // ---------------- chữ ----------------

    private static string Join(string line, string extra) =>
        string.IsNullOrWhiteSpace(extra) ? line.Trim() : (line + " " + extra.Trim()).Trim();

    internal static string Slug(string text, string fallback)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            var c = ch is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(ch);
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var s = sb.ToString().Trim('-');
        return s.Length == 0 ? fallback : s.Length > 40 ? s[..40].TrimEnd('-') : s;
    }

    private static string Unique(string name, HashSet<string> used)
    {
        if (!used.Contains(name)) return name;
        for (var i = 2; ; i++)
            if (!used.Contains($"{name}-{i}")) return $"{name}-{i}";
    }

    private static string Str(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s)
            sb.Append(c switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(c) => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        return sb.Append('"').ToString();
    }

    private static string Comment(string s) => s.Replace('\n', ' ').Replace('\r', ' ');

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:@/+-]*$")]
    private static partial Regex SafeId();
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class MigrationJson : System.Text.Json.Serialization.JsonSerializerContext;
