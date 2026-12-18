using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Core.Catalog;

// DTO của MCP Registry API v0.1, viết theo docs/reference/api/openapi.yaml của modelcontextprotocol/registry
// (components.schemas ServerList, ServerResponse, ServerDetail, Repository). packages/remotes giữ nguyên JSON:
// bộ cài đọc chúng ở T-202, không đoán trước ở đây.

/// <summary><c>ServerList</c>: một trang kết quả.</summary>
public sealed record ServerList(
    [property: JsonPropertyName("servers")] IReadOnlyList<ServerResponse> Servers,
    [property: JsonPropertyName("metadata")] ListMetadata? Metadata);

public sealed record ListMetadata(
    [property: JsonPropertyName("nextCursor")] string? NextCursor,
    [property: JsonPropertyName("count")] int? Count);

/// <summary><c>ServerResponse</c>: <c>server</c> là server.json nguyên bản, <c>_meta</c> do registry thêm.</summary>
public sealed record ServerResponse(
    [property: JsonPropertyName("server")] JsonElement Server,
    [property: JsonPropertyName("_meta")] ResponseMeta? Meta);

public sealed record ResponseMeta(
    [property: JsonPropertyName("io.modelcontextprotocol.registry/official")] OfficialMeta? Official);

/// <summary>Trạng thái do registry chính thức quản lý.</summary>
public sealed record OfficialMeta(
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("statusMessage")] string? StatusMessage,
    [property: JsonPropertyName("publishedAt")] DateTimeOffset? PublishedAt,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset? UpdatedAt,
    [property: JsonPropertyName("isLatest")] bool? IsLatest);

/// <summary>Các trường của <c>ServerDetail</c> (server.json) mà catalog cần để hiển thị và tìm.</summary>
public sealed record ServerDetail(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("websiteUrl")] string? WebsiteUrl,
    [property: JsonPropertyName("repository")] Repository? Repository,
    [property: JsonPropertyName("packages")] JsonElement? Packages,
    [property: JsonPropertyName("remotes")] JsonElement? Remotes);

public sealed record Repository(
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("source")] string? Source,
    [property: JsonPropertyName("subfolder")] string? Subfolder);

/// <summary>Một bản trong danh sách <c>/versions</c>: <c>server.json</c> của bản đó, có phải mới nhất, trạng thái (<c>active</c>, <c>deprecated</c>…).</summary>
public sealed record ServerVersion(string Version, JsonElement Server, bool IsLatest, string? Status, DateTimeOffset? PublishedAt)
{
    /// <summary>Mới nhất trước (theo thứ tự semver), bỏ mục không có <c>version</c>.</summary>
    public static IReadOnlyList<ServerVersion> From(ServerList list) => list.Servers
        .Select(r => (r, v: r.Server.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null))
        .Where(x => x.v is not null)
        .Select(x => new ServerVersion(x.v!, x.r.Server.Clone(), x.r.Meta?.Official?.IsLatest == true, x.r.Meta?.Official?.Status, x.r.Meta?.Official?.PublishedAt))
        .OrderByDescending(x => x.Version, Comparer<string>.Create(Install.VersionOrder.Compare))
        .ToList();
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = false)]
[JsonSerializable(typeof(ServerList))]
[JsonSerializable(typeof(ServerResponse))]
[JsonSerializable(typeof(ServerDetail))]
[JsonSerializable(typeof(List<ServerResponse>))]
[JsonSerializable(typeof(List<JsonElement>))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class CatalogJson : JsonSerializerContext;
