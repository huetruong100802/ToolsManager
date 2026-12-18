using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Core.Catalog;

/// <summary>Một loại nguồn tìm thấy trong link người dùng dán, và số mục đã thêm.</summary>
public sealed record AddedSource(SourceKind Kind, string Location, int Count);

/// <summary>
/// "Dán link để thêm nguồn" (R-03, R-04, R-05 qua một ô). Toolbox chỉ tìm trong danh mục **có cách cài viết sẵn**; một repo GitHub bất kỳ
/// không nói nó cài thế nào, và Toolbox không đoán lệnh từ README (R-10). Nên link được nhận khi repo (hoặc file) có một trong:
/// <list type="bullet">
/// <item><c>server.json</c> ở gốc repo (nơi <c>mcp-publisher init</c> ghi, research §9) → nguồn catalog MCP riêng;</item>
/// <item>thư mục có <c>SKILL.md</c> (quy tắc tìm của <c>vercel-labs/skills</c>, T-105) → nguồn skill;</item>
/// <item><c>.claude-plugin/marketplace.json</c> (T-106) → marketplace plugin.</item>
/// </list>
/// Link file <c>.json</c> thì đọc thẳng: có <c>plugins</c> + <c>owner</c> là marketplace, còn lại là catalog <c>server.json</c>.
/// </summary>
public static partial class SourceAdder
{
    /// <summary>
    /// Chuẩn hoá link trang GitHub (<c>https://github.com/o/r</c>, <c>/tree/…</c>, <c>.git</c>) về link clone; file <c>blob</c> về raw.
    /// Link khác giữ nguyên.
    /// </summary>
    public static string Normalize(string location)
    {
        var l = location.Trim();
        var m = GitHubBlob().Match(l);
        if (m.Success) return $"https://raw.githubusercontent.com/{m.Groups[1].Value}/{m.Groups[2].Value}/{m.Groups[3].Value}/{m.Groups[4].Value}";
        m = GitHubRepo().Match(l);
        if (m.Success) return $"https://github.com/{m.Groups[1].Value}/{m.Groups[2].Value.TrimEnd('/')}";
        return l;
    }

    [GeneratedRegex(@"^https?://github\.com/([^/\s]+)/([^/\s]+)/blob/([^/\s]+)/(\S+\.json)$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubBlob();

    [GeneratedRegex(@"^https?://(?:www\.)?github\.com/([^/\s]+)/([^/\s#?]+?)(?:\.git)?(?:/tree/\S*)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubRepo();

    /// <summary>Thêm mọi loại nguồn tìm thấy. Không thấy loại nào thì ném với lời giải thích.</summary>
    public static async Task<IReadOnlyList<AddedSource>> AddAsync(CatalogStore store, string location, string cacheRoot,
        HttpClient? http = null, CancellationToken ct = default)
    {
        var loc = Normalize(location);
        if (loc.Length == 0) throw new ArgumentException("Chưa nhập link.");
        var isHttp = Uri.TryCreate(loc, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

        // File .json (link hoặc đường dẫn): đọc nội dung để biết loại.
        if (loc.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && (isHttp || File.Exists(loc)))
        {
            string json;
            if (isHttp)
            {
                using var own = http is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(60) } : null;
                json = await (http ?? own!).GetStringAsync(uri, ct);
            }
            else json = await File.ReadAllTextAsync(loc, ct);
            return [IsMarketplace(json)
                ? new AddedSource(SourceKind.Marketplace, loc, (await MarketplaceCatalog.LoadAsync(store, loc, cacheRoot, http, ct)).Count)
                : new AddedSource(SourceKind.Custom, loc, await CustomCatalog.LoadAsync(store, loc, http, ct))];
        }

        // Repo git (link hoặc thư mục): clone nông một lần để xem có gì.
        string dir;
        string? temp = null;
        if (Directory.Exists(loc)) dir = loc;
        else
        {
            Directory.CreateDirectory(cacheRoot);
            temp = dir = Path.Combine(cacheRoot, "probe-" + Guid.NewGuid().ToString("N")[..8]);
            try { await GitSkillSource.Git(cacheRoot, ct, "clone", "--depth", "1", "--quiet", "--no-tags", "--", loc, dir); }
            catch (InvalidOperationException e) { throw new InvalidOperationException($"Không clone được {loc}: {e.Message}", e); }
        }
        try
        {
            var found = new List<AddedSource>();
            var serverJson = Path.Combine(dir, "server.json");
            if (File.Exists(serverJson))
            {
                // Repo GitHub: nguồn trỏ file raw (làm mới được); repo khác: chép file vào bộ đệm của Toolbox.
                var m = GitHubRepo().Match(loc);
                string catalogLoc;
                if (m.Success) catalogLoc = $"https://raw.githubusercontent.com/{m.Groups[1].Value}/{m.Groups[2].Value}/HEAD/server.json";
                else
                {
                    catalogLoc = Path.Combine(cacheRoot, "server-json-" + CustomCatalog.SourceId(loc).Replace(':', '-') + ".json");
                    File.Copy(serverJson, catalogLoc, overwrite: true);
                }
                var records = CustomCatalog.Parse(await File.ReadAllTextAsync(serverJson, ct));
                var id = CustomCatalog.SourceId(catalogLoc);
                store.SaveSource(new CatalogSource(id, SourceKind.Custom, catalogLoc, DateTimeOffset.UtcNow, null));
                found.Add(new AddedSource(SourceKind.Custom, catalogLoc, store.ReplaceAll(id, records)));
            }
            if (File.Exists(Path.Combine(dir, MarketplaceCatalog.ManifestPath)))
                found.Add(new AddedSource(SourceKind.Marketplace, loc, (await MarketplaceCatalog.LoadAsync(store, loc, cacheRoot, http, ct)).Count));
            if (SkillDiscovery.Find(dir).Count > 0)
                found.Add(new AddedSource(SourceKind.GitSkill, loc, await GitSkillSource.SyncAsync(store, loc, cacheRoot, ct)));
            if (found.Count == 0)
                throw new InvalidOperationException(
                    "Repo này không có server.json, SKILL.md hay .claude-plugin/marketplace.json, nên không biết cài thế nào. " +
                    "Toolbox không đoán lệnh từ README: xem README của repo, hoặc tìm server đó trong Registry MCP.");
            return found;
        }
        finally
        {
            if (temp is not null) GitSkillSource.DeleteDir(temp);
        }
    }

    private static bool IsMarketplace(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("plugins", out _) &&
                   doc.RootElement.TryGetProperty("owner", out _);
        }
        catch (JsonException) { return false; }
    }
}
