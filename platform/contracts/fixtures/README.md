# Fixtures contract v1

Mỗi file `.binpb` là một `WorkerMessage` (hoặc `ControlMessage` cho `job_dispatch`) đã encode protobuf.
C# (`ToolBox.Contracts.Tests`) và Rust (`worker-protocol/tests/fixtures.rs`) đều:
(a) decode fixture rồi assert từng field, (b) encode lại và so sánh **byte-for-byte** với file.

Regenerate chỉ qua test C#: `TOOLBOX_REGEN_FIXTURES=1 dotnet test platform/tests/ToolBox.Contracts.Tests`
(rồi chạy lại không có biến môi trường để xác nhận). Sửa giá trị ở `FixtureData.cs`, `fixtures.rs` và bảng này cùng lúc.

Chung: `protocol_major = 1`, `sent_at_unix_ms = 1764201600000`.

| File | Kiểu | message_id | sequence | Payload |
|---|---|---|---|---|
| `hello.binpb` | WorkerMessage | `fx-hello-0001` | 1 | `Hello{supported_majors=[1], worker_version="0.1.0", context=INTERACTIVE, hostname="TBX-HOST-01", os="windows", arch="x86_64", pid=4242}` |
| `job_dispatch.binpb` | ControlMessage | `fx-dispatch-0001` | 2 | `JobDispatch{job_id="job-0001", idempotency_key="idem-0001", action_id="probe.echo", action_version=1, params=[{text, "xin chào thế giới ✓ 日本語"}, {count, "3"}], timeout_seconds=30, expires_at_unix_ms=1764201900000, max_output_bytes=1048576, policy_decision_id="pd-0001", correlation_id="corr-0001"}` |
| `execution_event.binpb` | WorkerMessage | `fx-event-0001` | 3 | `ExecutionEvent{job_id="job-0001", seq=1, kind=STDOUT, at_unix_ms=1764201600123, data=FF 00 80 (không phải UTF-8), pid=5150}` |
| `job_result.binpb` | WorkerMessage | `fx-result-0001` | 4 | `JobResult{job_id="job-0001", state=FAILED, exit_code=-1, started_at_unix_ms=1764201600100, ended_at_unix_ms=1764201601100, last_seq=7, stdout_bytes=128, stderr_bytes=64, truncated=true, output_incomplete=false, detail="exit -1"}` |
| `reconcile_response.binpb` | WorkerMessage | `fx-reconcile-0001` | 5 | `ReconcileResponse{jobs=[{job-0001, known=true, SUCCEEDED, last_seq=9}, {job-0002, known=false, UNSPECIFIED, last_seq=0}]}` |
