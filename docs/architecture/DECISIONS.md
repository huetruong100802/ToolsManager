# Decision Register

## Confirmed direction

| ID | Decision | Status | Notes |
|---|---|---|---|
| D-001 | Canvas is Hybrid Workspace + Workflow | Confirmed | Two canonical models, one UI may project both |
| D-002 | Remote execution is in scope | Confirmed | Local execution remains supported |
| D-003 | Product scope is general-purpose | Confirmed | Developer, device, industrial are examples, not product boundary |
| D-004 | Control Plane supports Desktop-hosted and Server-hosted profiles | Confirmed | Shared domain/application code |
| D-005 | Worker supports Background Service and Interactive contexts | Confirmed | Distinct identities/contexts |
| D-006 | Core technology is hybrid .NET + Rust | Accepted | .NET Control Plane, Rust Worker proposed allocation |

## Proposed decisions requiring review

| ID | Proposal | Why | Open concern |
|---|---|---|---|
| P-001 | Start as a modular monolith Control Plane | Simpler transactions and deployment | Module boundaries must remain testable |
| P-002 | Initial monorepo  (Accepted for G1) | Contract changes span C# and Rust | Repository size and CI complexity |
| P-003 | gRPC bidirectional streaming + Protobuf  (Accepted for G1) | Worker command/event stream | Local Desktop transport details |
| P-004 | JSON Schema + YAML representation for blueprints | Validation and human editing | Expression/reference semantics |
| P-005 | SQLite for Desktop profile  (Accepted for G1) | Local-first deployment | Concurrency and backup |
| P-006 | PostgreSQL candidate for Server profile | Multi-user server persistence | Operational preference not confirmed |
| P-007 | Windows-first Worker  (Accepted for G1) | Current primary environment | Linux support timing |
| P-008 | CLI before MCP; Canvas last | Validate API and execution before UI complexity | CLI UX requirements |
| P-009 | Process execution as first adapter  (Accepted for G1) | Smallest end-to-end proof | Safe allowlist/action model |
| P-011 | Toolbox WPF: workflow v2 — chờ dòng log, hạn chờ từng bước, `needs` (đồ thị), `exports` qua `::toolbox-set-env::`, `onFail` (ADR-009, Accepted 2026-11-30) | Workflow dựng được môi trường nhiều dịch vụ có phụ thuộc, không cần agent trông | Đã code W1–W4; chưa ai dùng tay |
| P-012 | Toolbox WPF: sơ đồ chạy dạng đồ thị chỉ xem và chạy, chạy tới một bước (`StartTo`, MCP `run to`); chưa làm preset, quy tắc, bước agent, lần chạy sống qua lúc đóng app (ADR-010, Accepted 2026-11-30) | Người dùng thấy hình dạng workflow và chạy một nhánh mà không đổi dữ liệu lưu | Đã code U1+U2; người dùng chưa bấm tay |
| P-013 | Toolbox WPF: sửa workflow trên sơ đồ, preset và đổi profile theo bước, thử lại bước lỗi (0–5 lần), dòng thời gian (ADR-011, Accepted 2026-11-30); chưa làm quy tắc theo sự kiện, bước agent, lần chạy sống qua lúc đóng app | Cùng FE nhưng BE đổi profile, chạy một nhánh, xem lần chạy dài mà không phải sửa workflow gốc | Đã code; người dùng chưa bấm tay |
| P-014 | Toolbox WPF: quy tắc "Khi… thì…" (lỗi/chậm/log → dừng/ghi chú/nhờ agent), nhờ agent phân tích log (chỉ ghi chú, agent MCP không đặt được), lần chạy nền `--run-stack` sống qua lúc đóng app, `exited` + `stopdeps` (ADR-012, Accepted 2026-11-30); làm D7 của ADR-009 | Lần chạy nhiều giờ không chết theo cửa sổ; AI đọc log mà không được tự hành động | Đã code; đã gọi `claude -p` thật qua nút, người dùng chưa bấm tay |
| P-015 | Toolbox WPF: chạy lại lần chạy nền bị ngắt sau khi đăng nhập Windows, opt-in theo workflow (`ResumeOnLogon`, mục `HKCU\...\Run` → `--resume-runs`; ADR-013, Accepted 2026-11-30) | Người dùng yêu cầu; Task Scheduler "khi đăng nhập" đòi quyền quản trị; mặc định tắt vì app tự chạy lệnh lúc máy bật | Đã code và kiểm giả lập lúc đăng nhập; chưa thử đăng xuất hay khởi động lại thật |
| P-016 | Toolbox v2: viết lại thành trình quản lý bộ công cụ cho agent (Tìm → Cài → Nối → Kiểm → Ghép MCP server, skill, plugin, CLI theo dự án); uỷ quyền cài cho launcher chuẩn/mise/winget; workflow chung là tasks `mise.toml`, phần chạy giàu chỉ trong Toolbox; .NET 10 + Avalonia 12 + NativeAOT; giao diện omnibar + ba lăng kính, không sidebar (ADR-014, Accepted 2026-12-17 về hướng đi; D7/D8 chờ spike S0) | Người dùng mất thời gian tìm, cài, chép cấu hình công cụ agent cho từng client và dự án; v1 bị trói vào .NET Framework 4.8 và không tìm được gì ngoài máy | Chưa có code; plan `docs/plan-v2.md`, bằng chứng `docs/research-v2-prior-art.md` |
| P-010 | Toolbox WPF: `.toolbox/workspace.json` chia sẻ trong repo, khoá tool `key`, không có lớp đè Local (ADR-008, Accepted 2026-11-30) | Clone repo sang máy khác không phải dựng lại workspace | Code 1D vẫn chờ dùng thử lần 1 |

## Unresolved questions

1. What is the expected first deployment audience: one developer, a small team, or an organization?
2. Does Server-hosted need multi-tenant isolation in the first release?
3. Which authentication provider is required for users: local accounts, Windows/OS identity, OIDC, or a combination?
4. What is the preferred server database and artifact storage?
5. Should Desktop Control Plane expose remote access at all, or only connect outward to a Server Control Plane?
6. What is the minimum supported Windows version and Linux distribution?
7. Which UI shell is preferred, and is a native desktop shell required for MVP?
8. What is the first real remote-execution scenario and its allowlisted actions?
9. What resource limits should apply to Worker idle memory, concurrent jobs, output size, and artifacts?
10. What audit retention and tamper-resistance level is required?
11. How should secrets be resolved: Control Plane provider, Worker-local provider, or both by provider type?
12. Is a user-facing approval workflow required in the first remote-execution demo?

## Decision rule

Do not block the first process-execution slice on every long-term question. Resolve only the decisions that affect its security, protocol, packaging, or acceptance. Record the rest as explicit assumptions with an owner and revisit milestone.

## G1 assumptions (2026-11-27)

- P-002, P-003, P-005, P-007, P-009 are **Accepted for G1** only (see ADR-005, ADR-006).
- There is no Machine B in G1: a remote Worker is simulated by a separate process with its own identity, data dir and socket connection. A-07 is local-equivalent; two-machine G1 remains open.

## G3 assumptions (2026-11-28)

- The workflow engine is a Control Plane module in front of the G1 execution engine; each step is one ordinary execution (ADR-007). `worker.proto` is unchanged.
- Workflow definitions are JSON only for G3; P-004 (JSON Schema + YAML) stays Proposed.
- P-008 holds: G3 ships API, `tbx` and a read-only Runs tab; no canvas, no MCP.
