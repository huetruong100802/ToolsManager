using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Toolbox.Core.Workspaces
{
    /// <summary>
    /// Đọc lệnh từ file trong repo mà <c>jsonPath</c>/<c>pattern</c> của catalog không đủ: file khớp mẫu (<see cref="Glob"/>) và
    /// các bộ đọc viết bằng code chọn theo tên (<see cref="Read"/>). Mọi hàm chỉ đọc, không ném lỗi: file thiếu hoặc hỏng thì rỗng.
    /// </summary>
    public static class SourceReaders
    {
        private static readonly ConcurrentDictionary<string, Func<string, IReadOnlyList<SourceItem>>> Readers =
            new ConcurrentDictionary<string, Func<string, IReadOnlyList<SourceItem>>>(StringComparer.OrdinalIgnoreCase)
            {
                [BuiltinReaders.LaunchSettings] = BuiltinReaders.ReadLaunchSettings,
                [BuiltinReaders.ComposeServices] = BuiltinReaders.ReadComposeServices,
                [BuiltinReaders.VsCodeTasks] = BuiltinReaders.ReadVsCodeTasks,
            };

        /// <summary>Tên các bộ đọc đang có, để báo lỗi catalog.</summary>
        public static IEnumerable<string> Names => Readers.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase);

        public static bool Exists(string name) => name != null && Readers.ContainsKey(name);

        /// <summary>Thêm bộ đọc (nhận thư mục chạy, trả các mục). Dùng cho bộ đọc dựng sẵn và cho test.</summary>
        internal static void Register(string name, Func<string, IReadOnlyList<SourceItem>> reader) => Readers[name] = reader;

        /// <summary>Các mục của bộ đọc <paramref name="name"/>; rỗng nếu không có bộ đọc đó hoặc nó lỗi.</summary>
        public static IReadOnlyList<SourceItem> Read(string name, string workingDirectory)
        {
            if (name == null || !Readers.TryGetValue(name, out var reader))
                return new SourceItem[0];
            try
            {
                return reader(workingDirectory) ?? new SourceItem[0];
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)
            {
                return new SourceItem[0];
            }
        }

        /// <summary>Số cấp thư mục mà <see cref="Glob"/> tìm trong mỗi thư mục khai báo: chính nó và thư mục con trực tiếp.</summary>
        internal const int GlobDepth = 2;

        /// <summary>
        /// Mỗi file khớp một trong <paramref name="globs"/> trong <paramref name="folders"/> (tối đa <see cref="GlobDepth"/> cấp) là một mục:
        /// Id là tên file bỏ đuôi (trùng thì thêm thư mục làm tiền tố, vd. <c>tools.reset</c>), lệnh theo đuôi file
        /// (<see cref="ScriptCommand"/>), mô tả là dòng comment đầu tiên trong 5 dòng đầu. File có đuôi không chạy được thì bỏ.
        /// </summary>
        public static IReadOnlyList<SourceItem> Glob(string workingDirectory, IReadOnlyList<string> globs, IReadOnlyList<string> folders,
            Func<string, bool> commandExists = null)
        {
            var found = new List<(string Rel, string Folder)>();
            if (string.IsNullOrEmpty(workingDirectory) || globs == null || !Directory.Exists(workingDirectory))
                return new SourceItem[0];
            commandExists = commandExists ?? Readiness.OnPath;

            foreach (var folder in folders ?? new[] { "" })
            {
                var start = Path.Combine(workingDirectory, folder ?? "");
                if (!Directory.Exists(start))
                    continue;
                foreach (var dir in Dirs(start, GlobDepth))
                    foreach (var pattern in globs)
                        foreach (var file in SafeFiles(dir, pattern).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                            if (!found.Any(f => string.Equals(f.Rel, Relative(workingDirectory, file), StringComparison.OrdinalIgnoreCase)))
                                found.Add((Relative(workingDirectory, file), folder ?? ""));
            }

            var items = new List<SourceItem>();
            var names = found.GroupBy(f => Path.GetFileNameWithoutExtension(f.Rel), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (var (rel, _) in found)
            {
                var command = ScriptCommand(rel, commandExists);
                if (command == null)
                    continue;
                var name = Path.GetFileNameWithoutExtension(rel);
                var id = names[name] > 1
                    ? (Path.GetDirectoryName(rel) ?? "").Replace('\\', '.').Replace('/', '.') + "." + name
                    : name;
                items.Add(new SourceItem(id.Replace(' ', '-'), command, Describe(Path.Combine(workingDirectory, rel))));
            }
            return items;
        }

        /// <summary>
        /// Lệnh chạy một script theo đuôi file, đường dẫn tương đối và luôn trong nháy: <c>.ps1</c> chạy bằng <c>pwsh</c> nếu có, không thì
        /// Windows PowerShell (kèm <c>-ExecutionPolicy Bypass</c>, chỉ cho tiến trình đó, vì mặc định nó chặn chạy file .ps1);
        /// <c>.cmd</c>/<c>.bat</c> chạy thẳng. Đuôi khác thì null.
        /// </summary>
        public static string ScriptCommand(string relativePath, Func<string, bool> commandExists)
        {
            var quoted = "\"" + relativePath + "\"";
            switch (Path.GetExtension(relativePath).ToLowerInvariant())
            {
                case ".ps1":
                    return commandExists("pwsh")
                        ? "pwsh -NoProfile -File " + quoted
                        : "powershell -NoProfile -ExecutionPolicy Bypass -File " + quoted;
                case ".cmd":
                case ".bat":
                    return quoted;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Dòng comment đầu tiên (<c>#</c>, <c>::</c>, <c>REM</c>, <c>//</c>) trong 5 dòng đầu, bỏ shebang, <c>#requires</c>, <c>@echo off</c>,
        /// <c>&lt;#</c> và nhãn <c>.SYNOPSIS</c>. Gặp dòng code trước khi có comment thì null. Cắt còn 200 ký tự.
        /// </summary>
        internal static string Describe(string file)
        {
            try
            {
                foreach (var raw in File.ReadLines(file, Encoding.UTF8).Take(5))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#!") || line.StartsWith("<#")
                        || line.StartsWith("#requires", StringComparison.OrdinalIgnoreCase)
                        || line.StartsWith("@echo", StringComparison.OrdinalIgnoreCase)
                        || line.StartsWith(".SYNOPSIS", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string text;
                    if (line.StartsWith("::") || line.StartsWith("//"))
                        text = line.Substring(2);
                    else if (line.StartsWith("#"))
                        text = line.Substring(1);
                    else if (line.StartsWith("REM ", StringComparison.OrdinalIgnoreCase) || line.Equals("REM", StringComparison.OrdinalIgnoreCase))
                        text = line.Substring(3);
                    else if (line.StartsWith("@REM ", StringComparison.OrdinalIgnoreCase))
                        text = line.Substring(4);
                    else
                        return null;   // dòng code: script không có comment mô tả ở đầu

                    text = text.Trim().TrimStart('#', ':', ' ').Trim();
                    if (text.Length > 0)
                        return text.Length > 200 ? text.Substring(0, 200) : text;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
            return null;
        }

        /// <summary>Thư mục <paramref name="start"/> và các thư mục con tới <paramref name="depth"/> cấp (tính cả nó), bỏ thư mục ẩn.</summary>
        private static IEnumerable<string> Dirs(string start, int depth)
        {
            var level = new List<string> { start };
            for (var i = 0; i < depth && level.Count > 0; i++)
            {
                foreach (var dir in level)
                    yield return dir;
                level = level.SelectMany(SafeDirs)
                    .Where(d => !Path.GetFileName(d).StartsWith("."))
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        private static IEnumerable<string> SafeDirs(string dir)
        {
            try { return Directory.GetDirectories(dir); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new string[0]; }
        }

        private static IEnumerable<string> SafeFiles(string dir, string pattern)
        {
            try
            {
                // GetFiles("*.ps1") của Windows còn khớp "x.ps1xml" (đuôi 3 ký tự khớp cả đuôi dài hơn), nên lọc lại bằng đuôi.
                var extension = Path.GetExtension(pattern);
                return Directory.GetFiles(dir, pattern)
                    .Where(f => extension.Length == 0 || extension.Contains("*") || string.Equals(Path.GetExtension(f), extension, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return new string[0]; }
        }

        private static string Relative(string root, string path) =>
            path.Substring(root.TrimEnd('\\', '/').Length).TrimStart('\\', '/');
    }
}
