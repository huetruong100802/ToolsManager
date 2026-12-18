# Giao diện v2, lần chỉnh thứ bảy (2026-12-18): cập nhật và gỡ theo nơi, dọn kho, cập nhật bộ, kiểm skill

**Chỉ test tự động.** Ảnh sinh bởi `ScreenshotTests.Chup_cap_nhat_theo_noi` (Avalonia.Headless + Skia, render phần mềm, font Inter), cùng fixture với các lần trước. Registry giả trả AutoRFP 1.0.0 (`server.json` thật) và 1.1.0 (đường dẫn URL sửa thành `/mcp/v2`); catalog có 1.1.0. Client Codex/Cursor giả trong thư mục tạm; skill lấy từ thư mục cục bộ. Chưa ai bấm tay bản này trên máy có màn hình. Lý do và phạm vi: `docs/plan-v2.md` §11 "2026-12-18, lần 6"; ADR-016 (Accepted, mục "Lần 6"); nguồn: research §9, §10, §11.

| Ảnh | Nội dung |
|---|---|
| `kham-pha-cap-nhat-theo-noi-{light,dark}.png` | Máy này và dự án web dùng chung bản 1.0.0, catalog có 1.1.0. Khối "Có bản 1.1.0": **Cập nhật** (mọi nơi dùng dòng này) và **Chỉ dự án web** (máy này giữ 1.0.0); dòng chữ nói hai nút khác nhau thế nào, kèm khác biệt URL |
| `kham-pha-go-theo-noi-{light,dark}.png` | Bấm Gỡ một lần ở dự án web: "Bấm Gỡ lần nữa để gỡ khỏi dự án web; máy này vẫn giữ bản 1.0.0" |
| `cua-toi-don-kho-{light,dark}.png` | Của tôi: dòng ghi "dùng ở máy này, dự án web"; một bản 0.9.0 không ai dùng → nút **Dọn bản không dùng (1)**; bộ "team" có "1 có bản mới" và nút **Cập nhật bộ (1)** |
| `du-an-kiem-skill-{light,dark}.png` | Lăng kính Dự án: **Kiểm cập nhật skill**; `review-skill` "Có bản mới" (nguồn khác `skills-lock.json`) với nút Cập nhật; dải hoạt động "1/1 skill có bản mới" |
