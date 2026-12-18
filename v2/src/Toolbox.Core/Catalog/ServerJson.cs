using System.Text.Json;

namespace Toolbox.Core.Catalog;

/// <summary>Chuyển server.json (registry chính thức hoặc catalog riêng) thành mục catalog.</summary>
public static class ServerJson
{
    /// <summary>Đọc các trường cần cho catalog từ server.json. Thiếu <c>name</c> thì ném <see cref="InvalidDataException"/>.</summary>
    public static ServerDetail Detail(JsonElement server)
    {
        var d = server.Deserialize(CatalogJson.Default.ServerDetail);
        if (d is null || string.IsNullOrWhiteSpace(d.Name))
            throw new InvalidDataException("server.json thiếu trường name.");
        return d;
    }

    public static CatalogRecord ToRecord(JsonElement server, OfficialMeta? official = null)
    {
        var d = Detail(server);
        return new CatalogRecord(CatalogKind.Mcp, d.Name, d.Version, d.Title, d.Description, server.GetRawText(),
            official?.UpdatedAt ?? official?.PublishedAt, official?.Status == "deprecated");
    }

    public static bool IsDeleted(OfficialMeta? official) => official?.Status == "deleted";
}
