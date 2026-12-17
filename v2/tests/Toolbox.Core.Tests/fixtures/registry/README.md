# Fixture registry

Bản ghi trả lời thật của `https://registry.modelcontextprotocol.io/v0.1/servers`, lấy ngày 2026-12-17.

- `page1.json`: `?limit=3&version=latest`
- `page2.json`: trang sau của `page1.json` (theo `nextCursor`). Đã **bỏ** `metadata.nextCursor` để test dừng ở đây.
- `incremental.json`: hai mục thật lấy từ `?include_deleted=true&version=latest` (một `deprecated`, một `deleted`), gộp thành một trang để giả lập lần đồng bộ tăng dần.
