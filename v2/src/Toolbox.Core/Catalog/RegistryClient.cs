using System.Globalization;
using System.Net.Http.Json;

namespace Toolbox.Core.Catalog;

/// <summary>
/// Client chỉ đọc cho MCP Registry API v0.1 (<c>GET /v0.1/servers</c>), theo openapi.yaml của repo
/// modelcontextprotocol/registry. API đóng băng ở v0.1 từ 2025-10-24 nhưng chưa GA, nên lớp này là chỗ duy nhất phải sửa khi đổi.
/// </summary>
public sealed class RegistryClient(HttpClient http)
{
    public const string OfficialBaseUrl = "https://registry.modelcontextprotocol.io";

    /// <summary>Số mục mỗi trang khi đồng bộ.</summary>
    public const int PageSize = 100;

    public static HttpClient CreateHttpClient(string baseUrl = OfficialBaseUrl)
    {
        var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Toolbox/2 (+catalog sync)");
        return http;
    }

    /// <summary>
    /// Một trang <c>GET /v0.1/servers</c>. <paramref name="latestOnly"/> = <c>version=latest</c>.
    /// Khi có <paramref name="updatedSince"/>, API luôn trả cả mục đã xoá (<c>include_deleted</c> thành true).
    /// Đi tiếp trang sau phải giữ nguyên bộ lọc (tài liệu API).
    /// </summary>
    public async Task<ServerList> ListAsync(string? cursor = null, int limit = PageSize, DateTimeOffset? updatedSince = null,
        bool latestOnly = true, string? search = null, CancellationToken ct = default)
    {
        var q = new List<string> { "limit=" + limit.ToString(CultureInfo.InvariantCulture) };
        if (latestOnly) q.Add("version=latest");
        if (updatedSince is { } since) q.Add("updated_since=" + Uri.EscapeDataString(since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)));
        if (!string.IsNullOrEmpty(search)) q.Add("search=" + Uri.EscapeDataString(search));
        if (!string.IsNullOrEmpty(cursor)) q.Add("cursor=" + Uri.EscapeDataString(cursor));

        var page = await http.GetFromJsonAsync("v0.1/servers?" + string.Join('&', q), CatalogJson.Default.ServerList, ct);
        return page ?? throw new InvalidDataException("Registry trả về rỗng.");
    }

    /// <summary>
    /// Mọi bản của một server, mới nhất trước: <c>GET /v0.1/servers/{name}/versions</c> (gọi thật 2026-12-18: 55 bản của Brave trong một lần trả,
    /// mỗi phần tử là <c>server.json</c> đầy đủ kèm <c>_meta</c> có <c>isLatest</c>, <c>status</c>; research §9). Dùng cho ô "Phiên bản" như
    /// "Install Another Version" của VS Code (research §10).
    /// </summary>
    public async Task<IReadOnlyList<ServerVersion>> ListVersionsAsync(string name, CancellationToken ct = default)
    {
        using var resp = await http.GetAsync($"v0.1/servers/{Uri.EscapeDataString(name)}/versions", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return [];
        resp.EnsureSuccessStatusCode();
        var list = await resp.Content.ReadFromJsonAsync(CatalogJson.Default.ServerList, ct) ?? throw new InvalidDataException("Registry trả về rỗng.");
        return ServerVersion.From(list);
    }

    /// <summary>
    /// <c>server.json</c> của đúng một bản: <c>GET /v0.1/servers/{name}/versions/{version}</c> (openapi.yaml; gọi thật 2026-12-18, research §9).
    /// Dùng khi lock dự án ghim bản khác bản mới nhất trong catalog. Trả <c>null</c> khi registry không có bản đó (404).
    /// </summary>
    public async Task<System.Text.Json.JsonElement?> GetVersionAsync(string name, string version, CancellationToken ct = default)
    {
        using var resp = await http.GetAsync($"v0.1/servers/{Uri.EscapeDataString(name)}/versions/{Uri.EscapeDataString(version)}", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        var r = await resp.Content.ReadFromJsonAsync(CatalogJson.Default.ServerResponse, ct)
            ?? throw new InvalidDataException("Registry trả về rỗng.");
        return r.Server.Clone();
    }
}
