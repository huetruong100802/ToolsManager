# ToolBox Platform (G1 preview)

Sản phẩm song song với ứng dụng WPF (xem `docs/architecture/ADR/ADR-005-coexistence.md`). Đánh đổi của G1: `ADR-006-g1-local-tradeoffs.md`. Tiêu chí nghiệm thu và trạng thái: `docs/architecture/ACCEPTANCE_G1.md`.

G1 chứng minh một vòng khép kín trên **một máy**: Control Plane (.NET) điều phối, Worker (Rust) chạy process thật, mọi trạng thái đều trung thực (không có Succeeded nếu Worker không trả kết quả; không chạy lại job khi chưa chắc).

## Thành phần

| Thư mục | Nội dung |
|---|---|
| `src/ToolBox.ControlPlane` | ASP.NET Core: HTTP API và dashboard (`127.0.0.1:7820`), gRPC cho Worker (h2c, `127.0.0.1:7821`), SQLite, policy `g1-1`, state machine, reconcile |
| `src/ToolBox.Contracts` | Code sinh từ `contracts/worker.proto` (C#) |
| `src/ToolBox.Cli` | CLI `tbx` |
| `worker/` | Workspace Rust: `toolbox-worker`, `toolbox-probe` (tiến trình mẫu), `worker-protocol` |
| `contracts/` | `proto/` (`worker.proto`) và `fixtures/` (byte mẫu để kiểm hai phía khớp nhau) |
| `scripts/` | `cargo.ps1`, `dev-up.ps1`, `e2e.ps1`, `verify.ps1` |

## Yêu cầu
- .NET SDK 10, PowerShell 7 (`pwsh`), Rust stable.
- Cargo luôn chạy qua `pwsh -NoProfile -File platform/scripts/cargo.ps1 <args>`: dùng toolchain MSVC mặc định khi có Windows SDK, nếu không thì `stable-x86_64-pc-windows-gnu`. Kiểm tra bằng `-Probe`.

## Chạy nhanh
```powershell
pwsh -NoProfile -File platform/scripts/dev-up.ps1      # build, chạy Control Plane + enroll/approve 1 Worker interactive
```
Lệnh in URL dashboard (`http://127.0.0.1:7820`), key Human và key Agent (lấy từ `<DataDir>\control-plane\dev-keys.txt`). Dán key vào dashboard hoặc đặt `TOOLBOX_KEY`.
Dừng: `pwsh -NoProfile -File platform/scripts/dev-up.ps1 -Stop`.

Lưu ý: `dev-up.ps1` để process chạy nền; nếu đưa output qua pipe (`| Select-Object`) thì pipe chỉ đóng khi các process đó thoát, hãy chạy không qua pipe.

### CLI `tbx`
Build ra `platform/src/ToolBox.Cli/bin/Debug/net10.0/tbx.exe`; thêm thư mục đó vào PATH hoặc gọi trực tiếp.
```powershell
$env:TOOLBOX_KEY = '<human key>'      # TOOLBOX_API mặc định http://127.0.0.1:7820
tbx workers
tbx run <workerId> probe.identity@1 --wait
tbx run <workerId> probe.exit@1 code=3 --wait    # exit của tbx = exit code của process
tbx exec list | tbx exec show <id> | tbx exec cancel <id>
tbx enrollments --status pending | tbx enrollment approve <id>
tbx audit
```
Thêm `--json` để in dữ liệu thô. Lỗi HTTP in `title`/`detail` rồi exit 2.

### Worker thủ công
```powershell
toolbox-worker enroll --server http://127.0.0.1:7821 --token <t> --context interactive --data-dir <dir>
toolbox-worker run --data-dir <dir>
toolbox-worker status --data-dir <dir>
```
Mã thoát: 0 ok, 1 lỗi chung, 2 cấu hình/chưa enroll, 3 sai protocol, 4 bị từ chối (reject, hết hạn, revoke).
Allowlist cục bộ (lớp thẩm quyền thứ hai) ở `worker/config/actions.default.toml`.

## Kiểm tra
```powershell
pwsh -NoProfile -File platform/scripts/verify.ps1   # dotnet test, cargo test, cargo build, e2e
pwsh -NoProfile -File platform/scripts/e2e.ps1      # riêng E1–E11 (process thật, DataDir tạm)
```
`e2e.ps1` chọn cổng trống, tự dọn process, và ghi `platform/artifacts/<ts>/evidence.md` (bảng PASS/FAIL, PID, log hai phía, RSS). Dừng ngay ở bước đầu tiên fail.

## Kiến trúc ngắn
- Danh tính Worker là credential bearer 256-bit cấp sau khi người duyệt enroll; Control Plane chỉ lưu SHA-256; `workerId` suy ra từ credential.
- Execution đi qua 17 trạng thái, mọi chuyển đổi nguyên tử trong SQLite và có audit append-only. Agent không tự approve được.
- Mất kết nối: process của Worker vẫn chạy, Worker giữ journal; reconnect thì Control Plane gửi `ReconcileRequest`. Job không rõ kết quả đi tới `ReconciliationRequired` hoặc `ManualReview`, không tự chạy lại.

## Giới hạn đã biết
- G1 hai máy và TLS/mTLS chưa làm, nên Control Plane chỉ bind loopback. A-07 mới ở mức local-equivalent.
- Background Worker chưa cài thành Windows Service; chỉ có danh tính và context riêng.
- Có khe race giữa spawn và gán Job Object. Journal chưa compaction. Buffer event 4 MiB mỗi job.
- Dashboard chưa có test tự động trong trình duyệt.
- Chưa có workspace graph, workflow DAG, MCP, quét bí mật tự động (xem `ACCEPTANCE_G1.md`).
