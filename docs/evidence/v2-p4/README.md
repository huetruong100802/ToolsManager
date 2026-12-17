# Bằng chứng P4 (v2)

Ảnh chụp bằng Avalonia.Headless trong `ScreenshotTests.Chup_man_hinh` (Linux, render Skia), **không phải chụp tay trên Windows**.

| Ảnh | Việc | Nội dung |
|---|---|---|
| `du-an-moi-{light,dark}.png` | T-401, T-402 | Repo mới clone: chưa tin dự án, công cụ dự án khai so với máy này, stack phát hiện (.NET, Angular), nút tạo `mise.toml` |
| `workflow-{light,dark}.png` | T-404 | Sơ đồ workflow của monorepo (6 task, `build:*` giải ra hai cạnh), task `build:web` đang chọn, cạnh của nó nổi bật, bảng sửa nở dưới sơ đồ |
| `workflow-them-{light,dark}.png` | T-404 | Không chọn task: hàng "Thêm task" dưới sơ đồ |

Luồng sửa trên giao diện (chọn nút, sửa lệnh và timeout, nối phụ thuộc, thêm task, bỏ phụ thuộc bằng chip, file đổi ngoài Toolbox thì không ghi đè, xoá task, Esc quay lại) kiểm bằng `FlowTests.Workflow_so_do_sua_duoc_va_giu_dinh_dang`. Test gọi lệnh của nút, không bấm chuột thật.
