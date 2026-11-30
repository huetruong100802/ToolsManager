using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Toolbox.Core.Workspaces
{
    /// <summary>Một tool tìm thấy trong thư mục, kèm lý do để hiện cho người dùng.</summary>
    public sealed class Detection
    {
        public string Kind { get; set; }
        /// <summary>Thư mục chạy tương đối so với gốc; rỗng là gốc.</summary>
        public string Cwd { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>Kết quả một lần quét: các tool tìm thấy, và cờ <see cref="Truncated"/> nếu hết giờ trước khi xét hết.</summary>
    public sealed class DetectResult
    {
        public List<Detection> Detections { get; } = new List<Detection>();
        public bool Truncated { get; set; }
    }

    /// <summary>
    /// Nhìn file đánh dấu trong thư mục để đoán workspace dùng tool nào. Luật (file nào, quét mấy cấp) lấy từ
    /// <c>detect</c> của từng preset trong <see cref="ToolPresets"/>, nên tool mới nhận diện được mà không sửa code.
    /// <see cref="Detection.Kind"/> là kind của preset (cũng là Id của tool thư viện sinh từ preset).
    /// </summary>
    public static class WorkspaceDetector
    {
        private static readonly HashSet<string> SkipFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", ".git", "bin", "obj", ".vs", ".idea", "dist", "packages", "target", ".venv", "venv", ".next", "out",
        };

        /// <summary>Thư mục rác (build, phụ thuộc, công cụ) hoặc thư mục ẩn, không quét. Dùng chung với các bộ đọc nguồn lệnh.</summary>
        internal static bool IsSkipped(string folderName) =>
            string.IsNullOrEmpty(folderName) || SkipFolders.Contains(folderName) || folderName.StartsWith(".");

        /// <summary>Hạn thời gian mặc định của một lần quét, để monorepo lớn không làm treo màn hình hay cuộc gọi MCP.</summary>
        public static readonly TimeSpan DefaultBudget = TimeSpan.FromMilliseconds(300);

        /// <summary>Độ sâu lớn nhất <c>detect.depth</c> được khai (gốc là 0).</summary>
        public const int MaxDepth = 3;

        /// <summary>Mỗi tool lấy đúng một lần: thư mục đầu tiên (gốc trước, rồi rộng trước theo tên) có file đánh dấu.</summary>
        public static IReadOnlyList<Detection> Detect(string folder) => DetectAll(folder).Detections;

        /// <summary>
        /// Như <see cref="Detect(string)"/> nhưng có hạn thời gian (<see cref="DefaultBudget"/> nếu không truyền). Hết giờ thì dừng,
        /// trả những gì đã thấy và <see cref="DetectResult.Truncated"/> = true, không ném lỗi.
        /// </summary>
        public static DetectResult DetectAll(string folder, TimeSpan? budget = null)
        {
            var result = new DetectResult();
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return result;
            var limit = budget ?? DefaultBudget;
            var clock = Stopwatch.StartNew();

            foreach (var tool in ToolPresets.All)
            {
                if (tool.Detect == null)
                    continue;
                foreach (var dir in Candidates(folder, tool.Detect.Depth))
                {
                    if (clock.Elapsed > limit)
                    {
                        result.Truncated = true;
                        return result;
                    }
                    var marker = FindMarker(dir, tool.Detect.Patterns);
                    if (marker == null)
                        continue;
                    var entries = tool.ActionsFrom != null && (tool.Detect.RequireActions || IsFrom(tool.ActionsFrom.Source, marker))
                        ? ToolCatalog.ReadSource(dir, tool.ActionsFrom.Source).Count
                        : 0;
                    if (tool.Detect.RequireActions && tool.ActionsFrom != null && entries == 0)
                        continue;

                    var cwd = Relative(folder, dir);
                    var what = entries == 0 ? "" : IsFrom(tool.ActionsFrom.Source, marker) ? $" với {entries} mục" : $", đọc được {entries} lệnh";
                    result.Detections.Add(new Detection
                    {
                        Kind = tool.Kind,
                        Cwd = cwd,
                        Reason = "Thấy " + marker + what + (cwd.Length > 0 ? $", thư mục chạy {cwd}\\" : ""),
                    });
                    break;
                }
            }

            return result;
        }

        /// <summary>Tên workspace gợi ý: tên thư mục.</summary>
        public static string SuggestName(string folder) =>
            new DirectoryInfo(Path.GetFullPath(folder)).Name;

        /// <summary>Nguồn đọc từ đúng file đánh dấu vừa tìm thấy.</summary>
        private static bool IsFrom(ValueSource source, string marker) =>
            source?.File != null && string.Equals(source.File, marker, StringComparison.OrdinalIgnoreCase);

        /// <summary>Tên file khớp đầu tiên trong danh sách mẫu (có <c>*</c> thì là glob); null nếu không có.</summary>
        private static string FindMarker(string dir, IReadOnlyList<string> patterns)
        {
            foreach (var pattern in patterns)
            {
                if (pattern.IndexOf('*') >= 0)
                {
                    var file = Directory.GetFiles(dir, pattern).FirstOrDefault();
                    if (file != null)
                        return Path.GetFileName(file);
                }
                else if (File.Exists(Path.Combine(dir, pattern)) || Directory.Exists(Path.Combine(dir, pattern)))
                {
                    return pattern;
                }
            }
            return null;
        }

        /// <summary>Gốc rồi thư mục con tới <paramref name="depth"/> cấp, rộng trước, theo tên, bỏ thư mục rác và thư mục không đọc được.</summary>
        private static IEnumerable<string> Candidates(string folder, int depth)
        {
            var level = new List<string> { folder };
            for (var i = 0; i <= depth && level.Count > 0; i++)
            {
                foreach (var dir in level)
                    yield return dir;
                if (i == depth)
                    yield break;
                var next = new List<string>();
                foreach (var dir in level)
                {
                    try
                    {
                        next.AddRange(Directory.GetDirectories(dir)
                            .Where(d => !IsSkipped(Path.GetFileName(d)))
                            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                    }
                }
                level = next;
            }
        }

        private static string Relative(string root, string dir)
        {
            var rel = dir.Substring(root.TrimEnd('\\', '/').Length).TrimStart('\\', '/');
            return rel;
        }
    }
}
