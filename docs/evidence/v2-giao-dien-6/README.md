# Giao diện v2, lần chỉnh thứ sáu (2026-12-18): mỗi dự án một bản, chọn bản kiểu IDE

**Chỉ test tự động.** Ảnh sinh bởi `ScreenshotTests.Chup_moi_noi_mot_ban` và `Chup_ban_moi_nguon_va_repo_doi` (Avalonia.Headless + Skia, render phần mềm, font Inter), cùng fixture với các lần trước. Registry giả trả hai bản của AutoRFP: 1.0.0 (`server.json` thật) và 1.1.0 (sửa đường dẫn URL thành `/mcp/v2`); catalog có 1.1.0 như sau một lần đồng bộ. Client Codex/Cursor giả trong thư mục tạm. Chưa ai bấm tay bản này trên máy có màn hình, chưa thử hai dự án hai bản với Claude Code thật. Lý do và phạm vi: `docs/plan-v2.md` §11 "2026-12-18, lần 5"; ADR-016 (Accepted một phần); nguồn: research §10.

| Ảnh | Nội dung |
|---|---|
| `kham-pha-phien-ban-{light,dark}.png` | Cài cho máy này: ô **Phiên bản** (danh sách từ registry, mới nhất trước) đang chọn 1.0.0 thay cho bản mới nhất 1.1.0, như "Install Another Version" của VS Code; dòng tải từ đâu và lệnh đổi theo bản đã chọn |
| `kham-pha-dung-chung-{light,dark}.png` | Chuyển "Cài cho" sang dự án web: hàng ghi "Có ở máy này" (nút tải vẫn hiện); thẻ "Chưa cài cho dự án web"; chọn 1.0.0 (máy đã có) thì nút chính là **Nối** và dòng dưới ô nói nối dùng chung, cùng giá trị biến |
| `kham-pha-moi-noi-mot-ban-{light,dark}.png` | Sau khi đổi riêng dự án sang 1.1.0: hàng "Đã cài · máy này 1.0.0, dự án này 1.1.0"; ô Phiên bản "1.1.0 · mới nhất · đang dùng ở dự án này"; mục **Đang dùng ở** (mỗi nơi: bản, client) và lưu ý Claude Code dùng bản của dự án, client khác chưa có tài liệu; chip "AutoRFP.ai ở dự án web: 1.0.0 → 1.1.0 · máy này vẫn dùng 1.0.0" |
| `du-an-doi-rieng-{light,dark}.png` | Lăng kính Dự án sau khi repo lùi về 1.0.0: dòng **Khác bản** nói "Cài đủ chuyển riêng dự án này sang 1.0.0"; không còn nút "Đổi bản" (lần 4), "Cài đủ" làm luôn |
| `du-an-khac-ban-{light,dark}.png` | Cùng kịch bản của lần 5 với logic mới: máy đã lên 1.1.0, repo `shop-api` ghi 1.0.0 → dòng **Cần cài** "Chưa có cho dự án này. Máy này dùng 1.1.0; dự án sẽ có bản riêng", "Cài đủ" tải đúng 1.0.0; chip "Repo đổi" |
