namespace Toolbox.Core.Catalog;

public sealed record SyncResult(int Pages, int Upserted, int Deleted, bool Full, TimeSpan Elapsed);

/// <summary>
/// Đồng bộ registry chính thức vào catalog (R-01). Lần đầu lấy trọn (<c>version=latest</c>); các lần sau chỉ lấy mục
/// đổi từ mốc <c>last_sync</c> (<c>updated_since</c>, API khi đó trả cả mục đã xoá để mình xoá theo).
/// Mỗi trang ghi trong một giao dịch và lưu con trỏ, nên bị ngắt giữa chừng thì lần sau chạy tiếp từ trang đó.
/// </summary>
public static class RegistrySync
{
    public const string OfficialSourceId = "registry:official";

    /// <summary>Lùi mốc đồng bộ một chút để không lỡ mục ghi đúng lúc đang đồng bộ.</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    public static async Task<SyncResult> RunAsync(CatalogStore store, RegistryClient client, string sourceId = OfficialSourceId,
        string url = RegistryClient.OfficialBaseUrl, IProgress<int>? progress = null, Func<DateTimeOffset>? clock = null,
        CancellationToken ct = default)
    {
        var now = clock ?? (() => DateTimeOffset.UtcNow);
        var started = now();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var src = store.GetSource(sourceId);
        if (src is null)
        {
            src = new CatalogSource(sourceId, SourceKind.Registry, url, null, null);
            store.SaveSource(src); // mục catalog tham chiếu source qua khoá ngoại
        }
        var since = src.LastSync;                 // null = lấy trọn
        var cursor = src.Cursor;                  // khác null = đang dở
        int pages = 0, upserted = 0, deleted = 0;

        while (true)
        {
            var page = await client.ListAsync(cursor, RegistryClient.PageSize, since, latestOnly: true, ct: ct);
            using (var tx = store.Connection.BeginTransaction())
            {
                foreach (var item in page.Servers)
                {
                    var official = item.Meta?.Official;
                    var rec = ServerJson.ToRecord(item.Server, official);
                    if (ServerJson.IsDeleted(official))
                        deleted += store.Delete(sourceId, CatalogKind.Mcp, rec.Name, tx);
                    else
                    {
                        store.Upsert(sourceId, rec, tx);
                        upserted++;
                    }
                }
                cursor = string.IsNullOrEmpty(page.Metadata?.NextCursor) ? null : page.Metadata!.NextCursor;
                // Còn trang: lưu con trỏ, giữ mốc cũ. Hết trang: xoá con trỏ, đặt mốc mới.
                store.SaveSource(cursor is null
                    ? src with { LastSync = started - Overlap, Cursor = null }
                    : src with { Cursor = cursor }, tx);
                tx.Commit();
            }
            pages++;
            progress?.Report(upserted);
            if (cursor is null || page.Servers.Count == 0) break;
        }

        return new SyncResult(pages, upserted, deleted, since is null, sw.Elapsed);
    }
}
