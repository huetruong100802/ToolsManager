using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Toolbox.Core.Catalog;

/// <summary>Thông tin chung của một marketplace plugin.</summary>
public sealed record MarketplaceInfo(string Name, string Owner, string? Description, int Skipped);

/// <summary>
/// Đọc marketplace plugin của Claude Code (<c>.claude-plugin/marketplace.json</c>) để hiển thị (R-05). Không cài gì:
/// cài plugin là việc của CLI agent (<c>claude plugin install</c>), xem research §1 (UniGetUI).
/// Trường theo tài liệu "Plugin marketplaces" của Claude Code: bắt buộc <c>name</c>, <c>owner.name</c>, <c>plugins[]</c>;
/// mỗi plugin bắt buộc <c>name</c>, <c>source</c>. Mục plugin thiếu trường bắt buộc bị bỏ qua và đếm vào
/// <see cref="MarketplaceInfo.Skipped"/>; toàn bộ mục plugin gốc được giữ trong payload để hiển thị chi tiết.
/// </summary>
public static class MarketplaceCatalog
{
    public const string ManifestPath = ".claude-plugin/marketplace.json";

    public static string SourceId(string location) =>
        "marketplace:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(location)))[..12];

    public static (MarketplaceInfo Info, IReadOnlyList<CatalogRecord> Records) Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("marketplace.json phải là một object.");
        var name = Str(root, "name") ?? throw new FormatException("marketplace.json thiếu 'name'.");
        var owner = root.TryGetProperty("owner", out var o) && o.ValueKind == JsonValueKind.Object ? Str(o, "name") : null;
        if (owner is null) throw new FormatException("marketplace.json thiếu 'owner.name'.");
        if (!root.TryGetProperty("plugins", out var plugins) || plugins.ValueKind != JsonValueKind.Array)
            throw new FormatException("marketplace.json thiếu mảng 'plugins'.");
        var description = Str(root, "description")
            ?? (root.TryGetProperty("metadata", out var m) && m.ValueKind == JsonValueKind.Object ? Str(m, "description") : null);

        var records = new List<CatalogRecord>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var skipped = 0;
        var now = DateTimeOffset.UtcNow;
        foreach (var p in plugins.EnumerateArray())
        {
            var pname = p.ValueKind == JsonValueKind.Object ? Str(p, "name") : null;
            var hasSource = pname is not null && p.TryGetProperty("source", out var src)
                && (src.ValueKind == JsonValueKind.String || (src.ValueKind == JsonValueKind.Object && Str(src, "source") is not null));
            if (!hasSource || !names.Add(pname!)) { skipped++; continue; }
            records.Add(new CatalogRecord(CatalogKind.Plugin, pname!, Str(p, "version"), Str(p, "displayName"), Str(p, "description"),
                Payload(name, p), now));
        }
        return (new MarketplaceInfo(name, owner, description, skipped), records);
    }

    /// <summary>
    /// Mô tả ngắn nguồn của một plugin để hiển thị, ví dụ <c>./plugins/x</c>, <c>github:owner/repo</c>,
    /// <c>git-subdir:url#path</c>, <c>npm:@scope/pkg</c>. Loại lạ thì trả về tên loại.
    /// </summary>
    public static string DescribeSource(JsonElement source)
    {
        if (source.ValueKind == JsonValueKind.String) return source.GetString()!;
        if (source.ValueKind != JsonValueKind.Object) return "?";
        var kind = Str(source, "source") ?? "?";
        return kind switch
        {
            "github" => $"github:{Str(source, "repo")}",
            "url" => $"url:{Str(source, "url")}",
            "git-subdir" => $"git-subdir:{Str(source, "url")}#{Str(source, "path")}",
            "npm" => $"npm:{Str(source, "package")}",
            "archive" => $"archive:{Str(source, "url")}",
            _ => kind,
        };
    }

    /// <summary>
    /// Tải marketplace từ: thư mục cục bộ (đọc <see cref="ManifestPath"/>), file <c>.json</c>, URL http(s) tới file <c>.json</c>,
    /// hoặc URL repo git (clone nông vào <paramref name="cacheRoot"/>). Ghi đè toàn bộ mục của nguồn. Trả về số plugin.
    /// </summary>
    public static async Task<(MarketplaceInfo Info, int Count)> LoadAsync(CatalogStore store, string location, string cacheRoot,
        HttpClient? http = null, CancellationToken ct = default)
    {
        var id = SourceId(location);
        string json;
        if (Directory.Exists(location))
            json = await File.ReadAllTextAsync(Path.Combine(location, ManifestPath), ct);
        else if (File.Exists(location))
            json = await File.ReadAllTextAsync(location, ct);
        else if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                 && uri.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            using var own = http is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(60) } : null;
            json = await (http ?? own!).GetStringAsync(uri, ct);
        }
        else
        {
            var dir = Path.Combine(cacheRoot, id.Replace(':', '-'));
            if (Directory.Exists(dir)) GitSkillSource.DeleteDir(dir);
            Directory.CreateDirectory(cacheRoot);
            await GitSkillSource.Git(cacheRoot, ct, "clone", "--depth", "1", "--quiet", "--no-tags", "--", location, dir);
            var file = Path.Combine(dir, ManifestPath);
            if (!File.Exists(file)) throw new FileNotFoundException($"Repo không có {ManifestPath}.", file);
            json = await File.ReadAllTextAsync(file, ct);
        }

        var (info, records) = Parse(json);
        store.SaveSource(new CatalogSource(id, SourceKind.Marketplace, location, DateTimeOffset.UtcNow, null));
        return (info, store.ReplaceAll(id, records));
    }

    private static string Payload(string marketplace, JsonElement plugin)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("marketplace", marketplace);
            w.WritePropertyName("plugin");
            plugin.WriteTo(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
