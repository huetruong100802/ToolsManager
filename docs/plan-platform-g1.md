# Plan G1: ToolBox Platform (Control Plane .NET + Rust Worker)

> **Bàn giao cho:** Sonnet (executor), chạy từ P1 đến P10 trong một phiên.
> **Nguồn yêu cầu:** `docs/architecture/` (sau P1; hiện là `ToolBox-Architecture-Plan/`), gồm ROADMAP P0–P2, EXECUTION_MODEL, WORKER_PROTOCOL, SECURITY_MODEL và MVP_ACCEPTANCE.
> **Ngày lập:** 2026-11-27. **Branch:** `feature/platform-g1` (tạo trước P1, từ `main`).
> **Cách chạy:** dùng skill `plan-phases` (gate `plan-gate.ps1`), hoặc chạy tay tuần tự theo thứ tự wave ở §11. Mọi lựa chọn thiết kế ở §1–§9 **đã chốt**. Executor không được tự đổi; nếu buộc phải lệch, ghi vào `## Điều chỉnh`.

---

## 0. Mục tiêu, phạm vi, định nghĩa "xong"

**Mục tiêu:** chứng minh lát dọc rủi ro nhất của kiến trúc gồm danh tính Worker, enrollment có duyệt, protocol gRPC version hoá, chạy process thật có allowlist, stream output, timeout, cancel, chống trùng, journal và reconcile sau mất kết nối. Toàn bộ chạy được trên **một máy Windows** và kèm bằng chứng lặp lại được. Ngoài ra có CLI và dashboard đọc trạng thái thật để demo.

**Trong phạm vi:** ROADMAP P0 (phần cần cho slice), P1 (trừ Windows Service và mTLS), P2 đầy đủ, CLI tối thiểu, dashboard chỉ đọc kèm nút approve/cancel.

**Ngoài phạm vi (không làm, không tạo stub):** Workspace/Workflow (P3–P4), Server profile/PostgreSQL, mTLS/TLS, Windows Service install, secrets provider, artifacts, MCP gateway mới, Canvas, sửa app WPF `src/Toolbox`.

**Xong khi:** `platform/scripts/verify.ps1` exit 0. Script này chạy toàn bộ `dotnet test`, `cargo test` và `e2e.ps1`, với mọi kịch bản E1–E11 PASS, đồng thời sinh `platform/artifacts/<ts>/evidence.md`.

---

## 1. Ràng buộc môi trường đã đo (2026-11-27)

| Fact | Hệ quả |
|---|---|
| .NET SDK 10.0.401, 8.0.x | Project mới dùng `net10.0` |
| Rust 1.99.1, toolchain `stable-x86_64-pc-windows-msvc` | **`cargo build` hello-world FAIL ở bước link**: có MSVC 14.44 nhưng **không có Windows SDK** (`C:\Program Files (x86)\Windows Kits\10\Lib` không tồn tại) |
| Không có `protoc`, WSL, Docker | Rust codegen dùng `protox` (thuần Rust). .NET dùng `Grpc.Tools` (đã kèm protoc) |
| `C:\Program Files\Git\usr\bin\link.exe` nằm trong PATH của Bash | Không chạy cargo trong Git Bash; luôn chạy qua `platform/scripts/cargo.ps1` (pwsh) |
| Repo hiện tại: app WPF net48 `src/Toolbox`, `Toolbox.slnx`, CI `release.yml` chỉ build/test `src/Toolbox` + `tests/Toolbox.Tests` | Platform đặt trong `platform/` với `.slnx` riêng, **không đụng** `src/`, `tests/`, `Toolbox.slnx`, `.github/` |
| Test framework trong repo: xunit 2.9.2, Microsoft.NET.Test.Sdk 17.11.1 | Test project mới dùng cùng version |

**Xử lý Rust (P1):**
1. Ưu tiên, không cần admin: `rustup toolchain install stable-x86_64-pc-windows-gnu --profile minimal`. Toolchain GNU có sẵn linker mingw self-contained.
2. Hệ quả bắt buộc: **cấm crate cần trình biên dịch C/asm**, tức không dùng `ring`, `rustls`, `aws-lc-*`, `rusqlite` bundled, `openssl`, `zstd-sys`. Tonic chỉ dùng **không TLS**. Journal dùng JSONL, không dùng SQLite.
3. `cargo.ps1` tự chọn toolchain: nếu có Windows SDK Lib thì dùng mặc định (msvc), ngược lại dùng `+stable-x86_64-pc-windows-gnu`. Sau này user cài Windows SDK qua VS Installer thì tự chuyển sang msvc, không cần sửa gì.

---

## 2. Quyết định đã chốt (ghi thành ADR ở P1)

**ADR-005 Coexistence.** Platform mới là sản phẩm song song trong `platform/`. App WPF giữ nguyên. Không chia sẻ code với net48. Tích hợp sau này (WPF gọi API, import `tools.json`) thuộc milestone khác.

**ADR-006 G1 local-only trade-offs** (đều có lộ trình gỡ):
- Control Plane ↔ Worker: **gRPC h2c trên loopback**. Danh tính Worker = credential bearer 256-bit do Control Plane cấp sau khi approve; Control Plane chỉ lưu SHA-256. `workerId` lấy từ credential, **không** tin trường do client gửi.
- Control Plane **từ chối khởi động** nếu cấu hình bind địa chỉ không phải loopback, vì chưa có TLS. Đây là guard an toàn cho đến milestone TLS.
- Client principal: API key cục bộ, gồm 2 principal mặc định `local-user` (Human) và `local-agent` (Agent).
- Không có Machine B: "remote" được mô phỏng bằng **process Worker riêng, danh tính riêng, data dir riêng, kết nối qua socket**. Bằng chứng chạy trên Worker là `ppid` của process con == PID Worker và ≠ PID Control Plane. **A-07 đạt ở mức local-equivalent; G1 hai máy vẫn còn mở**, phải ghi trung thực trong evidence.
- Worker journal: JSONL append + `fsync` trước khi spawn.
- Kill cây process: Windows Job Object có `KILL_ON_JOB_CLOSE`. Process gán vào job ngay sau spawn. Khe race giữa spawn và assign được chấp nhận và ghi vào giới hạn đã biết.

**Chưa kiểm docs (engineering-guidance gate chưa route được vì chưa có project net10):** h2c cần endpoint `Http2` riêng; `TestServer` hỗ trợ gRPC bidi streaming; Microsoft.Data.Sqlite WAL. P1 phải chạy gate sau khi tạo csproj (xem P1). Nếu gate hoặc thực nghiệm cho kết quả khác thì sửa theo docs và ghi `## Điều chỉnh`.

---

## 3. Cấu trúc repo đích

```
docs/architecture/                 # chuyển từ ToolBox-Architecture-Plan/ (git mv sau khi add)
  ADR/ADR-005-coexistence.md
  ADR/ADR-006-g1-local-tradeoffs.md
platform/
  README.md                        # cách chạy, kiến trúc G1, giới hạn
  ToolBox.Platform.slnx
  Directory.Build.props            # net10.0, Nullable enable, ImplicitUsings, LangVersion latest, TreatWarningsAsErrors=false
  contracts/
    proto/toolbox/worker/v1/worker.proto
    fixtures/README.md             # bảng giá trị chuẩn
    fixtures/*.binpb
  src/ToolBox.Contracts/           # Grpc.Tools, GrpcServices=Both
  src/ToolBox.ControlPlane/        # ASP.NET Core: HTTP API + gRPC + dashboard
  src/ToolBox.Cli/                 # tbx.exe
  tests/ToolBox.Contracts.Tests/
  tests/ToolBox.ControlPlane.Tests/
  worker/
    Cargo.toml                     # workspace: crates/*
    config/actions.default.toml
    crates/worker-protocol/        # build.rs: protox + tonic-prost-build
    crates/toolbox-worker/         # bin
    crates/toolbox-probe/          # bin: tiến trình mẫu cho test/e2e
  scripts/cargo.ps1  dev-up.ps1  e2e.ps1  verify.ps1
  artifacts/                       # gitignored, evidence e2e
```

`.gitignore` thêm: `platform/worker/target/` và `platform/artifacts/`. `bin/`, `obj/` đã có.

---

## 4. Contract: `worker.proto` (P2, chép nguyên văn rồi mới sửa nếu compile lỗi)

```proto
syntax = "proto3";
package toolbox.worker.v1;
option csharp_namespace = "ToolBox.Contracts.Worker.V1";

service WorkerGateway {
  rpc Enroll(EnrollRequest) returns (EnrollResponse);
  rpc PollEnrollment(PollEnrollmentRequest) returns (PollEnrollmentResponse);
  // Metadata bắt buộc: authorization: Bearer <credential>
  rpc Connect(stream WorkerMessage) returns (stream ControlMessage);
}

enum WorkerContext { WORKER_CONTEXT_UNSPECIFIED = 0; WORKER_CONTEXT_BACKGROUND = 1; WORKER_CONTEXT_INTERACTIVE = 2; }
enum RiskClass {
  RISK_CLASS_UNSPECIFIED = 0; RISK_CLASS_READ = 1; RISK_CLASS_BUILD_TEST = 2; RISK_CLASS_PROCESS_CONTROL = 3;
  RISK_CLASS_MODIFY = 4; RISK_CLASS_DEVICE_CONTROL = 5; RISK_CLASS_ADMIN = 6;
}
enum EnrollmentStatus {
  ENROLLMENT_STATUS_UNSPECIFIED = 0; ENROLLMENT_STATUS_PENDING = 1; ENROLLMENT_STATUS_APPROVED = 2;
  ENROLLMENT_STATUS_REJECTED = 3; ENROLLMENT_STATUS_CLAIMED = 4; ENROLLMENT_STATUS_EXPIRED = 5;
}
enum JobState {
  JOB_STATE_UNSPECIFIED = 0; JOB_STATE_ACCEPTED = 1; JOB_STATE_RUNNING = 2; JOB_STATE_SUCCEEDED = 3;
  JOB_STATE_FAILED = 4; JOB_STATE_TIMED_OUT = 5; JOB_STATE_CANCELLED = 6; JOB_STATE_LOST = 7;
}
enum RejectReason {
  REJECT_REASON_UNSPECIFIED = 0; REJECT_REASON_UNKNOWN_ACTION = 1; REJECT_REASON_UNSUPPORTED_VERSION = 2;
  REJECT_REASON_INVALID_PARAMS = 3; REJECT_REASON_EXPIRED = 4; REJECT_REASON_PATH_OUTSIDE_ROOT = 5;
  REJECT_REASON_CAPACITY = 6; REJECT_REASON_INTERNAL = 7;
}
enum EventKind {
  EVENT_KIND_UNSPECIFIED = 0; EVENT_KIND_STARTED = 1; EVENT_KIND_STDOUT = 2; EVENT_KIND_STDERR = 3;
  EVENT_KIND_TRUNCATED = 4; EVENT_KIND_WARNING = 5;
}
enum CancelOutcome {
  CANCEL_OUTCOME_UNSPECIFIED = 0; CANCEL_OUTCOME_TERMINATED = 1; CANCEL_OUTCOME_ALREADY_EXITED = 2;
  CANCEL_OUTCOME_NOT_FOUND = 3; CANCEL_OUTCOME_FAILED_TO_STOP = 4;
}

message Param { string name = 1; string value = 2; }   // repeated thay cho map để encode tất định

message EnrollRequest {
  string enrollment_token = 1; string host_id = 2; string hostname = 3; WorkerContext context = 4;
  string worker_version = 5; string os = 6; string arch = 7;
}
message EnrollResponse { string enrollment_id = 1; string poll_secret = 2; }
message PollEnrollmentRequest { string enrollment_id = 1; string poll_secret = 2; }
message PollEnrollmentResponse { EnrollmentStatus status = 1; string worker_id = 2; string credential = 3; string reason = 4; }

message WorkerMessage {
  uint32 protocol_major = 1; string message_id = 2; uint64 sequence = 3; int64 sent_at_unix_ms = 4;
  oneof payload {
    Hello hello = 10; Heartbeat heartbeat = 11; CapabilitySnapshot capabilities = 12;
    JobAccepted job_accepted = 13; JobRejected job_rejected = 14; ExecutionEvent event = 15;
    JobResult result = 16; ReconcileResponse reconcile = 17; CancelAck cancel_ack = 18;
  }
}
message ControlMessage {
  uint32 protocol_major = 1; string message_id = 2; uint64 sequence = 3; int64 sent_at_unix_ms = 4;
  oneof payload { HelloAck hello_ack = 10; JobDispatch dispatch = 11; CancelJob cancel = 12; ReconcileRequest reconcile = 13; }
}

message Hello {
  repeated uint32 supported_majors = 1; string worker_version = 2; WorkerContext context = 3;
  string hostname = 4; string os = 5; string arch = 6; uint32 pid = 7;
}
message HelloAck { bool accepted = 1; uint32 negotiated_major = 2; string worker_id = 3; string reason = 4; }
message Heartbeat { uint32 running_jobs = 1; uint64 rss_bytes = 2; }

message ParamSpec { string name = 1; string kind = 2; bool required = 3; }   // kind: int|string|bool|path
message ActionCapability { string action_id = 1; uint32 version = 2; RiskClass risk = 3; repeated ParamSpec params = 4; }
message CapabilitySnapshot { repeated ActionCapability actions = 1; repeated Param facts = 2; }

message JobDispatch {
  string job_id = 1; string idempotency_key = 2; string action_id = 3; uint32 action_version = 4;
  repeated Param params = 5; uint32 timeout_seconds = 6; int64 expires_at_unix_ms = 7;
  uint64 max_output_bytes = 8; string policy_decision_id = 9; string correlation_id = 10;
}
message JobAccepted { string job_id = 1; bool duplicate = 2; JobState current_state = 3; }
message JobRejected { string job_id = 1; RejectReason reason = 2; string detail = 3; }
message ExecutionEvent { string job_id = 1; uint64 seq = 2; EventKind kind = 3; int64 at_unix_ms = 4; bytes data = 5; uint32 pid = 6; }
message JobResult {
  string job_id = 1; JobState state = 2; optional int32 exit_code = 3; int64 started_at_unix_ms = 4;
  int64 ended_at_unix_ms = 5; uint64 last_seq = 6; uint64 stdout_bytes = 7; uint64 stderr_bytes = 8;
  bool truncated = 9; bool output_incomplete = 10; string detail = 11;
}
message CancelJob { string job_id = 1; string reason = 2; }
message CancelAck { string job_id = 1; CancelOutcome outcome = 2; string detail = 3; }
message JobCursor { string job_id = 1; uint64 last_seq = 2; }
message ReconcileRequest { repeated JobCursor jobs = 1; }
message JobStatus { string job_id = 1; bool known = 2; JobState state = 3; uint64 last_seq = 4; }
message ReconcileResponse { repeated JobStatus jobs = 1; }
```

**Quy tắc protocol:**
- `protocol_major` = 1. Message đầu tiên trên stream **phải** là `Hello`; nếu không thì Control Plane đóng stream với `InvalidArgument`.
- Control Plane hỗ trợ major {1}. Nếu giao với `supported_majors` rỗng thì gửi `HelloAck{accepted=false, reason="incompatible protocol"}` rồi đóng stream. Worker exit code **3**.
- Credential không hợp lệ hoặc Worker đã bị revoke thì gRPC `Unauthenticated` trước cả Hello. Worker exit code **4** và **không** retry.
- `sequence` tăng dần theo từng chiều, từng stream. `seq` trong `ExecutionEvent` tăng dần **theo job**, bắt đầu từ 1, liên tục qua mọi lần reconnect.
- Mã exit của Worker: 0 bình thường, 2 lỗi cấu hình, 3 protocol không tương thích, 4 bị từ chối danh tính.

**Fixtures (P2):** `hello`, `job_dispatch` (2 param, có ký tự Unicode), `execution_event` (data chứa byte không phải UTF-8 `0xFF 0x00 0x80`), `job_result` (`exit_code = -1`), `reconcile_response` (2 job). Mỗi fixture bọc trong `WorkerMessage`/`ControlMessage`, `sent_at_unix_ms = 1764201600000`, `message_id` cố định. Giá trị chuẩn ghi trong `fixtures/README.md`. C# và Rust đều (a) decode fixture rồi assert từng field, (b) encode lại và **so sánh byte** với file. Regenerate chỉ qua test C# khi `TOOLBOX_REGEN_FIXTURES=1`.

---

## 5. Control Plane (.NET): thiết kế chốt

### 5.1 Hosting
- `Kestrel`: endpoint HTTP API và dashboard ở `127.0.0.1:7820` (Http1AndHttp2), endpoint gRPC ở `127.0.0.1:7821` (**Http2 only**, h2c). Cấu hình qua `ControlPlane:HttpUrl`, `ControlPlane:GrpcUrl`.
- `ControlPlaneOptions`: `DataDir` (mặc định `%LOCALAPPDATA%\ToolBox\platform\control-plane`), `HeartbeatTimeoutSeconds = 15`, `AcceptTimeoutSeconds = 10`, `DefaultExpirySeconds = 300`, `MaxExpirySeconds = 3600`, `DefaultTimeoutSeconds = 60`, `MaxTimeoutSeconds = 600`, `DefaultMaxOutputBytes = 1048576`, `DevTools = false`.
- **Guard:** host của URL nào khác `127.0.0.1`, `localhost` hoặc `::1` thì throw khi khởi động (ADR-006), kèm unit test.
- Log: console theo dạng `ILogger` mặc định. **Mọi log liên quan execution đều kèm `ExecutionId` và `WorkerId`**, để làm bằng chứng A-07.

### 5.2 Persistence: SQLite (`Microsoft.Data.Sqlite`, không EF)
Mỗi thao tác mở connection riêng; khi mở chạy `PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON`. Schema là file `Persistence/Schema.sql` dạng embedded resource, kèm bảng `schema_version` (v1). Mọi SQL dùng tham số, mọi lệnh list có `LIMIT` với tối đa 200.

```sql
CREATE TABLE workers(id TEXT PRIMARY KEY, host_id TEXT NOT NULL, hostname TEXT NOT NULL, context TEXT NOT NULL,
  os TEXT, arch TEXT, worker_version TEXT, credential_hash TEXT NOT NULL UNIQUE, status TEXT NOT NULL, -- active|revoked
  approved_by TEXT NOT NULL, created_at INTEGER NOT NULL, revoked_at INTEGER, last_seen_at INTEGER, last_pid INTEGER,
  capabilities_json TEXT, capabilities_at INTEGER);
CREATE TABLE enrollment_tokens(token_hash TEXT PRIMARY KEY, created_by TEXT NOT NULL, created_at INTEGER NOT NULL,
  expires_at INTEGER NOT NULL, max_uses INTEGER NOT NULL, used_count INTEGER NOT NULL DEFAULT 0);
CREATE TABLE enrollments(id TEXT PRIMARY KEY, poll_secret_hash TEXT NOT NULL, host_id TEXT NOT NULL, hostname TEXT NOT NULL,
  context TEXT NOT NULL, os TEXT, arch TEXT, worker_version TEXT, status TEXT NOT NULL, -- pending|approved|rejected|claimed|expired
  worker_id TEXT, created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL, decided_by TEXT, decided_at INTEGER);
CREATE TABLE executions(id TEXT PRIMARY KEY, requested_by TEXT NOT NULL, principal_kind TEXT NOT NULL, worker_id TEXT NOT NULL,
  action_id TEXT NOT NULL, action_version INTEGER NOT NULL, params_json TEXT NOT NULL, params_fingerprint TEXT NOT NULL,
  idempotency_key TEXT, state TEXT NOT NULL, state_reason TEXT, reconcile_from TEXT, policy_decision TEXT NOT NULL,
  policy_version TEXT NOT NULL, approved_by TEXT, timeout_seconds INTEGER NOT NULL, max_output_bytes INTEGER NOT NULL,
  expires_at INTEGER NOT NULL, created_at INTEGER NOT NULL, dispatched_at INTEGER, started_at INTEGER, ended_at INTEGER,
  exit_code INTEGER, pid INTEGER, stdout_bytes INTEGER NOT NULL DEFAULT 0, stderr_bytes INTEGER NOT NULL DEFAULT 0,
  truncated INTEGER NOT NULL DEFAULT 0, output_incomplete INTEGER NOT NULL DEFAULT 0, last_seq INTEGER NOT NULL DEFAULT 0,
  UNIQUE(requested_by, idempotency_key));
CREATE TABLE execution_events(execution_id TEXT NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, at INTEGER NOT NULL,
  data BLOB, PRIMARY KEY(execution_id, seq));
CREATE TABLE audit(id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, principal TEXT NOT NULL, kind TEXT NOT NULL,
  action TEXT NOT NULL, target TEXT, detail_json TEXT);
```
- Thời gian lưu dạng unix ms. ID dùng `Guid.CreateVersion7().ToString("N")`.
- `audit` **chỉ INSERT**: `AuditStore` không có hàm update/delete. Thêm test reflection để khẳng định điều này.
- Event: `INSERT OR IGNORE` theo (`execution_id`, `seq`), nên trùng thì bị bỏ (dedupe). `last_seq = MAX`.

### 5.3 Principal và xác thực
- Lần đầu khởi động: tạo `principals.json` (name, kind, key_hash) và `dev-keys.txt` (key plaintext, chỉ trong DataDir) cho `local-user` (Human) và `local-agent` (Agent). Key là 32 byte random dạng base64url.
- Header `X-Api-Key`. Thiếu hoặc sai trả 401 ProblemDetails. Endpoint `GET /api/v1/health` không cần auth.
- Dashboard và CLI đọc key từ người dùng hoặc từ biến môi trường `TOOLBOX_KEY`.

### 5.4 Action catalog (bên Control Plane là nguồn quyết định quyền)
File `ToolBox.ControlPlane/Catalog/actions.json` (copy ra output):

| action@ver | risk | requiresApproval | params |
|---|---|---|---|
| `probe.identity@1` | Read | false | none |
| `system.hostname@1` | Read | false | none |
| `dotnet.version@1` | Read | false | none |
| `probe.exit@1` | BuildTest | false | `code:int` (bắt buộc) |
| `probe.spam@1` | BuildTest | false | `bytes:int` (bắt buộc) |
| `probe.sleep@1` | ProcessControl | false | `seconds:int` (bắt buộc), `child:bool` |
| `probe.mark@1` | Modify | **true** | `dir:path` (bắt buộc) |
| `probe.identity@2` | Read | false | none; **cố ý không Worker nào cung cấp**, dùng cho test 409 |

### 5.5 Policy (`PolicyEngine.Decide`, `policy_version = "g1-1"`)
Thứ tự kiểm tra như sau. Hai bước 1–2 **không** lưu execution (chỉ ghi audit); từ bước 3 trở đi thì lưu execution:
1. Action@version không có trong catalog, hoặc params sai kiểu/thiếu/thừa: **400**.
2. Worker không tồn tại hoặc đã revoke: **404/409**. Capability snapshot của Worker không có action@version đó: **409** `"action not provided by worker"` (discovered ≠ authorized, và ngược lại).
3. Principal Agent và risk ≥ Modify: **Denied**, trả 403 kèm `executionId`.
4. `requiresApproval`, hoặc principal Agent với risk > Read: **AwaitingApproval** (202).
5. Còn lại: **Queued** (202).
- **Approve/Deny:** chỉ principal Human, nếu không trả 403. Agent **không bao giờ** approve được, kể cả request của người khác (A-16). Human tự approve request của chính mình được phép (Desktop một người dùng), và audit ghi rõ.
- Idempotency: `POST /executions` có `idempotencyKey` trùng (cùng `requested_by`) thì trả lại execution cũ với 200, không tạo mới.

### 5.6 State machine (`Execution/ExecutionState.cs`)
Enum: `Requested, Denied, AwaitingApproval, Queued, Expired, Dispatched, DispatchUncertain, Rejected, Accepted, Running, CancelRequested, Succeeded, Failed, TimedOut, Cancelled, ReconciliationRequired, ManualReview`.
Terminal: `Denied, Expired, Rejected, Succeeded, Failed, TimedOut, Cancelled, ManualReview`.

| Từ | Được phép chuyển sang |
|---|---|
| Requested | Denied, AwaitingApproval, Queued |
| AwaitingApproval | Queued, Denied, Expired, Cancelled |
| Queued | Dispatched, Expired, Cancelled |
| Dispatched | Accepted, Rejected, Running, DispatchUncertain, ReconciliationRequired, Failed |
| DispatchUncertain | Queued\*, Accepted, Running, ReconciliationRequired, Succeeded, Failed, TimedOut, Cancelled, ManualReview |
| Accepted | Running, Failed, CancelRequested, ReconciliationRequired |
| Running | Succeeded, Failed, TimedOut, CancelRequested, ReconciliationRequired |
| CancelRequested | Cancelled, Succeeded, Failed, TimedOut, ReconciliationRequired |
| ReconciliationRequired | Queued\*, Accepted, Running, CancelRequested, Succeeded, Failed, TimedOut, Cancelled, ManualReview |

\* Chỉ được quay về `Queued` khi Worker trả lời `known=false` **và** trạng thái trước đó (`reconcile_from`, hoặc chính trạng thái hiện tại) ∈ {Dispatched, DispatchUncertain}. Lý do: Worker ghi journal trước khi accept, nên `known=false` chứng minh job chưa từng chạy. `known=false` với trạng thái trước đó là Accepted/Running/CancelRequested thì **ManualReview** (journal mất). Tuyệt đối không chạy lại job đã có khả năng đã chạy.

`ExecutionStore.TryTransition(id, expectedFrom[], to, reason)` dùng `UPDATE … WHERE id=@id AND state IN (…)`. Nếu 0 dòng được cập nhật thì không đổi gì, ghi audit `invalid_transition` và log warning. **Mọi** thay đổi state đều đi qua hàm này, kèm ghi audit.

Ánh xạ kết quả từ Worker: `SUCCEEDED → Succeeded`, `FAILED → Failed`, `TIMED_OUT → TimedOut`, `CANCELLED → Cancelled`, `LOST → ManualReview` (reason = detail). Worker chỉ báo `SUCCEEDED` khi exit code = 0.

### 5.7 Worker gateway, session, dispatcher, reconciler
- **Enroll:** token phải còn hạn và `used_count < max_uses`, nếu không trả `PermissionDenied`. Tạo enrollment `pending`, hạn 30 phút, rồi trả `enrollment_id` và `poll_secret` (lưu hash).
- **PollEnrollment:** sai secret trả `PermissionDenied`. `approved` chưa claim thì sinh credential, tạo dòng `workers`, chuyển `claimed` và trả credential **một lần duy nhất**. Đã `claimed` thì trả `CLAIMED` nhưng không có credential.
- **Connect:** xác thực metadata → Hello → HelloAck → đăng ký `WorkerSessions[workerId]`. Mỗi Worker chỉ một session: session mới thay session cũ, session cũ bị huỷ. Cập nhật `last_seen_at` và `last_pid`. Sau đó:
  1. Gửi `ReconcileRequest` gồm mọi execution non-terminal của Worker này từ Dispatched trở đi (cursor = `last_seq`).
  2. Vòng đọc: `Heartbeat` cập nhật `last_seen`; `CapabilitySnapshot` lưu `capabilities_json`; còn lại chuyển cho `ExecutionCoordinator`.
- **Revoke** (`POST /workers/{id}/revoke`): `status=revoked`, huỷ session đang mở, rồi audit.
- **Mất session** (stream kết thúc hoặc lỗi): execution non-terminal từ Dispatched trở đi của Worker chuyển sang `ReconciliationRequired` (ghi `reconcile_from`).
- **Khởi động Control Plane:** mọi execution ở Dispatched, DispatchUncertain, Accepted, Running hoặc CancelRequested chuyển sang `ReconciliationRequired` với reason `"control plane restarted"`.
- **Dispatcher** (`BackgroundService`, tick 500 ms):
  - Queued/AwaitingApproval quá `expires_at` thì Expired.
  - Queued có Worker online thì gửi `JobDispatch` (job_id = execution id) và chuyển Dispatched.
  - Dispatched quá `AcceptTimeoutSeconds` chưa có accept/reject thì DispatchUncertain, rồi gửi `ReconcileRequest` cho job đó nếu session còn.
- **Xử lý ReconcileResponse:** `known` → chuyển theo `state` của Worker. Worker sau đó tự replay event có `seq > last_seq` và gửi `JobResult` nếu job đã terminal. `!known` → áp dụng quy tắc \* ở trên.
- **Cancel** (`POST /executions/{id}/cancel`):
  - Queued/AwaitingApproval: chuyển Cancelled ngay.
  - Accepted/Running: chuyển CancelRequested; gửi `CancelJob` nếu session còn, nếu không thì gửi lúc reconnect (sau reconcile, với job ở CancelRequested).
  - `CancelAck` chỉ ghi audit. State terminal đến từ `JobResult`. Trường hợp `NOT_FOUND` thì ManualReview.
- **DevTools** (chỉ khi `DevTools=true`, chỉ Human): `POST /api/v1/dev/executions/{id}/redispatch` gửi lại **nguyên** `JobDispatch` cũ, bất kể state hiện tại. Endpoint dùng cho A-10. Khi `DevTools=false` thì endpoint trả 404 (có test).

### 5.8 HTTP API (`/api/v1`, JSON camelCase, lỗi dạng ProblemDetails)

| Method | Path | Ai | Ghi chú |
|---|---|---|---|
| GET | `/health` | không cần auth | `{status, version, pid}` |
| GET | `/me` | mọi principal | `{name, kind}` |
| POST | `/enrollment-tokens` | Human | body `{ttlMinutes≤60=15, maxUses≤10=1}`; trả `{token, expiresAt}` |
| GET | `/enrollments?status=` | mọi principal | |
| POST | `/enrollments/{id}/approve` · `/reject` | Human | |
| GET | `/workers` · `/workers/{id}` | mọi principal | gồm `online`, `lastSeenAt`, `context`, `capabilities` |
| POST | `/workers/{id}/revoke` | Human | |
| GET | `/actions` | mọi principal | catalog |
| POST | `/executions` | mọi principal | `{workerId, actionId, actionVersion, params:{k:v}, idempotencyKey?, timeoutSeconds?, expiresInSeconds?}` |
| GET | `/executions?limit=50&workerId=&state=` | mọi principal | mới nhất trước |
| GET | `/executions/{id}` | mọi principal | record + `stdoutTail`/`stderrTail` (≤16 KB, UTF-8 lossy) |
| GET | `/executions/{id}/events?afterSeq=0&limit=200` | mọi principal | `data` dạng base64 |
| POST | `/executions/{id}/approve` · `/deny` | Human | |
| POST | `/executions/{id}/cancel` | mọi principal | |
| GET | `/audit?limit=100` | Human | |

---

## 6. Rust Worker: thiết kế chốt

### 6.1 Crates (dùng `cargo add` để lấy bản mới nhất tương thích; ghi version thực tế vào NOTES)
`tokio` (rt-multi-thread, macros, process, io-util, time, sync, fs, signal), `tonic` (mặc định, **không** feature tls), `prost`, `tonic-prost`. Build-deps: `tonic-prost-build`, `protox` (chọn bản cùng `prost-types` với `prost`; nếu xung đột thì chốt cặp nào compile được). Thêm: `clap` (derive), `serde`, `serde_json`, `toml`, `uuid` (v4), `tracing`, `tracing-subscriber`, `anyhow`, `windows-sys` (Win32_Foundation, Win32_System_JobObjects, Win32_System_Threading, Win32_System_ProcessStatus, Win32_System_Registry, Win32_Security). Nhắc lại cấm crate C ở §1.

`worker-protocol/build.rs`: `protox::compile(["toolbox/worker/v1/worker.proto"], ["../../../contracts/proto"])` → `tonic_prost_build::configure().compile_fds(fds)`. Thêm `cargo:rerun-if-changed`.

### 6.2 CLI `toolbox-worker`
```
toolbox-worker enroll --server http://127.0.0.1:7821 --token <t> --context interactive|background --data-dir <dir> [--wait-seconds 600]
toolbox-worker run    --data-dir <dir> [--actions <toml>] [--protocol-major <n>]   # --protocol-major ẩn, chỉ dùng test
toolbox-worker status --data-dir <dir>      # in JSON identity (không in credential) + số job trong journal
toolbox-worker unregister --data-dir <dir>  # xoá identity.json
```
- `identity.json`: `{workerId, credential, server, context, hostId}`. `hostId` lấy MachineGuid (`HKLM\SOFTWARE\Microsoft\Cryptography`) qua `RegGetValueW`; nếu lỗi thì dùng UUID lưu ở `<data>/host_id`.
- **Hai context** = hai data dir và hai lần enroll, nên ra hai `workerId` khác nhau trên cùng `hostId` (A-05). Chưa cài service; `--context background` chỉ là nhãn danh tính.
- `run`: kết nối → Hello (pid = PID chính nó) → chờ HelloAck → gửi CapabilitySnapshot (actions + facts: `exe_dir`, `dotnet_path`) → heartbeat mỗi 5 s.
  - Mất kết nối: backoff 1, 2, 4, 8 rồi 10 s (tối đa), **process đang chạy vẫn tiếp tục** và timeout cục bộ vẫn áp dụng.
  - Nhận Unauthenticated: exit 4. HelloAck bị từ chối: exit 3.
- Log `tracing` ra stderr, mọi dòng job kèm `job_id`.

### 6.3 Allowlist cục bộ (`config/actions.default.toml`; Worker là lớp thẩm quyền thứ hai)
```toml
roots = ["{data_dir}\\work"]          # thư mục làm việc được phép; tạo nếu thiếu
env_allow = ["PATH", "SYSTEMROOT", "TEMP", "TMP", "USERPROFILE"]

[[action]]
id = "probe.sleep"
version = 1
risk = "process_control"
exe = "{exe_dir}\\toolbox-probe.exe"
args = ["sleep", "--seconds", "{seconds}", "{child}"]
max_timeout_seconds = 600
max_output_bytes = 1048576
  [[action.param]]
  name = "seconds"
  kind = "int"
  min = 1
  max = 600
  required = true
  [[action.param]]
  name = "child"
  kind = "bool"
  flag = "--child"
```
Khai báo đủ các action: `probe.identity`, `system.hostname` (exe `C:\Windows\System32\hostname.exe`), `dotnet.version` (exe `{dotnet}` resolve từ PATH lúc load thành đường dẫn tuyệt đối; nếu không tìm thấy thì bỏ action đó khỏi capability và ghi warning), `probe.exit` (`code` 0..255), `probe.spam` (`bytes` 1..50_000_000), `probe.sleep`, `probe.mark` (`dir:path`, `cwd = "{dir}"`).

**Quy tắc expand (chống injection):**
- Mỗi phần tử `args` hoặc là literal, hoặc **đúng nguyên** `"{name}"`; không được nội suy chuỗi bên trong một arg.
- `int`: kiểm min/max rồi in dạng thập phân. `bool`: true thì ra `flag`, false thì bỏ phần tử. `string`: bắt buộc có `pattern` (regex thuần Rust, dùng crate `regex`) và `max_len ≤ 256`.
- `path`: chặn `\\?\`, `\\.\`, UNC `\\`, tên thiết bị; sau đó `canonicalize` và kiểm `starts_with(root canonical)` không phân biệt hoa thường; chặn nếu là reparse point (`symlink_metadata().file_type().is_symlink()` hoặc thuộc tính reparse). Path phải tồn tại.
- Param lạ hoặc thiếu param bắt buộc: `INVALID_PARAMS`.
- Môi trường cho process con: xoá sạch rồi copy `env_allow`, cộng `TOOLBOX_JOB_ID`.
- Timeout thực tế = `min(dispatch.timeout, max_timeout)`. Output tối đa = `min(dispatch.max_output, max_output)`.

### 6.4 Xử lý `JobDispatch` (thứ tự bắt buộc)
1. Job ID đã có trong journal: gửi `JobAccepted{duplicate=true, current_state}`. Nếu job đã terminal thì gửi lại `JobResult`. **Không spawn.** Ghi log `duplicate dispatch ignored`.
2. `now > expires_at`: `JobRejected(EXPIRED)`. Action lạ: `UNKNOWN_ACTION`. Sai version: `UNSUPPORTED_VERSION`. Param lỗi: `INVALID_PARAMS` hoặc `PATH_OUTSIDE_ROOT`. Đang chạy 4 job (giới hạn đồng thời): `CAPACITY`. Job bị reject **không** ghi journal.
3. Ghi journal `accepted` + **fsync** → gửi `JobAccepted`.
4. Spawn (`tokio::process::Command`, mảng args, `env_clear`, cwd, `CREATE_NO_WINDOW`) → gán Job Object (`KILL_ON_JOB_CLOSE`) → journal `running{pid}` → event `STARTED{pid}` (seq 1).
   - Spawn lỗi: journal `terminal FAILED` + `JobResult FAILED{detail}`.
5. Đọc stdout và stderr song song, mỗi chunk ≤ 16 KB thành một event STDOUT/STDERR với seq tăng dần. Tổng byte vượt giới hạn thì gửi **một** event `TRUNCATED`, ngừng gửi data nhưng vẫn đọc cạn pipe. Đây không phải lỗi.
6. Hết timeout: `TerminateJobObject` → `TIMED_OUT`. Cancel: nếu đang chạy thì terminate → `CancelAck TERMINATED` → `CANCELLED`; nếu đã thoát thì `ALREADY_EXITED`, giữ kết quả thật; nếu không có job thì `NOT_FOUND`; terminate lỗi thì `FAILED_TO_STOP`.
7. Kết thúc: exit 0 là `SUCCEEDED`, khác 0 là `FAILED`. Journal `terminal` (fsync) → `JobResult`.

**Buffer event:** mỗi job giữ các event trong RAM, tối đa 4 MiB; vượt thì bỏ event cũ nhất và đánh dấu `output_incomplete`. Lúc mất kết nối, event chỉ vào buffer. Khi nhận `ReconcileRequest`, Worker trả `ReconcileResponse`, rồi replay mọi event `seq > cursor` còn trong buffer, rồi gửi `JobResult` cho job đã terminal (theo thứ tự đó).

### 6.5 Journal (`<data>/journal.jsonl`)
```json
{"t":"accepted","job":"…","idem":"…","action":"probe.sleep","ver":1,"at":1764…}
{"t":"running","job":"…","pid":1234,"at":…}
{"t":"terminal","job":"…","state":"SUCCEEDED","exit":0,"last_seq":12,"stdout":10,"stderr":0,"truncated":false,"at":…}
```
- Lúc khởi động: replay để dựng map job → bản ghi mới nhất. Job ở `accepted` hoặc `running` mà không có `terminal` là do Worker đã chết, và process con đã bị Job Object giết. Ghi bổ sung `terminal LOST{detail:"worker restarted; process terminated with worker"}`.
- Dòng cuối file hỏng (do crash) thì bỏ qua kèm warning, không panic.
- Chưa compaction (ghi vào giới hạn đã biết).

### 6.6 `toolbox-probe` (tiến trình mẫu, deterministic)
- `identity`: in JSON `{pid, ppid, hostname, user, cwd, jobId}`. `ppid` lấy bằng `CreateToolhelp32Snapshot`; bật feature `Win32_System_Diagnostics_ToolHelp` của windows-sys.
- `sleep --seconds N [--child]`: in `tick i` mỗi giây. `--child` thì sau 200 ms spawn chính nó `sleep --seconds N` (không `--child`) và in `child <pid>`.
- `exit --code N`: in `bye` ra stderr rồi exit N.
- `spam --bytes N`: ghi N byte `x` ra stdout.
- `mark --dir D`: tạo `D\<pid>.mark`, sleep 2 s, in đường dẫn.

---

## 7. CLI `tbx` và dashboard

**`tbx`** (console net10, tự parse args, không thêm package). Biến môi trường `TOOLBOX_API` (mặc định `http://127.0.0.1:7820`) và `TOOLBOX_KEY`.
```
tbx me | health
tbx token create [--ttl 15] [--uses 1]
tbx enrollments [--status pending] | tbx enrollment approve|reject <id>
tbx workers | tbx worker show|revoke <id>
tbx actions
tbx run <workerId> <action>@<ver> [k=v ...] [--timeout s] [--key idem] [--wait]   # --wait: in event live, exit = exit code của process (không có thì 1)
tbx exec show|events|approve|deny|cancel <id>
tbx exec list [--limit 20]
tbx audit [--limit 50]
```
Mặc định in bảng gọn, có `--json` để in raw. Lỗi HTTP thì in `title`/`detail` của ProblemDetails rồi exit 2.

**Dashboard** (`wwwroot/index.html`, `app.css`, `app.js`, không framework, không CDN):
- Header gồm tên, trạng thái Control Plane, principal hiện tại. Lần đầu hỏi key, lưu `sessionStorage`.
- 4 tab: **Workers** (card: chấm online/offline, badge context, host, version, số capability, nút Revoke), **Enrollments** (pending, Approve/Reject), **Executions** (bảng: thời gian, action, worker, state pill có màu theo nhóm chờ/chạy/xanh/đỏ/vàng-uncertain, exit code; click mở panel bên phải với stdout/stderr dạng `<pre>` monospace tự cuộn, timeline state từ audit, nút Approve/Deny/Cancel theo state), **Audit**.
- Poll mỗi 1,5 s, **chỉ hiển thị dữ liệu từ API**, không tự suy state (A-19 bản nhẹ).
- CSS: biến màu, theo `prefers-color-scheme` cho dark/light, font hệ thống, góc bo 8px, khoảng cách 8/12/16, bảng sticky header, không tràn ngang ở 1280px.
- Mọi dữ liệu render bằng `textContent`, **không dùng innerHTML với dữ liệu**, để chặn XSS từ output process.

---

## 8. Test bắt buộc (viết cùng phase, chạy ở P10 trừ khi phase ghi khác)

**C# `ToolBox.Contracts.Tests`:** fixture decode/encode khớp byte (5 fixture).

**C# `ToolBox.ControlPlane.Tests`:**
- *Unit:* bảng transition (mọi cặp hợp lệ thì OK, ít nhất 10 cặp không hợp lệ bị chặn, terminal không đi tiếp được); quy tắc Queued\*; PolicyEngine (đủ 5 nhánh, agent approve bị 403); guard bind non-loopback; credential hash/lookup; AuditStore không có update/delete; idempotencyKey.
- *Integration* (`WebApplicationFactory`, DataDir tạm; Worker giả viết bằng C# dùng `WorkerGatewayClient` qua `Server.CreateHandler()`. Nếu bidi qua TestServer lỗi thì chạy Kestrel cổng động và ghi Điều chỉnh):
  - Enroll → poll pending → approve → claim credential một lần, claim lần hai không có credential.
  - Token hết hạn hoặc hết lượt bị chặn. Reject enrollment.
  - Connect không có hoặc sai credential: Unauthenticated. Revoke thì đóng session và connect lại cũng bị từ chối.
  - Hello sai major: HelloAck bị từ chối.
  - Capability được lưu và đọc lại qua `/workers/{id}`. Request action không có trong snapshot: 409.
  - Request → Dispatched → giả Accepted, STARTED, STDOUT, Result: Succeeded; event trùng seq bị bỏ.
  - Expiry khi Worker offline. DispatchUncertain → reconcile `known=false` → Queued → dispatch lại.
  - Ngắt session khi Running → ReconciliationRequired → reconnect, reconcile `known=true` + Result → Succeeded.
  - `known=false` sau Running → ManualReview.
  - Khởi động lại factory với cùng DataDir: history còn, execution dở chuyển sang ReconciliationRequired.
  - 401 khi không có key; agent approve 403; agent request Modify thì Denied; DevTools tắt thì 404.

**Rust (`cargo test`):**
- `worker-protocol`: fixture.
- `toolbox-worker`: expand args (literal, int ngoài biên, bool flag, string pattern); path (traversal `..`, `\\?\`, UNC, ngoài root, symlink/junction tạo bằng `std::os::windows::fs::symlink_dir`; nếu thiếu quyền thì dùng junction qua `mklink /J`, vẫn không được thì skip có log); journal (replay, dòng hỏng, LOST); dedupe (dispatch cùng job_id 2 lần thì spawn 1 lần, test với `probe mark` đếm file); timeout giết cả cây (probe `--child`, kiểm cả hai PID đã chết); cancel sau khi đã thoát ra `ALREADY_EXITED`; truncation.

**E2E `platform/scripts/e2e.ps1`** (process thật, DataDir trong `$env:TEMP\toolbox-e2e-<ts>`, Control Plane bật DevTools). Mỗi kịch bản in `PASS`/`FAIL Ex: lý do`, exit khác 0 nếu có FAIL, và ghi `platform/artifacts/<ts>/evidence.md` kèm trích log:

| ID | Kịch bản | AC |
|---|---|---|
| E1 | Token → enroll 2 Worker (interactive, background) → approve; enroll thứ 3 → reject → Worker đó exit ≠ 0 | A-03, A-05 |
| E2 | `/workers` có 2 workerId khác nhau, cùng hostId, đúng context, online, có capability | A-05, A-06 |
| E3 | `probe.identity` trên Worker interactive: `ppid == worker.last_pid` và `≠ PID Control Plane`; log Control Plane và log Worker cùng chứa execution id | A-07 (local-equivalent), A-08 |
| E4 | `probe.exit code=3`: Failed, exitCode 3, stderr chứa `bye` | A-08 |
| E5 | `probe.sleep seconds=60` với `timeoutSeconds=3`: TimedOut ≤ 6 s, PID không còn | A-09 |
| E6 | `probe.sleep seconds=60 child=true` → cancel: Cancelled, cả PID cha và PID con (đọc từ output `child <pid>`) đều không còn | A-09 |
| E7 | `probe.mark` (Human approve) → khi Running gọi dev redispatch: log Worker có `duplicate`, thư mục có đúng **1** file `.mark` | A-10 |
| E8 | `probe.sleep 8` → kill Control Plane ở giây thứ 2 → khởi động lại Control Plane → execution về Succeeded, output đủ tick 1..8 không trùng; execution của E3–E7 vẫn còn | A-11, persistence |
| E9 | `probe.sleep 30` → kill Worker → Control Plane ghi ReconciliationRequired → chạy lại Worker → ManualReview (LOST), PID probe không còn, không có execution mới | A-11, không chạy lại |
| E10 | Âm tính: không key 401; agent approve 403; agent `probe.mark` Denied; `probe.identity@2` 409; `expiresInSeconds=2` khi Worker dừng thì Expired; revoke Worker thì Worker exit 4; `--protocol-major 99` thì exit 3 | A-04, A-15, A-16 |
| E11 | Đo RSS idle của Control Plane và Worker sau 10 s; ghi số liệu (không có ngưỡng) | A-20 baseline |

`verify.ps1`: `dotnet test platform/ToolBox.Platform.slnx` → `cargo.ps1 test --workspace` → `cargo.ps1 build --workspace` → `e2e.ps1`. Dừng ngay ở bước đầu tiên fail.

---

## 9. Lưu ý cho executor (đọc trước mỗi phase)

- Chỉ sửa trong `touches`. **Không** đụng `src/`, `tests/`, `Toolbox.slnx`, `.github/`.
- Cargo luôn chạy qua `pwsh -NoProfile -File platform/scripts/cargo.ps1 <args>`. Git chạy bằng PowerShell.
- Build vòng lặp .NET: `dotnet build <csproj> --no-restore` sau lần restore đầu; build toàn `.slnx` ở exit.
- Không fake: không có đường code nào trả Succeeded nếu không có `JobResult` từ Worker. Không chạy lại job khi trạng thái chưa chắc.
- Không in hoặc log credential, API key hay poll secret. Log chỉ được phép ghi 8 ký tự đầu của hash.
- Không để TODO hoặc stub thay cho hành vi trong §4–§8. Không làm được thì `PHASE_STATUS: BLOCKED`.

---

## Giai đoạn
- [x] P1 Bootstrap: docs, ADR-005/006, gitignore, toolchain Rust, cargo.ps1, slnx rỗng — touches: ToolBox-Architecture-Plan, docs/architecture, .gitignore, platform/README.md, platform/ToolBox.Platform.slnx, platform/Directory.Build.props, platform/scripts/cargo.ps1 — kind: code — model: sonnet — effort: medium — risk: medium — exit: `pwsh -NoProfile -File platform/scripts/cargo.ps1 -Probe`
- [x] P2 Contract v1: worker.proto, ToolBox.Contracts, worker-protocol crate, fixtures và test hai phía — deps: P1 — touches: platform/contracts, platform/src/ToolBox.Contracts, platform/tests/ToolBox.Contracts.Tests, platform/worker/Cargo.toml, platform/worker/crates/worker-protocol, platform/worker/Cargo.lock, platform/scripts/cargo.ps1, platform/ToolBox.Platform.slnx — kind: code — model: sonnet — effort: high — risk: high — exit: `dotnet test platform/tests/ToolBox.Contracts.Tests && pwsh -NoProfile -File platform/scripts/cargo.ps1 test -p worker-protocol`
- [x] P3 Control Plane core: options, SQLite, principal, catalog, policy, state machine, stores, audit, WorkerSessions và unit test — deps: P2 — touches: platform/src/ToolBox.ControlPlane, platform/tests/ToolBox.ControlPlane.Tests, platform/ToolBox.Platform.slnx — kind: code — model: sonnet — effort: high — risk: high — exit: `dotnet build platform/ToolBox.Platform.slnx`
- [x] P4 Control Plane gateway: Kestrel hai endpoint, Enroll/Poll/Connect/Hello/Heartbeat/Capabilities/Revoke và API enrollment/worker/action/audit/me/health — deps: P3 — touches: platform/src/ToolBox.ControlPlane, platform/tests/ToolBox.ControlPlane.Tests — kind: code — model: sonnet — effort: high — risk: high — exit: `dotnet build platform/ToolBox.Platform.slnx`
- [x] P5 Control Plane execution: API executions, dispatcher, event/result, cancel, expiry, reconcile, restart recovery, dev redispatch và integration test — deps: P4 — touches: platform/src/ToolBox.ControlPlane, platform/tests/ToolBox.ControlPlane.Tests — kind: code — model: sonnet — effort: high — risk: high — exit: `dotnet build platform/ToolBox.Platform.slnx`
- [x] P6 Worker foundation: CLI, identity, enroll/poll, connect/Hello/heartbeat/capability, backoff, exit codes, toolbox-probe, actions.default.toml — deps: P2 — touches: platform/worker/Cargo.toml, platform/worker/crates/toolbox-worker, platform/worker/crates/toolbox-probe, platform/worker/config, platform/worker/Cargo.lock — kind: code — model: sonnet — effort: high — risk: medium — exit: `pwsh -NoProfile -File platform/scripts/cargo.ps1 build --workspace`
- [x] P7 Worker execution: allowlist expand, path guard, journal, dedupe, spawn + Job Object, stream, truncation, timeout, cancel, buffer/replay, reconcile, LOST và Rust test — deps: P6 — touches: platform/worker/crates/toolbox-worker, platform/worker/config, platform/worker/Cargo.lock — kind: code — model: sonnet — effort: high — risk: high — exit: `pwsh -NoProfile -File platform/scripts/cargo.ps1 build --workspace`
- [x] P8 Client: tbx CLI và dashboard wwwroot (static files trong Program.cs) — deps: P5 — touches: platform/src/ToolBox.Cli, platform/src/ToolBox.ControlPlane/wwwroot, platform/src/ToolBox.ControlPlane/Program.cs, platform/ToolBox.Platform.slnx — kind: code — model: sonnet — effort: medium — risk: medium — exit: `dotnet build platform/ToolBox.Platform.slnx`
- [x] P9 E2E và tài liệu: e2e.ps1 (E1–E11), dev-up.ps1, verify.ps1, platform/README.md, ACCEPTANCE_G1.md, link ở README gốc — deps: P7, P8 — touches: platform/scripts/e2e.ps1, platform/scripts/dev-up.ps1, platform/scripts/verify.ps1, platform/README.md, docs/architecture/ACCEPTANCE_G1.md, README.md — kind: code — model: sonnet — effort: high — risk: medium — exit: `pwsh -NoProfile -Command '$e=$null; foreach($f in "e2e","dev-up","verify"){ [void][System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path "platform/scripts/$f.ps1"),[ref]$null,[ref]$e); if($e){$e; exit 1} }'`
- [x] P10 Verify toàn bộ: dotnet test, cargo test, e2e E1–E11, evidence — deps: P9 — touches: platform/scripts/e2e.ps1 — kind: verify — model: sonnet — effort: medium — exit: `pwsh -NoProfile -File platform/scripts/verify.ps1`
hot-files: platform/ToolBox.Platform.slnx, platform/worker/Cargo.toml, platform/src/ToolBox.ControlPlane/Program.cs, platform/src/ToolBox.ControlPlane/ToolBox.ControlPlane.csproj
commit: none
workdir: C:/Users/HueTruong/Work/Repositories/Researchs/ToolsManager

## Điều chỉnh
- Lập plan: user yêu cầu Sonnet implement toàn bộ, nên các phase T3 (P2, P3, P4, P5, P7) dùng `sonnet/high` thay vì `opus/high`. Bù lại, contract, schema, state machine và thuật toán reconcile đã được chốt nguyên văn ở §4–§6. Nếu một phase T3 fail vì **suy luận** (không phải env), leo thang: effort xhigh trước, rồi model opus.
- Lập plan: test viết cùng phase và chạy tập trung ở P10. Ngoại lệ là P2 (contract parity cần xanh trước khi hai phía build trên nó).

---
- P1: CONTRACT: cargo chạy qua platform/scripts/cargo.ps1 (tự chọn GNU toolchain vì không có Windows SDK; -Probe OK). Rust 1.100.0 GNU đã cài mức user.
- P1: docs chuyển sang docs/architecture (git mv), ADR-005/006 tạo, DECISIONS/README/ADR-003 cập nhật; slnx rỗng + Directory.Build.props (net10.0) có sẵn.
- P2: INVARIANT: C# enum đã bỏ prefix (JobState.Running, WorkerContext.Interactive, EventKind.Stdout); namespace ToolBox.Contracts.Worker.V1; Rust: worker_protocol::v1 (re-export toolbox::worker::v1). Proto chép nguyên văn §4 tại platform/contracts/proto/toolbox/worker/v1/worker.proto.
- P2: C# xong: ToolBox.Contracts (Grpc.Tools/Google.Protobuf 3.36.2/Grpc.Net.Client+AspNetCore.Server 2.85.0, GrpcServices=Both) + Contracts.Tests 17/17 PASS (5 fixture byte-match, decode/assert field). Fixture regen: TOOLBOX_REGEN_FIXTURES=1 dotnet test (chạy lần 2 không env để xác nhận).
- P2: Rust viết xong nhưng CHƯA chạy được: worker-protocol (prost/tonic/tonic-prost 0.14, protox 0.10 + tonic-prost-build 0.14.9) + tests/fixtures.rs. BLOCKED do môi trường (xem report): (1) `cargo.ps1 test -p ...` bị PowerShell khớp `-p` vào `-Probe`; (2) toolchain GNU self-contained có dlltool nhưng thiếu `as.exe` => crate raw-dylib (windows-sys>=0.60, getrandom 0.4, tokio 1.54) không compile.
- P2: CONTRACT: Rust codegen dùng build_transport(false) vì rpc Connect đụng tên constructor connect của client; tạo client bằng WorkerGatewayClient::new(channel). Proto giữ nguyên văn. Rust fixtures 6/6 PASS byte-match C#; protox 0.10 + prost 0.14.6 + tonic 0.14.9 ghép được.
- P3: engineering-guidance `route aspnet-version` chỉ trả URL (learn.microsoft.com .../aspnetcore-10.0) và không có web tool để đọc nên 3 điểm "chưa kiểm docs" CHƯA xác nhận qua docs: SQLite WAL có test (PRAGMA journal_mode == wal, chưa chạy); h2c cần endpoint Http2 riêng và TestServer bidi để P4/P5 kiểm thực nghiệm, lệch thì ghi `## Điều chỉnh`.
- P3: CONTRACT: ExecutionStore.TryTransition(id, from[], to, reason, principal, TransitionFields? = null) lọc from theo bảng, tự set reconcile_from khi vào ReconciliationRequired, tự set dispatched_at/ended_at, chặn Queued* trong SQL; luôn audit transition/invalid_transition. Còn có Create(NewExecution, decided, reason) (idempotency), ResolveUnknown(id, principal) (known=false), MarkInFlightForReconciliation(workerId|null, reason, principal), AppendEvent (INSERT OR IGNORE, kind = ExecutionStore.KindName(EventKind) viết hoa), ListEvents, Tail.
- P3: CONTRACT: PolicyEngine.Decide(principal, CatalogAction) = bước 3-5; bước 1 = ParamValidator.Validate, bước 2 = PolicyEngine.CheckWorker(WorkerRecord?, action) -> WorkerCheckResult; approve/deny dùng PolicyEngine.CanDecideApproval. WorkerSession.SendAsync trả bool (false khi đóng) và tự điền protocol_major/message_id/sequence/sent_at; WorkerSessions.Remove(session) chỉ gỡ đúng instance, Register trả session cũ đã bị đóng. Enrollment: TryConsumeToken, Decide, TryClaim (nguyên tử, claim một lần), VerifyPollSecret; WorkerStore.FindByCredential trả cả worker revoked (gateway phải kiểm Status).
- P3: INVARIANT: ControlPlaneOptions.Validate()/LoopbackGuard từ chối URL không phải 127.0.0.1/localhost/::1 (AddControlPlaneCore gọi Validate khi đăng ký DI). Program.cs hiện chỉ composition lõi; `public partial class Program;` có sẵn cho WebApplicationFactory; P4 thêm Kestrel 2 endpoint. InternalsVisibleTo ToolBox.ControlPlane.Tests đã khai báo trong csproj.
- P3: `dotnet build platform/ToolBox.Platform.slnx` xanh (0 warning/0 error). Test viết (state machine 17x17, policy, store, race, guard, session, enrollment, principal, audit reflection) nhưng CHƯA chạy (plan: chạy ở P10); chưa có Mvc.Testing/integration (thuộc P4/P5).
- P6: Xong foundation: toolbox-worker (enroll/run/status/unregister, identity.json camelCase, Hello->HelloAck->Capabilities->heartbeat 5s, backoff 1/2/4/8/10) + toolbox-probe + config/actions.default.toml (nhúng bằng include_str, `--actions` ghi đè). build --workspace OK, cargo test --workspace 26+6 PASS, smoke CLI OK.
- P6: CONTRACT: exit Worker 0/1(lỗi chung, enroll không kết nối/hết hạn chờ/CLAIMED)/2(config, kể cả sai CLI, not enrolled)/3(HelloAck từ chối hoặc major lệch)/4(Unauthenticated|PermissionDenied, enroll REJECTED|EXPIRED). Tạo client bằng WorkerGatewayClient::new(net::connect(url)); chỉ chấp nhận http://.
- P6: INVARIANT: handlers.rs là điểm cắm của P7: hiện Dispatch -> JobRejected(INTERNAL), Cancel -> NOT_FOUND, Reconcile -> known=false (không giả Accepted/Result). Outbound (outbound.rs) giữ lock gán sequence+send nên thứ tự dây = thứ tự sequence; heartbeat running_jobs đang hardcode 0 (P7 thay). actions.rs đã nạp+validate TOML (không nội suy trong arg, drop action nếu exe/dotnet không có) nhưng chưa expand/path guard.
- P6: Hạn chế: chưa test e2e với Control Plane thật (P4/P5); identity.json chưa siết ACL; token enroll cũng đọc từ env TOOLBOX_ENROLL_TOKEN; log level qua env TOOLBOX_LOG.
- P7: Xong engine thực thi (làm trực tiếp ở phiên chính, không subagent vì executor nền cũ mất cùng phiên): expand.rs (resolve/expand/path guard), journal.rs (writer thread + fsync, LOST khi mở), jobobject.rs (KILL_ON_JOB_CLOSE), engine.rs (Table dùng chung, task/job, buffer 4 MiB, reconcile), engine_tests.rs (process thật cmd/ping). cargo build --workspace OK; cargo test --workspace 50+6 PASS. Thêm dep `regex`.
- P7: CONTRACT: Engine giữ kết nối hiện tại (attach sau Capabilities, detach khi phiên rớt); event live đi qua kết nối đó, event cũ chỉ phát lại khi nhận ReconcileRequest (ReconcileResponse -> event seq>cursor -> JobResult của job terminal). CancelAck TERMINATED/FAILED_TO_STOP do task job gửi nên luôn đến trước JobResult. Reject không ghi journal. Control Plane phải gửi ReconcileRequest sau mỗi lần Worker kết nối lại (P5).
- P7: Hạn chế: buffer event của job đã terminal giữ tới khi Worker restart (chưa có ack để dọn); gán process vào Job Object sau spawn nên có khe hở nhỏ trước khi gán; job sau restart có output_incomplete=true; tên env var so khớp theo std::env.
- P5: Xong Control Plane execution (làm trực tiếp, không subagent): Execution/ExecutionCoordinator (Submit/Approve/Deny/Cancel/Redispatch, TickAsync, hook gateway, reconcile, restart recovery), ExecutionDispatcher (BackgroundService 500 ms; RecoverAfterRestart khi khởi động), Api/ExecutionEndpoints. Test: tests/.../Integration (CpHost = WebApplicationFactory + FakeWorker qua gRPC bidi TestServer, không cần cổng). dotnet test ControlPlane.Tests 177/177 PASS (17 integration), build slnx 0 warning.
- P5: CONTRACT: OnWorkerConnected luôn gửi ReconcileRequest (kể cả rỗng, cursor = last_seq). Worker chỉ được báo cáo job của chính nó (Owned: sai worker thì bỏ qua + audit foreign_job_message). JobResult terminal đi tới đích qua ReconciliationRequired khi bảng không có cạnh trực tiếp (vd Running -> ManualReview, Dispatched -> Succeeded); DispatchUncertain + JobRejected -> Failed (bảng không có cạnh Rejected). Cancel khi ReconciliationRequired -> CancelRequested; CancelJob gửi lại sau reconcile known=true. Duplicate accept chỉ ghi audit. DevTools=false thì không map /dev/... (404). GET /executions/{id} trả record phẳng + stdoutTail/stderrTail. Submit lỗi 400/404/409 chỉ ghi audit request_rejected; Denied lưu execution (403 kèm executionId).
- P5: Hạn chế: TRUNCATED chỉ lưu thành event, cờ truncated lấy từ JobResult; chưa có test enroll hết hạn token theo thời gian (đã test hết lượt); log chuyển state của store chỉ có ExecutionId, WorkerId nằm ở log coordinator.
- P8: Xong client (trực tiếp, không subagent): platform/src/ToolBox.Cli (tbx.dll, không package, đủ lệnh §7, --json, --wait in event live và exit = exit code process, lỗi HTTP exit 2) và dashboard wwwroot (index.html/app.css/app.js; 4 tab, panel execution có stdout/stderr + timeline audit, poll 1,5 s, chỉ textContent). Program.cs thêm UseDefaultFiles/UseStaticFiles trước UseApiKeyAuth. Smoke thật: index/app.js/app.css 200, /api/v1/me không key 401, tbx health/me/actions/token/workers/run/exec list OK. slnx build 0 warning.
- P8: CONTRACT: tbx dùng TOOLBOX_API (mặc định 127.0.0.1:7820) và TOOLBOX_KEY; `tbx run ... --wait` kết thúc khi state terminal, exit = exitCode hoặc 1. Chưa kiểm dashboard bằng trình duyệt thật (chỉ node --check + static 200): P9/P10 hoặc user mở http://127.0.0.1:7820 sau dev-up.
- P10: lần verify đầu E9 flaky (state Failed thay vì ManualReview) vì `e2e.ps1` kill cả cây Worker (`taskkill /T`) nên probe chết trước và Worker kịp journal Failed thật. Sửa E9 chỉ kill process Worker (`Stop-Process`); 3 lần e2e liên tiếp 11/11 PASS. Thêm `touches: platform/scripts/e2e.ps1` cho P10.

## 10. Chi tiết từng phase (AC ngoài `exit:`)

**P1:**
1. `git add ToolBox-Architecture-Plan` rồi `git mv ToolBox-Architecture-Plan docs/architecture`. Viết ADR-005, ADR-006 theo §2. Cập nhật `docs/architecture/DECISIONS.md`: P-002, P-003, P-005, P-007, P-009 sang "Accepted for G1", ghi giả định no-Machine-B; sửa mâu thuẫn trạng thái D-006/ADR-003/README §2 thành "Accepted".
2. Chạy `rustup toolchain install stable-x86_64-pc-windows-gnu --profile minimal`.
3. Viết `cargo.ps1`: tham số `-Probe` (tạo crate hello trong `$env:TEMP`, build và chạy, in toolchain đã chọn) và chuyển tiếp args còn lại cho cargo sau khi `Set-Location platform/worker`. Chọn toolchain theo §1, trả về exit code của cargo.
4. Tạo `ToolBox.Platform.slnx` rỗng và `Directory.Build.props`.

**P2:** proto nguyên văn §4. `ToolBox.Contracts` dùng `Grpc.Tools` + `Google.Protobuf` + `Grpc.Net.Client` + `Grpc.AspNetCore.Server` (hoặc tách nếu cần; `GrpcServices="Both"`). Crate `worker-protocol` re-export module `toolbox::worker::v1`. Viết fixtures README và các file `.binpb`. Thêm `INVARIANT` vào NOTES: enum C# đã bỏ prefix (`JobState.Running`).

**P3:** chữ ký public chốt sẵn:
- `ExecutionStateMachine.CanTransition(from,to)`, `ExecutionStateMachine.IsTerminal(s)`.
- `ExecutionStore.TryTransition(string id, ExecutionState[] from, ExecutionState to, string reason, string principal)`.
- `PolicyEngine.Decide(Principal p, CatalogAction a)` trả `PolicyDecision{Outcome: Allow|RequireApproval|Deny, Reason, Version}`.
- `WorkerSessions.TryGet/Register/Remove`. `WorkerSession.SendAsync(ControlMessage)` qua `Channel<ControlMessage>` bounded 1024.

Tất cả đăng ký DI singleton, không interface khi chỉ có một implementation.

Ngay sau khi tạo `ToolBox.ControlPlane.csproj`: chạy `node "$HOME/.claude/skills/engineering-guidance/guide.js" route aspnet-version --for platform/src/ToolBox.ControlPlane/ToolBox.ControlPlane.csproj` cho 3 điểm "chưa kiểm docs" ở §2. Ghi kết quả vào NOTES, có lệch thì ghi `## Điều chỉnh`.

**P4:** `Program.cs` chỉ làm composition. Endpoint gom theo file `Api/*Endpoints.cs`. `WorkerGatewayService` mỏng: xác thực và chuyển message cho `ExecutionCoordinator`. P5 tạo `ExecutionCoordinator`, P4 chỉ để hook `OnWorkerMessage` có thể no-op cho execution payload. **Ghi CONTRACT** vào NOTES cho P5.

**P5:** đúng §5.6–§5.8. Có integration test §8. Thêm log `ExecutionId`/`WorkerId` cho mọi chuyển state.

**P6:** đúng §6.2 và §6.6; actions TOML parse và expand có thể để ở P7, nhưng P6 phải load file và gửi CapabilitySnapshot thật. Thủ công: `toolbox-worker status` chạy được khi chưa có identity (in `not enrolled`, exit 2).

**P7:** đúng §6.3–§6.5. Dùng mô hình một task tokio cho mỗi job; trạng thái chung `Arc<Mutex<JobTable>>`; ghi journal tuần tự qua một task writer duy nhất (mpsc + fsync).

**P8:** §7. `app.UseDefaultFiles(); app.UseStaticFiles();` thêm vào Program.cs. Thủ công: mở `http://127.0.0.1:7820` thấy 4 tab và dữ liệu thật sau `dev-up.ps1`.

**P9:** `dev-up.ps1`: build, chạy Control Plane (DevTools), tạo token, enroll và approve một Worker interactive, in URL dashboard và key. `e2e.ps1`: §8, dùng `Start-Process -PassThru -RedirectStandardOutput/-Error` cho từng process; `finally` dừng mọi process đã mở. `ACCEPTANCE_G1.md`: bảng A-01…A-20 với trạng thái Đạt / Local-equivalent / Chưa làm, kèm kịch bản chứng minh. README gốc chỉ thêm một mục ngắn "ToolBox Platform (preview)" trỏ tới `platform/README.md`.

**P10:** chạy `verify.ps1`. FAIL thì dừng plan và báo phiên chính sửa (không tự điều phối vòng sửa). PASS thì phiên chính review diff, commit trên `feature/platform-g1` theo chuẩn `feat(platform): …` và mở PR khi user đồng ý.

## 11. Wave và ước lượng (Sonnet)

| Wave | Phase | Song song | Ước lượng |
|---|---|---|---|
| W1 | P1 | — | 20′ |
| W2 | P2 | — | 40′ |
| W3 | P3 ∥ P6 | .NET và Rust độc lập (khác cây, khác output) | 60′ |
| W4 | P4 ∥ P7 | như trên | 75′ |
| W5 | P5 | — | 75′ |
| W6 | P8 | — | 40′ |
| W7 | P9 | — | 40′ |
| W8 | P10 + sửa lỗi | — | 30–60′ |

Tổng khoảng **6–7 giờ** nếu chạy song song W3/W4, khoảng 8 giờ nếu tuần tự. Nếu trễ, bỏ bớt theo thứ tự: tab Audit của dashboard → E11 → `tbx audit`. **Không cắt** dedupe, journal, reconcile, các test âm tính hay E8/E9.

## 12. Giới hạn đã biết (ghi vào platform/README.md)
- G1 hai máy và TLS/mTLS chưa làm, nên Control Plane chỉ bind loopback. A-07 mới ở mức local-equivalent.
- Background Worker chưa cài thành Windows Service; chỉ có danh tính và context riêng.
- Có khe race giữa spawn và gán Job Object. Journal chưa compaction. Buffer event 4 MiB mỗi job.
- `ManualReview` là trạng thái cuối, chưa có luồng xử lý tay.
- API key và `dev-keys.txt` là cơ chế dev cho Desktop, chưa phải auth production.
- TOUCH-MISS: platform/worker/Cargo.lock — cargo tự sinh khi build, không thấy lúc lập plan.
- TOUCH-MISS: platform/scripts/cargo.ps1 — orchestrator sửa lỗi -p khớp -Probe và thêm PATH mingw (WinLibs cài qua winget) sau khi P2 BLOCKED vì môi trường.
- TOUCH-MISS: platform/worker/Cargo.lock (P6) — cargo tự cập nhật khi build, thiếu trong touches lúc lập plan.
- TOUCH-MISS: platform/worker/Cargo.lock (P7) — cargo tự cập nhật khi thêm dependency/feature.
