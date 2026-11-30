using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>
    /// Ranh giới phụ thuộc (docs/TECHNOTE-REARCH-V2.md mục 1): <c>Core/</c> và <c>Mcp/</c> không phụ thuộc WPF hay WinForms,
    /// để logic lõi chạy được ở chế độ <c>--mcp</c> và test được mà không cần giao diện. Phần dùng WPF nằm ở <c>Ui/</c>, <c>Views/</c>.
    /// </summary>
    public class ArchitectureTests
    {
        private static readonly Regex WindowsRef = new Regex(@"\bSystem\.Windows\b", RegexOptions.Compiled);

        private static string SourceRoot()
        {
            for (var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "src", "Toolbox");
                if (File.Exists(Path.Combine(candidate, "Toolbox.csproj")))
                    return candidate;
            }
            return null;
        }

        [Theory]
        [InlineData("Core")]
        [InlineData("Mcp")]
        public void LoiKhongThamChieuWpf(string folder)
        {
            var root = SourceRoot();
            Assert.True(root != null, "Không tìm thấy src/Toolbox từ thư mục chạy test.");
            var files = Directory.GetFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories);
            Assert.NotEmpty(files);

            var offenders = files
                .SelectMany(f => File.ReadAllLines(f)
                    .Select((line, i) => new { File = f, Line = i + 1, Text = line.Trim() }))
                .Where(x => !x.Text.StartsWith("//", StringComparison.Ordinal) && WindowsRef.IsMatch(x.Text))
                .Select(x => $"{x.File.Substring(root.Length + 1)}:{x.Line}: {x.Text}")
                .ToList();

            Assert.True(offenders.Count == 0,
                $"{folder}/ không được dùng System.Windows (chuyển phần giao diện sang Ui/):\n" + string.Join("\n", offenders));
        }
    }
}
