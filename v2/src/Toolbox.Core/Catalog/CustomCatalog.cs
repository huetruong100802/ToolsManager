using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Toolbox.Core.Catalog;

/// <summary>
/// Catalog riêng (R-03) từ file hoặc URL, cùng định dạng với registry chính thức. Nhận ba dạng:
/// một trang <c>ServerList</c> (<c>{"servers":[{"server":{…}}]}</c>), một mảng server.json (hoặc mảng <c>ServerResponse</c>),
/// hoặc một server.json đơn lẻ. Mỗi lần tải là thay trọn danh sách của nguồn đó.
/// </summary>
public static class CustomCatalog
{
    public static string SourceId(string location) =>
        "custom:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(location)))[..12];

    /// <summary>Đọc nội dung catalog (không ghi DB). Mục không có <c>name</c> làm hỏng cả lần đọc, để người dùng sửa file.</summary>
    public static IReadOnlyList<CatalogRecord> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        var list = new List<CatalogRecord>();
        switch (root.ValueKind)
        {
            case JsonValueKind.Object when root.TryGetProperty("servers", out var servers):
                foreach (var item in servers.EnumerateArray()) Add(list, FromItem(item));
                break;
            case JsonValueKind.Array:
                foreach (var item in root.EnumerateArray()) Add(list, FromItem(item));
                break;
            case JsonValueKind.Object:
                list.Add(ServerJson.ToRecord(root.Clone()));
                break;
            default:
                throw new InvalidDataException("Catalog phải là object hoặc mảng JSON.");
        }

        var dup = list.GroupBy(r => r.Name).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) throw new InvalidDataException($"Catalog có hai mục cùng tên '{dup.Key}'.");
        return list;
    }

    /// <summary>Một phần tử: <c>ServerResponse</c> (có <c>server</c>) hoặc server.json trực tiếp. Mục registry báo <c>deleted</c> bị bỏ.</summary>
    private static CatalogRecord? FromItem(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("server", out var server))
        {
            var meta = item.Deserialize(CatalogJson.Default.ServerResponse)?.Meta?.Official;
            return ServerJson.IsDeleted(meta) ? null : ServerJson.ToRecord(server.Clone(), meta);
        }
        return ServerJson.ToRecord(item.Clone());
    }

    private static void Add(List<CatalogRecord> list, CatalogRecord? r)
    {
        if (r is not null) list.Add(r);
    }

    /// <summary>Tải từ đường dẫn file hoặc URL http(s), ghi vào catalog. Trả về số mục.</summary>
    public static async Task<int> LoadAsync(CatalogStore store, string location, HttpClient? http = null, CancellationToken ct = default)
    {
        string json;
        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            using var own = http is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(60) } : null;
            json = await (http ?? own!).GetStringAsync(uri, ct);
        }
        else
        {
            var path = uri is { IsFile: true } ? uri.LocalPath : location;
            json = await File.ReadAllTextAsync(path, ct);
        }

        var records = Parse(json);
        var id = SourceId(location);
        store.SaveSource(new CatalogSource(id, SourceKind.Custom, location, DateTimeOffset.UtcNow, null));
        return store.ReplaceAll(id, records);
    }
}
