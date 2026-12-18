using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Toolbox.Core.Projects;

/// <summary>Một stack tìm thấy: mã stack, thư mục tương đối so với gốc ("" là gốc), file đánh dấu, lý do để hiện cho người dùng.</summary>
public sealed record StackDetection(string Stack, string Dir, string Marker, string Reason);

/// <summary>Kết quả quét; <see cref="Truncated"/> khi hết giờ trước khi xét hết (monorepo lớn).</summary>
public sealed record StackScan(IReadOnlyList<StackDetection> Detections, bool Truncated);

/// <summary>
/// Phát hiện stack trong thư mục dự án (R-44). Thuật toán chuyển từ v1 <c>WorkspaceDetector</c>: file đánh dấu theo mẫu, quét gốc rồi
/// thư mục con rộng trước theo tên tới <c>depth</c> cấp, bỏ thư mục rác/ẩn, có hạn thời gian. Mỗi stack lấy thư mục đầu tiên có dấu.
/// v2 thêm kiểm nội dung (Spring Boot, Android, MAUI) để phân biệt các stack dùng chung file đánh dấu.
/// </summary>
public static partial class StackDetector
{
    /// <summary>Luật một stack: mẫu file (có <c>*</c> là glob), độ sâu, và điều kiện trên nội dung file đánh dấu (nếu có).</summary>
    private sealed record Rule(string Stack, string[] Patterns, int Depth, Func<string, bool>? Content = null, string? Excludes = null);

    private static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "bin", "obj", ".vs", ".idea", "dist", "packages", "target", ".venv", "venv", ".next", "out", "build", ".gradle",
    };

    public static readonly TimeSpan DefaultBudget = TimeSpan.FromMilliseconds(300);
    public const int MaxDepth = 3;

    // Thứ tự có nghĩa: MAUI trước .NET, Android và Spring trước khi coi build.gradle là Java thường (không có stack "java" trơn).
    private static readonly Rule[] Rules =
    [
        new("maui", ["*.csproj"], 1, text => text.Contains("<UseMaui>true</UseMaui>", StringComparison.OrdinalIgnoreCase)),
        new("dotnet", ["*.slnx", "*.sln", "*.csproj"], 1, Excludes: "maui"),
        new("angular", ["angular.json"], 1),
        new("spring-maven", ["pom.xml"], 1, text => text.Contains("spring-boot", StringComparison.Ordinal)),
        new("android", ["build.gradle.kts", "build.gradle"], 1, text => text.Contains("com.android.application", StringComparison.Ordinal) || text.Contains("com.android.library", StringComparison.Ordinal)),
        new("spring-gradle", ["build.gradle.kts", "build.gradle"], 1, text => text.Contains("org.springframework.boot", StringComparison.Ordinal)),
        new("go", ["go.mod"], 1),
        new("rust", ["Cargo.toml"], 1),
    ];

    /// <summary>Tên hiển thị của stack.</summary>
    public static string DisplayName(string stack) => stack switch
    {
        "dotnet" => ".NET",
        "maui" => ".NET MAUI",
        "angular" => "Angular",
        "spring-maven" => "Spring Boot (Maven)",
        "spring-gradle" => "Spring Boot (Gradle)",
        "android" => "Android (Gradle)",
        "go" => "Go",
        "rust" => "Rust",
        _ => stack,
    };

    public static StackScan Detect(string root, TimeSpan? budget = null)
    {
        var found = new List<StackDetection>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return new(found, false);
        root = Path.GetFullPath(root);
        var limit = budget ?? DefaultBudget;
        var clock = Stopwatch.StartNew();

        foreach (var rule in Rules)
        {
            if (rule.Excludes is { } ex && found.Any(f => f.Stack == ex)) continue;
            foreach (var dir in Candidates(root, rule.Depth))
            {
                if (clock.Elapsed > limit) return new(found, true);
                var marker = FindMarker(dir, rule);
                if (marker is null) continue;
                var rel = Path.GetRelativePath(root, dir) is "." ? "" : Path.GetRelativePath(root, dir).Replace('\\', '/');
                found.Add(new(rule.Stack, rel, marker, $"Thấy {(rel.Length > 0 ? rel + "/" : "")}{marker}"));
                break;
            }
        }
        return new(found, false);
    }

    private static string? FindMarker(string dir, Rule rule)
    {
        foreach (var pattern in rule.Patterns)
        {
            IEnumerable<string> files;
            try
            {
                files = pattern.Contains('*')
                    ? Directory.GetFiles(dir, pattern).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    : File.Exists(Path.Combine(dir, pattern)) ? [Path.Combine(dir, pattern)] : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
                if (rule.Content is null || rule.Content(ReadHead(f))) return Path.GetFileName(f);
        }
        return null;
    }

    /// <summary>Đọc tối đa 256 KB đầu file (file build thật nhỏ hơn nhiều; tránh đọc file khổng lồ).</summary>
    private static string ReadHead(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            var buf = new byte[Math.Min(s.Length, 256 * 1024)];
            var n = s.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
            return System.Text.Encoding.UTF8.GetString(buf, 0, n);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    internal static bool IsSkipped(string name) => string.IsNullOrEmpty(name) || SkipFolders.Contains(name) || name.StartsWith('.');

    private static IEnumerable<string> Candidates(string root, int depth)
    {
        var level = new List<string> { root };
        for (var i = 0; i <= depth && level.Count > 0; i++)
        {
            foreach (var d in level) yield return d;
            if (i == depth) yield break;
            var next = new List<string>();
            foreach (var d in level)
            {
                try { next.AddRange(Directory.GetDirectories(d).Where(x => !IsSkipped(Path.GetFileName(x))).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            level = next;
        }
    }

    // ---------------- phiên bản ghim sẵn trong dự án ----------------

    /// <summary>Major SDK trong <c>global.json</c> (<c>"version": "10.0.100"</c> → "10").</summary>
    internal static string? DotnetVersion(string dir) =>
        ReadIf(Path.Combine(dir, "global.json")) is { } t && SdkVersion().Match(t) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>Dòng <c>go 1.23</c> trong <c>go.mod</c> → "1.23".</summary>
    internal static string? GoVersion(string dir) =>
        ReadIf(Path.Combine(dir, "go.mod")) is { } t && GoLine().Match(t) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>Major trong <c>.nvmrc</c>/<c>.node-version</c> ("v22.3.0" → "22"; "lts/*" → "lts").</summary>
    internal static string? NodeVersion(string dir)
    {
        foreach (var f in new[] { ".nvmrc", ".node-version" })
            if (ReadIf(Path.Combine(dir, f))?.Trim() is { Length: > 0 } v)
                return v.StartsWith("lts", StringComparison.OrdinalIgnoreCase) ? "lts" : NodeMajor().Match(v) is { Success: true } m ? m.Groups[1].Value : null;
        return null;
    }

    /// <summary>Java: <c>&lt;java.version&gt;21&lt;/java.version&gt;</c> (Maven) hoặc <c>JavaLanguageVersion.of(21)</c> (Gradle toolchain).</summary>
    internal static string? JavaVersion(string dir)
    {
        foreach (var f in new[] { "pom.xml", "build.gradle.kts", "build.gradle" })
            if (ReadIf(Path.Combine(dir, f)) is { } t && (MavenJava().Match(t) is { Success: true } m1 ? m1 : GradleJava().Match(t)) is { Success: true } m)
                return m.Groups[1].Value;
        return null;
    }

    private static string? ReadIf(string path) => File.Exists(path) ? ReadHead(path) : null;

    [GeneratedRegex("\"version\"\\s*:\\s*\"(\\d+)\\.")]
    private static partial Regex SdkVersion();

    [GeneratedRegex(@"^go\s+(\d+\.\d+)", RegexOptions.Multiline)]
    private static partial Regex GoLine();

    [GeneratedRegex(@"^v?(\d+)")]
    private static partial Regex NodeMajor();

    [GeneratedRegex(@"<java\.version>\s*(\d+)\s*</java\.version>")]
    private static partial Regex MavenJava();

    [GeneratedRegex(@"JavaLanguageVersion\.of\(\s*(\d+)\s*\)")]
    private static partial Regex GradleJava();
}
