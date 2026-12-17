namespace Toolbox.Core.Catalog;

/// <summary>Một skill tìm thấy trong repo. <see cref="RelativePath"/> là thư mục chứa SKILL.md, tính từ gốc repo, dấu <c>/</c>.</summary>
public sealed record FoundSkill(string RelativePath, SkillMeta Meta);

/// <summary>
/// Tìm SKILL.md trong một thư mục repo, chép theo <c>discoverSkills</c> của <c>vercel-labs/skills</c>
/// (src/skills/discovery.ts + plugin-manifest.ts, MIT; docs/creating-skills.md "Skill Discovery"):
/// <list type="number">
/// <item>gốc repo có SKILL.md thì chỉ trả skill đó;</item>
/// <item>con trực tiếp của gốc (sâu 1 cấp), rồi từng thư mục chứa trong <c>Data/skill-containers.txt</c> (sâu tối đa 3 cấp),
/// rồi đường dẫn skill khai trong <c>.claude-plugin/marketplace.json</c> / <c>plugin.json</c> (chỉ đường dẫn cục bộ <c>./</c>,
/// mỗi đường dẫn là thư mục skill hoặc cha của các <c>&lt;tên&gt;/SKILL.md</c>, cộng <c>&lt;plugin&gt;/skills</c>);</item>
/// <item>SKILL.md nông hơn che các SKILL.md lồng bên dưới; trùng tên thì lấy cái gặp trước;</item>
/// <item>không thấy gì thì tìm đệ quy toàn repo (bỏ cả <c>dist</c>, <c>build</c>).</item>
/// </list>
/// Skill có <c>metadata.internal: true</c> bị ẩn. Chưa làm: <c>skills.sh.json</c> (thư mục tuỳ chỉnh), nhóm skill theo plugin.
/// </summary>
public static class SkillDiscovery
{
    public const int MaxDepth = 3;
    private static readonly string[] ContainerSkipDirs = [".git", "node_modules", "__pycache__"];
    private static readonly string[] FallbackSkipDirs = [.. ContainerSkipDirs, "dist", "build"];

    internal static IReadOnlyList<string> Containers { get; } = LoadContainers();

    public static IReadOnlyList<FoundSkill> Find(string repoRoot)
    {
        var found = new List<FoundSkill>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        var root = Path.GetFullPath(repoRoot);

        if (TryAdd(root, root, found, names, seenFiles)) return Visible(found);

        foreach (var container in Containers)
        {
            if (container == ".") { WalkChildren(root, root, 1, 1, ContainerSkipDirs, found, names, seenFiles); continue; }
            var dir = Path.Combine(root, container);
            if (Directory.Exists(dir)) WalkChildren(root, dir, 1, MaxDepth, ContainerSkipDirs, found, names, seenFiles);
        }

        foreach (var dir in PluginManifest.SkillPaths(root))
        {
            if (!Directory.Exists(dir)) continue;
            if (TryAdd(root, dir, found, names, seenFiles)) continue;
            WalkChildren(root, dir, 1, 1, ContainerSkipDirs, found, names, seenFiles);
        }

        if (found.Count == 0) WalkChildren(root, root, 1, int.MaxValue, FallbackSkipDirs, found, names, seenFiles);
        return Visible(found);
    }

    private static List<FoundSkill> Visible(List<FoundSkill> found) => found.Where(f => !f.Meta.Internal).ToList();

    /// <summary>Xét từng thư mục con: có SKILL.md thì lấy và không đi sâu hơn nhánh đó; không thì đi tiếp tới <paramref name="maxDepth"/>.</summary>
    private static void WalkChildren(string root, string dir, int depth, int maxDepth, string[] skip,
        List<FoundSkill> found, HashSet<string> names, HashSet<string> seenFiles)
    {
        List<string> children;
        try { children = Directory.EnumerateDirectories(dir).Order(StringComparer.Ordinal).ToList(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return; }
        foreach (var child in children)
        {
            if (new DirectoryInfo(child).LinkTarget is not null) continue; // không đi theo liên kết (có thể ra ngoài repo)
            if (TryAdd(root, child, found, names, seenFiles)) continue;
            if (depth >= maxDepth || skip.Contains(Path.GetFileName(child))) continue;
            WalkChildren(root, child, depth + 1, maxDepth, skip, found, names, seenFiles);
        }
    }

    private static bool TryAdd(string root, string dir, List<FoundSkill> found, HashSet<string> names, HashSet<string> seenFiles)
    {
        var file = Path.Combine(dir, "SKILL.md");
        if (!File.Exists(file)) return false;
        if (!seenFiles.Add(Path.GetFullPath(file))) return true;
        var meta = SkillFrontmatter.Parse(File.ReadAllText(file));
        if (meta is null) return true; // có SKILL.md nhưng frontmatter hỏng: vẫn che thư mục con, không thêm
        if (names.Add(meta.Name))
        {
            var rel = Path.GetRelativePath(root, dir).Replace('\\', '/');
            found.Add(new FoundSkill(rel == "." ? "" : rel, meta));
        }
        return true;
    }

    private static List<string> LoadContainers()
    {
        var asm = typeof(SkillDiscovery).Assembly;
        var res = asm.GetManifestResourceNames().Single(n => n.EndsWith("skill-containers.txt", StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(res)!);
        return reader.ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
    }
}
