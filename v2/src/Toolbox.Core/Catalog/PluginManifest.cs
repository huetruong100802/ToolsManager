using System.Text.Json;

namespace Toolbox.Core.Catalog;

/// <summary>
/// Đường dẫn skill cục bộ khai trong manifest plugin của một repo, chép theo <c>getPluginSkillPaths</c>
/// (vercel-labs/skills src/skills/plugin-manifest.ts, MIT): đọc <c>.claude-plugin/marketplace.json</c> (các plugin có
/// <c>source</c> bỏ trống hoặc là đường dẫn <c>./</c>, nối với <c>metadata.pluginRoot</c>) và <c>.claude-plugin/plugin.json</c>
/// (plugin ở gốc). Với mỗi plugin: từng mục <c>skills</c> bắt đầu bằng <c>./</c>, rồi <c>&lt;plugin&gt;/skills</c>.
/// Đường dẫn ra ngoài repo bị bỏ. File hỏng thì coi như không có.
/// </summary>
internal static class PluginManifest
{
    public static List<string> SkillPaths(string repoRoot)
    {
        var dirs = new List<string>();
        foreach (var (pluginBase, skills) in LocalPlugins(repoRoot))
        {
            foreach (var s in skills)
            {
                if (!IsLocal(s)) continue;
                var dir = Path.GetFullPath(Path.Combine(pluginBase, s));
                if (IsContained(dir, repoRoot)) dirs.Add(dir);
            }
            dirs.Add(Path.GetFullPath(Path.Combine(pluginBase, "skills")));
        }
        return dirs;
    }

    /// <summary>Spec plugin của Claude Code yêu cầu đường dẫn cục bộ bắt đầu bằng <c>./</c>.</summary>
    internal static bool IsLocal(string path) => path.StartsWith("./", StringComparison.Ordinal);

    internal static bool IsContained(string target, string root)
    {
        var b = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var t = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);
        return t == b || t.StartsWith(b + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static IEnumerable<(string PluginBase, List<string> Skills)> LocalPlugins(string repoRoot)
    {
        var market = ReadJson(repoRoot, Path.Combine(".claude-plugin", "marketplace.json"));
        if (market is { } m && m.ValueKind == JsonValueKind.Object)
        {
            string? pluginRoot = null;
            var rootOk = true;
            if (m.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                && meta.TryGetProperty("pluginRoot", out var pr))
            {
                pluginRoot = pr.ValueKind == JsonValueKind.String ? pr.GetString() : null;
                rootOk = pluginRoot is not null && IsLocal(pluginRoot);
            }
            if (rootOk && m.TryGetProperty("plugins", out var plugins) && plugins.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in plugins.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    string source = "";
                    if (p.TryGetProperty("source", out var src))
                    {
                        if (src.ValueKind != JsonValueKind.String || !IsLocal(src.GetString()!)) continue; // nguồn từ xa: bỏ
                        source = src.GetString()!;
                    }
                    var pluginBase = Path.GetFullPath(Path.Combine(repoRoot, pluginRoot ?? "", source));
                    if (IsContained(pluginBase, repoRoot)) yield return (pluginBase, Skills(p));
                }
            }
        }

        var single = ReadJson(repoRoot, Path.Combine(".claude-plugin", "plugin.json"));
        if (single is { ValueKind: JsonValueKind.Object } sp) yield return (Path.GetFullPath(repoRoot), Skills(sp));
    }

    private static List<string> Skills(JsonElement plugin)
    {
        var list = new List<string>();
        if (plugin.TryGetProperty("skills", out var s) && s.ValueKind == JsonValueKind.Array)
            foreach (var e in s.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String) list.Add(e.GetString()!);
        return list;
    }

    private static JsonElement? ReadJson(string repoRoot, string relative)
    {
        var file = Path.Combine(repoRoot, relative);
        try
        {
            if (!File.Exists(file)) return null;
            var info = new FileInfo(file);
            if (info.LinkTarget is not null && !IsContained(info.ResolveLinkTarget(true)!.FullName, repoRoot)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.Clone();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
}
