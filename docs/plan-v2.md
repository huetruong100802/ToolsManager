# Plan và spec Toolbox v2

- Quyết định: `docs/architecture/ADR/ADR-014-toolbox-v2-agent-toolkit.md`
- Bằng chứng: `docs/research-v2-prior-art.md`
- Ngày lập: 2026-12-17. Trạng thái từng việc ở §9.

## 0. Quy tắc cho agent làm v2 (đọc trước mỗi phiên)

Tài liệu này là **nguồn sự thật duy nhất** cho v2. Mục đích của các quy tắc dưới đây là để phiên dài không trôi khỏi plan.

1. **Mở đầu phiên**: đọc §0, §9 (bảng trạng thái) và mục của việc đang làm. Chỉ làm việc có mã `T-…` đang ở trạng thái "Đang làm" hoặc việc kế tiếp "Chưa làm" mà mọi việc nó phụ thuộc đã "Xong".
2. **Không thêm tính năng ngoài spec.** Thấy cần thì ghi vào §10 "Đề xuất chờ duyệt", không code.
3. **Không đoán API bên ngoài.** Trước khi dùng một API/định dạng của dự án khác, đọc tài liệu gốc hoặc mã nguồn của nó và ghi nguồn vào `docs/research-v2-prior-art.md`. Không có nguồn thì không dùng.
4. **Chép trước, viết sau.** Mỗi việc có cột "Lấy từ đâu" ở §8. Có nguồn thì chép/chuyển theo ADR-014 D12; chỉ tự viết khi bảng ghi "tự viết".
5. **Xong = có bằng chứng.** Mỗi việc có "Tiêu chí xong". Chỉ đổi sang "Xong" khi tiêu chí đạt và ghi đường dẫn test/ảnh/log vào cột Bằng chứng. Chỉ có test tự động, chưa bấm tay, thì ghi đúng như vậy.
6. **Lệch plan** (đổi tên, đổi thư viện, bỏ một tiêu chí): dừng, ghi vào §11 "Nhật ký lệch plan" với lý do, rồi mới làm. Đổi công nghệ của D7/D8 thì ghi thêm vào cuối ADR-014.
7. **Kết thúc phiên**: cập nhật §9, commit theo quy ước repo (`feat(v2): …`), tiếng Việt.
8. Không đụng `src/Toolbox` (v1) trừ sửa lỗi; không đụng `platform/`.

## 1. Mục đích

**Giúp người dùng dễ thở hơn khi tải và quản lý công cụ cho agent.** Một câu hỏi định hướng cho mọi quyết định giao diện và tính năng: *"Việc này có làm người dùng bớt phải tự tìm, tự tải, tự sửa file cấu hình, tự đoán vì sao không chạy không?"* Không thì không làm.

Người dùng chính: một lập trình viên trên Windows dùng 1–3 agent (Claude Code, Codex, Cursor…) cho nhiều dự án nhiều stack (C#, Angular, Spring Boot, Android, MAUI, Go, Rust).

Việc người dùng cần làm (đo trong kiểm thử chấp nhận P6):

| Mã | Việc | Đích |
|---|---|---|
| J1 | Tìm và cài một MCP server, dùng được ngay trong Claude Code | ≤ 60 s, ≤ 3 thao tác, không mở file cấu hình |
| J2 | Áp cùng một bộ công cụ cho dự án thứ hai, cho thêm một client nữa | ≤ 3 thao tác |
| J3 | Biết vì sao một server không chạy | Thông báo lỗi nói nguyên nhân + một nút sửa, không cần đọc log thô |
| J4 | Clone repo sang máy mới, có đủ công cụ dự án | Một nút "Cài đủ cho dự án này" |
| J5 | Có workflow build/test/smoke chạy được ở máy và ở CI | Một file `mise.toml`; CI chỉ cần `mise run ci` |
| J6 | Agent tự chạy build/test/smoke mà không phá gì | Agent chạy task qua CLI/MCP; cài mới phải được người duyệt |
| J7 | Chuyển từ v1 không mất dữ liệu | Thư viện, workspace, workflow, agent được nhập; báo rõ phần không chuyển được |

## 2. Phạm vi

**Trong v2.0**: ADR-014 D1–D12 trên Windows 10/11 x64.

**Ngoài v2.0** (không làm, không "chuẩn bị sẵn"): macOS/Linux; trình quản lý gói chung; container runtime/gateway MCP; remote cache; thực thi từ xa; đồng bộ đám mây; tài khoản người dùng; marketplace riêng của Toolbox.

## 3. Yêu cầu

Mỗi yêu cầu có mã R-…; việc ở §6 tham chiếu tới mã này.

### Catalog và tìm kiếm
- **R-01** Đồng bộ MCP Registry chính thức (`GET /v0.1/servers?version=latest`, phân trang `cursor`, tăng dần bằng `updated_since`) vào SQLite; lần đầu chạy nền, không chặn giao diện.
- **R-02** Tìm offline trên dữ liệu đệm (tên, mô tả, title, tag) bằng SQLite FTS5; kết quả ≤ 100 ms cho 10 000 mục.
- **R-03** Thêm catalog riêng từ file hoặc URL cùng định dạng `server.json`.
- **R-04** Thêm nguồn skill là repo git; liệt kê skill (thư mục có `SKILL.md`, đọc frontmatter `name`, `description`).
- **R-05** Đọc marketplace plugin (`.claude-plugin/marketplace.json`) để hiển thị.
- **R-06** Phát hiện thứ đã có trên máy: server trong config của các client hỗ trợ, skill trong thư mục skill các agent, tool mise đã cài, thư viện v1. Hiển thị chung danh sách "Của tôi" với nhãn "chưa quản lý" và nút "Nhận quản lý".

### Cài
- **R-10** Suy ra lệnh chạy từ `server.json` (`packages[].registryType`, `runtimeHint`, `transport`, `packageArguments`, `environmentVariables`); không tự đoán ngoài các trường này.
- **R-11** Hỗ trợ `npm`, `pypi`, `nuget`, `oci`, `mcpb`, `remotes`. `cargo` hiển thị nhưng ghi "chưa hỗ trợ cài" nếu S0 chưa kiểm.
- **R-12** Kiểm runtime cần thiết (node/npx, uv/uvx, dotnet/dnx, docker); thiếu thì đề xuất cài bằng mise (hoặc winget cho Docker Desktop) kèm lệnh cụ thể.
- **R-13** Form cấu hình sinh từ `environmentVariables` (và `user_config` của MCPB); trường `isSecret` lưu bằng DPAPI.
- **R-14** Cài skill: chép thư mục vào đường dẫn skill (dự án hoặc toàn cục) của từng agent đích theo bảng `vercel-labs/skills`; tính hash theo thuật toán `skills-lock.json` v2.
- **R-15** Cài/gỡ/bật/tắt plugin Claude Code qua CLI `claude plugin`; không tự duyệt lệnh shell của marketplace.
- **R-16** Lock toàn máy (SQLite) và lock dự án (`.toolbox/lock.json`): tên, nguồn, phiên bản chính xác, hash (nếu có), thời điểm.
- **R-17** Cập nhật: kiểm phiên bản mới theo nguồn; hiển thị khác biệt (phiên bản, lệnh, biến môi trường đổi); chỉ cập nhật khi người dùng bấm.
- **R-18** Gỡ: gỡ khỏi mọi client đã nối trước, rồi xoá file Toolbox quản lý; không xoá thứ Toolbox không quản lý.

### Nối client
- **R-20** Adapter cho Claude Code, Codex, Cursor, VS Code, Claude Desktop: phát hiện cài chưa, đọc, ghi, gỡ (server và skill). Claude Code ghi qua `claude mcp add/remove`; còn lại sửa file chỉ đụng khoá của Toolbox, sao lưu trước khi ghi (giữ 20 bản).
- **R-21** Phạm vi ghi: toàn máy hoặc dự án (file cấu hình dự án của client).
- **R-22** Phát hiện lệch: cấu hình client bị sửa tay khác với lock → hiển thị "lệch" và cho chọn giữ bản nào.

### Kiểm (sức khoẻ)
- **R-25** "Kiểm" một server: khởi động theo đúng cấu hình đã ghi, gọi `tools/list` bằng SDK MCP C#, báo số tool, tên tool, thời gian khởi động, ước lượng token của định nghĩa tool; hết 20 s thì báo quá hạn.
- **R-26** Lỗi thường gặp có thông điệp riêng và nút sửa: thiếu runtime, thiếu biến môi trường, sai token (401), cổng bận, lệnh không tồn tại, server ghi rác ra stdout.
- **R-27** Kiểm tự động sau mỗi lần cài/cập nhật; kiểm thủ công từ thẻ.

### Bộ và dự án
- **R-30** Tạo/sửa/xoá bộ (tên, danh sách mục). Áp bộ cho client toàn máy hoặc cho dự án.
- **R-31** Dự án = thư mục; file `.toolbox/project.toml` (schema §4.4) + `.toolbox/lock.json`, commit được, không chứa bí mật.
- **R-32** Mở dự án lần đầu trên máy mới: so `project.toml` với máy, liệt kê thiếu gì, một nút "Cài đủ".
- **R-33** Dự án lạ phải được người dùng "tin" trước khi Toolbox chạy bất kỳ task nào của nó.

### Workflow
- **R-40** Đọc và ghi tasks trong `mise.toml` của dự án (giữ nguyên định dạng và chú thích phần không sửa — bắt buộc dùng thư viện TOML giữ định dạng, chọn ở S0).
- **R-41** Sơ đồ workflow (đồ thị `depends`) sửa được: thêm bước, nối phụ thuộc, sửa lệnh, `sources`/`outputs`, `timeout`.
- **R-42** Lớp chạy Toolbox: chờ dòng log báo sẵn sàng, quy tắc lỗi/chậm → dừng/ghi chú/nhờ agent, chạy nền, dừng tác vụ đã bật. Lưu ở `.toolbox/flow.toml` khoá theo tên task. Bước có phần chỉ chạy trong Toolbox được đánh dấu.
- **R-43** Chạy task: qua `mise run` cho phần mise hiểu; Toolbox giám sát tiến trình, log, cổng.
- **R-44** Mẫu theo stack: phát hiện stack trong thư mục, đề xuất mẫu `mise.toml` (tools + tasks `build`, `test`, `smoke`, `ci`) và bộ công cụ agent đề xuất. Mẫu đợt đầu: .NET, Angular, Spring Boot (Maven và Gradle), Android (Gradle), Go, Rust. MAUI: chỉ `build`/`test` trên Windows, ghi rõ giới hạn.
- **R-45** Sinh file CI mẫu cho GitHub Actions gọi `mise run ci` (dùng action chính thức của mise; kiểm tên action ở S0).

### Agent
- **R-50** CLI `toolbox`: `search`, `show`, `add`, `remove`, `connect`, `check`, `status`, `run`, `logs`, `project init|sync`. Đầu ra người đọc mặc định, `--json` cho agent.
- **R-51** MCP server `toolbox mcp` (stdio, SDK C#), ≤ 8 tool: `search`, `show`, `propose_install`, `status`, `run_task`, `logs`, `stop`, `project`. Không có tool cài trực tiếp.
- **R-52** Quản trị agent kế thừa v1: phạm vi (một dự án / toàn máy), chế độ chạy (tự động / hỏi / cấm), đề xuất chờ duyệt, nhật ký hoạt động.
- **R-53** Skill `toolbox` (`SKILL.md`) dạy agent dùng CLI; Toolbox đề xuất cài vào client.

### Chuyển từ v1
- **R-60** Nhập từ thư mục dữ liệu v1: thư viện tool → mục "tool riêng"; workspace → dự án; workflow → `mise.toml` + `flow.toml`; agent và quyền → quản trị agent; biến nhóm bí mật → giữ mã hoá DPAPI (đọc bằng cùng tài khoản Windows).
- **R-61** Báo cáo chuyển đổi: mục đã chuyển, mục bỏ qua kèm lý do. Không sửa dữ liệu v1.

### Phi chức năng
- **R-70** Ngưỡng hiệu năng ADR-014 D7 (exe ≤ 60 MB, mở ≤ 1,0 s, RAM rảnh ≤ 150 MB).
- **R-71** Mọi thao tác mạng và cài chạy nền, huỷ được, không đóng băng giao diện.
- **R-72** Chữ giao diện tiếng Việt; chuỗi tách ra file tài nguyên.
- **R-73** Nhật ký lỗi cục bộ; không gửi dữ liệu đi đâu (không telemetry).

## 4. Kiến trúc

### 4.1 Thư mục

```
v2/
  Toolbox.slnx
  Directory.Build.props        # net10.0, Nullable, TreatWarningsAsErrors, IsAotCompatible
  Directory.Packages.props     # quản lý phiên bản tập trung
  THIRD_PARTY_NOTICES.md
  src/
    Toolbox.Core/              # domain + dịch vụ, không phụ thuộc UI
      Catalog/                 # RegistryClient, CatalogStore (SQLite+FTS5), SkillSource, MarketplaceReader
      Install/                 # Installer theo loại (D2), RuntimeProbe, Lock
      Clients/                 # IClientAdapter + adapter từng client
      Health/                  # HealthChecker (MCP client SDK)
      Projects/                # ProjectFile (project.toml, lock.json), Trust, StackDetector, Templates
      Flow/                    # MiseFile (đọc/ghi giữ định dạng), FlowOverlay, FlowRunner
      Agents/                  # quản trị agent, đề xuất, nhật ký
      Secrets/                 # DPAPI
      Migration/               # đọc dữ liệu v1
      Data/                    # SQLite, migration schema
    Toolbox.App/               # Avalonia 12, MVVM
    Toolbox.Cli/               # `toolbox` CLI + `toolbox mcp`
  templates/                   # mẫu mise.toml theo stack, skill toolbox
  tests/
    Toolbox.Core.Tests/        # xUnit, file mẫu thật của từng client
    Toolbox.App.Tests/         # Avalonia.Headless
```

Một exe duy nhất cho người dùng: `Toolbox.exe` mở GUI; `Toolbox.exe <lệnh>` chạy CLI; `Toolbox.exe mcp` chạy MCP server (cùng kiểu "một exe hai chế độ" của v1). Lệnh `toolbox` là shim trỏ vào exe này (cách đặt shim chốt ở P5).

### 4.2 Mô hình dữ liệu (SQLite, WAL)

| Bảng | Cột chính |
|---|---|
| `catalog_item` | `id`, `kind` (mcp/skill/plugin/tool), `source_id`, `name`, `version`, `title`, `description`, `payload_json` (nguyên `server.json` hoặc frontmatter), `updated_at` |
| `catalog_fts` | FTS5 trên `name`, `title`, `description` |
| `source` | `id`, `kind` (registry/custom/git-skill/marketplace), `url`, `last_sync`, `cursor` |
| `installed` | `id`, `catalog_item_id` (nullable cho mục nhận quản lý), `kind`, `version`, `hash`, `install_path`, `run_spec_json`, `managed` |
| `connection` | `installed_id`, `client`, `scope` (user/project), `project_id`, `written_at`, `fingerprint` (để phát hiện lệch) |
| `bundle`, `bundle_item` | bộ và mục |
| `project` | `id`, `path`, `trusted`, `last_opened` |
| `secret` | `owner_id`, `name`, `blob` (DPAPI) |
| `health_check` | `installed_id`, `at`, `ok`, `tool_count`, `startup_ms`, `token_estimate`, `error_code`, `detail` |
| `agent`, `proposal`, `activity` | như v1 |
| `run`, `run_step` | lần chạy workflow, trạng thái, đường dẫn log |

Schema có số phiên bản và script nâng cấp chỉ thêm (cùng quy tắc với Platform).

### 4.3 Trừu tượng chính

```csharp
interface IInstaller { bool CanHandle(CatalogEntry e); Task<InstallPlan> PlanAsync(CatalogEntry e, InstallOptions o, CancellationToken ct);
                       Task<Installed> ApplyAsync(InstallPlan p, IProgress<string> log, CancellationToken ct); Task RemoveAsync(Installed i, CancellationToken ct); }
interface IClientAdapter { string Id { get; } ClientPresence Detect(); IReadOnlyList<ClientEntry> Read(Scope s);
                           Task WriteAsync(Scope s, ServerRunSpec spec, CancellationToken ct); Task RemoveAsync(Scope s, string name, CancellationToken ct);
                           string? SkillDir(Scope s); }
```

`InstallPlan` luôn hiển thị cho người dùng (lệnh, đường dẫn, biến) trước khi `ApplyAsync`. Agent chỉ tạo được `InstallPlan` thành đề xuất.

### 4.4 File trong repo dự án

`.toolbox/project.toml`
```toml
schema = 1
bundles = ["dotnet-angular"]          # bộ dùng chung (tên bộ trên máy)
clients = ["claude-code", "codex"]    # client đích của dự án

[[mcp]]                               # mục riêng của dự án, ngoài bộ
name = "io.github.microsoft/playwright-mcp"
version = "1.2.3"
env = ["PLAYWRIGHT_BROWSERS_PATH"]   # chỉ tên, không giá trị

[[skill]]
source = "github:vercel-labs/agent-skills"
name = "web-design-guidelines"
```

`.toolbox/lock.json`: danh sách mục đã giải với phiên bản chính xác, `registryType`, `identifier`, hash. `.toolbox/flow.toml`: phần chạy riêng của Toolbox, khoá theo tên task mise (ví dụ `[task.api] ready_log = "Now listening on"`, `[[task.api.rule]] on = "failed" do = "stop"`).

### 4.5 Luồng "Cài & Nối" (J1)

1. Người dùng chọn thẻ → `PlanAsync` theo `registryType` → hiển thị kế hoạch (lệnh, biến cần nhập, client đích đã chọn sẵn theo dự án hiện tại).
2. Bấm **Cài & Nối** → kiểm runtime (R-12) → cài → ghi bí mật → ghi vào từng client (R-20) → kiểm sức khoẻ (R-25).
3. Thẻ hiển thị "Chạy được · 14 tool · ~3,2k token" hoặc lỗi kèm nút sửa (R-26).

## 5. Spec giao diện

### 5.1 Bố cục

```
┌─────────────────────────────────────────────────────────────────────┐
│ ◆ Toolbox   [ Dự án: shop-api ▾ ]                      ⚙   ─ □ ✕   │  thanh tiêu đề (kéo được)
├─────────────────────────────────────────────────────────────────────┤
│  Tìm công cụ, hoặc gõ lệnh…                              Ctrl+K     │  omnibar
│      ( Khám phá )  ( Của tôi )  ( Dự án )                           │  ba lăng kính
├─────────────────────────────────────────────────────────────────────┤
│  ┌─ Playwright MCP ─────────────── npm · microsoft ✓ ─── [Cài & Nối] │  thẻ đóng
│  │  Điều khiển trình duyệt cho kiểm thử…                            │
│  └──────────────────────────────────────────────────────────────── │
│  ┌─ GitHub ──────────────────────── từ xa · github ✓ ─────── [Nối] │
│  │  Nối tới:  [✓ Claude Code] [✓ Codex] [ Cursor ]   Phạm vi: Dự án │  thẻ đang mở
│  │  Cần: GITHUB_TOKEN [••••••••]                                    │
│  │  Lệnh: (URL lấy từ remotes của server.json)                      │
│  │                                    [Huỷ]  [Nối vào 2 client]     │
│  └──────────────────────────────────────────────────────────────── │
├─────────────────────────────────────────────────────────────────────┤
│ ● Đang cài Playwright MCP… 62%   ✓ GitHub chạy được · 41 tool   ⌃  │  dải hoạt động
└─────────────────────────────────────────────────────────────────────┘
```

### 5.2 Ba lăng kính

- **Khám phá**: kết quả catalog. Bộ lọc là chip ngay dưới omnibar (Loại: MCP / Skill / Plugin / Tool; Chạy: cục bộ / từ xa; Nguồn). Không có omnibar trống: khi chưa gõ thì hiện "Gợi ý cho dự án này" (theo stack phát hiện) và "Mới cập nhật".
- **Của tôi**: mọi thứ đã cài và đã phát hiện, nhóm theo trạng thái: *Cần chú ý* (lỗi, lệch, có cập nhật) lên đầu, rồi *Đang dùng*, *Chưa quản lý*. Hàng chip trên cùng là client đã phát hiện; bấm một client để lọc. Bộ (profile) hiện thành hàng thẻ ngang có thể kéo mục vào.
- **Dự án**: tiêu đề là đường dẫn và stack phát hiện. Ba khối dọc: *Công cụ của dự án* (từ `project.toml`, nút "Cài đủ"), *Workflow* (sơ đồ thu gọn, bấm để mở sơ đồ toàn cửa sổ), *Lần chạy* (danh sách gần nhất). Chưa có dự án: một nút "Mở thư mục…" và danh sách gần đây.

### 5.3 Omnibar

- Gõ chữ thường → tìm trên tất cả (catalog + của tôi + task dự án), nhóm kết quả theo lăng kính, Enter mở mục đầu.
- Tiền tố `>` → lệnh (danh sách lệnh có tìm kiếm mờ): "Cài đủ cho dự án", "Kiểm tất cả", "Chạy task…", "Đồng bộ catalog", "Nhập dữ liệu v1"…
- Tiền tố `@` → chọn client; `#` → chọn dự án.
- Phím: `Ctrl+K` mở/đặt con trỏ; `Ctrl+1/2/3` đổi lăng kính; `↑↓` chọn thẻ; `Space` mở/đóng thẻ; `Ctrl+Enter` hành động chính của thẻ; `Esc` đóng thẻ/xoá ô.

### 5.4 Thẻ

- Đóng: tên, một dòng mô tả, huy hiệu loại + cách chạy + nhà phát hành (✓ khi namespace đã xác minh), trạng thái (Chưa cài / Chạy được / Lỗi / Có cập nhật / Lệch), một nút hành động chính.
- Mở (tại chỗ, đẩy thẻ dưới xuống, hoạt ảnh ≤ 150 ms): chip client đích, phạm vi, form biến, lệnh sẽ chạy (chỉ đọc, chép được), kết quả kiểm sức khoẻ gần nhất (danh sách tool có thể mở), các hành động phụ (Cập nhật, Gỡ, Mở thư mục, Xem nguồn).
- Chỉ một thẻ mở một lúc.

### 5.5 Sơ đồ workflow

Mở toàn vùng nội dung (không cửa sổ mới), nút quay lại ở góc. Nút = task mise; cạnh = `depends`. Bấm nút: bảng sửa nở ra bên dưới sơ đồ (không phải sidebar). Biểu tượng nhỏ trên nút có phần "chỉ trong Toolbox". Thanh trên: Chạy tất cả, Chạy tới…, Mở `mise.toml`. Bố cục đồ thị chuyển từ `StackGraphLayout` của v1.

### 5.6 Dải hoạt động

Một dòng ở đáy, luôn có. Mỗi việc nền là một chip (đang chạy có tiến độ, lỗi màu đỏ). Bấm chip hoặc `Ctrl+J` → nở lên 40% chiều cao thành bảng log của việc đó, có nút Huỷ/Thử lại. Tự thu lại khi xong nếu không lỗi.

### 5.7 Hình thức

Theme Fluent của Avalonia, theo sáng/tối hệ thống, màu nhấn theo Windows. Font Inter (gói `Avalonia.Fonts.Inter`) cho giao diện, mono cho lệnh. Khoảng cách theo lưới 4 px. Không biểu tượng trang trí; biểu tượng chỉ khi mang nghĩa (loại, trạng thái). Trạng thái trống luôn có một câu nói phải làm gì và một nút.

### 5.7a Hệ thống hình thức (bổ sung 2026-12-17, học nguyên tắc từ StellarHub, research §7)

Chỉ lấy nguyên tắc; không chép mã, màu thương hiệu, font hay hình của StellarHub (GPLv3).

- **Token, không số rời.** Mọi màu, bo góc, khoảng cách, cỡ chữ nằm trong `Theme/Tokens.axaml` (hai bộ sáng/tối). View không viết mã màu trực tiếp.
  - Khoảng cách: 4 / 8 / 12 / 16 / 24 / 32.
  - Bo góc: 4 (chip nhỏ), 8 (ô nhập, nút), 12 (thẻ, bảng), viên thuốc (chip lọc, lăng kính).
  - Cỡ chữ: 12 (metadata) / 13 (phụ) / 14 (thân) / 16 (tiêu đề thẻ) / 20 (tiêu đề khối) / 26 (trạng thái trống). Số liệu (tool, ms, %) dùng chữ số đều.
- **Một công thức bề mặt** cho thẻ, bảng log, menu omnibar: nền bề mặt, viền 1 px, bóng mềm lệch xuống. Không glow màu, không blur nền.
- **Màu nhấn cho đúng một thứ mỗi vùng**: hành động chính của thẻ đang chọn, lăng kính đang bật. Màu trạng thái (ok/cảnh báo/lỗi) chỉ khi mang nghĩa trạng thái.
- **Ba bậc chữ**: nội dung, phụ, metadata; cả ba đạt WCAG AA (≥ 4,5:1) trên nền và nền bề mặt ở cả sáng lẫn tối. **Có test tự động đo tương phản token** (StellarHub có, ta làm theo).
- **Trạng thái trống là một component** (`EmptyState`: tiêu đề một dòng, giải thích ngắn, một nút), không bao giờ là câu trơ trọi.
- **Thông báo không đè nội dung**: dùng dải hoạt động §5.6 (không thêm làn toast riêng; dải hoạt động đã là làn đó).
- **Chuyển động**: ease-out, 120–150 ms cho thẻ mở/đóng, không nảy.
- **Sentence case**, không chữ IN HOA, không emoji trong UI (bỏ ký hiệu 🔍 ở phác thảo §5.1; giữ ✓ ✗ ● vì mang nghĩa trạng thái).
- **Thanh lăng kính giữ ở trên, dưới omnibar** (không chuyển thành dock dưới như StellarHub): đáy đã là dải hoạt động; lăng kính cạnh omnibar giữ luồng bàn phím (Ctrl+K rồi Ctrl+1/2/3).
- **Thay đổi hệ thống phải xác nhận và có đường lui**: đã có ở R-18, R-20 (sao lưu), lặp lại ở giao diện bằng câu "đã sao lưu …" trong kết quả.

### 5.8 Tiêu chí chấp nhận giao diện

- Không có sidebar cố định; không có cửa sổ con ngoài: Cài đặt (mở như lăng kính thứ tư ẩn qua ⚙), hộp xác nhận nguy hiểm, chọn thư mục của hệ điều hành.
- Mọi việc J1–J7 làm được chỉ bằng bàn phím.
- Ảnh chụp sáng/tối/trống bằng Avalonia.Headless cho mỗi lăng kính (thay `tools/shoot.ps1` của v1).
- Cửa sổ rộng tối thiểu 720 px vẫn dùng được (thẻ xuống một cột).

## 6. Các giai đoạn và việc

Ký hiệu: **Lấy từ** xem §8. Mỗi giai đoạn kết thúc bằng một cổng; chưa qua cổng thì không bắt đầu giai đoạn sau.

### P0. Spike và nền móng (cổng: ngưỡng D7)

| Mã | Việc | Tiêu chí xong | Yêu cầu |
|---|---|---|---|
| T-001 | Tạo `v2/` (solution, `Directory.Build.props/Packages.props`, 3 project, 2 project test), CI GitHub Actions `windows-latest` build + test + publish AOT | `dotnet test v2/Toolbox.slnx` xanh trên CI; artifact exe có trong lần chạy CI | — |
| T-002 | App Avalonia 12 trống (cửa sổ, omnibar giả, ba lăng kính giả) publish NativeAOT | Đo exe, thời gian mở, RAM rảnh trên Windows; ghi số vào §11 và ADR-014 | R-70 |
| T-003 | `Toolbox.exe mcp` với SDK `ModelContextProtocol`, một tool `ping`, dưới AOT | Claude Code gọi được `ping`; publish không cảnh báo trim/AOT | R-51 |
| T-004 | Client kiểm sức khoẻ bằng SDK: khởi động một server npm có thật, gọi `tools/list` dưới AOT | Test tích hợp chạy được trên CI (cần Node) | R-25 |
| T-005 | Chọn thư viện TOML giữ định dạng + hỗ trợ AOT; test đọc–sửa–ghi `mise.toml` mẫu giữ chú thích | Test round-trip; ghi tên, phiên bản, giấy phép vào research | R-40 |
| T-006 | `Microsoft.Data.Sqlite` + FTS5 dưới AOT; hai tiến trình ghi cùng lúc ở WAL | Test hai tiến trình ghi 1000 lần không lỗi | R-02 |
| T-007 | Kiểm các điểm "chưa kiểm" trong research: đường dẫn cấu hình 5 client trên máy thật, tên action mise cho GitHub Actions, chỉ mục skill trên website | Bảng research cập nhật, mỗi dòng có nguồn | R-20, R-45, R-04 |

**Cổng P0**: T-002 đạt ngưỡng hoặc đã chọn phương án dự phòng và ghi vào ADR-014.

### P1. Lõi catalog và dữ liệu (cổng: tìm được offline)

| Mã | Việc | Tiêu chí xong | Yêu cầu |
|---|---|---|---|
| T-101 | Schema SQLite v1 + migration | Test tạo mới và nâng cấp | §4.2 |
| T-102 | `RegistryClient` (sinh DTO từ `openapi.yaml` v0.1, đồng bộ đầy đủ + tăng dần) | Test với bản ghi API thật lưu làm fixture; đồng bộ toàn bộ registry thật một lần, ghi số mục | R-01 |
| T-103 | Tìm FTS5 | 10 000 mục, truy vấn ≤ 100 ms (test hiệu năng) | R-02 |
| T-104 | Catalog riêng từ file/URL | Test | R-03 |
| T-105 | Nguồn skill git (clone nông vào thư mục đệm, đọc frontmatter) | Test với repo mẫu cục bộ | R-04 |
| T-106 | Đọc `marketplace.json` | Test với file mẫu theo tài liệu Claude Code | R-05 |

### P2. Cài, nối, kiểm (cổng: J1 chạy được bằng CLI)

| Mã | Việc | Tiêu chí xong | Yêu cầu |
|---|---|---|---|
| T-201 | `RuntimeProbe` (node, uv, dotnet, docker, mise, claude, codex) | Test với PATH giả | R-12 |
| T-202 | Installer npm/pypi/nuget (dựng `ServerRunSpec` từ `server.json`) | Test với 10 `server.json` thật từ registry làm fixture | R-10, R-11 |
| T-203 | Installer `remotes` | Test | R-11 |
| T-204 | Installer `oci` | Test dựng lệnh; chạy thật nếu CI có Docker, nếu không ghi "chưa chạy thật" | R-11 |
| T-205 | Installer `mcpb` + form `user_config` | Test với một `.mcpb` mẫu từ repo `modelcontextprotocol/mcpb` | R-11, R-13 |
| T-206 | Bí mật DPAPI | Test mã hoá/giải mã; agent không đọc được giá trị | R-13 |
| T-207 | Adapter Claude Code (chuyển từ `src/Toolbox/Core/AgentClients/ClaudeCodeClient.cs`) | Test với `~/.claude.json` mẫu; chạy thật trên máy người dùng | R-20 |
| T-208 | Adapter Codex (chuyển từ `CodexClient.cs`) | Như trên | R-20 |
| T-209 | Adapter Cursor, VS Code, Claude Desktop | Test với file mẫu thật thu ở T-007 | R-20 |
| T-210 | Phạm vi dự án + phát hiện lệch | Test | R-21, R-22 |
| T-211 | `HealthChecker` + phân loại lỗi R-26 | Test mỗi mã lỗi bằng server giả | R-25–R-27 |
| T-212 | Installer skill + hash tương thích `skills-lock.json` v2 | Hash khớp với `npx skills` trên cùng thư mục (test so sánh) | R-14 |
| T-213 | Plugin Claude Code qua CLI | Test với `claude` giả; chạy thật một lần | R-15 |
| T-214 | Lock, cập nhật, gỡ | Test | R-16–R-18 |
| T-215 | CLI `search/show/add/remove/connect/check/status` | J1 làm được bằng CLI, ghi lại phiên chạy làm bằng chứng | R-50 |

### P3. Giao diện (cổng: J1–J3 trên GUI)

| Mã | Việc | Tiêu chí xong | Yêu cầu |
|---|---|---|---|
| T-301 | Khung: thanh tiêu đề, omnibar, ba lăng kính, dải hoạt động | Ảnh headless sáng/tối | §5.1 |
| T-302 | Khám phá + thẻ mở tại chỗ + Cài & Nối | J1 trên GUI ≤ 60 s (bấm tay, ghi thời gian) | §5.2, §5.4 |
| T-303 | Của tôi (nhóm trạng thái, client, bộ) | Ảnh + test ViewModel | §5.2, R-30 |
| T-304 | Omnibar lệnh `>`, `@`, `#` + phím tắt | Test ViewModel; J1–J3 chỉ bằng bàn phím | §5.3 |
| T-305 | Dải hoạt động + bảng log | Ảnh | §5.6 |
| T-306 | Cài đặt (nguồn catalog, client, thư mục dữ liệu) | Ảnh | — |

### P4. Dự án và workflow (cổng: J4, J5)

| Mã | Việc | Tiêu chí xong | Yêu cầu |
|---|---|---|---|
| T-401 | `project.toml`/`lock.json`, tin dự án, "Cài đủ" | Test; J4 bấm tay trên máy thứ hai hoặc thư mục dữ liệu thứ hai | R-31–R-33 |
| T-402 | `StackDetector` (chuyển từ `ToolCatalog`/`Capabilities` v1) + mẫu theo stack | Test với repo mẫu mỗi stack; `mise run build` chạy thật cho .NET, Angular, Go, Rust trên CI | R-44 |
| T-403 | Đọc/ghi tasks `mise.toml` giữ định dạng | Test round-trip với mẫu có chú thích | R-40 |
| T-404 | Sơ đồ workflow sửa được (chuyển `StackGraphLayout`, `StackGraphEditor`) | Ảnh + test | R-41, §5.5 |
| T-405 | `flow.toml` + `FlowRunner` (chờ log, quy tắc, chạy nền, dừng; chuyển từ `StackRunner`, `StackRules`, `DetachedRun`) | Test chuyển từ test v1 tương ứng | R-42, R-43 |
| T-406 | Sinh GitHub Actions gọi `mise run ci` | Workflow mẫu chạy xanh trên một repo thử | R-45 |

### P5. Agent (cổng: J6)

| Mã | Việc | Tiêu chí xong | Yêu cầu |
|---|---|---|---|
| T-501 | Quản trị agent (chuyển `Core/Agents` v1 sang SQLite) | Test chuyển từ v1 | R-52 |
| T-502 | MCP server 8 tool | Claude Code thật chạy `run_task build` trong dự án mẫu; `propose_install` tạo đề xuất, không cài | R-51 |
| T-503 | CLI `run/logs/project` + shim `toolbox` trên PATH | Agent gọi qua terminal được | R-50 |
| T-504 | Skill `toolbox` + cài vào client | Claude Code thật dùng skill để chạy test | R-53 |

### P6. Chuyển đổi và phát hành (cổng: ngang bằng v1)

| Mã | Việc | Tiêu chí xong | Yêu cầu |
|---|---|---|---|
| T-601 | Nhập dữ liệu v1 + báo cáo | Test trên bản sao dữ liệu v1 thật của người dùng (chép, không đọc trực tiếp) | R-60, R-61 |
| T-602 | Kiểm thử chấp nhận J1–J7 bấm tay, ghi thời gian | Bảng kết quả trong `docs/plan-v2.md` §9 | §1 |
| T-603 | Phát hành: `release.yml` thêm job v2, tag `v2.*`; README mới; "Giới hạn đã biết" trung thực | Release có exe + sha256 | — |
| T-604 | Quyết định ngừng v1 (ADR mới) | ADR | — |

### P7. Phiên bản theo nơi (ADR-016, thêm 2026-12-18, §11 "lần 6")

| Mã | Việc | Tiêu chí xong | Yêu cầu |
|---|---|---|---|
| T-701 | Gỡ và kiểm theo nơi (thẻ, CLI `remove`/`check --project`, `remove --all`); đổi sang bản đã có ở nơi khác thì gộp | Test Core, CLI, App | ADR-016 D2 |
| T-702 | Khoảng bản trong `project.toml` (`^`, `~`, `latest`) theo node-semver; "Cài đủ" giải theo `/versions`; ghi lại giữ toán tử | Test `VersionSpecTests`, `ProjectTests` | ADR-016 D3 |
| T-703 | CLI `toolbox outdated` (mọi nơi, thoát 1 khi có nơi cũ) | Test CLI + AOT | ADR-016 D5 |
| T-704 | Cập nhật theo phạm vi: CLI `update [--project \| --all] [--latest]`; thẻ "Chỉ {nơi}", "Mọi nơi"; `propose_install` nhận bản | Test CLI, App, MCP | ADR-016 D6 |
| T-705 | Bộ ghim bản: `version = "bundle:<tên>"`, "Cập nhật bộ" | Test Core + ảnh | ADR-016 D8 |
| T-706 | Dọn bản không dùng (Của tôi, CLI `prune`) | Test Core, CLI, App | ADR-016 D9 |
| T-707 | Kiểm/cập nhật skill theo nguồn (lăng kính Dự án) | Test Core, App | ADR-016 D10 |

## 7. Kiểm thử và bằng chứng

- Mỗi adapter client, installer có test với **file mẫu thật** (thu thập ở T-007, lưu `v2/tests/fixtures/`), không với file tự bịa.
- Fixture từ registry là bản ghi API thật, ghi ngày lấy.
- Test giao diện bằng Avalonia.Headless cho ViewModel và ảnh chụp; bấm tay ghi riêng.
- Lệnh kiểm toàn bộ: `pwsh -NoProfile -File v2/scripts/verify.ps1` (tạo ở T-001): build, test, publish AOT, đo kích thước exe.
- Ghi bằng chứng vào cột Bằng chứng ở §9. "Chỉ test tự động" và "đã bấm tay" là hai trạng thái khác nhau.

## 8. Lấy từ đâu

| Phần | Nguồn | Cách dùng |
|---|---|---|
| DTO và API registry | `modelcontextprotocol/registry` `docs/reference/api/openapi.yaml` | Sinh/viết DTO theo đúng spec |
| Định dạng catalog | `server.json` schema (`static.modelcontextprotocol.io/schemas/2025-12-11/server.schema.json`, kiểm phiên bản mới nhất ở T-007) | Lưu nguyên trong `payload_json` |
| Khung app Avalonia + AOT | UniGetUI `src/UniGetUI.Avalonia/*.csproj`, `scripts/publish-nativeaot.ps1` (MIT) | Chép cấu hình publish |
| Gọi CLI plugin của agent | UniGetUI extension Agent Skills (MIT) | Đọc cách gọi `claude plugin`, chuyển sang adapter |
| Bảng đường dẫn skill | `vercel-labs/skills` `docs/agents.md` (MIT) | Chép thành dữ liệu (JSON nhúng), ghi nguồn |
| Hash skill | `vercel-labs/skills` README mục `skills-lock.json` | Cài đặt theo mô tả, test so khớp |
| Mô hình profile | MCPM README, Docker MCP Toolkit | Khái niệm, không chép code |
| MCPB | `modelcontextprotocol/mcpb` `MANIFEST.md` | Đọc `manifest.json`, `user_config` |
| MCP server/client | NuGet `ModelContextProtocol` | Dùng gói |
| Workflow chạy chung | mise tasks (`docs/tasks/task-configuration.md`) | Sinh `mise.toml` |
| Adapter Claude Code, Codex; phát hiện stack; bố cục và sửa đồ thị; runner, quy tắc, chạy nền; quản trị agent; DPAPI | v1 `src/Toolbox/Core/...` | Chuyển sang .NET 10, giữ test tương ứng |
| Omnibar, lăng kính, dải hoạt động | tự viết (Avalonia) | — |

## 9. Bảng trạng thái

| Mã | Trạng thái | Bằng chứng | Ghi chú |
|---|---|---|---|
| ADR-014, plan, research | Xong | các file này | |
| T-001 | Xong | CI `v2` run 49968017510 (windows-latest) xanh; `v2/scripts/verify.ps1` | Artifact exe có trong lần chạy CI |
| T-002 | Xong (đo trên CI) | §11 bảng số đo; `measure.md` trong log CI | Đạt cả ba ngưỡng trên runner Windows Server 2025. **Chưa đo trên máy người dùng** |
| T-003 | Xong | Test `McpTests`; `verify.ps1` kiểm dưới AOT; Claude Code 2.1.351 thật: `claude mcp list` báo Connected và `claude -p` gọi `ping` nhận `pong (toolbox 2.0.0)` | Claude Code thật mới thử trên Linux; trên Windows chỉ có client SDK trong CI |
| T-004 | Xong | Test `HealthIntegrationTests`; `verify.ps1` dưới AOT trên Windows và Linux (`@modelcontextprotocol/server-everything`, 13 tool) | |
| T-005 | Xong | Test `MiseFileTests` (5); `verify.ps1` dưới AOT | Chọn Tomlyn 2.11.2 (BSD-2), xem research §1 |
| T-006 | Xong | Test `DbTests`; `verify.ps1`: FTS5 và hai tiến trình ghi 1000 lần dưới AOT, Windows và Linux | |
| T-007 | Một phần | research §2, §4 | Đã kiểm: action mise, đường dẫn và định dạng của Claude Code (chạy thật). Còn: đường dẫn cấu hình trên **máy Windows thật** của Cursor, VS Code, Claude Desktop, Codex; định dạng chỉ mục skill trên website (chưa có tài liệu) |
| Cổng P0 | Đạt trên CI | T-002 | Ngưỡng D7 đạt; không cần phương án dự phòng. Chờ người dùng đo lại trên máy mình (chạy `Toolbox.exe` với `TOOLBOX_PROBE_OUT`) |
| T-101 | Xong | Test `SchemaTests` (4); `001_init.sql` | Lệch: §11 P1 mục 1 |
| T-102 | Xong | Test `RegistrySyncTests` (3) với fixture trả lời API thật; đồng bộ toàn bộ registry thật (§11 P1) | |
| T-103 | Xong | Test `CatalogSearchTests` (8, có test hiệu năng 10 000 mục); đo trên 95 693 mục thật: 62–103 ms | §11 P1 mục 5 |
| T-104 | Xong | Test `CustomCatalogTests` (7) | |
| T-105 | Xong | Test `SkillSourceTests` (11) với repo git cục bộ; repo thật `anthropics/skills` 20 skill và `vercel-labs/agent-skills` 9 skill, **khớp đúng** `npx skills add <repo> --list` | Quy tắc chép từ mã nguồn `vercel-labs/skills`; lệch §11 P1 mục 3, 6 |
| T-106 | Xong | Test `MarketplaceTests` (10) với file thật đã cắt và file mẫu theo tài liệu; nạp thật `anthropics/claude-plugins-official`: 316/316 plugin | Chỉ đọc để hiển thị, đúng R-05 |
| Kiểm P1 dưới AOT | Xong | `verify.ps1` dòng "T-101…T-106 catalog (AOT)" đạt trên Linux và CI windows-latest run 49972416134 (58 test, 4 bỏ qua là test mạng) | Lệnh `catalog` của `AotProbe` |
| T-201 | Xong | Test `RuntimeProbeTests` (3, PATH giả) | Lệnh cài đề xuất theo registry mise, winget cho Docker Desktop và mise trên Windows (research §6) |
| T-202 | Xong | Test `RunSpecBuilderTests` (12) với 11 `server.json` thật | Chép theo VS Code; lệch §11 P2 mục 1–3 |
| T-203 | Xong | Như T-202 (remotes: URL có biến, header) | |
| T-204 | Xong | Như T-202 (oci: `docker run -i --rm`, `-e`) | Chưa chạy container thật |
| T-205 | Xong | Test `McpbTests` (13, gồm ca chép từ SDK); tải thật một `.mcpb` từ registry, sha256 khớp | Cài `.mcpb` qua CLI chưa có (để giao diện P3), lệch §11 P2 mục 4 |
| T-206 | Xong (chỉ test tự động) | Test `SecretStoreTests`; probe `install` (có DPAPI) đạt dưới NativeAOT trên Windows ở CI run 49993642513 | Ngoài Windows báo lỗi rõ, không lưu dạng rõ |
| T-207 | Một phần | Test `ClientAdapterTests` (đọc `.claude.json` mẫu, CLI giả: gỡ trước rồi `add-json` qua stdin) | Chạy thật bị Claude Code từ chối vì Toolbox chạy trong phiên Claude Code (`docs/evidence/v2-p2-j1-cli.md`). **Cần chạy trên máy người dùng** |
| T-208 | Xong (Linux) | Test `ClientAdapterTests` (6 ca Codex); J1 bằng CLI ghi `~/.codex/config.toml` thật | Chưa chạy `codex` thật để đọc lại (không có Codex CLI trong container) |
| T-209 | Một phần | Test `ClientAdapterTests` (JSON: giữ khoá lạ, sao lưu 20, chú thích, dự án + git exclude); J1 ghi `~/.cursor/mcp.json` | Đường dẫn theo add-mcp, **chưa kiểm trên Windows thật** (T-007) |
| T-210 | Xong | Test `ConnectionsTests` (khớp/lệch/mất, giữ bản nào, gỡ theo phạm vi); J1: sửa tay file Codex → `status` báo "lệch" | |
| T-211 | Xong | Test `HealthClassifyTests` (15) với server giả thật sự chạy (`tests/Toolbox.FakeMcp`) và server HTTP 401 giả | |
| T-212 | Xong | Test `SkillInstallerTests`: hash và `skills-lock.json` khớp từng byte với `npx skills@1.11.0` (chạy thật, `TOOLBOX_LIVE_SKILLS=1`) | |
| T-213 | Xong | Test `ClaudePluginTests` (CLI giả theo JSON thật) + chạy thật `claude plugin install/list/uninstall` với marketplace cục bộ (`TOOLBOX_LIVE_CLAUDE=1`) | Nhánh `--accept-command` chưa chạy thật |
| T-214 | Xong | Test `LifecycleTests` (lock máy + dự án, khác biệt, áp cập nhật, gỡ đúng thứ tự, giữ thư mục bị sửa) | "Cài đủ" từ lock dự án là T-401 |
| T-215 | Xong (Linux) | Test `CliCommandsTests`; `docs/evidence/v2-p2-j1-cli.md`; `verify.ps1` "T-215 CLI status --json (AOT)" | Claude Code xem T-207 |
| Kiểm P2 dưới AOT | Xong | `verify.ps1`: "T-201…T-214 cài, nối, lệch, hash skill (AOT)", "T-215 CLI status --json (AOT)" đạt trên Linux và trên Windows (CI run 49993642513, commit bf4dc2f: 146 test đạt, publish 54.6 MB, mở cửa sổ 121 ms, RAM rảnh 68 MB) | CI lần đầu hỏng 2 test chỉ có trên Windows (tìm `cmd.exe` ghép thêm đuôi PATHEXT; JSON ghi CRLF) — đã sửa ở bf4dc2f |
| Cổng P2 | Đạt một phần | J1 bằng CLI với Codex, Cursor | Còn: J1 với Claude Code ngoài phiên Claude Code, trên máy người dùng |
| T-301 | Xong (chỉ test tự động) | Test `MainWindowTests` (3); ảnh sáng/tối `docs/evidence/v2-p3/` | Hệ thống hình thức §5.7a; token đạt AA (test `Token_dat_tuong_phan_AA`) |
| T-302 | Xong (chỉ test tự động) | Test `FlowTests.J1_chi_bang_ban_phim_tim_cai_noi_hai_client` (headless, Codex + Cursor giả, < 60 s), `Thieu_bien_*`, `Thieu_runtime_*`; ảnh `kham-pha-*` | **Chưa bấm tay J1 ≤ 60 s trên máy có màn hình.** Chỉ MCP cài được từ GUI; skill/plugin chỉ xem (§11 P3) |
| T-303 | Xong (chỉ test tự động) | Test `FlowTests.J2_*`, `J3_*`, `Lech_*`, `Go_*`; `BundlesTests` (3); ảnh `cua-toi-*` | |
| T-304 | Xong (chỉ test tự động) | Test `ViewModelTests` (lệnh `>`/`@`/`#`, tìm mờ bỏ dấu, ↑↓/Space/Esc); J1 trong `FlowTests` chỉ dùng phím | J2, J3 có test nhưng gọi ViewModel, chưa lái hoàn toàn bằng phím. **Chưa bấm tay** |
| T-305 | Xong (chỉ test tự động) | Test `ViewModelTests.Dai_hoat_dong_*`, `Viec_xong_*`; ảnh `nhat-ky-*` | |
| T-306 | Xong (chỉ test tự động) | Ảnh `cai-dat-*` | Thêm nguồn catalog/skill/marketplace gọi lại Core P1 đã có test |
| Kiểm P3 | Xong | `verify.ps1` đạt trên Linux và CI Windows run 50000216904 (commit 6d04f41): 149 + 24 test, publish 56,6 MB, mở cửa sổ 204 ms, **RAM rảnh 106 MB với catalog thật 95 832 mục**; ảnh Windows trong artifact CI | Publish Windows còn cách ngưỡng 60 MB 3,4 MB: theo dõi ở P4 |
| Cổng P3 | Đạt một phần | J1–J3 bằng test headless lái giao diện thật; ngưỡng D7 đạt trên CI Windows | Còn: J1–J3 bấm tay trên máy người dùng |
| T-401 | Xong (chỉ test tự động) | Test `ProjectTests` (9: đọc/sửa `project.toml` giữ chú thích, J4 trên hai thư mục dữ liệu với server remote và npm thật, chỉ nối, bộ không có trên máy, không có trong catalog, khôi phục skill, tin dự án); `FlowTests.J4_may_thu_hai_mo_du_an_tin_roi_cai_du` (hai cửa sổ, hai thư mục dữ liệu); ảnh `docs/evidence/v2-p4/du-an-moi-*.png` | **Chưa bấm tay J4 trên máy thứ hai.** Lệch §11 P4 |
| T-402 | Xong (chỉ test tự động) | CI run 50040400260 xanh (job `stacks`: `mise run build` thật bằng `jdx/mise-action@v5` trên Ubuntu; job `verify` trên Windows). Test `StackDetectorTests` (phát hiện 8 stack + monorepo, phiên bản ghim, bản vàng `mise.toml` trong `v2/tests/stacks/*`, không ghi đè); `mise run build` thật bằng mise 2026.12.10 trên .NET, Go, Rust, Angular, monorepo (công cụ từ PATH); job CI `stacks`; `FlowTests.Du_an_phat_hien_stack_va_tao_mise_toml`; ảnh `docs/evidence/v2-p4/du-an-moi-*.png` | Lệch §11 P4 |
| T-403 | Xong (chỉ test tự động) | Test `MiseFileTests` (10: round-trip giữ chú thích, đọc ba dạng khai task, đổi task nội tuyến sang bảng, sửa `depends`/`sources`/`outputs`/`timeout`/`description` giữ chú thích cuối dòng, thêm task tên `build:web`, xoá task bỏ tham chiếu; `mise tasks ls --json` của mise 2026.12.10 đọc đúng file đã sửa) | Lệch §11 P4. GUI sửa task là T-404 |
| T-404 | Xong (chỉ test tự động) | Test `FlowGraphTests` (7: giải `build:*` và tham số trong `depends`, bố cục giống ca kim cương của v1, báo vòng, nối/bỏ nối từ chối vòng, thêm/lưu/xoá task, task có bước `{ task = … }`); `FlowTests.Workflow_so_do_sua_duoc_va_giu_dinh_dang` (sơ đồ trên giao diện, sửa lệnh/timeout, nối, thêm task, bỏ phụ thuộc, file đổi ngoài Toolbox không bị ghi đè, xoá, Esc); ảnh `docs/evidence/v2-p4/workflow-*.png` | **Chưa bấm tay.** Nút Chạy tất cả / Chạy tới… và dấu "chỉ trong Toolbox" thuộc T-405. Lệch §11 P4 |
| T-405 | Xong (chỉ test tự động) | Test `FlowRunnerTests` (21, chuyển ca từ v1 `StackLogWaitTests`, `StackParallelTests`, `StackPartialRunTests`, `StackOnFailTests`, `StackRulesTests`: đọc/sửa `flow.toml` giữ chú thích, cờ `mise run` đặt trước tên task, chạy tới, vòng, song song, chờ dòng log, hết hạn giữ tiến trình, thoát trước khi thấy, lỗi thì không bật thêm, dừng, quy tắc log/failed/slow/exited với stop/note/agent, prompt coi log là dữ liệu, log ra file); `Mise_that_chay_dich_vu_cho_log_roi_task_sau` với mise 2026.12.10 thật (dịch vụ chờ log, cổng, task sau, dừng không sót tiến trình, mã thoát), thêm vào job CI `stacks`; `FlowTests.Workflow_chay_can_tin_cho_log_dich_vu_roi_dung` (chưa tin thì không chạy, tin từ sơ đồ, chạy tới, trạng thái trên nút, Dừng, sửa `ready_log`, "Lần chạy" ở lăng kính Dự án); ảnh `docs/evidence/v2-p4/workflow-chay-*.png`, `du-an-lan-chay-*.png` | **Chưa bấm tay; chưa chạy mise thật trên Windows.** Chạy nền tách khỏi cửa sổ (v1 `DetachedRun`) làm cùng CLI `run` ở T-503. Lệch §11 P4 |
| T-406 | Xong (bằng chứng CI, xem cột ghi chú) | Test `CiWorkflowTests` (6: mẫu giống hệt `mise generate github-action --task=ci`, dự án ở thư mục con thêm `working_directory`, không ghi đè, từ chối khi thiếu task `ci` hoặc không trong repo git, nhánh từ HEAD/worktree/HEAD tách rời, file mẫu trong repo đúng đầu ra Toolbox); `Mise_that_sinh_dung_mau_nhung` so với mise 2026.12.10 thật, thêm vào job CI `stacks`; `FlowTests.Du_an_phat_hien_stack_va_tao_mise_toml` (nút "Tạo CI GitHub Actions" ở lăng kính Dự án, mở file vừa ghi, ẩn khi đã có); workflow mẫu `.github/workflows/v2-ci-mau.yml` (đầu ra Toolbox cho `v2/tests/stacks/go`) chạy xanh trên GitHub Actions run 50048616196 (mise-action cài go, `mise run ci` chạy `go build` + `go test`); ảnh `docs/evidence/v2-p4/du-an-lan-chay-*.png` | **Chưa bấm tay.** "Repo thử" là thư mục con của repo này, không phải repo riêng. Lệch §11 P4 |
| Cổng P4 | Đạt một phần | J5: `mise.toml` mẫu theo stack chạy `mise run build` thật trên CI (run 50040400260) và workflow do Toolbox sinh chỉ gọi `mise run ci` chạy xanh (run 50048616196); J4 bằng test hai thư mục dữ liệu (`FlowTests.J4_*`). `verify.ps1` và CI `v2` (verify Windows + stacks) xanh ở commit f0ddc28 (run 50048616113) | **Chưa bấm tay** J4 trên máy thứ hai, sơ đồ và chạy workflow trên Windows với mise thật |
| T-501 | Xong (chỉ test tự động) | Test `AgentGovernanceTests` (26, chuyển ca từ v1 `AgentStoreTests` (AgentStore, ProposalStore, ActivityLog), `RunApprovalsTests`, `RunApprovalsAskTests`, cổng chế độ/phạm vi của v1 `McpServer.AgentError`; thêm: tên không phân biệt hoa thường, giữ 100 lệnh "luôn cho", nhật ký giữ 5000 dòng, gỡ agent giữ đề xuất, migration 004); `FlowTests.Agent_quan_ly_o_cai_dat_va_duyet_de_xuat_o_cua_toi` (thêm/đổi chế độ/quên/gỡ agent ở Cài đặt, duyệt một lần/luôn/từ chối ở Của tôi, duyệt cài chỉ mở Khám phá); `verify.ps1` "T-501 quản trị agent, duyệt chạy (AOT)"; ảnh `docs/evidence/v2-p5/` | **Chưa bấm tay.** Chưa có agent thật gọi vào (MCP là T-502, CLI là T-503). Lệch §11 P5 |
| T-502 | Xong (Linux) | **Claude Code thật** (2.1.351, `claude -p --mcp-config`) gọi `run_task build` trên dự án mẫu Go: lần 1 bị giữ chờ duyệt, duyệt một lần rồi chạy xong `go build` (mã 0); `search` + `propose_install` tạo đề xuất, `installed` vẫn rỗng — `docs/evidence/v2-p5/claude-code-mcp.md`. Test `McpAgentToolsTests` (6: đủ 8 tool không có tool cài, hỏi→duyệt→chạy→logs, luôn cho chỉ áp đúng lệnh, task lỗi trả mã thoát và stderr, dịch vụ chờ log có cổng rồi `stop`, không dừng được lần chạy của người khác, cấm/khác phạm vi/chưa đăng ký/thiếu `--agent`, đề xuất cài gộp trùng; `Mcp_that_run_task_bang_mise_that` với mise thật, thêm vào job `stacks`); `FlowTests` chip "Chờ duyệt"; `verify.ps1` "T-502 MCP server 8 tool…" và "T-502 gọi tool MCP có tham số (AOT)" | **Chưa chạy trên Windows; chưa bấm tay.** Lệch §11 P5 |
| T-503 | Xong (Linux) | **Claude Code thật** (2.1.351, công cụ `Bash(toolbox:*)`) gọi `toolbox project` rồi `toolbox run build --agent claude-code` qua shim trên PATH trỏ tới bản NativeAOT: lần 1 mã 4 "Chờ duyệt", duyệt rồi chạy `go build` mã 0 — `docs/evidence/v2-p5/claude-code-cli.md`. Test `CliAgentCommandsTests` (7, tiến trình `Toolbox.dll` thật: agent chưa tin/chờ duyệt/duyệt một lần/log/project, người dùng không `--agent` vẫn cần tin, task lỗi mã 1, task lạ, dịch vụ dừng khi lệnh thoát, `--wait` hết giờ mã 124 không sót tiến trình, `add/remove/connect/project init/sync` từ chối `--agent`, `propose` tạo đề xuất, `project init` theo stack không ghi đè, `sync` cần tin; nội dung shim Windows/Unix, PATH thêm/bỏ không trùng, shim chạy được và không ghi đè file lạ); `FlowTests.Cai_lenh_toolbox_o_cai_dat`; `verify.ps1` "T-503 shim toolbox gọi exe (AOT)" và "T-503 CLI project/run/agent không cài (AOT)"; ảnh `docs/evidence/v2-p5/cai-dat-lenh-toolbox-*.png` | **Chưa chạy trên Windows** (`toolbox.cmd`, `AttachConsole`, PATH ở `HKCU`); **chưa bấm tay.** Chạy nền tách khỏi cửa sổ chưa làm (§10). Lệch §11 P5 |
| T-504 | Xong (Linux, Claude Code) | **Claude Code thật** (2.1.351) được nhờ "Chạy test của dự án này" (không nhắc Toolbox), tự mở skill `toolbox` do Toolbox ghi vào `.claude/skills/toolbox` của dự án, gọi `toolbox project` rồi `toolbox run test --agent claude-code`: lần 1 chờ duyệt (mã 4, báo người dùng đúng chỗ duyệt), lần 2 `go test ./...` mã 0 — `docs/evidence/v2-p5/claude-code-skill.md`. Test `ToolboxSkillTests` (4: frontmatter đọc được, mọi lệnh có `--agent`, phạm vi dự án/toàn máy theo agent, không chép thêm `.agents/skills` cho Claude Code, không ghi `skills-lock.json`, `.git/info/exclude`, agent khác cùng dự án, không ghi đè/xoá skill lạ, Claude Desktop không có thư mục skill); `FlowTests.Cai_skill_toolbox_cho_agent_o_cai_dat`; `verify.ps1` "T-504 skill toolbox cho agent (AOT)"; ảnh `cai-dat-*.png` | **Chưa thử Codex, Cursor, VS Code thật đọc skill; chưa chạy trên Windows; chưa bấm tay.** Nối MCP vào client vẫn chép lệnh tay. Lệch §11 P5 |
| Cổng P5 | Đạt một phần | J6 với **Claude Code thật** trên Linux: agent chế độ tự chạy, nhờ "chạy build, test và smoke … và lo luôn MCP server trình duyệt": tự dùng skill, chạy ba task qua `toolbox run` (đều `succeeded`), phần cài chỉ thành đề xuất `pending`, `installed` = 0, repo không bị đổi ngoài file do chính `go build` sinh — `docs/evidence/v2-p5/j6-claude-code.md`. Cùng với bằng chứng MCP (T-502), CLI (T-503), skill (T-504). `verify.ps1` đạt trên container | **Chưa chạy trên Windows, chưa thử Codex/Cursor/VS Code thật, chưa bấm tay** |
| T-601 | Xong (chỉ test tự động; chưa chạy trên dữ liệu v1 thật) | Test `V1ImportTests` (11: không sửa v1 và chỉ đọc bản chép, tool thành nguồn catalog `v1` nhập lại không nhân đôi, workspace thành dự án chưa tin, thư mục mất bỏ qua, workflow lô và đồ thị thành `mise.toml` + `flow.toml` với `depends`/`dir`/`timeout`/`ready_log`/quy tắc, bước không dựng được kèm lý do, không ghi đè `mise.toml` có sẵn, agent `none` → `deny` không nới phạm vi, báo cáo không lộ bản mã biến, JSON hỏng); `FlowTests.Nhap_du_lieu_v1_o_cai_dat`; `verify.ps1` "T-601 nhập dữ liệu v1 (AOT)"; chạy thật workflow vừa nhập bằng `toolbox run` + mise 2026.12.10: `dir` con, chờ dòng log rồi mới chạy bước sau — `docs/evidence/v2-p6/import-v1.md`; ảnh `cai-dat-nhap-v1-*` | Dữ liệu v1 trong test là JSON tự dựng theo khoá `[DataMember]` của v1, **chưa thử trên bản chép dữ liệu v1 thật** (tiêu chí của T-601 cần máy người dùng). Phạm vi chuyển và phần không chuyển: §11 P6 |
| T-602 | Chưa làm | Bảng kiểm để điền: §9a | Cần người dùng bấm tay trên Windows |
| T-603 | Đang làm (chưa phát hành) | Job `v2` trong `.github/workflows/release.yml`: cổng `verify.ps1`, publish win-x64 với số phiên bản từ tag `v2.*`, kiểm `Toolbox.exe --version` đúng tag, zip + sha256, bản thử khi tag có hậu tố; job v1 bỏ qua tag `v2.*`. `toolbox version` in đủ hậu tố (`2.0.0-beta.1`). `v2/README.md` mới có "Giới hạn đã biết"; README gốc trỏ tới. Chạy tay (workflow_dispatch) run 50188833518 ở commit e89d886: cổng verify đạt trên Windows, `Toolbox.exe --version` → `2.0.0-alpha.0`, artifact `Toolbox-v2-dev-win-x64.zip` 24,8 MB + sha256; thư mục publish Windows 58,5 MB (ngưỡng 60 MB) | **Chưa đẩy tag, chưa có Release**: đẩy tag là việc ra ngoài, chờ người dùng đồng ý. Tiêu chí "Release có exe + sha256" chưa đạt |
| T-604 | Chờ người dùng quyết | Bản nháp `docs/architecture/ADR/ADR-015-ngung-toolbox-v1.md` (Proposed) | Agent không tự chấp nhận ADR |
| T-701 | Xong (chỉ test tự động) | `Lifecycle.RemovePlaceAsync`, gộp "song sinh" trong `MoveMcpPlaceAsync`; test `ProjectTests.Hai_du_an_hai_ban…` (gộp khi máy này đổi sang bản web đã có, gỡ khỏi máy này web giữ), `CliCommandsTests.Moi_noi_mot_ban_outdated_update_remove_prune`, `VersionPickerTests.Go_va_cap_nhat_theo_noi_roi_moi_noi`; ảnh `docs/evidence/v2-giao-dien-7/kham-pha-go-theo-noi-*` | Của tôi vẫn gỡ cả dòng (thẻ ở đó là một dòng). **Chưa bấm tay** |
| T-702 | Xong (chỉ test tự động) | `VersionSpec` (Core); `VersionSpecTests` (31 ca theo node-semver), `ProjectTests.Khoang_ban_trong_project_toml…` (lock hợp khoảng thì giữ; máy B không có lock giải `^1.0.0` → 1.4.0, bỏ 2.0.0 và bản thử; lên 2.0.0 ghi `^2.0.0` và thêm lock) | Registry giả. Không nhận `x`, `*`, `-`, `\|\|` |
| T-703 | Xong (chỉ test tự động) | `VersionAdmin.Outdated`; CLI `outdated`; `CliCommandsTests.Moi_noi…`; `verify.ps1` "T-703/T-706 CLI outdated/prune…(AOT)" | Không có bảng cột ở giao diện (lệch ADR-016 D5) |
| T-704 | Xong (chỉ test tự động) | CLI `update`; `VersionAdmin.TargetAsync`/`UpdateEverywhereAsync`; thẻ "Chỉ {nơi}"/"Mọi nơi"; `propose_install version` + CLI `propose --pin`; test `CliCommandsTests.Moi_noi…`, `VersionPickerTests.Go_va_cap_nhat…`, `McpAgentToolsTests` (xin bản, bản không chính xác bị từ chối, nơi đã có đúng bản thì báo); ảnh `kham-pha-cap-nhat-theo-noi-*` | Nút ở thẻ lên bản catalog, không giải khoảng. **Chưa bấm tay** |
| T-705 | Xong (chỉ test tự động) | `ProjectSync` giải `bundle:`; "Cập nhật bộ (N)" ở Của tôi; `ProjectTests.Outdated_cap_nhat_moi_noi_ban_ghim_theo_bo_va_don_kho`; ảnh `cua-toi-don-kho-*` | **Chưa bấm tay** |
| T-706 | Xong (chỉ test tự động) | `VersionAdmin.Unused`/`PruneAsync`; nút "Dọn bản không dùng (N)"; CLI `prune`; test Core, CLI, `VersionPickerTests.Cua_toi_don_ban_khong_dung…`; ảnh `cua-toi-don-kho-*` | Chỉ xét dự án máy này biết. **Chưa bấm tay** |
| T-707 | Xong (chỉ test tự động) | `ProjectSync.CheckSkillsAsync`/`UpdateSkillAsync`; nút "Kiểm cập nhật skill"; `ProjectTests.Kiem_va_cap_nhat_skill_theo_nguon…` (nguồn cục bộ: mới nhất → có bản mới → cập nhật → sửa tay thì không ghi đè), `VersionPickerTests.Du_an_kiem_va_cap_nhat_skill…`; ảnh `du-an-kiem-skill-*` | So hash, không theo commit; nguồn GitHub (clone nông) chưa thử với repo thật trong test. **Chưa bấm tay** |

Khi bắt đầu một giai đoạn, tách dòng gộp thành từng việc.

### 9a. Bảng kiểm T-602 (người dùng bấm tay trên Windows, điền cột Thời gian và Kết quả)

Dùng bản phát hành `v2.*` hoặc artifact `toolbox-v2-release` của CI; đặt `TOOLBOX2_DATA` sang thư mục tạm nếu không muốn đụng dữ liệu thật.

| Mã | Làm gì | Đích (§1) | Thời gian | Kết quả |
|---|---|---|---|---|
| J1 | Khám phá → tìm một MCP server (ví dụ `filesystem`) → Cài & Nối vào Claude Code → mở Claude Code, gọi được tool | ≤ 60 s, ≤ 3 thao tác, không mở file cấu hình | | |
| J2 | Của tôi → áp cùng bộ cho dự án thứ hai, thêm Codex | ≤ 3 thao tác | | |
| J3 | Cài một server thiếu biến (ví dụ cần API key), xem thẻ báo lỗi, bấm nút sửa | Lỗi nói nguyên nhân + một nút sửa | | |
| J4 | Clone một repo có `.toolbox/project.toml` sang thư mục mới → Tin → "Cài đủ cho dự án này" | Một nút | | |
| J5 | Dự án → tạo `mise.toml` theo stack → chạy build/test → sinh GitHub Actions, đẩy lên, CI xanh | Một file; CI chỉ `mise run ci` | | |
| J6 | Thêm agent Claude Code (chế độ hỏi), cài skill toolbox, nhờ agent "chạy test"; duyệt; nhờ agent cài thêm một server | Chạy task qua CLI/MCP; cài mới thành đề xuất | | |
| J7 | Cài đặt › Nhập từ Toolbox v1 với **bản chép** `%APPDATA%\Toolbox` → đọc `report.md` → chạy một workflow đã nhập | Thư viện, workspace, workflow, agent được nhập; báo rõ phần không chuyển | | |

## 10. Đề xuất chờ duyệt

(Ý tưởng ngoài spec ghi ở đây, không code.)

- **Phiên bản theo nơi dùng, kiểu pnpm** (người dùng hỏi 2026-12-18): kho nhiều bản, mỗi nơi (máy này, từng dự án) một bản, "Cài đủ" đúng bản lock, kiểm/đổi/cập nhật bản theo nơi dùng, bộ làm catalog, dọn bản không dùng. Bản nháp `docs/architecture/ADR/ADR-016-phien-ban-theo-noi-dung.md` (Proposed), chờ người dùng quyết. Phát hiện khi soạn: R-17 mới có ở Core, giao diện và CLI chưa kiểm/hiện/áp cập nhật (T-214 ghi Xong theo test Core; trạng thái "Có cập nhật" của §5.4 chưa có). Cập nhật 2026-12-18 lần 4 (§11): giao diện đã kiểm/hiện/áp cập nhật và "Cài đủ" đúng bản lock (bước 1–2); CLI `outdated`/`update` và các bước 3–6 vẫn chờ quyết định.
- **Chạy nền tách khỏi cửa sổ** (v1 `DetachedRun`, `--run-stack`): lần chạy sống tiếp khi đóng giao diện/terminal, dừng từ tiến trình khác qua file dừng. Hoãn từ T-405/T-503 (§11 P5).

## 11. Nhật ký lệch plan và số đo

### 2026-12-17, P0

**Số đo T-002** (`verify.ps1`, bản publish NativeAOT, lần đo nóng trung bình):

| Môi trường | Thư mục publish | Riêng exe | Mở cửa sổ | RAM rảnh (working set) | MCP tự kiểm | Server npm thật |
|---|---|---|---|---|---|---|
| CI windows-latest (Windows Server 2025, 10.0.26100), win-x64 | 48,9 MB | 29 MB | 152 ms | 66 MB | 52 ms | 1310 ms |
| Container Ubuntu 24.04 + Xvfb (render phần mềm), linux-x64 | 43,4 MB | 28,7 MB | 116 ms | 134 MB | 43 ms | 916 ms |

Ngưỡng ADR-014 D7: ≤ 60 MB, ≤ 1000 ms, ≤ 150 MB. Runner CI là máy ảo không phải máy người dùng; plan yêu cầu đo trên máy người dùng nên số này chưa phải số cuối.

**Lệch plan đã chấp nhận:**

1. **"Một file" thành "một thư mục".** NativeAOT không gộp được thư viện native của Avalonia/SQLite: bản publish Windows là `Toolbox.exe` + `av_libglesv2.dll`, `e_sqlite3.dll`, `libHarfBuzzSharp.dll`, `libSkiaSharp.dll` (UniGetUI cũng phát hành như vậy). Ngưỡng 60 MB áp cho cả thư mục (không tính `.pdb`).
2. **Thêm project `tests/Toolbox.AotProbe`** (không có trong §4.1): exe nhỏ chạy SQLite/Tomlyn dưới AOT và làm tiến trình ghi thứ hai cho test đồng thời. Chỉ dùng cho kiểm thử, không phát hành.
3. **Thêm công cụ đo khởi động** trong app (`StartupProbe`, chỉ bật khi có biến `TOOLBOX_PROBE_OUT`). Là công cụ đo của T-002, không phải tính năng.
4. **`Toolbox.Cli` là thư viện**, `Toolbox.App` (exe duy nhất) gọi vào khi có tham số, đúng ý "một exe" của §4.1. Hệ quả **chưa kiểm**: `Toolbox.exe` là ứng dụng GUI (WinExe) nên khi gõ `Toolbox check …` trực tiếp trong cmd/PowerShell có thể không thấy chữ in ra; khi bị client MCP hoặc script chuyển hướng stdout thì chạy đúng (CI đã kiểm). Cách giải (exe CLI nhỏ đi kèm như UniGetUI, hoặc gắn console) quyết ở T-503.
5. **Phiên bản gói khác research**: Avalonia 12.2.2 (UniGetUI dùng 12.0.4); `Microsoft.Data.Sqlite` và `Microsoft.Extensions.Hosting` dùng 10.0.16 (bản 11.x nhắm .NET 11); xunit.v3 3.2.2 vì `Avalonia.Headless.XUnit` 12.2.2 đòi `xunit.v3.extensibility.core` < 4.
6. **Đặt `AVALONIA_TELEMETRY_OPTOUT=1`** trong `verify.ps1` và CI: lúc build, gói Avalonia gửi telemetry về máy chủ của Avalonia (thấy trong log proxy). Không liên quan tới app khi chạy, nhưng tắt cho đúng R-73.

### 2026-12-17, P1

**Số đo thật** (container Linux, mạng qua proxy; test `RegistryLiveTests`, bật bằng `TOOLBOX_LIVE_REGISTRY=1`, không chạy trong CI):

| Việc | Kết quả |
|---|---|
| Đồng bộ toàn bộ MCP Registry chính thức (`version=latest`, `limit=100`) | 957 trang, 95 693 mục, 60–63 s |
| Đồng bộ tăng dần ngay sau đó (`updated_since`) | 1 trang, 15–23 mục cập nhật, 0 xoá, ≤ 0,1 s |
| Tìm `github` trên 95 693 mục (FTS5, bm25, lấy 50) | 62–103 ms |
| Repo skill thật | `anthropics/skills` 20, `vercel-labs/agent-skills` 9 (bằng CLI chính thức) |
| Marketplace thật `anthropics/claude-plugins-official` | 316 plugin, bỏ 0 |

**Lệch plan đã chấp nhận:**

1. **Schema khác §4.2 một chút**: thêm cột `status` (`active`/`deprecated`) cho `catalog_item` để giữ trạng thái từ `_meta` của registry; thêm cột `name` cho `installed`. `packages`/`remotes` của `server.json` để nguyên JSON trong payload tới T-202 (khi dựng lệnh chạy mới cần kiểu).
2. **`CustomCatalog` nhận ba dạng JSON**: trang `ServerList` của registry, mảng `server.json`/`ServerResponse`, hoặc một `server.json`. R-03 chỉ nói "cùng định dạng `server.json`"; ba dạng đều là định dạng của registry, không thêm trường mới.
3. **Đọc frontmatter SKILL.md bằng bộ đọc YAML tối giản tự viết** (`SkillFrontmatter`): chỉ khoá cấp 1, chuỗi nháy, khối `|`/`>`, `metadata.internal`. Không thêm thư viện YAML vì chỉ cần `name`, `description`. Quy tắc tìm skill chép từ `src/skills/discovery.ts` và `plugin-manifest.ts` của `vercel-labs/skills` (MIT), không theo đoạn tóm tắt trong tài liệu: gốc có SKILL.md thì chỉ trả skill đó; con trực tiếp của gốc quét 1 cấp (vì vậy thấy `template/SKILL.md`); thư mục chứa quét 3 cấp; đọc đường dẫn skill trong manifest plugin.
4. **Số mục registry thật ~95,7k**, gấp ~10 lần giả định 10 000 của R-02. Tìm vẫn ~60–100 ms trên container; ngưỡng 100 ms của R-02 vẫn đo bằng test 10 000 mục. Đo lại trên máy người dùng khi có giao diện tìm (T-301).
5. **R-02 nói tìm theo cả tag** nhưng `server.json` không có tag; FTS5 hiện chỉ có `name`, `title`, `description`. Tag/category của plugin chỉ nằm trong payload. Thêm cột tag vào FTS khi giao diện cần (T-301), qua migration mới.
6. **Chưa làm** so với CLI `skills`: `skills.sh.json` (thư mục skill tuỳ chỉnh), nhóm skill theo plugin, chế độ `--full-depth`. Cả hai repo mẫu đều không cần.
7. **Marketplace nạp được từ thư mục, file, URL `.json`, hoặc repo git** (clone nông). Claude Code còn nhận viết tắt `owner/repo`; chưa làm.
8. **Test thật (mạng) tách riêng**, bật bằng `TOOLBOX_LIVE_REGISTRY=1`, ghi số vào file `TOOLBOX_LIVE_OUT`. CI không chạy để không phụ thuộc mạng bên ngoài; fixture lấy từ trả lời thật.

### 2026-12-17, P2

- **Người dùng yêu cầu** giao diện tham khảo StellarHub "nếu làm tốt hơn thì tốt". Ghi nguyên tắc ở research §7. Repo là GPLv3 nên chỉ lấy nguyên tắc thiết kế, không chép mã/tài sản. Áp dụng khi bắt đầu P3: cập nhật §5 trước khi làm T-301 (dock dưới thay thanh lăng kính nếu hợp; token màu/chữ/bo góc; component trạng thái rỗng; làn toast; chế độ sáng/tối đạt AA).

**Số đo thật** (container Linux): đồng bộ registry đầy đủ 95 791 mục 70 s; `add` (cài + nối 2 client + kiểm Brave Search qua npx) 4,9 s; kiểm lại 1,4 s; gate `verify.ps1` đạt (publish 49,2 MB, mở cửa sổ 126 ms, RAM rảnh 135 MB).

**Lệch plan đã chấp nhận:**

1. **`runtimeHint` không quyết định lệnh** (như VS Code): lệnh lấy theo `registryType`; nếu `runtimeHint` khác thì thêm ghi chú. R-10 liệt kê `runtimeHint` là trường đọc; Toolbox đọc nhưng không dùng để đoán lệnh.
2. **Gói chạy HTTP cục bộ** (`packages[].transport` là `streamable-http`/`sse`, 378+ mục npm) và `cargo` hiển thị "chưa hỗ trợ cài". Header `Authorization` của remote không bị bỏ (VS Code bỏ cho GitHub Copilot vì tự đăng nhập).
3. **Ô nhập trùng id gộp lại** (giữ cái đầu), thêm cờ `IsRequired`; biến của remote trùng nhau mà khác nghĩa thì báo lỗi.
4. **MCPB**: thêm so với SDK: `server.type = "binary"` có lệnh tương đối thì nối vào thư mục gói, thêm `.exe` trên Windows (theo MANIFEST.md). CLI `add` chưa cài `.mcpb` (cần form `user_config`, để P3).
5. **Bí mật DPAPI chỉ có trên Windows** (ADR-014 nhắm Windows). Nơi khác `SecretStore` báo lỗi; CLI vẫn ghi bí mật vào client nhưng không lưu, báo rõ.
6. **Thư mục dữ liệu v2** `%APPDATA%\Toolbox2`, biến `TOOLBOX2_DATA` (tách khỏi v1 `TOOLBOX_DATA`).
7. **Claude Code phạm vi dự án ghi `--scope local`** (riêng máy, trong `.claude.json`), không phải `.mcp.json` (research §2): `.mcp.json` commit được mà mục có thể chứa bí mật. Ghi qua `claude mcp add-json … -` (JSON qua stdin) để bí mật không nằm trên dòng lệnh. Trong một phiên Claude Code, Claude Code từ chối stdin; Toolbox báo kèm bước tự làm, **không** lách bằng cách đưa JSON lên dòng lệnh hay xoá biến môi trường của phiên.
8. **Tên server trong client** suy từ tên registry: phần sau dấu `/` cuối, ký tự ngoài `[A-Za-z0-9_-]` thành `-` (quy tắc chặt nhất: Claude Code). Hai server khác nhà cùng phần đuôi sẽ trùng tên; chưa xử lý (chưa gặp trong J1).
9. **Codex**: không ghi khoá `type` (add-mcp có ghi, mã Codex không có trường này); SSE không hỗ trợ (Codex không có). Server khai báo dạng bảng nội tuyến/khoá chấm thì đọc được nhưng không sửa, báo người dùng sửa tay. Phạm vi dự án `.codex/config.toml` (chỉ có hiệu lực khi người dùng tin dự án trong Codex) và thêm vào `.git/info/exclude`.
10. **File JSON của client được ghi lại có thụt lề chuẩn** (giữ khoá, mất định dạng riêng); file có chú thích thì không ghi (như v1).
11. **Dấu vân tay lệch lấy từ bản đọc lại** sau khi ghi, không phải bản định ghi: Cursor không lưu `type` nên SSE đọc lại là HTTP; lấy bản đọc lại thì không báo lệch giả.
12. **Skill**: cài kiểu chép (`--copy` của `skills`), không dùng symlink (Windows cần quyền). Phạm vi dự án luôn chép thêm vào `.agents/skills` và ghi `skills-lock.json` như `npx skills`. Lock bản 1 thì không ghi, bảo chạy `npx skills` để nâng cấp.
13. **Plugin**: Toolbox không bao giờ truyền `-y`; lệnh do marketplace khai báo phải người xác nhận rồi mới chạy lại với `--accept-command <sha256>` (R-15).
14. **Lock dự án `.toolbox/lock.json`** có `installedAt` (R-16 yêu cầu "thời điểm") dù `skills-lock.json` cố ý bỏ thời điểm để dễ gộp nhánh. Giữ theo R-16; xem lại ở T-401 nếu gây xung đột merge.
15. **CLI nhận bí mật chỉ qua biến môi trường cùng tên hoặc nhập ẩn**, từ chối `--set` cho biến bí mật (lộ trong lịch sử shell). Lệnh in ra là bản mẫu, env/header chỉ hiện tên.
16. **`tests/Toolbox.FakeMcp`**: project mới, MCP server giả nhiều kiểu hỏng cho T-211; không ship.

### 2026-12-17, P3

- **Bắt đầu P3 khi cổng P2 mới "Đạt một phần".** Phần thiếu (J1 với Claude Code ngoài phiên Claude Code) chỉ làm được trên máy người dùng, không làm được trong container. Người dùng yêu cầu làm tiếp ("hoàn thành"). P3 không phụ thuộc phần thiếu đó: GUI gọi cùng adapter Claude Code đã có test với CLI giả. Cổng P2 vẫn để "Đạt một phần" cho tới khi người dùng chạy J1.
- **§5 thêm §5.7a** (hệ thống hình thức học từ StellarHub, theo yêu cầu người dùng, research §7). Không đổi bố cục §5.1 trừ bỏ emoji trong omnibar.
- **Tách luồng "Cài & Nối" khỏi CLI** sang `Toolbox.Core` (`Install/McpSetup.cs`) để GUI và CLI dùng chung, không viết lại logic. Không thêm tính năng.
- **Tiêu chí "bấm tay" của T-302, T-304** (J1 ≤ 60 s trên GUI, J1–J3 chỉ bằng bàn phím) không làm được trong container không có màn hình. Làm bằng test headless lái giao diện thật (bấm, gõ phím) và ghi "chỉ test tự động"; phần bấm tay chờ người dùng.
- **Chuỗi giao diện chưa nằm trong file tài nguyên** (lệch R-72 "chuỗi tách ra file tài nguyên"): chuỗi tiếng Việt viết thẳng trong XAML/ViewModel. Tách ra trước cổng P6; P3 ưu tiên luồng chạy được.
- **Cài skill/plugin từ GUI chưa có**: thẻ skill/plugin ở Khám phá chỉ có "Xem nguồn"; áp bộ có mục không phải MCP thì báo "chưa hỗ trợ". Cài skill/plugin vẫn qua CLI (T-212, T-213). Không thêm ở P3 vì §5.4 chỉ mô tả luồng MCP; đưa vào §10 nếu người dùng cần.
- **Nhận quản lý (adopt) giữ nguyên `args`** của mục chưa quản lý: env/header được thay bằng `${input:…}` và giá trị vào kho bí mật, nhưng bí mật nằm trong `args` (ví dụ `--token=…`) vẫn vào lock. Giới hạn đã biết.
- **Lăng kính Dự án ở P3 chỉ có chọn dự án và các mục đã nối/khoá cho dự án**; `project.toml`, "Cài đủ", workflow là P4.
- **Migration `003_catalog_updated_idx.sql`**: chỉ mục `updated_at` cho danh sách "Mới cập nhật" (tránh quét + sắp xếp 95k dòng mỗi lần mở). Không đổi RAM đo được.
- **Biểu tượng ⚙ ▾ ✓ ✗ ● thay bằng Path tự vẽ hoặc chữ** ("Xong ·", "Lỗi ·"): Inter không có các ký tự đó nên Skia nạp font dự phòng của hệ thống, mỗi máy một kiểu.
- **RAM rảnh và cách đo.** Sau P3, `verify.ps1` trên container Linux đo 190–204 MB (P0: 134 MB, P2: 135 MB), vượt 150 MB. Phân tích `/proc/<pid>/smaps` khi app rảnh với catalog 95k mục: ~61 MB vùng nhớ ẩn danh (heap .NET + bề mặt Skia), **46 MB `libLLVM` + 9 MB `libgallium`** (Mesa llvmpipe: Xvfb render bằng phần mềm, máy thật dùng GPU), 29 MB exe, 11 MB font CJK dự phòng (do ký tự trong mô tả catalog). Đã thử: làm chi tiết thẻ lười (chỉ dựng khi mở) và ảo hoá danh sách Khám phá (232 → 191 MB); chỉ mục SQLite, các biến GC (`gcConcurrent`, `GCConserveMemory`, `GCgen0size`) không đổi gì. Quyết định: (1) `verify.ps1` đo trên thư mục dữ liệu riêng `artifacts/<rid>/gui-data` có catalog đầy đủ đồng bộ bằng CLI trước khi đo (trước đây đo trên thư mục mặc định của máy chạy, nên phụ thuộc máy, và catalog trống thì đo lúc đang đồng bộ); (2) ngưỡng 150 MB chỉ áp trên Windows, đúng tiêu chí T-002 ("RAM rảnh trên Windows"); trên Linux số ghi "tham khảo". Kết quả CI Windows (run 50000216904): 106 MB với catalog đầy đủ, đạt; publish 56,6 MB, mở 204 ms.

### 2026-12-17, P4

- **T-402 "bộ công cụ agent đề xuất" theo stack** chưa có danh sách cố định: chưa có nguồn nào nói server nào hợp stack nào, và §0.3 cấm đoán tên server. Thay bằng nút "Tìm công cụ cho <stack>" mở Khám phá với từ khoá của stack. Danh sách đề xuất cụ thể đưa vào §10 khi có nguồn.
- **Task `smoke` theo quy ước "test có tên/nhãn Smoke"** (`Category=Smoke`, `*Smoke*`, `-run Smoke`, `*.smoke.spec.ts`), vì không có quy ước chung giữa các hệ. File sinh ra ghi rõ để người dùng sửa.
- **Repo mẫu Spring Boot, Android, MAUI chỉ kiểm phát hiện và mẫu**, không build trên CI (tiêu chí T-402 chỉ yêu cầu .NET, Angular, Go, Rust). Android SDK và workload MAUI không do mise cài; file sinh ra ghi chú điều đó.
- **Đã có `mise.toml` thì không ghi đè**; thêm task vào file có sẵn là T-403.

- **Tin dự án chặn cả "Cài đủ"**, không chỉ chạy task (R-33 chỉ nói task): cài MCP server từ file của repo là chạy lệnh trên máy (`npx`, `uvx`, `docker`), nên dự án chưa tin thì chỉ liệt kê. Tin theo đường dẫn thư mục (khái niệm Workspace Trust của VS Code, research §8).
- **Giá trị không bí mật cũng không nằm trong repo.** §4.4 chỉ cho `env` là tên biến; nên ở máy thứ hai, biến bắt buộc (kể cả `api_host` không bí mật) phải có ở biến môi trường cùng tên hoặc nhập ở thẻ ("Cần nhập giá trị", nút "Mở thẻ để nhập"). Không thêm chỗ lưu giá trị trong repo vì không có trong spec; ghi vào §10 nếu người dùng muốn.
- **Phiên bản**: catalog chỉ giữ bản mới nhất của mỗi server, nên "Cài đủ" cài bản catalog và ghi rõ khi khác bản trong lock ("Dự án ghi bản X, catalog có Y"). Chưa ghim đúng bản cũ.
- **"Cài đủ" không ghi lại file của repo** (`project.toml`, `lock.json`): máy thứ hai không tạo diff. Chỉ máy cài/áp bộ/gỡ mới ghi. Áp bộ cho dự án ghi tên bộ vào `bundles` (không ghi từng `[[mcp]]`); máy không có bộ đó vẫn cài được nhờ lock.
- **Skill của dự án** lấy từ `skills-lock.json` (định dạng của `npx skills`), vì thư mục skill dự án thường đã commit cùng repo. Thiếu thì khôi phục từ nguồn `github`/`local`; bị sửa tay thì báo, không ghi đè. `[[skill]]` của `project.toml` chưa có trong `skills-lock.json` thì gợi ý lệnh `npx skills add … --skill …` (research §8), Toolbox chưa cài skill từ GUI (§11 P3).
- **T-405: mỗi task một tiến trình `mise run --skip-deps <task>`, Toolbox giữ thứ tự** theo đồ thị `depends` (không gọi `mise run ci` một lần): chỉ thế mới chờ được dòng log báo sẵn sàng của dịch vụ không bao giờ thoát (mise không có khái niệm này). Kết quả cuối giống `mise run` (cùng lệnh, cùng `dir`, `env`, `tools` của mise); khác: song song không giới hạn `--jobs`, không dùng cache `sources`/`outputs` giữa các task trong cùng lần chạy theo cách mise tự xếp. "Chạy trên CI" vẫn là `mise run ci` (T-406).
- **T-405: tin dự án ở Toolbox thì báo mise tin `mise.toml` của đúng thư mục đó** qua biến `MISE_TRUSTED_CONFIG_PATHS` chỉ cho tiến trình Toolbox bật; không gọi `mise trust` (không đổi danh sách tin chung của mise trên máy). Chưa tin thì không chạy (R-33), sửa sơ đồ thì được.
- **T-405: `flow.toml` chỉ có `ready_log`, `ready_timeout` (mặc định 120 giây như v1) và `[[task.<tên>.rule]]` với `on` = failed/slow/log/exited, `do` = stop/note/agent** (đúng R-42). Không chuyển các phần v1 ngoài spec: chờ cổng, xuất biến (`exports`), thử lại, preset, `onFail`, quy tắc `run`/`stopdeps`. Sửa `ready_log` ở bảng sửa; quy tắc sửa trong file (nút "Mở flow.toml" tạo file mẫu có chú thích nếu chưa có).
- **T-405: "nhờ agent" gọi `claude -p` (prompt qua stdin, như v1 `AgentRunner` mặc định)** nếu có `claude` trên PATH; không có thì ghi chú nói rõ. Chưa có chỗ đặt lệnh agent khác (v1 có ở Cài đặt): ghi §10 nếu cần.
- **T-405: "chạy nền" là chạy ngoài luồng giao diện, còn khi đổi lăng kính/đóng sơ đồ** (chip ở dải hoạt động, Dừng ở sơ đồ hoặc Huỷ ở chip); đóng ứng dụng thì dừng mọi tác vụ đã bật. Chạy tiếp sau khi đóng cửa sổ (v1 `DetachedRun`, `--run-stack`) cần một tiến trình riêng: làm cùng CLI `toolbox run` ở T-503. Lần chạy dở khi ứng dụng tắt được ghi "bị ngắt", không tự chạy lại (v1 ADR-013 tự chạy lại khi đăng nhập là tính năng riêng, không có trong spec v2).
- **T-406: Toolbox nhúng đúng mẫu của `mise generate github-action --task=ci`, không gọi mise để sinh**: chạy được khi máy chưa có mise; test sống so mẫu nhúng với mise thật để biết khi mise đổi mẫu. Khác mise: **không bao giờ ghi đè** (`--write` của mise thay file có sẵn); từ chối khi `mise.toml` chưa có task `ci`; dự án nằm trong thư mục con của repo git thì file ghi ở gốc repo và thêm `working_directory` (mise-action) + `working-directory` (bước chạy). Chỉ sinh runner `ubuntu-latest` như mise: dự án MAUI cần runner Windows/macOS thì người dùng sửa `runs-on`.
- **T-406: "repo thử" là `v2/tests/stacks/go` trong chính repo này** (không tạo repo riêng): file `.github/workflows/v2-ci-mau.yml` là đầu ra Toolbox với tên `v2-ci-mau` (mise có `--name`), test giữ file khớp đầu ra. Workflow này chạy theo mọi pull request của repo (như mẫu mise), tốn khoảng một phút.
- **T-405: dừng trên Linux giết cả nhóm tiến trình của task** (đã thấy mise để sót tiến trình con khi bị giết); Windows dùng `Process.Kill(entireProcessTree: true)`, chưa kiểm với mise thật trên Windows.
- **T-404: sơ đồ chưa có nút chạy và dấu "chỉ trong Toolbox"** (§5.5 có): cả hai cần `FlowRunner` và `flow.toml` của T-405, nên thêm ở T-405. Sửa sơ đồ không cần tin dự án (chỉ ghi `mise.toml`, không chạy gì); chạy task thì cần (T-405). Bố cục dùng thứ tự topo của đồ thị `depends` (v1 dùng thứ tự bước trong danh sách), nên task trong vòng phụ thuộc được xếp cuối và viền đỏ. Cạnh vượt nhiều cột đi thẳng theo làn rồi mới uốn ở khe cuối (v1 vẽ đường thẳng). Không kéo thả nút: vị trí do bố cục tính, nối phụ thuộc bằng ô chọn ở bảng sửa (chỉ liệt kê task không tạo vòng). Mise.toml bị đổi ngoài Toolbox từ lúc đọc thì không ghi đè mà tải lại và báo.
- **T-403: task dạng ngắn (`[tasks] a = "…"`) hoặc nội tuyến (`a = { … }`) được đổi sang bảng `[tasks.a]` ở cuối file khi sửa**, vì Tomlyn không chèn khoá vào bảng nội tuyến mà giữ được định dạng. Chú thích trên dòng cũ của task đó mất; phần còn lại của file giữ nguyên. Task dạng file (`mise-tasks/`), task khai bằng khoá chấm ở gốc (`tasks.a.run = …`) và `[task_config]` chỉ đọc qua mise, Toolbox không sửa. Bước `{ task = "x" }` trong `run` được đọc là có bước gọi task (không sửa từ Toolbox); xoá task không đụng các bước đó.

### 2026-12-17, P5

- **T-501: bảng `agent`, `proposal`, `activity` dựng lại bằng migration `004_agents.sql`** (chưa có mã nào ghi ba bảng này từ 001): thêm cột v1 có mà 001 thiếu (`last_seen_at`, `client_name`, `client_version`; đề xuất giữ `agent_name`, `project_id`, `target`, `reason`, trạng thái `used`; nhật ký có `target`, `result`, `project_id`) và bảng `agent_allow_run` (v1 `AllowRuns`, tối đa 100 lệnh mỗi agent).
- **T-501: chỉ chuyển phần v1 còn nghĩa trong v2.** Agent v2 không sửa được gì trực tiếp (R-51: chỉ đề xuất cài và chạy task), nên không chuyển `ActivityUndo`, `ProposalApplier`, `SetupProposals`, đề xuất `update_tool`/`delete_tool` và phạm vi `shared`/`workspace` của v1. Loại đề xuất v2: `install` (cài, R-51) và `run` (chế độ hỏi). `AgentRunner`/`AgentPrompts` đã chuyển phần cần ở T-405 (`LogAnalysis`).
- **T-501: chế độ chạy lạ hoặc thiếu thì coi là "hỏi"** (v1 coi là tự động; schema 001 đã đặt mặc định `ask`). Tên chế độ "cấm" ghi là `deny` (v1 `none`); nhập dữ liệu v1 (T-601) đổi `none` → `deny`.
- **T-501: agent xác định bằng tên** (duy nhất, không phân biệt hoa thường; v1 dùng id 8 ký tự ngẫu nhiên). Cấu hình MCP của client sẽ là `toolbox mcp --agent <tên>` (T-502).
- **T-501: nhật ký giữ 5000 dòng mới nhất** (v1 cắt nửa file khi quá 2 MB).
- **T-501: §5 chưa có chỗ cho quản lý agent và duyệt đề xuất.** Đặt: duyệt/từ chối đề xuất ở nhóm *Cần chú ý* của lăng kính Của tôi (đúng nghĩa "lên đầu khi cần người làm"); duyệt đề xuất cài không cài mà mở thẻ ở Khám phá để người dùng xem lệnh/biến rồi tự Cài & Nối (§4.3). Chip báo đề xuất mới ở dải hoạt động làm cùng T-502 (khi có MCP server ghi đề xuất từ tiến trình khác); danh sách agent (thêm, phạm vi, chế độ, gỡ, quên lệnh đã cho luôn) ở Cài đặt. Không thêm lăng kính hay sidebar.
- **T-502: bỏ công cụ `ping` của T-003** để đúng R-51 (≤ 8 tool); kiểm khung MCP ở `verify.ps1` đổi sang kiểm đủ 8 tên.
- **T-502: agent nhận diện bằng `toolbox mcp --agent <tên>`**; thiếu tên hoặc tên chưa đăng ký thì công cụ chỉ đọc (`search`, `show`, `status`, `project`, `logs`) vẫn dùng được, `run_task`/`propose_install` từ chối kèm hướng dẫn. Cài đặt › Agent hiện lệnh này (chỉ đọc, chép được) cho từng agent; nối tự động vào client chưa làm (để T-504 cùng skill).
- **T-502: `run_task` chạy như "Chạy tới <task>"** (task và mọi task nó cần, cùng `flow.toml`), chờ tối đa `wait_seconds` (mặc định 300, tối đa 1800) rồi trả trạng thái, mã thoát, cổng, 60 dòng log cuối kèm ghi chú "log là dữ liệu". Kiểm theo thứ tự: đã đăng ký → đúng phạm vi → dự án đã tin (R-33; không tạo đề xuất cho dự án chưa tin) → chế độ chạy. Quy tắc `do = "agent"` trong lần chạy của agent không gọi thêm `claude -p` (chỉ ghi chú).
- **T-502: `stop` chỉ dừng lần chạy chính phiên đó bật; phiên MCP kết thúc thì dừng hết** (v1 `SessionRuns`). `logs` đọc được cả lần chạy người dùng bật ở giao diện (cùng dự án agent thấy).
- **T-502: bảng `run` thêm `pid`, `source` (migration 005)**: giao diện mở lại chỉ đánh dấu "bị ngắt" lần chạy mà tiến trình chủ đã tắt, không đánh dấu nhầm lần chạy agent đang chạy qua MCP.
- **T-502: giao diện kiểm đề xuất mới mỗi 3 giây** (đề xuất đến từ tiến trình MCP khác) và báo bằng chip "Chờ duyệt · …" ở dải hoạt động.
- **T-502: bằng chứng Claude Code dùng `claude -p --mcp-config <file> --strict-mcp-config`** (cờ có trong `claude --help`), không ghi vào cấu hình thật của Claude Code; thao tác người dùng (thêm agent, tin dự án, duyệt) được thay bằng ghi thẳng cơ sở dữ liệu trong script, luồng giao diện của chúng kiểm riêng bằng test.
- **T-503: lệnh `run`/`logs`/`project` của CLI dùng chung `AgentTasks` với MCP.** Có `--agent <tên>` thì đi qua quản trị agent y như MCP (đăng ký, phạm vi, chế độ, đề xuất "chờ duyệt"). Không có `--agent` thì coi là người dùng gõ (nguồn `cli`): vẫn bắt dự án đã tin (R-33), không qua duyệt. Terminal không phân biệt được người với agent, và agent có shell vẫn gõ thẳng `mise run` được, nên quản trị ở CLI là để ghi và hiện cho người dùng thấy, **không phải ranh giới bảo mật**. Ranh giới vẫn là: Toolbox không chạy lệnh của dự án chưa tin, và agent không cài trực tiếp. Skill (T-504) dạy agent luôn truyền `--agent`.
- **T-503: lệnh cài/gỡ/nối (`add`, `remove`, `connect`, `project init`, `project sync`) từ chối khi có `--agent`** (R-51: agent chỉ đề xuất). Thêm lệnh `toolbox propose <tên> --agent <tên> [--reason …]` cho agent đề xuất cài qua terminal (cùng `propose_install` của MCP). R-50 không liệt kê `propose`; thêm vì T-503 yêu cầu "agent gọi qua terminal được" mà R-51 chỉ cho agent đề xuất.
- **T-503: `toolbox run` chạy ở tiền cảnh, đến khi các task đích xong.** Còn dịch vụ đang chạy (task có `ready_log`) thì: có `--hold` giữ đến Ctrl+C; không có thì dừng dịch vụ rồi thoát, báo rõ. `--wait <giây>` giới hạn thời gian chờ (hết hạn thì dừng lần chạy, mã thoát 124). **Chạy nền tách khỏi cửa sổ (v1 `DetachedRun`) chưa làm**, chuyển sang §10: R-42 "chạy nền" đã có ở giao diện (chip, chạy ngoài luồng giao diện) và MCP (giữ đến hết phiên); tách hẳn tiến trình cần cơ chế dừng giữa hai tiến trình, không có trong R-50.
- **T-503: shim `toolbox` là file chữ, không phải exe thứ hai.** Thư mục shim: Windows `%LOCALAPPDATA%\Toolbox2\bin` (thêm vào PATH của người dùng ở `HKCU\Environment`, như `uv tool update-shell` và thư mục `Links` của WinGet, research §8), chứa `toolbox.cmd` (cmd/PowerShell) và `toolbox` (script sh cho Git Bash, nơi Claude Code chạy lệnh trên Windows). Linux/macOS: `~/.local/bin/toolbox` (script sh); không sửa file cấu hình shell, chỉ báo nếu thư mục chưa có trong PATH. Chỉ cài/gỡ từ giao diện (Cài đặt), không ghi đè file không do Toolbox tạo (dòng đánh dấu `toolbox2-shim`). Biến `TOOLBOX2_BIN` đổi thư mục (cho test).
- **T-503: chốt §11 P0 mục 4 (exe GUI và console)**: khi chạy lệnh mà stdout không dùng được (gõ trực tiếp trong cmd/PowerShell), `Toolbox.exe` gọi `AttachConsole(ATTACH_PARENT_PROCESS)` trước khi in. Qua `toolbox.cmd`, cmd chờ exe chạy xong (file batch chờ cả chương trình GUI) nên dấu nhắc không chen vào giữa. Bị chuyển hướng (agent, script) thì ghi stdout/stderr bằng UTF-8: CI Windows cho thấy .NET ghi theo code page của console nên chữ tiếng Việt bị hỏng với agent đọc qua pipe (kiểm "T-503 CLI…" của `verify.ps1` bắt được). MCP dùng luồng riêng của SDK, không đổi. **Chưa kiểm bằng tay trên Windows có console thật.**
- **T-504: skill `toolbox` sinh riêng cho từng agent**: `SKILL.md` ghi sẵn tên agent (`--agent <tên>`), vì CLI không biết ai đang gọi (T-503). Phạm vi theo phạm vi agent: agent theo dự án thì skill ghi vào thư mục skill dự án của client (`.claude/skills/toolbox`, `.agents/skills/toolbox`, như `SkillInstaller` T-212) và thêm các thư mục đó vào `.git/info/exclude` (skill chứa tên agent của máy này, như cấu hình Codex dự án ở §11 P2 mục 9); agent toàn máy thì ghi vào thư mục skill toàn máy của client. **Không ghi `skills-lock.json`**: skill riêng máy, "Cài đủ" không khôi phục nó. Ghi đè chỉ khi file cũ là skill `toolbox` do Toolbox tạo (dòng đánh dấu `toolbox2-skill`).
- **T-504: "Toolbox đề xuất cài vào client" (R-53) đặt ở Cài đặt › Agent**: mỗi agent có chọn client (4 client có thư mục skill: Claude Code, Codex, Cursor, VS Code; Claude Desktop không có) và nút "Cài skill toolbox" / "Gỡ skill". Agent không tự cài skill được (không có lệnh CLI/MCP cho việc này). Nối MCP `toolbox mcp --agent <tên>` vào client vẫn là chép lệnh tay (T-502); R-53 chỉ nói skill.

### 2026-12-17, P6

- **T-601: biến nhóm của v1 không chuyển** (R-60 ghi "giữ mã hoá DPAPI"): v2 chưa có chỗ nào dùng biến nhóm (task mise lấy biến từ `[env]` của `mise.toml`; kho bí mật v2 gắn với mục đã cài). Giá trị vẫn nằm, đã mã hoá, trong dữ liệu v1 (không bị sửa); báo cáo chỉ ghi tên nhóm và tên biến, không ghi giá trị hay bản mã. Khi v2 có chỗ dùng thì làm việc riêng.
- **T-601: chỉ dựng lại lệnh mà v1 lưu đủ trong dữ liệu**: lệnh riêng (`commandLine` + tham số thêm của profile, như `CommandBuilder.CustomLine` + `PairLine.Render`), tool thư viện chạy lệnh gốc (lệnh hoặc file theo đuôi, như `LibraryCommandLine`) và hậu tố theo mẫu `{id}` của `suffixSource`. Không dựng: tool dựng sẵn của v1 (`ToolPresets`, không có trong `tools.json`), hậu tố từ bảng khả năng (quét trợ giúp), nguồn `reader`/`glob`, profile điền ô của mẫu lệnh, tham số "hỏi lúc chạy". Các bước đó bỏ qua, báo lý do; không đoán lệnh.
- **T-601: cách chờ của v1 đổi sang `depends` của mise**: `exit` → task sau phụ thuộc; `log` → `ready_log` (+ `ready_timeout` từ `timeout`) trong `flow.toml`; `none` và `port` → task sau **không** phụ thuộc bước đó (v1 không chờ nó xong; v2 chưa chờ cổng, báo trong báo cáo). Lô cũ (`group`) và đồ thị (`needs`) đều thành `depends`; thêm một task gộp mang tên workflow. `onFail = stop` → quy tắc `failed → stop` trên từng task (v2 mặc định giữ dịch vụ còn chạy khi một task lỗi). Quy tắc `stopdeps`/`run`, `retry`, `exports`, preset, `resumeOnLogon` chưa có ở v2: báo, không chuyển.
- **T-601: không ghi đè cấu hình có sẵn**: dự án đã có `mise.toml` (hoặc file cấu hình mise khác) hay `.toolbox/flow.toml` thì bản dựng từ v1 ghi vào `<dữ liệu>/import-v1/<giờ>/projects/…` để người dùng chép tay. Dự án nhập vào **chưa tin** (R-33). Agent có workspace không chuyển được thì bỏ qua, không nới thành agent cả máy; "luôn cho" của v1 không chuyển (khác dạng lệnh). Thư viện tool thành nguồn catalog `v1` (mục loại `tool`), nhập lại thì thay trọn nguồn đó.
- **T-603: chạy thử job phát hành lộ hai test giao diện chập chờn trên Windows** (Cài đặt dò 7 runtime lần lượt, quá hạn chờ 15 giây của test; danh sách lần chạy đọc trước khi trạng thái cuối được ghi ở nền): dò runtime song song, test chờ đúng điều kiện. Thư mục publish Windows đã lên 58,5 MB, còn 1,5 MB tới ngưỡng D7 (60 MB): theo dõi.
- **T-603: bản phát hành là zip của thư mục publish + sha256** (tiêu chí ghi "exe + sha256"): publish NativeAOT của v2 có `Toolbox.exe` cùng thư viện native (`libSkiaSharp.dll`, `libHarfBuzzSharp.dll`, `e_sqlite3.dll`) phải nằm cạnh exe, nên đăng `Toolbox-v2.x.y-win-x64.zip` (kèm `THIRD_PARTY_NOTICES.md`), `.sha256` của zip và `Toolbox.exe.sha256`. Tag `v*` của v1 cũng khớp `v2.*`, nên job v1 thêm điều kiện bỏ qua tag `v2.*`. `toolbox version` (và `serverInfo.version` của MCP) đổi sang `AssemblyInformationalVersion` để giữ hậu tố bản thử.
- **T-601: nhập chạy ở Cài đặt › Dữ liệu › "Nhập từ Toolbox v1"** (chưa có chỗ trong §5): thư mục mặc định `TOOLBOX_DATA` hoặc `%APPDATA%\Toolbox` như v1, sửa được. Không thêm lệnh CLI. Tiêu chí "test trên bản sao dữ liệu v1 thật của người dùng" cần máy người dùng: phiên này chỉ test bằng JSON tự dựng theo khoá `[DataMember]` của v1.

### 2026-12-18, chỉnh giao diện theo phản hồi người dùng

Người dùng xem ảnh P3–P6 và nói giao diện "chưa đẹp và gọn giống StellarHub". Đối chiếu ảnh `docs/img/*.png` của StellarHub (commit `539ff2e`, chỉ xem, không chép) với ảnh của ta, lệch chính: hàng đầu chiếm ba dòng (tiêu đề, omnibar, lăng kính); không có tiêu đề màn hình; nội dung là thẻ rộng xếp dọc nên thưa và dài; bề mặt phẳng, màu nhấn mỗi máy một kiểu. Sửa (vẫn là T-301…T-306, không thêm tính năng):

- **Một hàng đầu**: tên app, lăng kính dạng nhóm nút liền (segmented), omnibar ở giữa có phím `Ctrl K`, chọn dự án, cài đặt. Bỏ hai dòng.
- **Mỗi lăng kính có header**: tiêu đề lớn + một dòng mô tả bên trái, hành động bên phải (nguyên tắc "module header" của StellarHub, research §7).
- **Khám phá đổi từ "thẻ mở tại chỗ" (§5.4) sang danh sách + bảng chi tiết bên phải**: hàng gọn (chữ cái đầu làm biểu tượng, tên, mô tả một dòng, trạng thái); mục đang mở hiện chi tiết Cài & Nối ở bảng phải; chưa mở mục nào thì bảng phải là tóm tắt (số mục, đã cài). Logic mở/chọn trong ViewModel giữ nguyên.
- **Màu nhấn riêng của Toolbox** (chàm/tím, tự chọn, khác coral/ice của StellarHub) thay màu nhấn của hệ điều hành (§5.7): màu nhấn hệ điều hành làm ảnh mỗi máy một khác và có màu không đạt tương phản với chữ trắng. Test tương phản thêm chữ trên màu nhấn.
- **Token**: bo góc 6/10/16/22 (thay 4/8/12), nền tối sâu hơn, bề mặt có viền sáng 1 px phía trên, cỡ tiêu đề màn hình 28.

Đã làm (chỉ test tự động, ảnh ở `docs/evidence/v2-giao-dien-2/`):
- Khám phá như trên. ViewModel thêm `OpenCard`, `ShownCount`, `InstalledShown`; tiêu điểm Enter chuyển sang bảng chi tiết (`CardDetails`). J1 bằng bàn phím vẫn qua.
- Của tôi: bộ (R-30) chuyển từ hàng ngang sang bảng phải cùng số liệu (đang quản lý, cần chú ý, chưa quản lý); lọc client và "Kiểm tất cả" lên header (lệnh có sẵn ở omnibar, chỉ thêm nút).
- Dự án: header là tên dự án + đường dẫn; công cụ dự án ở cột chính; workflow, stack phát hiện, lần chạy ở bảng phải.
- Cài đặt: cột mục bên trái (bấm để cuộn tới mục), nội dung bên phải.
- Màu nhấn đặt qua `FluentTheme.Palettes` trong `App.axaml`; test `Token_dat_tuong_phan_AA` kiểm thêm chữ nhấn, chữ trên nền hàng đang chọn, chữ trắng trên nút nhấn, và màu trong `App.axaml` trùng token. Nút mặc định của Fluent dùng nền/viền của token (trước đây xám đậm ở giao diện sáng).
- Không chép mã, màu, font hay hình của StellarHub; font vẫn là Inter của Avalonia.

### 2026-12-18, lần 2: dock biểu tượng, cỡ giao diện tự động, bớt chữ

Người dùng xem ảnh lần 1: (1) cửa sổ không co giãn như StellarHub, (2) nhiều chỗ còn chật, (3) "dùng kiểu tab, lạm dụng chữ", muốn một thanh như StellarHub/taskbar Windows/dock macOS/Ubuntu, ít chữ nhiều biểu tượng. Lệch so với §5:
- **Bỏ quyết định "lăng kính giữ ở trên" (§5, dòng "Thanh lăng kính giữ ở trên")**: lăng kính, Nhật ký, Cài đặt thành **dock biểu tượng nổi ở giữa đáy**; mục đang mở có nền nhấn nhạt và vạch nhấn nhỏ dưới biểu tượng; Nhật ký có huy hiệu số việc đang chạy. Dải hoạt động một dòng (§5.6) đổi thành làn bên phải dock, chỉ hiện việc mới nhất; mọi việc xem ở Nhật ký (Ctrl+J). Phím Ctrl+K, Ctrl+1/2/3, Ctrl+J giữ nguyên. Nhãn chữ chuyển vào ToolTip và `AutomationProperties.Name` (trình đọc màn hình vẫn đọc được).
- **Cỡ giao diện tự động** (research §7): cả cây giao diện nằm trong `LayoutTransformControl`; 100 % khi cửa sổ ≥ 1100 × 700 px logic, phóng 110/115/125 % khi còn dư 1440 × 820, thu 90/80 % khi nhỏ hơn, không dưới 80 %. Cửa sổ mở 1600 × 960, kẹp trong vùng làm việc; tối thiểu vẫn 720 × 480 (§5) thay vì 1024 × 576 của StellarHub.
- **Bố cục co giãn**: `Controls/SplitPane` thay lưới hai cột cố định. Rộng thì hai cột; hẹp (< 860 px logic) thì một cột: ở Khám phá mục đang mở chiếm cả cột, đóng thì về danh sách; ở Của tôi, Dự án bảng phải xếp dưới.
- **Bớt chữ**: nút phụ thành nút biểu tượng (đồng bộ, kiểm, gỡ, chép, xem nguồn, đổi tên, xoá, mở thư mục, đóng dự án, đọc lại, mở file, dừng, quay lại, log); chip "cách chạy" thành biểu tượng; mô tả header rút còn một ý; cột Cài đặt có biểu tượng. Biểu tượng tự vẽ (`Theme/Icons.axaml`, lưới 24, nét 1,6 px, `Controls/Icon`), không lấy bộ biểu tượng ngoài. Nút chính (Cài & Nối, Chạy tất cả, Cài đủ…) vẫn có chữ.
- Test: lăng kính kiểm theo `AutomationProperties.Name`; cửa sổ 720 px kiểm thu 80 %, gộp một cột, mọi bảng trong cửa sổ, mục mở chiếm cột; `InterfaceScale` có test quy tắc; ảnh thêm `khung-1600-*`, `khung-720-*`, `khung-720-mo-*`.
- Chỉ test tự động (headless). Chưa thử trên Windows thật: nút cửa sổ của hệ điều hành, kéo thanh trên, DPI 125–150 %.

### 2026-12-18, lần 3: cài cho máy hay cho dự án, ô tìm, nút GitHub và nút tải

Người dùng xem bản lần 2: (1) "tìm tool để cài vào máy hay riêng cho workspace" chưa được định nghĩa rõ; (2) không thấy chỗ tìm công cụ; (3) không có chỗ bấm (ví dụ biểu tượng GitHub) để tới repo; (4) nút tải vẫn là chữ. Lệch so với §5 và lần 2 (vẫn là T-302, không thêm tính năng ngoài R-21, R-02):
- **"Cài cho" là khái niệm hiện ra ngoài, không còn là hai nút radio giữa form.** Header Khám phá có nhóm nút *Máy này* / *Dự án <tên>* và một dòng nói Toolbox ghi vào đâu; bảng chi tiết có hai ô chọn có giải thích (cùng một trạng thái với header). Mở dự án thì chọn sẵn dự án (§4.5 "client đích đã chọn sẵn theo dự án hiện tại"); đóng dự án thì về máy này. Bấm "Dự án…" khi chưa mở dự án thì mở hộp chọn thư mục. Client không có cấu hình theo dự án bị tắt kèm lý do khi cài cho dự án (trước đây lỗi lúc cài). Thêm dòng **"Sẽ ghi vào"**: file cấu hình của từng client đang chọn theo `ConfigPath` của adapter (trong dự án thì đường dẫn tương đối; Claude Code phạm vi dự án ghi "mục của dự án" vì nằm trong `~/.claude.json`), cộng `.toolbox/project.toml`, `.toolbox/lock.json` khi cài cho dự án. Hàng đã cài ghi nơi đã nối ("Đã cài · máy này", "dự án này", "dự án khác") theo bảng `connection`.
- **Ô tìm thứ hai, ngay trên danh sách Khám phá**, cùng chữ với omnibar (một trạng thái `Query`; tiền tố lệnh `>`/`@`/`#` không hiện vào ô này). ↑↓ và Enter trong ô này cư xử như omnibar. Omnibar ở thanh trên giữ nguyên (lệnh, client, dự án, tìm ở lăng kính khác).
- **Nút mở nguồn lên hàng và đầu bảng chi tiết**, biểu tượng GitHub khi URL là `github.com`, biểu tượng "mở ngoài" khi khác. URL: MCP `repository.url` của `server.json` (đã dùng từ T-302); skill: repo git đã quét, trên GitHub thì trỏ `tree/<commit>/<thư mục skill>`; plugin: `homepage` của marketplace (research §5). **Chỉ mở http/https** (trước đây mở mọi chuỗi trong `repository.url`, kể cả `file:`). Biểu tượng GitHub tự vẽ dạng nét (đầu mèo, đuôi) theo lưới 24 như các biểu tượng khác, không chép logo dạng tô của GitHub.
- **Nút tải trên hàng** (MCP chưa cài): bấm lần đầu mở bảng chi tiết, không cài ngay, vì §4.3 bắt buộc người dùng thấy kế hoạch (lệnh, biến, client, nơi cài) trước `ApplyAsync`; bấm lần nữa hoặc Ctrl+Enter thì cài. Nút chính "Cài & Nối"/"Nối"/"Mở GitHub" có biểu tượng tải/nối/GitHub đi kèm chữ. Hàng chưa cài bỏ chữ "Chưa cài" (nút tải đã nói lên điều đó).
- Test: `DiscoverScopeTests` (máy/dự án một trạng thái, chọn thư mục khi chưa mở dự án, client không có cấu hình dự án bị tắt, file sẽ ghi đổi theo client và nơi cài, cài cho dự án không đụng cấu hình chung, nơi đã nối trên hàng, ô tìm dùng chung omnibar + Enter, nút tải mở bảng trước, URL nguồn chỉ http/https, đường dẫn rút gọn); ảnh `docs/evidence/v2-giao-dien-4/`. Chỉ test tự động (headless, Linux); chưa bấm tay trên Windows.

### 2026-12-18, lần 4: tìm dựa trên gì, tải thế nào, repo đổi sau git pull, bản mới

Người dùng hỏi: (1) "tìm kiếm" dựa trên cái gì, GitHub à, repo nào cũng tải giống nhau sao, vậy tải thế nào; (2) clone repo về rồi nhờ agent thêm công cụ thì sao, remote có commit mới thì sao; (3) có phiên bản mới thì sao. Yêu cầu: giải quyết cả ba mà giao diện vẫn gọn, cân, hiện đại. Lệch so với §5, §6 và ADR-016 (vẫn Proposed):
- **Tìm dựa trên gì (R-01…R-05, không thêm nguồn mới).** Bảng tóm tắt của Khám phá (khi chưa mở mục) thay khối hướng dẫn bằng danh sách **"Tìm trong"**: từng nguồn đã thêm, tên dễ đọc (`owner/repo` thay id băm, cũng dùng cho chip lọc nguồn và dòng meta của thẻ), loại file mô tả cách cài (`server.json` trên registry, `server.json`, thư mục có `SKILL.md`, `.claude-plugin/marketplace.json`) và số mục. Câu giải thích: chỉ tìm mục có cách cài do tác giả viết sẵn, repo không có các file đó thì không cài tự động. Ba ô số (danh mục, đang hiện, đã cài) gộp thành một số và một dòng.
- **Thêm từ link GitHub** (một ô thay cho ba loại nguồn ở Cài đặt, R-03…R-05; Cài đặt giữ nguyên): `SourceAdder` chuẩn hoá link GitHub (trang repo, `tree/…`, `.git` → link clone; `blob/….json` → raw), clone nông một lần rồi nhận **mọi** loại tìm thấy: `server.json` ở gốc repo (nơi `mcp-publisher init` ghi, research §9) → nguồn catalog riêng (repo GitHub thì trỏ `raw…/HEAD/server.json` để làm mới được, repo khác thì chép file vào bộ đệm); `.claude-plugin/marketplace.json` → marketplace; `SKILL.md` → nguồn skill. Không thấy gì thì báo "không đoán lệnh từ README" (R-10). Bản clone tạm luôn bị xoá.
- **Tải thế nào.** Thẻ mở có một dòng ngay dưới mô tả, theo cách chạy đang chọn: npm/pypi/nuget/oci thì client tải gói bằng npx/uvx/dnx/docker khi bật server, từ máy chủ trong `registryBaseUrl` của `server.json` (không ghi thì "registry mặc định của …"), bản đã ghim; `.mcpb` thì Toolbox tải, so SHA-256 rồi giải nén; từ xa thì không tải gì. Huy hiệu trên hàng ghi cả cách chạy ("MCP · npm", "MCP · từ xa").
- **Bản mới (R-17, §5.4 "Có cập nhật"; ADR-016 bước 1, đã nằm trong spec).** Khám phá: hàng đã cài có "Có bản X · máy này" màu cảnh báo và nút mũi tên lên; bấm lần đầu mở thẻ (luôn xem trước, §4.3), thẻ có khối "Có bản X": bản đang dùng, nơi đang nối, khác biệt `UpdateDiff` (lệnh, tham số, URL, biến mới), biến mới còn thiếu; bấm "Cập nhật" thì ghi lại mọi client đã nối (máy giữ một bản mỗi tên cho tới ADR-016 D2), rồi ghi bản mới vào `.toolbox/lock.json` (và `version` của `project.toml` nếu đã khai) của các dự án đang nối, để commit. Của tôi: mục có bản mới vào *Cần chú ý*, trạng thái "Có bản X", nút cập nhật cạnh nút kiểm. **Đồng bộ registry tự chạy nền khi lần trước đã quá 24 giờ** (trước đây chỉ khi catalog trống) để biết bản mới; không tự cập nhật gì.
- **"Cài đủ" đúng bản lock (ADR-016 bước 2, D4, làm trước khi ADR được chấp nhận vì người dùng giao giải quyết "có phiên bản mới").** Repo ghi bản khác bản trong catalog thì lấy `server.json` đúng bản đó qua `GET /v0.1/servers/{name}/versions/{version}` (research §9), không âm thầm cài bản khác; registry không có bản đó hoặc mất mạng thì báo rõ. Không đệm vào catalog (khác D4: chưa cần). CLI `toolbox project sync` cũng vậy. Trạng thái mới **"Khác bản"** (`NeedState.Version`) khi máy đã cài bản khác bản repo ghi (sau `git pull`): bản đó không nối ở đâu khác thì "Cài đủ" đổi luôn; còn nối ở máy này hay dự án khác thì không tự đổi, dòng có nút **"Đổi bản"** và nói rõ đổi cả nơi kia (giới hạn một bản mỗi máy, ADR-016 D2).
- **Repo đổi sau `git pull` hay khi agent sửa repo.** Lăng kính Dự án theo dõi (`FileSystemWatcher`, không đệ quy, gộp 400 ms) `.toolbox/project.toml`, `.toolbox/lock.json`, `skills-lock.json` của dự án đang mở: danh sách "cần có" tự làm mới; số mục thiếu tăng thì báo chip "Repo đổi · <dự án>: N mục cần cài" ở dải hoạt động. Không tự cài (R-33).
- **Agent đề xuất cài sau khi clone (R-51, R-52).** Duyệt đề xuất cài của agent gắn với một dự án thì mở đúng dự án đó, mở thẻ của mục với "Cài cho" chọn sẵn dự án (trước đây chỉ gõ tên vào ô tìm). Cài xong `project.toml` + `lock.json` của repo có mục đó; commit lên, máy khác mở dự án thấy "Cần cài" và bấm "Cài đủ". Agent vẫn không tự cài.
- Test: Core `ProjectTests` (so bản kiểu semver; cập nhật ghi lại client, lock, `project.toml`; máy thứ hai cài đúng bản lock từ registry giả; registry không có bản thì không cài; "Khác bản" riêng thì Cài đủ đổi, dùng chung thì phải bấm Đổi bản), `SourceAdderTests` (chuẩn hoá link; repo có cả ba loại; repo chỉ có README thì báo; link `.json` đọc thẳng); App `UpdateSourceTests` (bản mới ở Khám phá và Của tôi rồi cập nhật; dòng tải từ đâu và huy hiệu; "Tìm trong" và dán link; repo đổi → chip, Cài đủ đúng bản lock, Khác bản), `FlowTests` (duyệt đề xuất mở đúng dự án và thẻ); ảnh `docs/evidence/v2-giao-dien-5/`. **Chỉ test tự động** (headless, Linux, registry và git cục bộ giả); chưa bấm tay trên Windows, chưa thử với registry thật cho `/versions/{v}` trong luồng Cài đủ. CLI `toolbox outdated`/`update` (ADR-016 D5, D6) chưa làm.

### 2026-12-18, lần 5: mỗi dự án một bản, chọn bản kiểu IDE

Người dùng: "làm tiếp đi cái mà mỗi dự án một bản riêng. Việc cài và chọn phiên bản/quản lý các phiên bản thì tương tự các tool của IDE thôi?". Đọc là chấp nhận ADR-016 D1, D2, D7 (ADR ghi "Accepted một phần", phần còn lại vẫn Proposed). Mẫu giao diện: "Install Another Version" và Auto Update theo từng extension của VS Code (research §10). Lệch so với §4.2, §5.4, R-16, R-17:
- **Mỗi nơi một bản.** Một tên MCP có thể có nhiều dòng `installed`; mỗi dòng là một bản kèm giá trị biến, dùng ở một hay nhiều nơi (máy này, từng dự án) qua `connection`. Mỗi nơi nhiều nhất một dòng cho mỗi tên. Không cần migration (`installed` chưa có ràng buộc duy nhất theo tên). `Places` (Core) trả nơi, dòng và client; `Lifecycle.MoveMcpPlaceAsync` đổi bản cho đúng một nơi: nơi đó dùng chung dòng thì tách sang dòng mới (chép giá trị và bí mật), dùng riêng thì đổi tại chỗ. Cài cho một nơi mà nơi đó đã có thì báo `already-installed` kèm nơi và bản; nơi khác có thì vẫn cài được, giá trị biến lấy từ dòng cùng tên (không nhập lại).
- **Khám phá theo nơi đang xem** ("Cài cho" ở header). Thẻ "đã cài" khi nơi đang xem có dòng; nơi khác có thì hàng ghi "Có ở máy này" và nút tải vẫn hiện; khác bản giữa các nơi thì kèm bản ("Đã cài · máy này 1.0.0, dự án này 1.1.0"). Thẻ mở có ô **"Phiên bản"** (danh sách từ `/v0.1/servers/{name}/versions`, mới nhất trước, đánh dấu "mới nhất", "ngừng hỗ trợ", "đang dùng ở …"; chỉ nguồn registry chính thức; tải lỗi thì nói vẫn cài được bản catalog) và mục **"Đang dùng ở"** (mỗi nơi: bản, client). Nút chính theo bản đang chọn: "Cài & Nối" (nơi này chưa có), "Nối" (bản này đã cài ở nơi khác: dùng chung dòng đó; hoặc đúng bản nơi này đang dùng), **"Đổi sang X"** (đổi riêng nơi này; nơi là dự án thì ghi bản vào `lock.json` và `project.toml` để commit). Một dòng dưới ô nói nút sẽ làm gì và nơi nào giữ bản cũ. "Nối" cho dự án giờ ghi cả `project.toml`/`lock.json` như Cài & Nối.
- **Cập nhật** (khối "Có bản X") đổi mọi nơi đang dùng dòng đó (D6 "mọi nơi đang ở bản này"); muốn đổi riêng một nơi thì chọn bản. Không có tự cập nhật (R-17), khác VS Code.
- **Bản nào thắng.** Máy này và dự án cùng tên khác bản: thẻ có lưu ý theo tài liệu Claude Code ("Scope hierarchy and precedence": dự án thắng người dùng, research §10); Codex, Cursor và client khác chưa có nguồn nên chỉ cảnh báo.
- **Dự án.** "Khác bản" (repo ghi bản khác bản dự án đang dùng) giờ luôn "Cài đủ" được: đổi riêng dự án, nơi dùng chung giữ bản cũ (dòng nói rõ); bỏ nút "Đổi bản" của lần 4. Repo ghi một bản đã cài ở nơi khác thì "Cài đủ" nối dùng chung. "Cài đủ" vẫn không sửa file của repo.
- CLI: `toolbox add` chặn theo nơi (`--project`), `toolbox connect` nối dòng của nơi đó nếu có. **Giới hạn**: `toolbox remove` và `toolbox check` vẫn lấy dòng đầu tiên theo tên; Gỡ ở thẻ và ở Của tôi gỡ cả dòng (mọi nơi đang dùng dòng đó). Đổi sang một bản đã có ở nơi khác vẫn tạo dòng mới (chưa gộp). CLI `outdated`/`update`, khoảng bản (D3), bộ ghim bản (D8), dọn kho (D9) chưa làm.
- Test: Core `ProjectTests` (repo đổi bản → Cài đủ tách riêng dự án, máy giữ bản; hai dự án cùng bản dùng chung một dòng rồi tách khi một dự án lên bản; cài cho máy lấy lại giá trị từ dự án; cài lại cùng nơi bị chặn; đổi tại chỗ khi nơi là người dùng duy nhất; danh sách bản từ fixture `/versions` thật); App `VersionPickerTests` (chọn bản cũ cho máy, dự án nối dùng chung, đổi riêng dự án, lưu ý bản nào thắng, quay về máy thấy bản của máy; mất mạng vẫn cài bản catalog; một bản thì ẩn ô chọn), `DiscoverScopeTests` (chữ "Có ở …", nơi kèm bản); ảnh `docs/evidence/v2-giao-dien-6/`. **Chỉ test tự động** (headless, Linux, registry giả; fixture `/versions` lấy từ một lần gọi registry thật); chưa bấm tay trên Windows, chưa thử hai dự án hai bản với Claude Code thật.

### 2026-12-18, lần 6: làm nốt ADR-016

Người dùng: "cụ thể là chưa làm phần nào thì làm cho xong". Đọc là chấp nhận nốt ADR-016 (giờ **Accepted**, lệch ghi trong ADR mục "Lần 6") và làm các giới hạn của lần 5. Thêm P7 (T-701…T-707) vào §6. Lệch so với §4.2, §4.4, R-16, R-17, R-30, R-50, R-51:
- **Gỡ theo nơi.** Gỡ ở thẻ chỉ bỏ nơi đang xem (dòng còn nơi khác thì giữ, chữ xác nhận nói nơi nào giữ bản nào); nơi là người dùng duy nhất của dòng thì gỡ hẳn như trước. CLI `remove <tên> [--project <thư mục> | --all]`: mặc định máy này; tên chưa nối ở đâu thì gỡ luôn; không có ở máy này mà có ở dự án thì báo nơi đang dùng, không gỡ. `check <tên> [--project]` kiểm bản của nơi đó.
- **Gộp khi đổi bản.** Đổi bản một nơi sang bản đã có ở nơi khác, cùng cách cài (`registryType` + `identifier`) và cùng giá trị biến (kể cả bí mật): nối nơi đó vào dòng có sẵn, dòng cũ không còn ai thì xoá. Khác giá trị thì vẫn tách dòng riêng (không trộn giá trị của hai nơi).
- **Khoảng bản (D3).** `[[mcp]] version` nhận `"^1.2.3"`, `"~1.2"`, `"latest"`, `"bundle:<tên>"` ngoài bản chính xác; nghĩa theo node-semver (research §11). Bản cần có: lock nếu còn hợp; bản dự án đang dùng nếu hợp; có registry thì "Cài đủ" chọn bản cao nhất hợp khoảng từ `/versions` (ưu tiên `isLatest` cho `latest`), không có thì bản catalog nếu hợp. Bản giải ra đã cài ở nơi khác thì nối dùng chung. "Cài đủ" vẫn không sửa file của repo. Đổi bản (thẻ, CLI) ghi `project.toml` giữ toán tử như `pnpm up`; lock chưa có mục mà `project.toml` khai thì thêm vào lock.
- **outdated/update (D5, D6).** CLI `toolbox outdated [--offline] [--all-rows] [--json]`: mỗi nơi một hàng (Đang dùng, Hợp khai báo, Mới nhất), thoát 1 khi có nơi cũ; chỉ hỏi registry cho tên mà dự án khai bằng khoảng. CLI `toolbox update <tên> [--project <thư mục> | --all] [--latest] [--json]`: máy này lên bản catalog; dự án khai khoảng lên bản cao nhất hợp khoảng; ghim đúng bản hoặc theo bộ thì cần `--latest`; `--all` lên bản catalog mọi nơi, mỗi dòng giữ giá trị của mình. Agent không gọi được `update`/`prune` (như `add`/`remove`, R-51). Thẻ: "Cập nhật" (mọi nơi dùng dòng này) như lần 5, thêm "Chỉ {nơi}" khi dòng dùng chung và "Mọi nơi" khi nơi khác ở bản cũ khác; cả ba lên bản catalog. `propose_install` có `version` (bản chính xác; CLI `propose --pin <bản>`): nơi đã có đúng bản thì báo; duyệt thì thẻ mở với bản đó chọn sẵn và tiêu đề đề xuất ghi bản.
- **Bộ ghim bản (D8).** `bundle:<tên>` lấy bản của mục trong bộ trên máy này; bộ không có thì dùng lock, ghi chú. Bộ có "Cập nhật bộ (N)" khi có mục có bản mới: cập nhật các dòng của bộ (mọi nơi dùng dòng đó, ghi lock dự án), `project.toml` giữ `bundle:`; đổi riêng một dự án thì dự án rời bộ (ghi bản chính xác).
- **Dọn kho (D9).** "Dọn bản không dùng (N)" ở cột phải Của tôi (bấm hai lần) và CLI `prune [--dry-run]`: dòng MCP không nối, không trong bộ, không trùng (tên, bản) với `lock.json` của dự án máy này biết. Của tôi ghi "dùng ở …" cho mỗi dòng.
- **Skill (D10).** "Kiểm cập nhật skill" ở lăng kính Dự án (khi dự án có skill trong `skills-lock.json`): lấy nguồn (clone nông GitHub `--depth 1`, hoặc thư mục cục bộ), so `computedHash` (research §11). Hàng: Mới nhất / Có bản mới (nút Cập nhật, cần tin dự án) / Đã sửa tay (không ghi đè) / Không kiểm được. Cập nhật chép bản mới vào thư mục client của dự án và ghi `skills-lock.json` (người dùng xem diff rồi commit).
- **`.mcpb` theo bản.** Chỉ thêm `ToolboxPaths.PackageDir(tên, bản)`; v2 chưa cài `.mcpb` nên không nối vào đâu.
- Test: Core `VersionSpecTests` (31), `ProjectTests` (khoảng bản, outdated/mọi nơi/bộ/dọn kho, kiểm và cập nhật skill, gộp và gỡ theo nơi), `CliCommandsTests.Moi_noi_mot_ban_outdated_update_remove_prune`, `McpAgentToolsTests` (xin bản); App `VersionPickerTests` (gỡ và cập nhật theo nơi rồi mọi nơi, dọn kho ở Của tôi, kiểm skill ở Dự án); `verify.ps1` thêm bước AOT cho `outdated`/`prune`/`update --agent`; ảnh `docs/evidence/v2-giao-dien-7/`. Toàn bộ: Core 320 đạt, 17 bỏ qua; App 65 đạt (Release, Linux); NativeAOT publish App và AotProbe đạt với `-warnaserror`. **Chỉ test tự động** (headless, Linux, registry giả); chưa bấm tay trên Windows, chưa thử với Claude Code/Codex/Cursor thật, kiểm skill từ GitHub chưa thử với repo thật.

## 12. Rủi ro

| Rủi ro | Dấu hiệu | Xử lý |
|---|---|---|
| Một thư viện bắt buộc không chạy dưới AOT | Cảnh báo trim ở T-002…T-006 | Phương án dự phòng D7 |
| API registry đổi khi lên GA | Lỗi parse khi đồng bộ | `RegistryClient` cô lập, có fixture; đổi phiên bản API là một việc riêng |
| Client đổi định dạng cấu hình | Test adapter với file mới hỏng | Ưu tiên CLI chính thức của client; adapter có phát hiện phiên bản |
| Mẫu stack sai với dự án thật | Người dùng sửa tay nhiều | Mẫu là đề xuất, luôn cho xem trước và sửa trước khi ghi |
| Phiên agent dài trôi khỏi plan | Việc không có mã T-…, file ngoài §4.1 | Quy tắc §0; review theo §9 |
