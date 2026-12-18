# Giao diện v2, lần chỉnh thứ ba (2026-12-18): dock biểu tượng, cỡ giao diện tự động

**Chỉ test tự động.** Ảnh sinh bởi `ScreenshotTests` (Avalonia.Headless + Skia, render phần mềm, font Inter), cùng fixture với P3–P6: 5 `server.json` thật, client Codex/Cursor giả trong thư mục tạm. Chưa ai bấm tay bản này trên máy có màn hình. Lý do và phạm vi chỉnh: `docs/plan-v2.md` §11 "2026-12-18, lần 2".

Ảnh cũ của từng phase vẫn ở `v2-p3` … `v2-p6` và `v2-giao-dien-2` để so trước/sau.

| Ảnh | Nội dung |
|---|---|
| `kham-pha-{light,dark}.png` | Khám phá: hàng đầu một dòng, header, danh sách gọn (chữ cái đầu, tên, mô tả một dòng, trạng thái), bảng phải là tóm tắt |
| `kham-pha-the-mo-{light,dark}.png` | Mục đang mở: chi tiết Cài & Nối ở bảng phải |
| `kham-pha-trong-{light,dark}.png` | Catalog trống |
| `cua-toi-{light,dark}.png`, `cua-toi-trong-*`, `cua-toi-de-xuat-*` | Của tôi: header có lọc client và Kiểm tất cả; bảng phải là số liệu và bộ |
| `du-an-{light,dark}.png`, `du-an-trong-*`, `du-an-moi-*`, `du-an-lan-chay-*` | Dự án: header tên + đường dẫn; cột chính là công cụ dự án; bảng phải là workflow, stack, lần chạy |
| `workflow*-{light,dark}.png` | Sơ đồ workflow với header mới |
| `omnibar-lenh-{light,dark}.png` | Menu lệnh `>` thả từ omnibar giữa hàng đầu |
| `nhat-ky-{light,dark}.png` | Bảng log (Ctrl+J) |
| `cai-dat*-{light,dark}.png` | Cài đặt: cột mục bên trái, nội dung bên phải |
| `khung-1600-{light,dark}.png` | Cửa sổ 1600 × 960: giao diện phóng 110 % |
| `khung-720-{light,dark}.png`, `khung-720-mo-*` | Cửa sổ 720 × 560: thu 80 %, một cột; mục mở chiếm cả cột |
