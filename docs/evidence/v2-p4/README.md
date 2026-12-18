# Bằng chứng P4 (v2)

Ảnh chụp bằng Avalonia.Headless trong `ScreenshotTests.Chup_man_hinh` (Linux, render Skia), **không phải chụp tay trên Windows**.

| Ảnh | Việc | Nội dung |
|---|---|---|
| `du-an-moi-{light,dark}.png` | T-401, T-402 | Repo mới clone: chưa tin dự án, công cụ dự án khai so với máy này, stack phát hiện (.NET, Angular), nút tạo `mise.toml` |
| `workflow-{light,dark}.png` | T-404 | Sơ đồ workflow của monorepo (6 task, `build:*` giải ra hai cạnh), task `build:web` đang chọn, cạnh của nó nổi bật, bảng sửa nở dưới sơ đồ |
| `workflow-them-{light,dark}.png` | T-404 | Không chọn task: hàng "Thêm task" dưới sơ đồ; dự án chưa tin nên có dòng "Tin dự án này" |
| `workflow-chay-{light,dark}.png` | T-405 | Sau "Chạy tới smoke": api sẵn sàng (cổng 5000, dấu ◆ = có phần chỉ Toolbox trong flow.toml), smoke xong, lint không chạy; nút Dừng vì dịch vụ còn chạy; chip ở dải hoạt động. Tiến trình giả, không phải mise thật |
| `du-an-lan-chay-{light,dark}.png` | T-405, T-406 | Lăng kính Dự án: khối "Lần chạy" với trạng thái và nút mở log; nút "Tạo CI GitHub Actions" (repo git có mise.toml, chưa có ci.yml) |

Luồng sửa trên giao diện (chọn nút, sửa lệnh và timeout, nối phụ thuộc, thêm task, bỏ phụ thuộc bằng chip, file đổi ngoài Toolbox thì không ghi đè, xoá task, Esc quay lại) kiểm bằng `FlowTests.Workflow_so_do_sua_duoc_va_giu_dinh_dang`. Test gọi lệnh của nút, không bấm chuột thật.

Chạy task trên giao diện (chưa tin thì không chạy, tin từ sơ đồ, chạy tới, trạng thái trên nút, Dừng, sửa `ready_log`, "Lần chạy") kiểm bằng `FlowTests.Workflow_chay_can_tin_cho_log_dich_vu_roi_dung` với tiến trình giả. Chạy `mise run` thật (Linux, mise 2026.12.10) ở `FlowRunnerTests.Mise_that_chay_dich_vu_cho_log_roi_task_sau`.
