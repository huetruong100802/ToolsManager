using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Toolbox.Core.Clients;

namespace Toolbox.Core.Install;

/// <summary>Thư mục skill của một client (vercel-labs/skills <c>src/agents/definitions.ts</c>, commit 1fce3040).</summary>
public sealed record SkillTarget(string ClientId, string ProjectDir, Func<string> GlobalDir);

/// <summary>Kết quả cài: các thư mục đã chép và hash <c>computedHash</c> của skills-lock.json v2.</summary>
public sealed record SkillInstallResult(string DirName, IReadOnlyList<string> Dirs, string Hash);

/// <summary>Trạng thái skill so với lock (skills <c>getLockedSkillState</c>).</summary>
public enum SkillState { Tracked, Missing, Modified }

/// <summary>
/// Cài skill bằng cách chép thư mục (T-212, R-14), theo cách <c>npx skills add --copy</c> của vercel-labs/skills 1.11.0 (MIT):
/// tên thư mục <c>sanitizeName</c>; bỏ <c>metadata.json</c>, <c>.git</c>, <c>__pycache__</c>, <c>__pypackages__</c>;
/// phạm vi dự án chép thêm vào thư mục chuẩn <c>.agents/skills/&lt;tên&gt;</c> và ghi <c>skills-lock.json</c> v2
/// (khoá sắp xếp, thụt 2, <c>installMode: "copy"</c>) để <c>npx skills</c> đọc được.
/// Hash: <c>skills/hash.ts hashSkillFiles</c> — SHA-256 qua các file sắp theo byte UTF-8 của đường dẫn, mỗi file
/// <c>path NUL len NUL content</c>, CRLF→LF với file không có byte NUL. Liên kết tượng trưng: chỉ theo khi đích nằm trong thư mục skill
/// (skills còn cho phép đích trong gốc bản clone; Toolbox không dùng gốc clone).
/// </summary>
public static partial class SkillInstaller
{
    public const string LockFile = "skills-lock.json";
    public const string CanonicalProjectDir = ".agents/skills";
    private static readonly HashSet<string> ExcludeFiles = ["metadata.json"];
    private static readonly HashSet<string> ExcludeDirs = [".git", "__pycache__", "__pypackages__"];

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string EnvHome(string env, string fallback)
    {
        var v = Environment.GetEnvironmentVariable(env)?.Trim();
        return string.IsNullOrEmpty(v) ? Path.Combine(Home, fallback) : v;
    }

    /// <summary>Bốn client có thư mục skill. Claude Desktop không có (skills không liệt kê).</summary>
    public static readonly IReadOnlyDictionary<string, SkillTarget> Targets = new Dictionary<string, SkillTarget>
    {
        ["claude-code"] = new("claude-code", ".claude/skills", () => Path.Combine(EnvHome("CLAUDE_CONFIG_DIR", ".claude"), "skills")),
        ["codex"] = new("codex", ".agents/skills", () => Path.Combine(Home, ".agents", "skills")),
        ["cursor"] = new("cursor", ".agents/skills", () => Path.Combine(Home, ".cursor", "skills")),
        // VS Code dùng skill qua GitHub Copilot ('github-copilot' trong skills).
        ["vscode"] = new("vscode", ".agents/skills", () => Path.Combine(Home, ".copilot", "skills")),
    };

    public static IReadOnlyList<string> TargetDirs(IEnumerable<string> clientIds, ClientScope scope, string dirName)
    {
        var dirs = new List<string>();
        void Add(string d) { var full = Path.GetFullPath(d); if (!dirs.Contains(full, PathComparer)) dirs.Add(full); }
        if (scope.Kind == ScopeKind.Project) Add(Path.Combine(scope.ProjectDir!, CanonicalProjectDir, dirName));
        foreach (var id in clientIds)
        {
            if (!Targets.TryGetValue(id, out var t)) throw new NotSupportedException($"Client '{id}' không có thư mục skill.");
            Add(scope.Kind == ScopeKind.Project ? Path.Combine(scope.ProjectDir!, t.ProjectDir, dirName) : Path.Combine(t.GlobalDir(), dirName));
        }
        return dirs;
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Chép skill ở <paramref name="sourceDir"/> (có <c>SKILL.md</c>) vào thư mục của các client.
    /// <paramref name="source"/>/<paramref name="sourceType"/> ghi vào lock như skills (<c>github</c> + <c>owner/repo</c>, hoặc <c>local</c> + đường dẫn).
    /// </summary>
    public static SkillInstallResult Install(string sourceDir, string skillName, IEnumerable<string> clientIds, ClientScope scope,
        string source, string sourceType)
    {
        if (!HasSkillMd(sourceDir)) throw new InvalidDataException($"Thư mục {sourceDir} không có SKILL.md.");
        var dirName = SanitizeName(skillName);
        var dirs = TargetDirs(clientIds, scope, dirName);
        var realSource = Path.GetFullPath(sourceDir);
        foreach (var dir in dirs)
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Copy(realSource, dir, realSource);
        }
        var hash = ComputeHash(dirs[0]);
        if (scope.Kind == ScopeKind.Project)
        {
            if (sourceType == "local") source = PortableLocalSource(source, scope.ProjectDir!);
            UpdateLock(scope.ProjectDir!, lockSkills =>
                lockSkills[dirName] = new JsonObject
                {
                    ["computedHash"] = hash,
                    ["installMode"] = "copy",
                    ["source"] = source,
                    ["sourceType"] = sourceType,
                });
        }
        return new SkillInstallResult(dirName, dirs, hash);
    }

    public static void Remove(string skillName, IEnumerable<string> clientIds, ClientScope scope)
    {
        var dirName = SanitizeName(skillName);
        foreach (var dir in TargetDirs(clientIds, scope, dirName))
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        if (scope.Kind == ScopeKind.Project) RemoveLockEntry(scope.ProjectDir!, dirName);
    }

    /// <summary>Bỏ mục khỏi <c>skills-lock.json</c> (không đụng thư mục).</summary>
    public static void RemoveLockEntry(string projectDir, string dirName)
    {
        if (File.Exists(Path.Combine(projectDir, LockFile))) UpdateLock(projectDir, lockSkills => lockSkills.Remove(dirName));
    }

    /// <summary>skills <c>getLockedSkillState</c>: thiếu SKILL.md là mất; hash rỗng hoặc khác là đã sửa.</summary>
    public static SkillState State(string dir, string? lockedHash)
    {
        if (!HasSkillMd(dir)) return SkillState.Missing;
        if (string.IsNullOrEmpty(lockedHash)) return SkillState.Modified;
        return ComputeHash(dir) == lockedHash ? SkillState.Tracked : SkillState.Modified;
    }

    /// <summary>Đọc <c>skills-lock.json</c> của dự án: tên → computedHash.</summary>
    public static IReadOnlyDictionary<string, string> ReadLock(string projectDir)
    {
        var skills = LoadLock(Path.Combine(projectDir, LockFile))["skills"]!.AsObject();
        return skills.ToDictionary(kv => kv.Key, kv => kv.Value?["computedHash"]?.GetValue<string>() ?? "");
    }

    /// <summary>Một mục <c>skills-lock.json</c> đầy đủ (để "Cài đủ" khôi phục skill thiếu, T-401).</summary>
    public sealed record LockEntry(string DirName, string Hash, string? Source, string? SourceType);

    /// <summary>Đọc mọi mục của <c>skills-lock.json</c>; không có file thì rỗng.</summary>
    public static IReadOnlyList<LockEntry> ReadLockEntries(string projectDir)
    {
        var path = Path.Combine(projectDir, LockFile);
        if (!File.Exists(path)) return [];
        return LoadLock(path)["skills"]!.AsObject().Select(kv => new LockEntry(kv.Key, (string?)kv.Value?["computedHash"] ?? "",
            (string?)kv.Value?["source"], (string?)kv.Value?["sourceType"])).ToList();
    }

    private static bool HasSkillMd(string dir) =>
        Directory.Exists(dir) && Directory.EnumerateFiles(dir).Any(f => Path.GetFileName(f).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase));

    private static bool Excluded(string name, bool isDirectory) => ExcludeFiles.Contains(name) || (isDirectory && ExcludeDirs.Contains(name));

    private static void Copy(string src, string dest, string root)
    {
        Directory.CreateDirectory(dest);
        foreach (var entry in new DirectoryInfo(src).EnumerateFileSystemInfos())
        {
            if (Resolve(entry, root) is not { } info) continue;
            var isDir = info is DirectoryInfo;
            if (Excluded(entry.Name, isDir)) continue;
            var target = Path.Combine(dest, entry.Name);
            if (isDir) Copy(info.FullName, target, root);
            else File.Copy(info.FullName, target, overwrite: true);
        }
    }

    /// <summary>Mục thật (đã theo liên kết nếu đích nằm trong <paramref name="root"/>); null nếu bỏ qua.</summary>
    private static FileSystemInfo? Resolve(FileSystemInfo entry, string root)
    {
        if (entry.LinkTarget is null) return entry is FileInfo or DirectoryInfo ? entry : null;
        FileSystemInfo? target;
        try { target = entry.ResolveLinkTarget(returnFinalTarget: true); }
        catch (IOException) { return null; }
        if (target is null || !target.Exists) return null;
        var full = Path.GetFullPath(target.FullName);
        var inside = full.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (!inside || full.Split(Path.DirectorySeparatorChar).Any(p => p.Equals(".git", StringComparison.OrdinalIgnoreCase))) return null;
        return target;
    }

    // ---------------- Hash (skills/hash.ts) ----------------

    public static string ComputeHash(string skillDir)
    {
        var root = Path.GetFullPath(skillDir);
        var files = new List<(byte[] Path, byte[] Content)>();
        Collect(root, "", root, files, new HashSet<string>(PathComparer));
        return HashFiles(files);
    }

    internal static string HashFiles(IEnumerable<(byte[] Path, byte[] Content)> files)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, content) in files.OrderBy(f => f.Path, ByteComparer.Instance))
        {
            var body = NormalizeLineEndings(content);
            sha.AppendData(path);
            sha.AppendData([0]);
            sha.AppendData(Encoding.ASCII.GetBytes(body.Length.ToString(CultureInfo.InvariantCulture)));
            sha.AppendData([0]);
            sha.AppendData(body);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private static void Collect(string dir, string prefix, string root, List<(byte[], byte[])> into, HashSet<string> ancestors)
    {
        if (!ancestors.Add(Path.GetFullPath(dir))) return;
        foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            if (Resolve(entry, root) is not { } info) continue;
            var isDir = info is DirectoryInfo;
            if (Excluded(entry.Name, isDir)) continue;
            var rel = prefix + entry.Name;
            if (isDir) Collect(info.FullName, rel + "/", root, into, [.. ancestors]);
            else into.Add((Encoding.UTF8.GetBytes(rel), File.ReadAllBytes(info.FullName)));
        }
    }

    /// <summary>CRLF → LF cho file văn bản (không có byte NUL).</summary>
    private static byte[] NormalizeLineEndings(byte[] content)
    {
        if (Array.IndexOf(content, (byte)0) >= 0) return content;
        var span = content.AsSpan();
        if (span.IndexOf("\r\n"u8) < 0) return content;
        var output = new List<byte>(content.Length);
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] == '\r' && i + 1 < content.Length && content[i + 1] == '\n') continue;
            output.Add(content[i]);
        }
        return [.. output];
    }

    private sealed class ByteComparer : IComparer<byte[]>
    {
        public static readonly ByteComparer Instance = new();
        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }

    // ---------------- Tên (skills/sanitize.ts sanitizeName) ----------------

    public static string SanitizeName(string name)
    {
        var normalized = name.ToLowerInvariant().Normalize(NormalizationForm.FormC);
        var sanitized = NonAsciiSafe().Replace(normalized, "-").Trim('.', '-');
        if (HasAsciiAlnum().IsMatch(sanitized)) return sanitized.Length > 255 ? sanitized[..255] : sanitized;
        var nonAscii = SanitizeNonAscii(normalized);
        if (nonAscii.Length > 0) return nonAscii;
        if (sanitized.Length > 0) return sanitized.Length > 255 ? sanitized[..255] : sanitized;
        return "unnamed-skill";
    }

    private static string SanitizeNonAscii(string normalized)
    {
        var cleaned = OrphanMarks().Replace(NotLetterMarkNumber().Replace(normalized, "-"), "$1");
        var sb = new StringBuilder();
        var bytes = 0;
        var e = StringInfo.GetTextElementEnumerator(cleaned);
        while (e.MoveNext())
        {
            var seg = e.GetTextElement();
            bytes += Encoding.UTF8.GetByteCount(seg);
            if (bytes > 255) break;
            sb.Append(seg);
        }
        return sb.ToString().TrimEnd('-');
    }

    [GeneratedRegex("[^a-z0-9._]+")]
    private static partial Regex NonAsciiSafe();

    [GeneratedRegex("[a-z0-9]")]
    private static partial Regex HasAsciiAlnum();

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}]+")]
    private static partial Regex NotLetterMarkNumber();

    [GeneratedRegex(@"(^|-)[\p{M}-]+")]
    private static partial Regex OrphanMarks();

    // ---------------- skills-lock.json (lock/local.ts + lock/file.ts) ----------------

    private static JsonObject LoadLock(string path)
    {
        if (!File.Exists(path)) return new JsonObject { ["skills"] = new JsonObject(), ["version"] = 2 };
        JsonNode? node;
        try { node = JsonNode.Parse(File.ReadAllText(path)); }
        catch (JsonException e) { throw new InvalidDataException($"{path} không phải JSON hợp lệ: {e.Message}", e); }
        if (node is not JsonObject o || o["skills"] is not JsonObject || o["version"] is not JsonValue v || !v.TryGetValue<int>(out var version))
            throw new InvalidDataException($"{path} thiếu \"version\" hoặc \"skills\".");
        if (version != 2)
            throw new InvalidDataException($"{path} là bản {version}; Toolbox chỉ ghi bản 2. Chạy `npx skills` một lần để nâng cấp file.");
        return o;
    }

    private static void UpdateLock(string projectDir, Action<JsonObject> change)
    {
        var path = Path.Combine(projectDir, LockFile);
        var root = LoadLock(path);
        change(root["skills"]!.AsObject());
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            SpecJson.WriteSorted(w, root);
        ms.WriteByte((byte)'\n');
        ConfigBackup.WriteAtomic(path, ms.ToArray());
    }

    /// <summary>lock/local.ts <c>getPortableLocalSource</c>: đường dẫn tương đối kiểu <c>./x</c>, <c>../x</c>, dấu <c>/</c>.</summary>
    internal static string PortableLocalSource(string source, string lockDir)
    {
        var abs = Path.GetFullPath(Path.IsPathRooted(source) ? source : Path.Combine(lockDir, source));
        var rel = Path.GetRelativePath(lockDir, abs);
        if (Path.IsPathRooted(rel)) return abs.Replace('\\', '/');
        var portable = rel.Replace('\\', '/');
        if (portable is "" or ".") return ".";
        if (portable == ".." || portable.StartsWith("../", StringComparison.Ordinal)) return portable;
        return "./" + portable;
    }
}
