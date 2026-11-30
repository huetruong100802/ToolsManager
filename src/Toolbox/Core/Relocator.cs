using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Toolbox.Core
{
    public enum RelocateMatch
    {
        /// <summary>Cùng tên, cùng dung lượng, cùng SHA-256 với fingerprint đã ghi: đúng file cũ, cập nhật đường dẫn không cần hỏi.</summary>
        Exact,

        /// <summary>Chỉ cùng tên file (có thể là bản khác): phải hỏi người dùng.</summary>
        SameName,
    }

    /// <summary>Một file tìm thấy có thể là file của tool bị mất.</summary>
    public sealed class RelocateCandidate
    {
        public string Path { get; set; }
        public RelocateMatch Match { get; set; }
        public long Size { get; set; }
        public DateTime LastWriteTime { get; set; }

        /// <summary>ProductName và FileVersion trong tài nguyên của file (exe, dll); null nếu không có. Giúp người dùng nhận ra đúng bản.</summary>
        public string ProductName { get; set; }
        public string FileVersion { get; set; }
    }

    public sealed class RelocateResult
    {
        /// <summary>File khớp fingerprint; null nếu không có.</summary>
        public RelocateCandidate Exact { get; set; }

        /// <summary>File cùng tên nhưng không khớp fingerprint (hoặc tool không có fingerprint), theo thứ tự tìm thấy.</summary>
        public List<RelocateCandidate> Candidates { get; } = new List<RelocateCandidate>();

        /// <summary>Hết hạn thời gian hoặc bị huỷ trước khi duyệt hết: có thể còn file chưa tìm tới.</summary>
        public bool Incomplete { get; set; }
    }

    /// <summary>
    /// Tìm lại file của tool khi đường dẫn đã đăng ký không còn (file bị dời, đổi thư mục cài). Lọc theo thứ tự rẻ tới đắt:
    /// tên file, rồi dung lượng, rồi SHA-256, nên chỉ đọc nội dung vài file còn lại sau hai bước đầu. Chỉ đọc đĩa, không sửa gì;
    /// cập nhật tool là việc của <see cref="Apply"/>.
    /// </summary>
    public static class Relocator
    {
        public static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(10);

        /// <summary>Số cấp thư mục tối đa dưới mỗi gốc tìm kiếm.</summary>
        private const int MaxDepth = 8;

        /// <summary>Số file tối đa được đọc để tính SHA-256 trong một lần tìm.</summary>
        private const int MaxHashes = 5;

        private const int MaxCandidates = 10;

        /// <summary>Thư mục không bao giờ chứa tool cần tìm mà lại rất nhiều file.</summary>
        private static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", ".git", "$Recycle.Bin", "WindowsApps",
        };

        /// <summary>Tool có thể tìm lại: tool file (không phải lệnh) có đường dẫn mà đường dẫn đó không còn.</summary>
        public static bool CanRelocate(ToolEntry tool) =>
            tool != null && !tool.IsCommand && !string.IsNullOrWhiteSpace(tool.Path) && !tool.PathExists;

        /// <summary>
        /// Các chỗ tìm mặc định, theo thứ tự ưu tiên: quanh đường dẫn cũ, Program Files (cả x86), %LOCALAPPDATA%\Programs, Downloads.
        /// Quanh đường dẫn cũ là thư mục cha của thư mục gần nhất còn tồn tại, để bắt cả trường hợp đổi tên thư mục cài; không bao giờ
        /// là gốc ổ đĩa, vì duyệt cả ổ thì quá lâu.
        /// </summary>
        public static IReadOnlyList<string> DefaultRoots(string oldPath)
        {
            var roots = new List<string>();
            var near = NearRoot(oldPath);
            if (near != null)
                roots.Add(near);

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            roots.Add(string.IsNullOrEmpty(localAppData) ? null : System.IO.Path.Combine(localAppData, "Programs"));
            roots.Add(string.IsNullOrEmpty(profile) ? null : System.IO.Path.Combine(profile, "Downloads"));

            return roots.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Thư mục cha của thư mục gần nhất còn tồn tại quanh <paramref name="oldPath"/>; null nếu chỉ còn gốc ổ đĩa.</summary>
        internal static string NearRoot(string oldPath)
        {
            string dir;
            try
            {
                dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Environment.ExpandEnvironmentVariables(oldPath ?? "")));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }
            while (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                dir = System.IO.Path.GetDirectoryName(dir);
            if (string.IsNullOrEmpty(dir) || IsDriveRoot(dir))
                return null;
            var parent = System.IO.Path.GetDirectoryName(dir);
            return string.IsNullOrEmpty(parent) || IsDriveRoot(parent) ? dir : parent;
        }

        private static bool IsDriveRoot(string dir) =>
            string.Equals(dir.TrimEnd('\\'), (System.IO.Path.GetPathRoot(dir) ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Tìm file của <paramref name="tool"/> trong <paramref name="roots"/> (theo thứ tự). Gặp file khớp fingerprint thì dừng ngay.
        /// Hết <paramref name="budget"/> hoặc bị huỷ thì trả về những gì đã thấy, kèm <see cref="RelocateResult.Incomplete"/>.
        /// </summary>
        public static RelocateResult Find(ToolEntry tool, IEnumerable<string> roots, TimeSpan budget, CancellationToken cancel)
        {
            var result = new RelocateResult();
            var expected = ParseFingerprint(tool.Fingerprint);
            var name = expected?.Name ?? System.IO.Path.GetFileName(tool.ResolvedPath);
            if (string.IsNullOrEmpty(name))
                return result;

            var clock = Stopwatch.StartNew();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hashes = 0;

            foreach (var root in roots)
            {
                var pending = new Stack<KeyValuePair<string, int>>();
                pending.Push(new KeyValuePair<string, int>(root, 0));
                while (pending.Count > 0)
                {
                    if (cancel.IsCancellationRequested || clock.Elapsed > budget)
                    {
                        result.Incomplete = true;
                        return result;
                    }

                    var current = pending.Pop();
                    string dir;
                    try
                    {
                        dir = System.IO.Path.GetFullPath(current.Key).TrimEnd('\\');
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                    {
                        continue;
                    }
                    if (!visited.Add(dir))
                        continue;

                    foreach (var file in FilesNamed(dir, name))
                    {
                        if (!seen.Add(file.FullName))
                            continue;
                        var candidate = new RelocateCandidate { Path = file.FullName, Size = file.Length, LastWriteTime = file.LastWriteTime, Match = RelocateMatch.SameName };
                        if (expected != null && file.Length == expected.Size && hashes < MaxHashes)
                        {
                            hashes++;
                            if (string.Equals(Hash(file.FullName), expected.Hash, StringComparison.OrdinalIgnoreCase))
                            {
                                candidate.Match = RelocateMatch.Exact;
                                Describe(candidate);
                                result.Exact = candidate;
                                return result;
                            }
                        }
                        if (result.Candidates.Count < MaxCandidates)
                        {
                            Describe(candidate);
                            result.Candidates.Add(candidate);
                        }
                    }

                    if (current.Value >= MaxDepth)
                        continue;
                    // Đẩy ngược để thư mục con được duyệt theo thứ tự tên.
                    foreach (var sub in SubDirectories(dir).Reverse())
                        pending.Push(new KeyValuePair<string, int>(sub, current.Value + 1));
                }
            }
            return result;
        }

        /// <summary>
        /// Trỏ tool tới file mới: đổi Path, đặt store=link (đây là file gốc người dùng đang có, không phải bản chép) và ghi fingerprint.
        /// Lưu như mọi lần sửa tools.json (khoá, trộn với bản trên đĩa, backup, changes.log). Trả về bản đã lưu.
        /// </summary>
        /// <exception cref="KeyNotFoundException">Tool vừa bị xoá ở nơi khác.</exception>
        public static ToolEntry Apply(ToolStore store, ToolEntry tool, string newPath, string fingerprint)
        {
            var copy = tool.Clone();
            copy.Path = newPath;
            copy.Store = StoreMode.Link;
            copy.Fingerprint = fingerprint ?? copy.Fingerprint;
            store.Update(copy);
            store.Save();
            return copy;
        }

        internal sealed class FingerprintParts
        {
            public string Name { get; set; }
            public long Size { get; set; }
            public string Hash { get; set; }
        }

        /// <summary>Tách fingerprint dạng <c>tên|dung lượng|sha256</c> (xem <see cref="Library.Fingerprint"/>); null nếu không đúng dạng.</summary>
        internal static FingerprintParts ParseFingerprint(string fingerprint)
        {
            var parts = (fingerprint ?? "").Split('|');
            if (parts.Length != 3 || parts[0].Length == 0 || parts[2].Length == 0 || !long.TryParse(parts[1], out var size))
                return null;
            return new FingerprintParts { Name = parts[0], Size = size, Hash = parts[2] };
        }

        private static IEnumerable<FileInfo> FilesNamed(string dir, string name)
        {
            try
            {
                // Mẫu tìm của Windows còn khớp cả tên ngắn 8.3, nên so lại tên đầy đủ.
                return new DirectoryInfo(dir).GetFiles(name)
                    .Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is ArgumentException)
            {
                return Enumerable.Empty<FileInfo>();
            }
        }

        private static IEnumerable<string> SubDirectories(string dir)
        {
            try
            {
                // Bỏ junction và symlink: tránh vòng lặp và tránh duyệt lại cùng một chỗ dưới tên khác.
                return new DirectoryInfo(dir).GetDirectories()
                    .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 && !Skipped.Contains(d.Name))
                    .Select(d => d.FullName)
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return Enumerable.Empty<string>();
            }
        }

        private static string Hash(string path)
        {
            try
            {
                return ParseFingerprint(Library.Fingerprint(path))?.Hash;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static void Describe(RelocateCandidate candidate)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(candidate.Path);
                candidate.ProductName = string.IsNullOrWhiteSpace(info.ProductName) ? null : info.ProductName.Trim();
                candidate.FileVersion = string.IsNullOrWhiteSpace(info.FileVersion) ? null : info.FileVersion.Trim();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FileNotFoundException)
            {
            }
        }
    }
}
