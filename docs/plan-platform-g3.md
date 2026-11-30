# Plan G3: Workflow Engine cho ToolBox Platform (ROADMAP P4)

> **Trạng thái:** Đã duyệt 2026-11-28. Xong 2026-11-29: `verify.ps1` PASS, E2E 18/18.
> **Nguồn yêu cầu:** `docs/architecture/ROADMAP.md` §P4, `WORKFLOW_MODEL.md`, `EXECUTION_MODEL.md`, ADR-004, `ACCEPTANCE_G1.md` (A-13, A-14).
> **Ngày lập:** 2026-11-28. **Branch dự kiến:** `feature/platform-g3` (tạo từ `main` trước P1).
> **Nền:** G1 đã xong (`verify.ps1` PASS, E1–E11). G3 xây **trên** execution G1, không viết lại.

---

## 0. Mục tiêu, phạm vi, định nghĩa "xong"

**Mục tiêu:** một Workflow là DAG có version, chạy qua **ít nhất hai Worker**, đúng thứ tự phụ thuộc, các bước độc lập chạy song song, có lịch sử từng bước, và không chạy trùng khi mất kết nối. Mỗi bước của workflow là **một execution G1 thật**, nên mọi bảo đảm của G1 vẫn còn: policy, duyệt, timeout, cancel, reconcile và không giả Succeeded.

**Trong phạm vi:**
- Định nghĩa workflow (JSON) có version bất biến sau khi publish. Validate DAG.
- Scheduler chọn Worker theo luật tất định, có lý do.
- Run, các bước, các lần thử (attempt). Cancel cả run. Retry có giới hạn với lớp lỗi chắc chắn chưa chạy.
- Duyệt từng bước (tái dùng `AwaitingApproval` của execution). Phục hồi sau khi Control Plane restart.
- API, lệnh `tbx wf …`, tab **Runs** trên dashboard (chỉ đọc + Cancel).
- E2E E12–E18.

**Ngoài phạm vi (không làm, không tạo stub):** Workspace graph (P3/A-12), YAML, expression language, output mapping giữa các bước, vòng lặp, điều kiện `if`, trigger theo sự kiện/lịch, sửa workflow giữa lúc chạy, Machine B thật hoặc TLS, MCP, canvas hoặc editor kéo thả, đổi app WPF `src/Toolbox`. **Không đổi `worker.proto` và không đổi Worker Rust.**

**Xong khi:** `platform/scripts/verify.ps1` exit 0, với E1–E18 đều PASS, kèm `evidence.md`. `ACCEPTANCE_G1.md` cập nhật A-13 thành Đạt và A-14 thành Local-equivalent, có kịch bản chứng minh.

---

## 1. Bằng chứng hiện trạng (đã đọc code 2026-11-28)

| Fact | Hệ quả cho G3 |
|---|---|
| `ExecutionCoordinator.Submit(principal, SubmitRequest)` đã làm validate param, `CheckWorker`, policy, idempotency `(requested_by, idempotency_key)` UNIQUE | Workflow engine **chỉ gọi Submit/Cancel**, không tự dispatch, không đụng `WorkerSessions` |
| `ExecutionDispatcher` tick 500 ms gọi `TickAsync` | Thêm `WorkflowCoordinator.TickAsync` vào cùng vòng tick, chạy sau execution tick |
| `ExecutionState` có 17 trạng thái; `ManualReview` là trạng thái cuối | Bước có execution ở `ManualReview` thành `NeedsAttention`, không bao giờ retry |
| `workers.context` (interactive/background) và `capabilities_json` có sẵn | Ràng buộc Worker trong G3 = `workerId` hoặc `context` + capability. Chưa có label tuỳ ý |
| `SqliteDatabase.SchemaVersion = 1`, schema chỉ tạo khi DB trống, **chưa có cơ chế migration** | P2 phải thêm migration v1 → v2 (chỉ thêm bảng, không sửa bảng cũ) |
| Policy `g1-1`: agent + Modify thì Deny; `requiresApproval` thì AwaitingApproval; agent + risk > Read thì AwaitingApproval | Mỗi bước chịu policy như một request lẻ của **người khởi chạy run**. Không có đường tắt |
| Integration test có `CpHost` (WebApplicationFactory) + `FakeWorker` qua gRPC TestServer | Test đa Worker dùng 2 FakeWorker, không cần cổng thật |

---

## 2. Quyết định cần chốt (ghi thành ADR-007 ở P1)

Mỗi dòng có phương án đề xuất. Duyệt plan là chốt luôn các dòng này; muốn đổi dòng nào thì ghi rõ khi duyệt.

| # | Câu hỏi | Đề xuất | Lý do |
|---|---|---|---|
| D1 | Định dạng định nghĩa | **JSON** theo cấu trúc `WORKFLOW_MODEL.md` §2. YAML để sau | P-004 vẫn là Proposed; JSON không cần thêm package |
| D2 | Tham số động | Chỉ thay **nguyên giá trị** `"${inputs.<tên>}"`. Không nối chuỗi, không biểu thức | `WORKFLOW_MODEL` §2, §9 cấm expression language ở slice đầu |
| D3 | Bước lỗi thì sao | Các bước phụ thuộc (trực tiếp hoặc gián tiếp) thành **Skipped**. Nhánh độc lập **vẫn chạy tiếp** đến hết. Run = Failed | Tất định, dễ giải thích. `failFast` toàn run để sau |
| D4 | Retry | Mặc định 1 lần thử, `maxAttempts` ≤ 3. Chỉ retry khi execution ở **Rejected, Expired, NoEligibleWorker**, vì đó là các trường hợp chắc chắn process chưa chạy. `Failed`/`TimedOut` **không** retry trong G3. `DispatchUncertain`, `ReconciliationRequired`, `ManualReview` **không bao giờ** retry | §5 của WORKFLOW_MODEL: không retry việc không chắc chắn; catalog chưa có cờ idempotent |
| D5 | Ai được publish workflow | Chỉ **Human**. Agent được đọc, validate và khởi chạy run, nhưng từng bước vẫn qua policy với principal Agent | Định nghĩa workflow là cấu hình, tương đương duyệt |
| D6 | Version | `POST /workflows` tạo v1. `POST /workflows/{id}/versions` tạo vN+1. Mọi version bất biến, lưu kèm SHA-256 của JSON chuẩn hoá. Chưa có draft | §8 WORKFLOW_MODEL; draft để sau vì chưa có editor |
| D7 | Chọn Worker | Lọc: Active → có session online → có action@version → khớp `workerId` hoặc `context` nếu bước khai báo. Xếp hạng: ít execution đang in-flight nhất → `workerId` theo thứ tự chữ. Lưu cả danh sách bị loại kèm lý do. Không ai đủ điều kiện thì sau `scheduleTimeoutSeconds` (mặc định 30) bước ra `NoEligibleWorker` | §4 WORKFLOW_MODEL yêu cầu tất định + giải thích |
| D8 | Song song | `maxParallel` mỗi run (mặc định 4, tối đa 16) | Chặn một run chiếm hết Worker |
| D9 | Idempotency | Mỗi attempt submit với `idempotencyKey = wf:{runId}:{stepId}:{attempt}`. Crash giữa lúc tạo execution và lúc ghi liên kết thì tick sau tìm lại bằng `FindByIdempotency` | Dùng lại UNIQUE của G1, không cần transaction xuyên store |
| D10 | Run gặp bước NeedsAttention | Bước phụ thuộc thành Skipped, run = **NeedsAttention** (trạng thái cuối trong G3). Người xử lý bằng tay ngoài hệ thống | Đúng tinh thần G1: không tự đoán kết quả |

---

## 3. Mô hình

### 3.1 Định nghĩa (ví dụ, dùng action probe có sẵn)

```json
{
  "apiVersion": "toolbox.io/workflow/v1",
  "kind": "Workflow",
  "metadata": { "id": "diamond-demo", "name": "Diamond demo" },
  "spec": {
    "maxParallel": 4,
    "inputs": { "code": { "type": "int", "required": true } },
    "steps": [
      { "id": "a", "action": "probe.identity", "actionVersion": 1 },
      { "id": "b", "action": "probe.sleep", "actionVersion": 1, "dependsOn": ["a"],
        "inputs": { "seconds": "2" }, "worker": { "context": "background" } },
      { "id": "c", "action": "probe.sleep", "actionVersion": 1, "dependsOn": ["a"],
        "inputs": { "seconds": "2" }, "worker": { "context": "interactive" } },
      { "id": "d", "action": "probe.exit", "actionVersion": 1, "dependsOn": ["b", "c"],
        "inputs": { "code": "${inputs.code}" }, "timeoutSeconds": 30, "retry": { "maxAttempts": 1 } }
    ]
  }
}
```

### 3.2 Luật validate (`WorkflowValidator`, trả **toàn bộ** lỗi, mỗi lỗi có `path` + `code` + `message`)
- `apiVersion`/`kind` đúng; `metadata.id` khớp `^[a-z0-9][a-z0-9-]{0,62}$`; 1 ≤ số bước ≤ 100.
- `step.id` duy nhất, cùng regex; `dependsOn` trỏ tới bước có thật, không tự phụ thuộc, **không có chu trình** (Kahn; lỗi chu trình liệt kê các bước trong chu trình).
- `action@actionVersion` có trong `ActionCatalog`; `inputs` sau khi thay `${inputs.x}` phải qua `ParamValidator` (bước này chạy lúc khởi chạy run vì cần giá trị input; lúc publish chỉ kiểm tên param và tên input có khai báo).
- `${inputs.x}` phải là input đã khai báo; mọi chuỗi chứa `${` mà không đúng dạng nguyên giá trị đều bị từ chối.
- `worker` chỉ có `workerId` **hoặc** `context` ∈ {interactive, background}; `timeoutSeconds` trong giới hạn `ControlPlaneOptions`; `retry.maxAttempts` 1..3; `maxParallel` 1..16.

### 3.3 Trạng thái

**Run:** `Pending → Running → {Succeeded | Failed | Cancelled | NeedsAttention}`, cộng thêm `Cancelling` (chờ các execution đang chạy dừng).

**Bước:** `Waiting` (chờ bước phụ thuộc) → `Scheduling` (tìm Worker) → `Submitted` (đã có execution; mọi trạng thái chi tiết đọc từ execution) → `{Succeeded | Failed | Skipped | Cancelled | NeedsAttention}`.
`AwaitingApproval` hiển thị qua execution của bước, không thêm trạng thái bước riêng.

**Ánh xạ execution sang bước** (`StepOutcome.From(ExecutionState)`, mọi kết luận suy từ execution thật):

| Execution | Bước |
|---|---|
| Succeeded | Succeeded |
| Failed, TimedOut, Denied | Failed (không retry) |
| Rejected, Expired | retry nếu còn lượt, ngược lại Failed |
| Cancelled | Cancelled |
| ManualReview | NeedsAttention |
| còn lại (chưa terminal) | Submitted, chờ tiếp |

Run kết thúc khi mọi bước đã terminal. Thứ tự ưu tiên khi tổng hợp: NeedsAttention > Cancelled (nếu có yêu cầu cancel) > Failed > Succeeded.

### 3.4 Persistence (schema v2, chỉ thêm bảng)

```sql
CREATE TABLE workflows(id TEXT PRIMARY KEY, name TEXT NOT NULL, created_by TEXT NOT NULL, created_at INTEGER NOT NULL);
CREATE TABLE workflow_versions(workflow_id TEXT NOT NULL, version INTEGER NOT NULL, definition_json TEXT NOT NULL,
  definition_sha256 TEXT NOT NULL, published_by TEXT NOT NULL, published_at INTEGER NOT NULL,
  PRIMARY KEY(workflow_id, version));
CREATE TABLE workflow_runs(id TEXT PRIMARY KEY, workflow_id TEXT NOT NULL, workflow_version INTEGER NOT NULL,
  inputs_json TEXT NOT NULL, requested_by TEXT NOT NULL, principal_kind TEXT NOT NULL, idempotency_key TEXT,
  state TEXT NOT NULL, state_reason TEXT, cancel_requested_by TEXT, created_at INTEGER NOT NULL, ended_at INTEGER,
  UNIQUE(requested_by, idempotency_key));
CREATE TABLE workflow_run_steps(run_id TEXT NOT NULL, step_id TEXT NOT NULL, state TEXT NOT NULL, state_reason TEXT,
  attempt INTEGER NOT NULL DEFAULT 0, scheduling_since INTEGER, started_at INTEGER, ended_at INTEGER,
  PRIMARY KEY(run_id, step_id));
CREATE TABLE workflow_step_attempts(run_id TEXT NOT NULL, step_id TEXT NOT NULL, attempt INTEGER NOT NULL,
  execution_id TEXT, worker_id TEXT, selection_json TEXT NOT NULL, created_at INTEGER NOT NULL,
  PRIMARY KEY(run_id, step_id, attempt));
CREATE INDEX ix_runs_state ON workflow_runs(state);
```
- Migration: `SqliteDatabase` đọc `schema_version`; nếu = 1 thì chạy `Migrations/002_workflows.sql` trong một transaction rồi set 2. DB mới thì tạo thẳng v2. Có test cho cả hai đường.
- Mọi đổi trạng thái run/bước đi qua `TryTransition` kiểu G1 (UPDATE … WHERE state IN (…)) và ghi `audit` (kind `workflow`).
- Run lưu `workflow_version`; engine luôn đọc `definition_json` của **đúng version đó** (G3 acceptance: run tham chiếu version bất biến). `action_version` đã nằm trong execution.

---

## 4. Thành phần .NET (thư mục mới `ToolBox.ControlPlane/Workflows/`)

| File | Việc |
|---|---|
| `WorkflowDefinition.cs` | Record + parse JSON (`System.Text.Json`, camelCase, không cho trường lạ), chuẩn hoá + SHA-256 |
| `WorkflowValidator.cs` | Luật §3.2, Kahn topo sort, `ResolveInputs(def, inputs)` |
| `WorkflowStore.cs` | CRUD workflow/version (version bất biến: không có UPDATE) |
| `RunStore.cs` | Run, bước, attempt; `TryTransitionRun`/`TryTransitionStep` nguyên tử |
| `WorkerSelector.cs` | Luật D7; trả `Selection { WorkerId?, Candidates[{workerId, eligible, reason}] }` |
| `WorkflowCoordinator.cs` | `StartRun`, `CancelRun`, `TickAsync`: (1) cập nhật bước `Submitted` từ execution; (2) bước Waiting có đủ phụ thuộc thì sang Scheduling, có bước lỗi thì sang Skipped; (3) Scheduling + còn slot `maxParallel` thì chọn Worker và `Submit` với key D9; (4) tổng hợp trạng thái run. Chỉ phụ thuộc `ExecutionCoordinator`, `ExecutionStore` (đọc), `WorkerStore`/`WorkerSessions` (đọc cho selector) |
| `Api/WorkflowEndpoints.cs` | Endpoint §5 |

Ràng buộc (kiểm bằng test kiến trúc dùng reflection, giống test audit của G1): `Workflows/*` **không** tham chiếu `ToolBox.Contracts.Worker.V1.ControlMessage` và không gọi `WorkerSession.SendAsync`.

Thứ tự trong `ExecutionDispatcher`: `RecoverAfterRestart()` của execution → tick execution → tick workflow. Sau restart không cần bước phục hồi riêng cho workflow, vì mọi trạng thái nằm trong SQLite và tick đầu tiên tự suy lại từ execution (D9 bảo đảm không submit trùng).

---

## 5. API (`/api/v1`, ProblemDetails, camelCase)

| Method | Path | Ai | Ghi chú |
|---|---|---|---|
| POST | `/workflows/validate` | Human, Agent | Body = định nghĩa. 200 `{ok, errors[]}`; không lưu |
| POST | `/workflows` | Human | Tạo workflow + v1. 409 nếu id đã có |
| POST | `/workflows/{id}/versions` | Human | vN+1. `metadata.id` phải khớp |
| GET | `/workflows`, `/workflows/{id}`, `/workflows/{id}/versions/{v}` | Human, Agent | |
| POST | `/runs` | Human, Agent | `{workflowId, version?, inputs, idempotencyKey?}`; mặc định version mới nhất; 202 |
| GET | `/runs?state=&workflowId=`, `/runs/{id}` | Human, Agent | Chi tiết gồm các bước, các attempt, `executionId`, `workerId`, `selection` |
| POST | `/runs/{id}/cancel` | Human, Agent (run do chính agent khởi chạy) | Các bước Waiting/Scheduling thành Cancelled; bước Submitted gọi `CancelAsync` |

Duyệt bước dùng endpoint có sẵn `POST /executions/{id}/approve` (chỉ Human). Không thêm đường duyệt mới.

---

## 6. Client

- **`tbx`:** `wf validate <file>`, `wf publish <file>` (tự chọn tạo mới hoặc version mới), `wf list`, `wf show <id> [--version n]`, `wf run <id> k=v… [--version n] [--wait]` (in từng bước khi đổi trạng thái; exit 0 nếu Succeeded, 1 nếu Failed/Cancelled, 5 nếu NeedsAttention), `runs list`, `runs show <id>`, `runs cancel <id>`. Có `--json`.
- **Dashboard:** thêm tab **Runs**: danh sách run và bảng bước (trạng thái, Worker, attempt, link sang execution sẵn có, lý do chọn Worker). Có nút Cancel. Dùng `textContent`, poll 1,5 s như G1. **Không** vẽ đồ thị DAG (thuộc P7 canvas).

---

## 7. Test bắt buộc

**Unit (ControlPlane.Tests):**
- Validator: định nghĩa hợp lệ; trùng id; thiếu bước phụ thuộc; tự phụ thuộc; chu trình 2 và 3 nút (liệt kê đúng các nút); action lạ; input chưa khai báo; `${` sai dạng; vượt giới hạn; `worker` có cả hai khoá.
- Topo và ready-set: diamond, chuỗi, rừng nhiều gốc; Skipped lan theo phụ thuộc gián tiếp.
- `StepOutcome.From` cho đủ 17 trạng thái execution. Retry chỉ ở Rejected/Expired/NoEligibleWorker và dừng ở `maxAttempts`.
- Selector: lọc theo từng lý do, xếp hạng tất định (cùng input cho cùng output), `NoEligibleWorker` sau timeout.
- Store: version bất biến, hash ổn định, migration v1 → v2 giữ nguyên dữ liệu G1, transition nguyên tử khi chạy đua.
- Kiến trúc: `Workflows/*` không gửi message tới Worker.

**Integration (CpHost + 2 FakeWorker):** diamond qua 2 Worker; bước lỗi kéo theo Skipped; duyệt bước; agent bị Deny ở bước Modify; cancel run; restart CpHost giữa run (không execution trùng: mỗi `(run, step, attempt)` đúng một execution); FakeWorker rớt kết nối thì bước thành NeedsAttention.

**E2E (`e2e.ps1`, process thật, 2 Worker thật cùng máy: interactive + background):**

| ID | Kịch bản | Bằng chứng |
|---|---|---|
| E12 | Diamond §3.1 qua 2 Worker | `b`, `c` có `workerId` khác nhau, `ppid` mỗi process = PID Worker tương ứng; `started_at(d) ≥ max(ended_at(b), ended_at(c))`; `b`, `c` chồng thời gian (song song) |
| E13 | `d` dùng `code=3` | `d` Failed, exitCode 3; bước sau `d` Skipped; nhánh độc lập Succeeded; run Failed; `tbx wf run --wait` exit 1 |
| E14 | Định nghĩa lỗi (chu trình, thiếu phụ thuộc, trùng id, action lạ) | 400 với đủ danh sách lỗi; không có dòng nào trong `workflow_versions` |
| E15 | Bước `probe.mark` cần duyệt; run do agent với bước Modify | Run dừng ở AwaitingApproval cho tới khi Human approve rồi chạy tiếp; run của agent: bước Denied, run Failed; agent approve bị 403 |
| E16 | Kill Worker khi bước đang chạy; restart Control Plane giữa run | Bước NeedsAttention, bước phụ thuộc không chạy, run NeedsAttention; sau restart run chạy tiếp; đúng 1 file `.mark` |
| E17 | Cancel run khi `b` đang `probe.sleep 30` | Process của `b` chết (PID không còn), `d` Cancelled, run Cancelled |
| E18 | Bước pin `workerId` đã revoke | Bước Failed với `NoEligibleWorker`, `selection` ghi lý do `revoked` |

---

## 8. Lưu ý cho executor

- Đọc `docs/architecture/AGENT_IMPLEMENTATION_GUIDE.md` trước mỗi phase. Không sửa `worker.proto`, `platform/worker/**`, `src/Toolbox/**`.
- Không thêm package NuGet mới trừ khi ghi lý do vào `## Điều chỉnh`.
- Không đổi hành vi hay API của execution G1. E1–E11 phải vẫn PASS.
- Không viết "Đạt" vào ACCEPTANCE khi chưa có E2E PASS; phần chỉ có ở mức local-equivalent thì ghi đúng như vậy.

## Giai đoạn
- [x] P1 ADR-007 (D1–D10), cập nhật DECISIONS.md, ROADMAP ghi G3 slice — touches: docs/architecture/ADR, docs/architecture/DECISIONS.md, docs/architecture/ROADMAP.md — kind: docs — risk: low — exit: `test -f docs/architecture/ADR/ADR-007-workflow-engine-g3.md`
- [x] P2 Domain + persistence: WorkflowDefinition, WorkflowValidator, schema v2 + migration, WorkflowStore, RunStore, unit test — deps: P1 — touches: platform/src/ToolBox.ControlPlane/Workflows, platform/src/ToolBox.ControlPlane/Persistence, platform/src/ToolBox.ControlPlane/ToolBox.ControlPlane.csproj, platform/tests/ToolBox.ControlPlane.Tests — kind: code — risk: medium — exit: `dotnet test platform/tests/ToolBox.ControlPlane.Tests --filter "FullyQualifiedName~Workflow"`
- [x] P3 Engine: WorkerSelector, WorkflowCoordinator, nối vào ExecutionDispatcher, DI, integration test 2 FakeWorker — deps: P2 — touches: platform/src/ToolBox.ControlPlane/Workflows, platform/src/ToolBox.ControlPlane/Execution/ExecutionDispatcher.cs, platform/src/ToolBox.ControlPlane/ControlPlaneServiceCollectionExtensions.cs, platform/tests/ToolBox.ControlPlane.Tests — kind: code — risk: high — exit: `dotnet test platform/ToolBox.Platform.slnx`
- [x] P4 API + client: WorkflowEndpoints, Program.cs, `tbx wf`/`tbx runs`, tab Runs — deps: P3 — touches: platform/src/ToolBox.ControlPlane/Api, platform/src/ToolBox.ControlPlane/Program.cs, platform/src/ToolBox.ControlPlane/wwwroot, platform/src/ToolBox.Cli — kind: code — risk: medium — exit: `dotnet build platform/ToolBox.Platform.slnx`
- [x] P5 E2E E12–E18 + fixture workflow + tài liệu (platform/README.md, ACCEPTANCE_G1.md → thêm mục G3, README gốc, CLAUDE.md) — deps: P4 — touches: platform/scripts/e2e.ps1, platform/contracts/workflows, platform/README.md, docs/architecture/ACCEPTANCE_G1.md, README.md, CLAUDE.md — kind: code — risk: medium — exit: parse 3 script không lỗi
- [x] P6 Verify toàn bộ (E1–E18) và evidence — deps: P5 — kind: verify — exit: `pwsh -NoProfile -File platform/scripts/verify.ps1`

Ước lượng: P1 15′, P2 60′, P3 90′, P4 60′, P5 60′, P6 30–60′. Tổng **5–6 giờ**, chạy tuần tự (P2 → P4 phụ thuộc nhau). Nếu trễ thì cắt theo thứ tự: tab Runs trên dashboard → `tbx runs list` → E18. **Không cắt** D9 (idempotency), E12, E16 hay test âm tính của validator.

## Điều chỉnh
- P2: `workflow_run_steps` có thêm cột `position` (thứ tự trong file, để hiển thị). `WorkflowInput` có `required` (mặc định true) và `default`; `metadata` có `description`.
- P2: tách `ParamValidator.ValidateValue` từ `ParamValidator.Validate` (G1) để kiểm literal lúc publish; hành vi G1 không đổi (194 test G1 vẫn xanh).
- P2: migration là script nối tiếp `Persistence/Migrations/002_workflows.sql`; `Schema.sql` (v1) giữ nguyên.
- P3: API (`WorkflowEndpoints`) làm luôn trong P3 để integration test đi qua HTTP như G1; P4 còn lại CLI và dashboard.
- P3: `WorkerSelector` tính cả `Queued` là "đang bận" khi xếp hạng (để nhiều bước submit cùng tick không dồn vào một Worker).
- P3: run đang `Cancelling` luôn kết thúc `Cancelled` (hoặc `NeedsAttention`), kể cả khi các bước còn lại kịp Succeeded; từng bước vẫn ghi đúng kết quả thật.
- P4: `tbx wf publish` gặp 409 (workflow đã có) thì tự publish thành version mới.
- P5: E2E G3 dừng Worker interactive của G1 và enroll một cặp Worker mới (sau E10 Worker background cũ đã bị revoke), để mỗi context đúng một Worker online. E18 dùng chính Worker bị revoke ở E10.
- P5: lần đầu máy này chưa có PowerShell 7, Rust, Windows SDK. Đã cài mức user qua winget: PowerShell 7, rustup + `stable-x86_64-pc-windows-gnu`, WinLibs (như ghi chú G1); `cargo.ps1 -Probe` OK.
- P6: lần verify đầu E2E 15/18. Ba lỗi đều ở script E2E, không ở engine: (1) `Wait-Step` có tham số `$Cond` trùng tên với `Wait-Until` nên đệ quy vô hạn (E15, E16); (2) PowerShell 7 trả body `application/problem+json` dạng byte[] nên `ConvertFrom-Json` im lặng thất bại (E14). Sửa bằng `ConvertFrom-Body`, áp cho cả `Invoke-Api` của G1 (trước đó các kiểm tra G1 đọc body lỗi 4xx có thể qua mà không thật sự đọc được body); (3) trong `Invoke-ApiRaw`, biến `$json` trùng tên (không phân biệt hoa thường) với tham số `[string]$Json`. Lần sau: `verify.ps1` PASS, dotnet 238/238, cargo test xanh, E2E 18/18. Evidence: `platform/artifacts/20261129-002943/evidence.md` (không commit).

## 9. Giới hạn đã biết sau G3 (sẽ ghi vào platform/README.md)
- "Hai Worker" là hai context trên cùng một máy (A-14 local-equivalent); Machine B + TLS vẫn mở.
- Không có output mapping giữa các bước, không có điều kiện, không có vòng lặp, chưa hỗ trợ YAML.
- `NeedsAttention` là trạng thái cuối; chưa có luồng xử lý tay hay "chạy lại từ bước lỗi".
- Retry không áp dụng cho Failed/TimedOut vì catalog chưa có cờ idempotent.
- Dashboard chưa vẽ đồ thị DAG; chưa có test trình duyệt tự động.
