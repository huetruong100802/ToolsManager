# Giao diện v2, lần chỉnh thứ năm (2026-12-18): tìm dựa trên gì, tải thế nào, repo đổi sau git pull, bản mới

**Chỉ test tự động.** Ảnh sinh bởi `ScreenshotTests` (Avalonia.Headless + Skia, render phần mềm, font Inter), cùng fixture với các lần trước: 5 `server.json` thật, client Codex/Cursor giả trong thư mục tạm. "Bản mới" là `server.json` của AutoRFP sửa thành 1.1.0 (đổi đường dẫn URL) gieo vào catalog như sau một lần đồng bộ; nguồn skill là một repo git cục bộ (`file://`). Chưa ai bấm tay bản này trên máy có màn hình. Lý do và phạm vi: `docs/plan-v2.md` §11 "2026-12-18, lần 4".

| Ảnh | Nội dung |
|---|---|
| `kham-pha-{light,dark}.png` | Bảng phải khi chưa mở mục: số mục và một dòng tóm tắt; **Tìm trong** (từng nguồn, loại file mô tả cách cài, số mục); ô **Thêm từ link GitHub** kèm giải thích vì sao repo bất kỳ không cài tự động |
| `kham-pha-nguon-{light,dark}.png` | Sau khi dán link một repo có `SKILL.md`: nguồn thứ hai trong "Tìm trong" và chip lọc (`team-skills` thay id băm), skill mới ở đầu danh sách, dòng kết quả dưới ô link |
| `kham-pha-du-an-{light,dark}.png` | Thẻ mở: dòng **tải từ đâu** ngay dưới mô tả (npx tải gói npm `…@2.2.0` từ registry.npmjs.org khi client bật server); huy hiệu hàng ghi cách chạy (`MCP · npm`, `MCP · từ xa`, `MCP · pypi`) |
| `kham-pha-ban-moi-{light,dark}.png` | Mục đã cài có bản mới: hàng ghi "Có bản 1.1.0 · máy này" và nút mũi tên lên; thẻ có khối **Có bản 1.1.0** (bản đang dùng, nơi đang nối, khác biệt URL) và nút Cập nhật |
| `cua-toi-ban-moi-{light,dark}.png` | Của tôi: mục có bản mới nằm ở Cần chú ý, trạng thái "Có bản 1.1.0", nút cập nhật cạnh nút kiểm |
| `du-an-khac-ban-{light,dark}.png` | Sau "git pull" (`project.toml` ghi 1.0.0 trong khi máy đã lên 1.1.0 cho cả máy): dòng **Khác bản** nói rõ dùng chung với máy này, nút **Đổi bản**; chip "Repo đổi · shop-api: 1 mục cần cài" ở dải hoạt động |
