namespace Toolbox.Core.Catalog;

/// <summary>Các trường frontmatter của SKILL.md mà catalog dùng (chuẩn Agent Skills; trường bắt buộc: name, description).</summary>
public sealed record SkillMeta(string Name, string Description, bool Internal);

/// <summary>
/// Đọc frontmatter YAML ở đầu SKILL.md. Không dùng thư viện YAML: chỉ cần một tập con nhỏ (giá trị vô hướng một dòng,
/// chuỗi trong nháy đơn/kép, khối <c>|</c> và <c>&gt;</c>, và một cấp lồng cho <c>metadata.internal</c>).
/// Gặp cấu trúc ngoài tập con đó thì bỏ qua khoá đó, không đoán.
/// </summary>
public static class SkillFrontmatter
{
    public static SkillMeta? Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd() != "---") return null;
        var end = Array.FindIndex(lines, 1, l => l.TrimEnd() == "---");
        if (end < 0) return null;

        var top = new Dictionary<string, string>(StringComparer.Ordinal);
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < end; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            if (char.IsWhiteSpace(line[0])) continue; // dòng lồng không thuộc khoá đang đọc
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var raw = line[(colon + 1)..].Trim();

            if (raw is "|" or ">" or "|-" or ">-" or "|+" or ">+")
            {
                var block = new List<string>();
                while (i + 1 < end && (lines[i + 1].Length == 0 || char.IsWhiteSpace(lines[i + 1][0])))
                    block.Add(lines[++i].Trim());
                while (block.Count > 0 && block[^1].Length == 0) block.RemoveAt(block.Count - 1);
                top[key] = raw.StartsWith('|') ? string.Join('\n', block) : string.Join(' ', block.Where(b => b.Length > 0));
                continue;
            }
            if (raw.Length == 0)
            {
                // ánh xạ lồng một cấp: key:\n  child: value
                var nested = key == "metadata" ? metadata : null;
                while (i + 1 < end && lines[i + 1].Length > 0 && char.IsWhiteSpace(lines[i + 1][0]))
                {
                    var child = lines[++i].Trim();
                    var c = child.IndexOf(':');
                    if (nested is not null && c > 0) nested[child[..c].Trim()] = Scalar(child[(c + 1)..].Trim());
                }
                continue;
            }
            top[key] = Scalar(raw);
        }

        if (!top.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)) return null;
        top.TryGetValue("description", out var desc);
        var hidden = metadata.TryGetValue("internal", out var v) && v is "true" or "1";
        return new SkillMeta(name.Trim(), desc?.Trim() ?? "", hidden);
    }

    private static string Scalar(string raw)
    {
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
            return raw[1..^1].Replace("\\\"", "\"").Replace("\\n", "\n").Replace("\\\\", "\\");
        if (raw.Length >= 2 && raw[0] == '\'' && raw[^1] == '\'')
            return raw[1..^1].Replace("''", "'");
        var hash = raw.IndexOf(" #", StringComparison.Ordinal);
        return hash >= 0 ? raw[..hash].TrimEnd() : raw;
    }
}
