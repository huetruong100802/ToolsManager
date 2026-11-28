# ACCEPTANCE G1 + G3: trạng thái A-01…A-20 cho bản preview cục bộ

Đối chiếu `MVP_ACCEPTANCE.md` với những gì G1 (một máy, Control Plane + Worker Rust, loopback) đã làm. Kịch bản E1–E11 (G1) và E12–E18 (G3) nằm ở `platform/scripts/e2e.ps1`; chạy tất cả bằng `platform/scripts/verify.ps1`. Mỗi lần chạy e2e ghi `platform/artifacts/<ts>/evidence.md` (thư mục này không commit).

Quy ước trạng thái:
- **Đạt:** có kiểm chứng tự động trong phạm vi G1.
- **Local-equivalent:** chứng minh bằng mô phỏng trên một máy; chưa đủ cho tiêu chí gốc.
- **Chưa làm:** ngoài phạm vi G1 và G3.

| ID | Tiêu chí | Trạng thái | Kịch bản chứng minh | Ghi chú |
|---|---|---|---|---|
| A-01 | Desktop Control Plane chạy cục bộ | Đạt | `dev-up.ps1` dựng Control Plane tại `127.0.0.1:7820`; e2e khởi động nó ở mọi kịch bản | Chạy bằng `dotnet`, chưa có installer |
| A-02 | Server Control Plane chạy | Chưa làm | | G1 chỉ bind loopback, từ chối địa chỉ khác (ADR-006), chưa có TLS/mTLS |
| A-03 | Enroll Worker cần duyệt | Đạt | E1; integration test enroll → pending → approve/reject → claim một lần | Reject làm Worker exit 4 và không có `identity.json` |
| A-04 | Danh tính Worker duy nhất, thu hồi được | Đạt | E10 (revoke → Worker exit 4); integration test connect sau revoke bị từ chối | Chỉ lưu SHA-256 của credential |
| A-05 | Context Background và Interactive tách biệt | Đạt | E1, E2: hai `workerId` khác nhau, cùng `hostId` | Background mới là nhãn danh tính, chưa cài thành Windows Service |
| A-06 | Worker báo capability | Đạt | E2; integration test snapshot lưu và đọc lại qua `/workers/{id}` | |
| A-07 | Process chạy trên Worker đích | Local-equivalent | E3: `ppid` của process con == PID Worker, khác PID Control Plane; log hai phía cùng execution id | Chưa có Machine B. G1 hai máy vẫn mở |
| A-08 | stdout, stderr, exit code trả về | Đạt | E3, E4 (`exitCode` 3, stderr chứa `bye`) | |
| A-09 | Timeout và cancel trung thực | Đạt | E5 (TimedOut ≤ 6 s, PID chết), E6 (cancel, cả cây tiến trình chết) | Job Object; còn khe race giữa spawn và gán Job Object |
| A-10 | Dispatch trùng là idempotent | Đạt | E7 (redispatch khi Running, đúng 1 file `.mark`); test Rust dedupe | |
| A-11 | Reconcile sau mất kết nối | Đạt | E8 (restart Control Plane, kết quả Succeeded, tick không trùng), E9 (kill Worker → ReconciliationRequired → ManualReview, không chạy lại) | Không bao giờ tự chạy lại job khi trạng thái chưa chắc |
| A-12 | Workspace graph hợp lệ | Chưa làm | | Ngoài phạm vi G1 |
| A-13 | Workflow DAG hợp lệ | Đạt | E14 (chu trình, thiếu phụ thuộc, trùng id, action lạ: 400 kèm lỗi, không lưu gì; `tbx wf validate` exit 1); Unit test `WorkflowValidatorTests` (trùng id, thiếu phụ thuộc, tự phụ thuộc, chu trình 2 và 3 nút, action/param sai, tham chiếu input sai dạng); integration test 400 kèm đủ lỗi, không lưu gì | G3 (ADR-007) |
| A-14 | Workflow qua nhiều Worker | Local-equivalent | E12 (diamond: b, c chạy chồng thời gian trên 2 Worker khác nhau, parent PID của từng process = PID Worker đó; d bắt đầu sau cả hai), E16 (Worker mất job → NeedsAttention, không chạy lại; restart Control Plane giữa run → chạy tiếp, đúng 1 execution mỗi bước), E17 (cancel run); integration test 2 Worker giả: diamond đúng thứ tự, b/c chồng thời gian trên 2 Worker khác nhau, restart Control Plane giữa run không tạo execution trùng, Worker mất job thì NeedsAttention và không chạy lại | "Hai Worker" là hai context trên cùng một máy; Machine B vẫn mở |
| A-15 | Policy chặn thao tác trái phép | Đạt | E10 (401 không key, agent Modify bị Denied, `probe.identity@2` bị 409, Expired); unit test 5 nhánh `PolicyEngine` | Policy `g1-1`; Worker còn một lớp allowlist riêng |
| A-16 | Agent không tự duyệt | Đạt | E10 (agent approve → 403); integration test | |
| A-17 | Không lộ giá trị bí mật | Chưa làm | | Có quy tắc: không log credential, API key, poll secret (chỉ 8 ký tự đầu của hash). Chưa có bước quét log/artifact tự động |
| A-18 | CLI/MCP cùng ranh giới policy | Local-equivalent | `tbx` và dashboard gọi cùng API `/api/v1` nên cùng policy; E10 kiểm qua API | MCP chưa làm |
| A-19 | Canvas phản ánh state thật | Local-equivalent | Dashboard chỉ hiển thị dữ liệu API, poll 1,5 s, không tự suy state | Chưa có UI integration test, chưa kiểm trong trình duyệt tự động |
| A-20 | Overhead Worker chấp nhận được | Local-equivalent | E11: RSS idle sau 10 s (xem evidence) | Chỉ baseline idle bản Debug, chưa có ngưỡng, chưa đo khi đang chạy job |

## Failure injection (MVP_ACCEPTANCE §4) đã phủ

| Kịch bản | Nơi kiểm |
|---|---|
| Worker mất kết nối khi đang chạy | E9; integration test |
| Control Plane restart sau dispatch | E8; integration test restart |
| Dispatch trùng | E7; test Rust |
| Worker restart với journal chưa xong | E9 (journal → LOST → ManualReview); test Rust journal |
| Job hết hạn khi đang queue | E10 (Expired) |
| Cancel đến sau khi process đã thoát | test Rust (`ALREADY_EXITED`) |
| Protocol không tương thích | E10 (`--protocol-major 99` → exit 3) |
| Credential Worker bị thu hồi | E10 |
| Worker mất kết nối trước khi accept; trước khi start event | Integration test (DispatchUncertain → reconcile) |
| Truyền artifact bị ngắt | Chưa làm (G1 không có artifact) |

## Việc còn mở sau G1
1. Machine B thật + TLS/mTLS (A-02, A-07 đầy đủ).
2. Worker background thành Windows Service.
3. A-12 (workspace graph). A-13 đạt và A-14 đạt mức local-equivalent ở G3 (plan-platform-g3, E12–E18).
4. Quét bí mật tự động (A-17), MCP (A-18), UI integration test (A-19), benchmark khi đang chạy job (A-20).
