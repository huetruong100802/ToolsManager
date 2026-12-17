# T-601: nhập dữ liệu v1 rồi chạy workflow vừa nhập

Ngày 2026-12-17, Linux (phiên cloud), mise 2026.12.10, bản Debug của `Toolbox.dll` và `Toolbox.AotProbe`.
Script: `import-v1.sh` (cùng thư mục). Dữ liệu v1 là `workspaces.json` tự dựng theo khoá `[DataMember]` của v1,
**không phải dữ liệu v1 thật của người dùng**. Bước "Tin dự án này" ở giao diện được thay bằng ghi thẳng cơ sở dữ liệu.

Workflow v1 "Dev": `build` (chờ thoát) → `api` (thư mục `api`, chờ dòng log `READY`, hạn 20 giây) → `test` (chờ thoát).

## Kết quả

```
+ Dự án | Demo | `…/v1e/proj`, chưa tin: mở dự án rồi bấm Tin để chạy task.
+ Bước | Demo › Dev › c2 | task `dev-c2`: `echo build-ok`
+ Bước | Demo › Dev › c1 | task `dev-c1`: `sh -c 'pwd; echo READY; sleep 30'`
+ Bước | Demo › Dev › c3 | task `dev-c3`: `sh -c 'echo test in $(pwd)'`
+ Workflow | Demo › Dev | task `dev` (3/3 bước, theo lô)
+ File workflow | Demo | Đã ghi `…/v1e/proj/mise.toml` và `…/v1e/proj/.toolbox/flow.toml`.
--- v1 không đổi:
giống
--- mise.toml:
# Nhập từ Toolbox v1 (workspace "Demo"). Chạy: mise run <tên workflow>.

[tasks.dev-c2]
description = "Dev › c2 (v1)"
run = "echo build-ok"

[tasks.dev-c1]
description = "Dev › c1 (v1)"
depends = ["dev-c2"]
dir = "{{config_root}}/api"
run = "sh -c 'pwd; echo READY; sleep 30'"

[tasks.dev-c3]
description = "Dev › c3 (v1)"
depends = ["dev-c1"]
run = "sh -c 'echo test in $(pwd)'"

[tasks.dev]
description = "Workflow \"Dev\" (v1)"
depends = ["dev-c2", "dev-c1", "dev-c3"]
--- .toolbox/flow.toml:
# Nhập từ Toolbox v1: phần mise không có (chờ dòng log, quy tắc).

[task.dev-c1]
ready_log = "READY"
ready_timeout = "20s"
--- toolbox run dev:
[dev-c2] [dev-c2] $ echo build-ok
[dev-c2] build-ok
[dev-c1] [dev-c1] $ sh -c 'pwd; echo READY; sleep 30'
[dev-c1] …/v1e/proj/api
[dev-c1] READY
[dev-c3] [dev-c3] $ sh -c 'echo test in $(pwd)'
[dev-c3] test in …/v1e/proj
Dịch vụ vẫn chạy: dừng khi lệnh thoát (thêm --hold để giữ đến Ctrl+C).
[dev-c1] [dev-c1] ERROR sh exited with non-zero status: killed by SIGKILL
[dev-c1] [dev-c1] ERROR task failed
  ✓ dev-c2 (mã 0) · xong
  – dev-c1 (mã 1) · đã dừng
  ✓ dev-c3 (mã 0) · xong
  ✓ dev (mã 0) · xong
Lần chạy 1: xong · Đã chạy 4 task; dịch vụ còn chạy: dev-c1.
rc=0
```

## Đọc kết quả

- File v1 giữ nguyên (so sha256 trước và sau).
- `dir = "{{config_root}}/api"` đưa `api` vào đúng thư mục con; `test` chạy ở gốc dự án.
- `test` chỉ bắt đầu sau khi `api` in `READY` (ready_log), như "chờ dòng log" của v1.
- `api` là dịch vụ: `toolbox run` không có `--hold` nên dừng nó khi thoát. Dòng `killed by SIGKILL` là do bị dừng, không phải do lỗi.

## Chưa làm

- Chưa chạy trên bản chép dữ liệu v1 thật (tiêu chí T-601), chưa chạy trên Windows.
