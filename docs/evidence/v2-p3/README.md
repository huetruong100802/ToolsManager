# Bằng chứng P3 (giao diện), 2026-12-17

**Chỉ test tự động.** Mọi bằng chứng dưới đây là test headless (Avalonia.Headless + Skia) lái giao diện thật: bấm nút, gõ phím, đọc trạng thái control. Chưa ai bấm tay trên máy có màn hình. Tiêu chí "bấm tay" của T-302 (J1 ≤ 60 s) và T-304 (J1–J3 chỉ bằng bàn phím) chờ người dùng.

## Ảnh

Sinh bởi `ScreenshotTests` (chạy trong `verify.ps1`; biến `TOOLBOX_SHOTS` đổi thư mục ra). Catalog trong ảnh là 5 `server.json` thật làm fixture, client là Codex/Cursor giả trong thư mục tạm.

| Ảnh | Nội dung |
|---|---|
| `kham-pha-{light,dark}.png` | Khám phá: chip lọc, danh sách "Mới cập nhật", chỉ thẻ đang chọn có nút nhấn |
| `kham-pha-the-mo-{light,dark}.png` | Thẻ mở tại chỗ: client, phạm vi, form biến, lệnh sẽ chạy |
| `kham-pha-trong-{light,dark}.png` | Catalog trống: trạng thái trống có nút đồng bộ |
| `cua-toi-{light,dark}.png` | Của tôi: nhóm trạng thái, chip client, hàng bộ |
| `cua-toi-trong-{light,dark}.png` | Của tôi khi chưa cài gì |
| `du-an-{light,dark}.png`, `du-an-trong-*` | Dự án đã chọn / chưa chọn |
| `omnibar-lenh-{light,dark}.png` | Menu lệnh `>` |
| `nhat-ky-{light,dark}.png` | Dải hoạt động + bảng log mở (Ctrl+J) |
| `cai-dat-{light,dark}.png` | Cài đặt: nguồn catalog, client, runtime, thư mục dữ liệu |

## Test

`v2/tests/Toolbox.App.Tests` (24 test, đạt trên Linux):

- `MainWindowTests`: khung có omnibar, ba lăng kính, dải hoạt động, không sidebar; Ctrl+K, Ctrl+1/2/3; cửa sổ hẹp 720 px.
- `FlowTests`:
  - `J1_chi_bang_ban_phim_tim_cai_noi_hai_client`: Ctrl+K, gõ tên, Enter mở thẻ, con trỏ vào ô biến đầu tiên (ô chọn), ↓ chọn giá trị, Ctrl+Enter; kiểm file cấu hình Codex và Cursor có URL đúng, chip hoạt động "nối 2/2 client", tổng thời gian < 60 s (headless, không kiểm sức khoẻ). Bí mật không vào lock: `BundlesTests`, test CLI P2.
  - `Thieu_bien_bat_buoc_thi_bao_loi_khong_ghi_gi`, `Thieu_runtime_nut_sua_chep_lenh_cai`.
  - `J2_ap_bo_cho_du_an_thu_hai_them_client`: tạo bộ, thêm mục, áp cho dự án thứ hai, `.toolbox/lock.json` được ghi.
  - `J3_loi_401_noi_nguyen_nhan_va_mot_nut_sua`: lần kiểm lỗi 401 → thẻ "Cần chú ý", một nút "Nhập lại giá trị" mở thẻ Khám phá ở chế độ nhập lại.
  - `Lech_cho_chon_giu_ban_nao_va_nhan_quan_ly`, `Go_tu_the_can_bam_hai_lan`.
- `ViewModelTests`: tìm mờ bỏ dấu, lệnh omnibar bằng phím, chữ thường tìm trên cả ba nơi, ↑↓/Space/Esc trên thẻ, dải hoạt động (lỗi đỏ, Ctrl+J, thử lại, huỷ), tự thu bảng khi việc xong không lỗi, **token màu đạt tương phản WCAG AA** (đọc `Tokens.axaml`).

`v2/tests/Toolbox.Core.Tests/BundlesTests.cs` (3): bộ công cụ, lần kiểm gần nhất, phát hiện và nhận quản lý mục chưa quản lý (giá trị bí mật không vào lock/metadata).

## Số đo

`verify.ps1` trên container Linux (Xvfb, render phần mềm), catalog thật 95 831 mục: thư mục publish 51,3 MB, mở cửa sổ 126 ms, RAM rảnh 204 MB (tham khảo, xem `docs/plan-v2.md` §11 P3). Số trên Windows lấy từ CI.
