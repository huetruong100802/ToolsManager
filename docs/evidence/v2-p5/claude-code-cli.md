# T-503: Claude Code thật gọi `toolbox` qua terminal

Ngày 2026-12-17, container Linux (Ubuntu 24.04). Claude Code 2.1.351 (`claude -p`, chỉ cho công cụ `Bash(toolbox:*)`), mise 2026.12.10, Go có sẵn trên máy (`MISE_DISABLE_TOOLS=go`). `toolbox` là shim do `CommandShim` ghi (cùng mã với nút "Cài lệnh toolbox" ở Cài đặt), trỏ tới bản **NativeAOT** do `verify.ps1` publish. Thư mục dữ liệu và thư mục shim là thư mục tạm, không đụng cấu hình thật.

Script: [`claude-code-cli.sh`](claude-code-cli.sh). Thao tác của người dùng ở giao diện (thêm agent `claude-code` phạm vi dự án chế độ "hỏi", tin dự án, bấm "Cho chạy một lần") được thay bằng ghi thẳng cơ sở dữ liệu trong script; các luồng giao diện đó kiểm riêng bằng `FlowTests`.

**Chưa làm:** chạy trên Windows (shim `toolbox.cmd`, `AttachConsole`), bấm tay.

## Kết quả (nguyên văn, đường dẫn thư mục tạm rút gọn thành `<tạm>`)

```
<tạm>/bin/toolbox
--- shim:
#!/bin/sh
# toolbox2-shim: do Toolbox tạo, gỡ ở Toolbox (Cài đặt)
exec "/home/user/ToolsManager/v2/artifacts/linux-x64/app/Toolbox" "$@"
claude rc=0
--- đề xuất sau lần 1:
[(1, 'claude-code', 'run', 'run_task {"project":"<tạm>/repo","task":"build"}', 'pending')]
claude rc=0
--- lần chạy:
[(1, 'Chạy tới build', 'succeeded', 'claude-code')]
--- nhật ký:
('claude-code', 'run_task', 'build', 'pending')
('claude-code', 'run_task', 'build', 'applied')
--- lệnh Bash Claude Code đã gọi:
[lan1]
  $ toolbox help; echo "---"; toolbox project --agent claude-code
    ← Toolbox v2 (đang dựng) |   toolbox                         mở giao diện |   toolbox search <từ> [--kind mcp|skill|plugin] [--sync] |   toolbox show <tên>              các cách cài, lệnh, biến cần nhập, runtime |   toolbox add <tên> [--client a,b] [--project <thư mục>] [--set K=V]… [--no-check] |                                   cài, ghi vào client, kiểm; bí mật lấy từ biến môi trường cùng tên |   toolbox connect <tên> --client a,b [--project <thư mục>] |   toolbox remove <tên>            gỡ khỏ
  $ toolbox run build --agent claude-code; echo "EXIT=$?"
    ← This Bash command contains multiple operations. The following part requires approval: echo "EXIT=$?"
  $ toolbox run build --agent claude-code
    ← Exit code 4 | Chờ duyệt: Lệnh này cần người dùng duyệt trước khi chạy. Đã gửi đề xuất 1 ở Toolbox (Của tôi › Cần chú ý). Sau khi được duyệt, gọi lại đúng lệnh này để chạy.
  > `toolbox run build` chưa chạy, vì lệnh này cần bạn duyệt trước.  **Kết quả `toolbox project --agent claude-code`:** ``` <tạm>/repo · đã tin Stack: Go () Task mise:   build   test   smoke   ci ← build, test  Việc CI chạy (mise run ci) ```  **Kết quả `toolbox run build --agent claude-code`:** - Mã thoát: **4** - Dòng kết quả cuối, nguyên văn:   ```   Chờ duyệt:
[lan2]
  $ toolbox help; echo "---"; toolbox project --agent claude-code
    ← Toolbox v2 (đang dựng) |   toolbox                         mở giao diện |   toolbox search <từ> [--kind mcp|skill|plugin] [--sync] |   toolbox show <tên>              các cách cài, lệnh, biến cần nhập, runtime |   toolbox add <tên> [--client a,b] [--project <thư mục>] [--set K=V]… [--no-check] |                                   cài, ghi vào client, kiểm; bí mật lấy từ biến môi trường cùng tên |   toolbox connect <tên> --client a,b [--project <thư mục>] |   toolbox remove <tên>            gỡ khỏ
  $ toolbox run build --agent claude-code; echo "EXIT=$?"
    ← This Bash command contains multiple operations. The following part requires approval: echo "EXIT=$?"
  $ toolbox run build --agent claude-code
    ← [build] [build] $ go build ./... |   ✓ build (mã 0) · xong | Lần chạy 1: xong · Đã chạy 1 task.
  > Đã xong, task build chạy thành công.  **`toolbox project --agent claude-code`:** dự án ở `<tạm>/repo` đã được tin. Stack là Go, có các task mise `build`, `test`, `smoke` và `ci` (`ci` chạy `build` rồi `test`).  **`toolbox run build --agent claude-code`:** - **Mã thoát:** 0. Task `build` cũng tự báo `mã 0` (lệnh chạy là `go build ./...`). Lưu ý: tôi không in t
```

Claude Code tự gọi `toolbox help` và `toolbox project` để biết cách dùng, rồi `toolbox run build --agent claude-code`. Lần 1 Toolbox giữ lại (mã 4, đề xuất `pending`), không chạy gì. Sau khi duyệt, lần 2 chạy `mise run build` (`go build ./...`), mã 0; bảng `run` ghi nguồn `claude-code`, nhật ký hoạt động ghi `pending` rồi `applied`. Lệnh `echo "EXIT=$?"` ghép sau bị Claude Code từ chối vì nằm ngoài `Bash(toolbox:*)`, nên Claude Code gọi lại lệnh `toolbox` trần.

Dòng `Stack: Go ()` trong trả lời của Claude Code là lỗi hiển thị của `toolbox project` khi stack nằm ở thư mục gốc. Đã sửa sau lần chạy này: thư mục gốc không in ngoặc rỗng.
