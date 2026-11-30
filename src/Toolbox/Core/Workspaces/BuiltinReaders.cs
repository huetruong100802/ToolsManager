using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Toolbox.Core.AgentClients;

namespace Toolbox.Core.Workspaces
{
    /// <summary>
    /// Bộ đọc dựng sẵn cho file mà <c>jsonPath</c>/<c>pattern</c> của catalog không đủ (đăng ký trong <see cref="SourceReaders"/>).
    /// Tất cả chỉ đọc, nhận thư mục chạy, và trả lệnh đầy đủ cho từng mục. File hỏng thì rỗng; mục lạ thì bỏ, không đoán.
    /// </summary>
    internal static class BuiltinReaders
    {
        public const string LaunchSettings = "launchSettings";
        public const string ComposeServices = "composeServices";
        public const string VsCodeTasks = "vscodeTasks";

        /// <summary>Số cấp thư mục dưới thư mục chạy mà <see cref="ReadLaunchSettings"/> tìm project (src\Api là 2 cấp).</summary>
        internal const int LaunchDepth = 3;

        /// <summary>Số service tối đa sinh lệnh <c>up:&lt;service&gt;</c>, để repo nhiều service không làm danh sách quá dài.</summary>
        internal const int MaxComposeServices = 10;

        private static readonly Regex UnsafeIdChars = new Regex(@"[^A-Za-z0-9:_.\-@]+", RegexOptions.Compiled);

        /// <summary>Tên hiển thị (profile, label) thành id an toàn: bỏ dấu, chữ thường, ký tự lạ thành <c>-</c>; rỗng thì null.</summary>
        internal static string ToId(string text)
        {
            var id = UnsafeIdChars.Replace(Text.Fold((text ?? "").Trim()), "-").Trim('-', '.', ':');
            return id.Length == 0 ? null : id;
        }

        private static string Quote(string value) => "\"" + value + "\"";

        // ---------------------------------------------------------------- launchSettings.json

        /// <summary>
        /// Mỗi profile <c>"commandName": "Project"</c> trong <c>&lt;project&gt;\Properties\launchSettings.json</c> (tìm tới
        /// <see cref="LaunchDepth"/> cấp, bỏ thư mục rác) là một mục <c>&lt;project&gt;:&lt;profile&gt;</c> chạy
        /// <c>dotnet run --project "&lt;dir&gt;" --launch-profile "&lt;profile&gt;"</c>. IIS Express, Docker... bị bỏ vì <c>dotnet run</c>
        /// không chạy được chúng. Mô tả là <c>applicationUrl</c> nếu có.
        /// </summary>
        public static IReadOnlyList<SourceItem> ReadLaunchSettings(string root)
        {
            var items = new List<SourceItem>();
            foreach (var dir in Breadth(root, LaunchDepth))
            {
                var file = Path.Combine(dir, "Properties", "launchSettings.json");
                if (!File.Exists(file))
                    continue;
                var profiles = Get(ReadJsonc(file), "profiles") as Dictionary<string, object>;
                if (profiles == null)
                    continue;

                var rel = Relative(root, dir);
                var project = Path.GetFileName(dir.TrimEnd('\\', '/'));
                foreach (var pair in profiles)
                {
                    var profile = pair.Value as Dictionary<string, object>;
                    if (profile == null || !string.Equals(Get(profile, "commandName") as string, "Project", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var id = ToId(project + ":" + pair.Key);
                    if (id == null)
                        continue;
                    var command = "dotnet run " + (rel.Length > 0 ? "--project " + Quote(rel) + " " : "") + "--launch-profile " + Quote(pair.Key);
                    items.Add(new SourceItem(id, command, Get(profile, "applicationUrl") as string));
                }
            }
            return items;
        }

        // ---------------------------------------------------------------- compose

        /// <summary>Tên file compose theo đúng thứ tự Docker Compose tự chọn khi không có <c>-f</c>.</summary>
        internal static readonly string[] ComposeFiles = { "compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml" };

        /// <summary>
        /// Service trong file compose ở thư mục chạy thành các mục <c>up</c>, <c>down</c> và <c>up:&lt;service&gt;</c> (tối đa
        /// <see cref="MaxComposeServices"/>). Không có service nào thì rỗng. Không cần <c>-f</c> vì file nằm đúng chỗ Compose tự tìm.
        /// </summary>
        public static IReadOnlyList<SourceItem> ReadComposeServices(string root)
        {
            var file = ComposeFiles.Select(f => Path.Combine(root, f)).FirstOrDefault(File.Exists);
            if (file == null)
                return new SourceItem[0];
            var services = ComposeServiceNames(File.ReadAllLines(file, Encoding.UTF8));
            if (services.Count == 0)
                return new SourceItem[0];

            var items = new List<SourceItem>
            {
                new SourceItem("up", "docker compose up", "Bật mọi service: " + string.Join(", ", services)),
                new SourceItem("down", "docker compose down", "Tắt và gỡ các container của compose"),
            };
            items.AddRange(services.Take(MaxComposeServices).Select(s => new SourceItem("up:" + s, "docker compose up " + s, "Chỉ bật " + s)));
            return items;
        }

        private static readonly Regex ComposeKey = new Regex(@"^(\s*)[""']?([A-Za-z0-9][A-Za-z0-9_.\-]*)[""']?\s*:(\s|$)", RegexOptions.Compiled);

        /// <summary>
        /// Khoá ở mức thụt lề đầu tiên dưới <c>services:</c> (cột 0). Quét theo dòng, không cần parser YAML: chấp nhận thụt 2 hay 4
        /// dấu cách, bỏ comment và dòng trống, dừng khi gặp khoá khác ở cột 0 (<c>volumes:</c>, <c>networks:</c>...).
        /// </summary>
        internal static List<string> ComposeServiceNames(IEnumerable<string> lines)
        {
            var names = new List<string>();
            var inServices = false;
            var level = -1;
            foreach (var raw in lines)
            {
                var line = raw.TrimEnd();
                var trimmed = line.TrimStart();
                if (trimmed.Length == 0 || trimmed.StartsWith("#"))
                    continue;
                var indent = line.Length - trimmed.Length;
                if (indent == 0)
                {
                    inServices = Regex.IsMatch(line, @"^services\s*:\s*(#.*)?$");
                    level = -1;
                    continue;
                }
                if (!inServices)
                    continue;
                if (level < 0)
                    level = indent;
                if (indent != level)
                    continue;
                var match = ComposeKey.Match(line);
                if (match.Success && !names.Contains(match.Groups[2].Value))
                    names.Add(match.Groups[2].Value);
            }
            return names;
        }

        // ---------------------------------------------------------------- .vscode/tasks.json

        /// <summary>
        /// Task trong <c>.vscode/tasks.json</c> (cho phép comment và dấu phẩy thừa như VS Code). Chỉ nhận task <c>type</c> là
        /// <c>shell</c> hoặc <c>process</c> có <c>command</c> là chuỗi; ưu tiên <c>windows.command</c>/<c>windows.args</c>.
        /// Bỏ task <c>npm</c> (nguồn npm đã có lệnh đó), task có <c>dependsOn</c> (workflow đang đóng băng), task đổi <c>options.cwd</c>,
        /// và task còn biến <c>${...}</c> ngoài <c>${workspaceFolder}</c> (thay bằng <c>.</c>). Id từ <c>label</c>, mô tả từ <c>detail</c>.
        /// </summary>
        public static IReadOnlyList<SourceItem> ReadVsCodeTasks(string root)
        {
            var file = Path.Combine(root, ".vscode", "tasks.json");
            if (!File.Exists(file))
                return new SourceItem[0];
            var tasks = Get(ReadJsonc(file), "tasks") as object[];
            if (tasks == null)
                return new SourceItem[0];

            var items = new List<SourceItem>();
            foreach (var task in tasks.OfType<Dictionary<string, object>>())
            {
                var type = Get(task, "type") as string;
                if (!string.Equals(type, "shell", StringComparison.OrdinalIgnoreCase) && !string.Equals(type, "process", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (Get(task, "dependsOn") != null)
                    continue;
                var cwd = Get(Get(task, "options") as Dictionary<string, object>, "cwd") as string;
                if (cwd != null && cwd.Trim() != "${workspaceFolder}" && cwd.Trim() != ".")
                    continue;

                var windows = Get(task, "windows") as Dictionary<string, object>;
                var command = (Get(windows, "command") ?? Get(task, "command")) as string;
                var args = (Get(windows, "args") ?? Get(task, "args")) as object[];
                if (string.IsNullOrWhiteSpace(command))
                    continue;
                var parts = new List<string> { Substitute(command.Trim()) };
                var ok = parts[0] != null;
                foreach (var arg in args ?? new object[0])
                {
                    var text = arg as string ?? Get(arg as Dictionary<string, object>, "value") as string;
                    var value = text == null ? null : Substitute(text);
                    if (value == null)
                    {
                        ok = false;
                        break;
                    }
                    parts.Add(value.IndexOf(' ') >= 0 && !value.StartsWith("\"") ? Quote(value) : value);
                }
                var id = ToId(Get(task, "label") as string);
                if (ok && id != null)
                    items.Add(new SourceItem(id, string.Join(" ", parts), Get(task, "detail") as string));
            }
            return items;
        }

        /// <summary>Thay <c>${workspaceFolder}</c> bằng <c>.</c>; còn biến <c>${...}</c> khác thì null (không đoán giá trị).</summary>
        private static string Substitute(string text)
        {
            var result = text.Replace("${workspaceFolder}", ".");
            return result.Contains("${") ? null : result;
        }

        // ---------------------------------------------------------------- chung

        private static Dictionary<string, object> ReadJsonc(string file)
        {
            try
            {
                var clean = JsonConfig.StripJsonc(File.ReadAllText(file, Encoding.UTF8), out _);
                return new JavaScriptSerializer().DeserializeObject(clean) as Dictionary<string, object>;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static object Get(Dictionary<string, object> map, string key) =>
            map != null && map.TryGetValue(key, out var value) ? value : null;

        /// <summary>Thư mục chạy và thư mục con tới <paramref name="depth"/> cấp, rộng trước, bỏ thư mục rác và thư mục ẩn.</summary>
        private static IEnumerable<string> Breadth(string root, int depth)
        {
            var level = new List<string> { root };
            for (var i = 0; i <= depth && level.Count > 0; i++)
            {
                foreach (var dir in level)
                    yield return dir;
                level = level.SelectMany(d =>
                    {
                        try { return Directory.GetDirectories(d); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new string[0]; }
                    })
                    .Where(d => !WorkspaceDetector.IsSkipped(Path.GetFileName(d)))
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        private static string Relative(string root, string dir) =>
            dir.Length <= root.TrimEnd('\\', '/').Length ? "" : dir.Substring(root.TrimEnd('\\', '/').Length).TrimStart('\\', '/');
    }
}
