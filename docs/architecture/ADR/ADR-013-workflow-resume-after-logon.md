# ADR-013: Chạy lại lần chạy nền bị ngắt sau khi đăng nhập Windows

- Trạng thái: Accepted (2026-11-30), theo yêu cầu của người dùng ("Làm chạy lại sau khởi động")
- Liên quan: ADR-012 D3 (lần chạy nền), ADR-009 D7

## Bối cảnh

Lần chạy nền (`Toolbox.exe --run-stack`) sống qua việc đóng Toolbox nhưng chết khi đăng xuất hoặc khởi động lại máy. ADR-012 ghi đó là việc chưa làm vì nó cho app tự chạy lệnh của người dùng lúc máy bật.

## Quyết định

- **D1. Opt-in theo workflow, mặc định tắt.** `StackDef.ResumeOnLogon` (JSON `resumeOnLogon`, không ghi ra file khi false). Chỉ bật được từ GUI: công tắc trong cửa sổ "Lần chạy nền…", có hộp xác nhận nói rõ việc chạy lại từ đầu bằng lệnh và tài khoản của người dùng. MCP không đổi được cờ (`UpdateStack` không đụng tới), gói chia sẻ và import không mang cờ. `Clone()`, sơ đồ, form và diagram cũ đều chép cờ để sửa workflow không làm mất nó.
- **D2. Cơ chế: giá trị Run của người dùng, không dùng Task Scheduler.** `schtasks /SC ONLOGON` báo "Access is denied" khi không có quyền quản trị (đã thử). Toolbox ghi `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ToolboxResume` = `"<Toolbox.exe>" --resume-runs`. Không cần quyền quản trị, không dịch vụ. Giá trị có khi còn ít nhất một workflow bật cờ; `AutoResume.Sync` đăng ký hoặc gỡ và ghi lại đường dẫn exe hiện tại mỗi khi bật tắt cờ và mỗi khi mở Toolbox; `--uninstall` gỡ giá trị. Thư mục dữ liệu tuỳ chỉnh (`TOOLBOX_DATA`) có giá trị riêng `ToolboxResume-<8 ký tự băm>` và lệnh kèm `--data-dir "<thư mục>"`, để bản chạy thử, bản di động không đè hay gỡ nhầm đăng ký thật.
- **D3. `--resume-runs`.** Chạy lúc đăng nhập, không mở cửa sổ. Với mỗi lần chạy nền bị ngắt (tiến trình đã chết mà còn bước đang chạy hoặc còn tác vụ do nó bật, trong 7 ngày) của workflow đang bật cờ: bật một lần chạy nền mới với cùng `--to`/`--use` (hai tham số này nay được ghi vào file trạng thái, `to`/`use`), rồi đóng lần cũ (trạng thái `failed`, ghi chú nói đã chạy lại bằng lần nào, `tasksRunning=0`). Mỗi workflow chỉ chạy lại lần mới nhất; các lần bị ngắt cũ hơn chỉ bị đóng. Lần có file dừng (người dùng đã xin dừng) không chạy lại. Lần đã xong bình thường không chạy lại. Mở Toolbox sau đó thì thấy lần mới như mọi lần chạy nền.

## Hệ quả và giới hạn

- Chạy lại **từ đầu** (hoặc từ `--to`/`--use` cũ), không tiếp tục từ bước đang dở; bước đã xong sẽ chạy lại.
- Nếu tiến trình dịch vụ cũ còn sống sau khi đăng xuất (không bị hệ điều hành dọn) thì lần chạy lại có thể đụng cổng đang bị chiếm.
- Xoá workflow hay workspace thì giá trị Run chỉ được gỡ ở lần mở Toolbox sau; `--resume-runs` khi đó không làm gì.
- Kiểm: 10 test (`AutoResumeTests`, khoá registry tạm, hàm chạy giả); trên GUI thật bằng UI Automation (bật công tắc, giá trị Run và cờ được ghi); giả lập lúc đăng nhập bằng cách chạy đúng lệnh trong khoá Run với một lần chạy bị ngắt giả: lần cũ được đóng, lần mới chạy. **Chưa thử đăng xuất hay khởi động lại máy thật**, và người dùng chưa tự dùng thử.
