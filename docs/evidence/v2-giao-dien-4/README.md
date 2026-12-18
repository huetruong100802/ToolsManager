# Giao diện v2, lần chỉnh thứ tư (2026-12-18): cài cho máy hay cho dự án, ô tìm, nút GitHub và nút tải

**Chỉ test tự động.** Ảnh sinh bởi `ScreenshotTests` (Avalonia.Headless + Skia, render phần mềm, font Inter), cùng fixture với các lần trước: 5 `server.json` thật, client Codex/Cursor giả trong thư mục tạm (nên đường dẫn "Sẽ ghi vào" là `/tmp/...`). Chưa ai bấm tay bản này trên máy có màn hình. Lý do và phạm vi: `docs/plan-v2.md` §11 "2026-12-18, lần 3". Chỉ chụp lại Khám phá; các lăng kính khác không đổi, xem `v2-giao-dien-3`.

| Ảnh | Nội dung |
|---|---|
| `kham-pha-{light,dark}.png` | Header có "Cài cho: Máy này / Dự án…" và dòng nói Toolbox ghi vào đâu; ô tìm lớn trên danh sách (ghi số mục trong danh mục); mỗi hàng có nút GitHub (mở repo) và nút tải (Cài & Nối) |
| `kham-pha-the-mo-{light,dark}.png` | Mục đang mở: nút GitHub cạnh nút đóng; nút chính có biểu tượng tải; "Cài cho" thành hai ô có giải thích; "Sẽ ghi vào" liệt kê file cấu hình của từng client đang chọn |
| `kham-pha-du-an-{light,dark}.png` | Đã mở dự án: "Cài cho" chọn sẵn dự án; file sẽ ghi là đường dẫn trong dự án (`.codex/config.toml`, `.cursor/mcp.json`, `.toolbox/project.toml`); mục đã cài ghi rõ nối ở đâu ("Đã cài · máy này") |
| `kham-pha-trong-{light,dark}.png` | Catalog trống (không đổi) |
| `khung-720-{light,dark}.png`, `khung-720-mo-*` | Cửa sổ 720 × 560: header, ô tìm và hai ô "Cài cho" vẫn vừa |
