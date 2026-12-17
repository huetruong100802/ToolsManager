# Nghiên cứu giải pháp có sẵn cho Toolbox v2 (2026-12-17)

Tài liệu này là bằng chứng cho ADR-014 và `docs/plan-v2.md`. Mỗi dòng ghi nguồn đã đọc. Dòng nào chưa kiểm bằng tay hay bằng chạy thật thì ghi **chưa kiểm**. Agent làm v2 không được dựa vào điều gì không có ở đây hoặc trong tài liệu gốc mà không ghi bổ sung vào đây trước.

## 1. Ai đang làm phần nào

| Dự án | Làm gì | Giấy phép | Dùng lại cho v2 thế nào | Nguồn đã đọc |
|---|---|---|---|---|
| MCP Registry chính thức (`registry.modelcontextprotocol.io`) | Danh bạ MCP server công khai, REST API `GET /v0.1/servers` (tham số `search`, `cursor`, `limit`, `version=latest`, `updated_since`), `/v0.1/servers/{name}/versions[/{version}]`. API đóng băng ở v0.1 từ 2025-10-24. | Đang chuyển MIT → Apache-2.0 | Nguồn catalog chính. Định dạng `server.json` làm định dạng catalog nội bộ luôn. | README và `docs/reference/api/openapi.yaml` của repo `modelcontextprotocol/registry`; đã gọi API thật ngày 2026-12-17 (trả về `servers[]` + `metadata.nextCursor`) |
| `server.json` | `packages[].registryType` ∈ `npm`, `pypi`, `nuget`, `oci`, `mcpb`, `cargo`; `runtimeHint` (`npx`, `dnx`, …); `transport.type` ∈ `stdio`, `streamable-http`, `sse`; `environmentVariables[]` có `isSecret`; `remotes[]` cho server từ xa | như trên | Bộ cài suy ra lệnh chạy từ đây, không tự đoán | `docs/reference/server-json/generic-server-json.md` |
| Thực tế registry | 100 server đầu (`version=latest`, xếp theo tên): 94 chỉ có `remotes` (server từ xa), 5 npm, 1 pypi | — | "Cài" phần lớn là **ghi URL vào client**, không phải tải code. Đăng nhập OAuth do client lo | Gọi API thật 2026-12-17; mẫu nhỏ, chưa phải thống kê toàn bộ |
| UniGetUI (Devolutions, trước là WingetUI) | GUI cho WinGet, Scoop, Chocolatey, npm, pip, uv, Cargo, .NET Tool, vcpkg…; có extension **Agent Skills** (cài skill vào thư mục skill của từng agent; quản plugin Claude Code, Codex, Cursor, Copilot qua CLI của chính chúng); CLI + IPC API cục bộ | MIT | Mẫu kiến trúc và code đọc được: Avalonia 12.0.4 + `CommunityToolkit.Mvvm` + **NativeAOT** (`PublishAot=true`) cho cả Windows/macOS/Linux; quy tắc "không tự duyệt lệnh shell do marketplace đưa"; gọi CLI của agent thay vì tự sửa file plugin | README, `docs/CLI.md`, `docs/IPC.md`, `src/UniGetUI.Avalonia/UniGetUI.Avalonia.csproj` |
| ToolHive (Stacklok) | Chạy MCP server trong container, gateway, registry server, app desktop (toolhive-studio: Electron 45 + React + TanStack) | Apache-2.0 | Không chép runtime container. Học: catalog = `server.json` + `_meta` riêng; "nhóm" server; tự kết nối client | README `stacklok/toolhive`, `toolhive-studio/package.json` |
| Docker MCP Toolkit | Catalog → profile → gateway; `docker mcp gateway run --profile <id>`; catalog tuỳ chỉnh qua OCI | (sản phẩm Docker) | Khái niệm **profile** = nhóm server đặt tên, gắn vào client | docs.docker.com/ai/mcp-catalog-and-toolkit (qua kết quả tìm kiếm, chưa đọc trang gốc đầy đủ) |
| MCPM (`pathintegral-institute/mcpm.sh`) | CLI: cài server một lần vào cấu hình chung, **profile là tag**, gắn vào Claude Desktop, Cursor, Windsurf…, router | MIT | Mẫu mô hình "cài một lần, gắn nhiều client"; code quản lý cấu hình từng client (Python) để tham khảo khi viết adapter C# | README |
| `vercel-labs/skills` (`npx skills`) | Cài skill (thư mục có `SKILL.md`) cho 80 agent; bảng đường dẫn skill dự án/toàn cục từng agent; `skills-lock.json` v2 có `computedHash` (SHA-256 theo quy tắc ghi trong README) | MIT | **Chép bảng đường dẫn agent** (`docs/agents.md`) làm dữ liệu adapter; **chép thuật toán hash** để lock file của Toolbox tương thích với `skills-lock.json` | README, `docs/agents.md` |
| Agent Skills (agentskills.io) | Chuẩn mở `SKILL.md`, đã chuyển cho Agentic AI Foundation (Linux Foundation) | mở | Định dạng skill v2 hỗ trợ | Thông báo của Anthropic (qua tìm kiếm) |
| Plugin Claude Code | `marketplace.json` (`name`, `owner`, `plugins[]` với `name`, `source`); plugin chứa skills, agents, hooks, MCP servers | — | Đọc marketplace để hiển thị; cài qua `claude plugin …` như UniGetUI | `code.claude.com/docs/en/plugin-marketplaces`, `code.claude.com/docs/en/plugins/marketplace-reference` (đọc 2026-12-17, xem §5) |
| MCPB (`.mcpb`) | Zip gồm server cục bộ + `manifest.json` (`server.type` ∈ `node`, `python`, `binary`; `user_config` sinh form cấu hình) | — | Cài được gói `.mcpb` (registryType `mcpb`); dùng `user_config` để sinh form | `modelcontextprotocol/mcpb` `MANIFEST.md` |
| mise | Ghim phiên bản công cụ (backend aqua, npm, cargo…), biến môi trường, **tasks**: `depends`, `wait_for`, `sources`/`outputs` (bỏ qua task không đổi), `cache` (thử nghiệm, có remote cache), `timeout`, `retry`/`shard`/`matrix` (thử nghiệm), `run_windows`, sandbox. `mise mcp` (thử nghiệm) cho agent đọc tool/task/env và chạy task; từ chối dự án chưa `mise trust` | MIT | **Lớp workflow chạy được cả máy dev lẫn CI** (`mise run`). Toolbox sinh và sửa `mise.toml`, không tự viết lại task runner cho CI | `docs/mcp.md`, `docs/tasks/task-configuration.md`, `docs/installing-mise.md` (có bản Windows qua winget/Scoop/PowerShell) |
| WinGet Configuration | File `.winget` (DSC), `winget configure -f`; cần module `Microsoft.WinGet.DSC` | — | Cài app desktop/SDK cấp máy (Android Studio, VS Build Tools…) khi mise không có | learn.microsoft.com (qua tìm kiếm); **chưa kiểm** COM API |
| MCP C# SDK chính thức (`ModelContextProtocol` NuGet) | Client + server stdio/HTTP, đang ở 2.x | Apache-2.0/MIT | Viết MCP server của Toolbox và bộ "kiểm tra sức khoẻ" (client gọi `tools/list`) | README và `docs/concepts/getting-started.md` của `modelcontextprotocol/csharp-sdk`; `ModelContextProtocol.Core.csproj` có `IsAotCompatible`. **Đã kiểm 2026-12-17**: bản 2.4.1 chạy dưới NativeAOT trên Windows và Linux, không cảnh báo trim (T-003, T-004) |
| Đặc tả MCP | Bản mới nhất 2026-07-28: không còn handshake phiên, mỗi request mang phiên bản; tasks thành extension | — | Không tự cài đặt giao thức; dùng SDK | blog.modelcontextprotocol.io (qua tìm kiếm) |
| Tomlyn (`xoofx/Tomlyn`) 2.11.2 | Parser TOML 1.1, cây cú pháp không mất thông tin (`SyntaxParser` → `DocumentSyntax`), serializer có source generator | BSD-2-Clause | Sửa `mise.toml` giữ chú thích (R-40). **Đã kiểm** dưới AOT (T-005). Lưu ý đã thấy: chú thích cuối dòng gắn vào token của giá trị, không gắn vào node | README; tài liệu XML trong gói NuGet |
| `jdx/mise-action` | Action GitHub cài mise và công cụ trong `mise.toml` | MIT | Mẫu CI của R-45: `uses: jdx/mise-action@v5` | `docs/continuous-integration.md` của mise |
| WPF Fluent (.NET 9/10) | `ThemeMode` vẫn là API thử nghiệm (`WPF0001`), phủ control chưa đủ | — | Lý do không ở lại WPF cho bản viết lại | learn.microsoft.com "What's new .NET 10" (qua tìm kiếm) |

## 2. Vị trí cấu hình MCP của client (cần kiểm lại từng cái trong S0)

Nguồn tìm kiếm không thống nhất hoàn toàn. Bảng dưới là điểm bắt đầu, **adapter nào cũng phải có test với file mẫu thật của client đó trước khi bật**.

| Client | Cách ghi ưu tiên | File (Windows) | Khoá gốc |
|---|---|---|---|
| Claude Code | CLI `claude mcp add` (**đã chạy thật**, bản 2.1.351 trên Linux) | phạm vi user: `.claude.json` trong `CLAUDE_CONFIG_DIR` (mặc định `~/.claude.json`); phạm vi project: `.mcp.json` ở gốc dự án, mục có `"type": "stdio"`, `command`, `args`, `env`. Server phạm vi project cần người dùng duyệt; thư mục chưa "trust" thì không kiểm sức khoẻ | `mcpServers` |
| Claude Desktop | sửa file | `%APPDATA%\Claude\claude_desktop_config.json` | `mcpServers` |
| Codex | sửa file (cách v1 đang làm) | `~/.codex/config.toml` hoặc `%CODEX_HOME%` | `[mcp_servers.<tên>]` |
| Cursor | sửa file | `~/.cursor/mcp.json`, dự án `.cursor/mcp.json` | `mcpServers` |
| VS Code / Copilot | sửa file | `.vscode/mcp.json` (dự án), user `mcp.json` | `servers` |
| Windsurf | sửa file | `~/.codeium/windsurf/mcp_config.json` | `mcpServers` |

v1 đã có adapter cho Claude Code và Codex (`src/Toolbox/Core/AgentClients/`), chạy thật trên máy người dùng; logic đó được chuyển sang v2.

## 3. Kết luận dùng cho ADR

1. Không viết lại trình quản lý gói (UniGetUI, winget, mise làm rồi), không viết runtime container/gateway (ToolHive, Docker), không viết task runner cho CI (mise).
2. Chỗ còn trống mà Toolbox lấp: **một nơi** để tìm, cài, nối và kiểm tra *bộ công cụ của agent* (MCP server, skill, plugin, CLI) **theo từng dự án**, rồi ghép chúng thành workflow chạy được ở máy và CI, có kiểm soát khi agent tự gọi.
3. Công nghệ đã được chứng minh trên đúng loại app này: .NET 10 + Avalonia 12 + NativeAOT (UniGetUI phát hành bằng nó trên cả ba hệ điều hành).

## 4. Kết quả T-007 (2026-12-17)

- **Đã kiểm**: hành vi `claude mcp add/list/get` của Claude Code (bảng §2); tên action mise cho GitHub Actions (`jdx/mise-action@v5`).
- **Chỉ mục skill trên website**: CLI `skills` có hỗ trợ ("Well-known endpoint", `npx skills add example.com`) nhưng các tài liệu đã đọc (`README.md`, `docs/commands.md`, `docs/agents.md`) không mô tả đường dẫn hay định dạng. Theo quy tắc §0.3 của plan, v2.0 **không** hỗ trợ nguồn này; R-04 giữ nguyên là repo git.
- **Chưa kiểm** (cần máy Windows thật của người dùng): đường dẫn và định dạng file cấu hình của Cursor, VS Code, Claude Desktop, Codex trên Windows. Trang tài liệu của Cursor bị chặn từ container; tài liệu VS Code và Claude Desktop chưa tìm thấy bản gốc trên GitHub. Việc này phải xong trước T-209.


## 5. Kết quả P1 (2026-12-17)

- **MCP Registry thật**: 957 trang × 100, 95 693 mục `version=latest`; `_meta."io.modelcontextprotocol.registry/official".status` có `active`, `deprecated`, `deleted` (mục `deleted` chỉ trả khi `include_deleted=true` hoặc có `updated_since`). Fixture trong `v2/tests/Toolbox.Core.Tests/fixtures/registry/`.
- **Tìm skill trong repo**: chép từ mã nguồn `vercel-labs/skills` (MIT) `src/skills/discovery.ts` (`discoverSkills`) và `src/skills/plugin-manifest.ts` (`getPluginSkillPaths`), không chỉ tài liệu `docs/creating-skills.md`: tài liệu không nói gốc repo được quét 1 cấp. Kiểm chéo bằng `npx skills add <repo> --list`: `anthropics/skills` 20 skill, `vercel-labs/agent-skills` 9, Toolbox ra đúng như vậy.
- **Marketplace plugin Claude Code** (tài liệu ở §1):
  - Bắt buộc `name`, `owner.name`, `plugins[]`; mỗi plugin bắt buộc `name`, `source`. Tuỳ chọn: `description` (hoặc `metadata.description`), `version`, `metadata.pluginRoot` (thư mục cho tên nguồn trần), `renames`.
  - Mục plugin: `description`, `version`, `category`, `tags`, `strict`, `displayName`, `author`, `homepage`, `skills`, `commands`, `agents`, `hooks`, `mcpServers`, `lspServers`…
  - Loại nguồn plugin: đường dẫn `./…` (hoặc tên trần dưới `pluginRoot`), `github` (`repo`, `ref`, `sha`), `url` (`url`, `ref`, `sha`), `git-subdir` (`url`, `path`, `ref`, `sha`), `npm` (`package`, `version`, `registry`), `archive` (`url` https, `sha256`), `command` (`command`, `timeout`, `mode`). `sha` là commit đầy đủ 40 ký tự thường.
  - File thật `anthropics/claude-plugins-official` (commit `03ee161`): 316 plugin; nguồn `url` 161, `git-subdir` 99, đường dẫn 55, `command` 1.

## 6. Kết quả P2 (2026-12-17)

Nguồn chép cho P2, mỗi dòng có repo và commit đã đọc. "Chạy thật" là đã chạy chương trình gốc trong container Linux; còn lại là đọc mã.

| Phần v2 | Nguồn | Ghi chú |
|---|---|---|
| Dựng lệnh từ `server.json` (`RunSpecBuilder`) | `microsoft/vscode` `src/vs/platform/mcp/common/mcpManagementService.ts` (`McpServerManifestParser`), `mcpManagement.ts` (`replaceMcpServerVariableReferences`), MIT, commit `964c2976` | npm → `npx [--registry X] id@ver`; pypi → `uvx [--index-url X] id@ver`; nuget → `dnx id@ver --yes [--source X] [--]`; oci → `docker run -i --rm … -e TÊN … image:ver`; `runtimeHint` không dùng để chọn lệnh. Kiểm bằng 11 `server.json` thật (`fixtures/serverjson`) |
| `npx` không cần `-y` | tài liệu npm `npm exec`: "When standard input is not a TTY or a CI environment is detected, `--yes` is assumed" | Client chạy server không qua TTY |
| Gói MCPB (`McpbInstaller`) | `modelcontextprotocol/mcpb` `src/shared/config.ts` (`getMcpConfigForManifest`, `replaceVariables`, `hasRequiredConfigMissing`), `MANIFEST.md`, commit `d66d7328` | Test "SDK_" chép từ `test/config.test.ts`. Chạy thật: tải `.mcpb` từ registry, sha256 khớp, 11 mục `user_config` |
| Lệnh cài runtime (`RuntimeProbe`) | `jdx/mise` `registry/*.toml` (node, uv, dotnet, claude, codex), `docs/cli/use.md` (`-g`), `docs/lang/node.md` (`node@lts`), commit `9ff1cda6`; `microsoft/winget-pkgs` (`Docker.DockerDesktop`, `jdx.mise`) | |
| Claude Code MCP (`ClaudeCodeClient`) | Chạy thật Claude Code 2.1.351, `CLAUDE_CONFIG_DIR` riêng | `claude mcp add-json --scope user\|local <tên> <json>`; lưu `{type:"stdio",command,args,env}` / `{type:"http"\|"sse",url,headers}`; local ở `projects[<thư mục>].mcpServers`; tên chỉ `[A-Za-z0-9_-]`; thêm trùng tên bị từ chối; gỡ tên không có trả mã 1; **đọc JSON từ stdin (`-`) bị từ chối khi chạy bên trong một phiên Claude Code** ("its permission prompt would not show the server"), Toolbox không lách |
| Codex (`CodexClient`) | `openai/codex` `codex-rs/config/src/mcp_types.rs` (`RawMcpServerConfig`), `codex-rs/core/src/config/edit/document_helpers.rs` (`serialize_mcp_server_table`), `codex-rs/config/src/loader/mod.rs` (`PROJECT_LOCAL_CONFIG_DENYLIST`), `config_layer_source.rs`, commit `88157066` | stdio `command/args/env`, HTTP `url/http_headers`; không có SSE, không có khoá `type`; `env`/`http_headers` ghi thành bảng con, khoá sắp xếp; dự án: `<dự án>/.codex/config.toml` (lớp `Project`, `mcp_servers` không bị cấm ở lớp dự án, chỉ áp khi dự án được tin) |
| Cursor, VS Code, Claude Desktop (`JsonFileClient`) | `neondatabase/add-mcp` `src/agents.ts`, Apache-2.0, commit `36b2c27e`; v1 `JsonFileClient.cs` | Cursor `~/.cursor/mcp.json`, dự án `.cursor/mcp.json`, từ xa không có `type`; VS Code `<AppSupport>/Code/User/mcp.json`, dự án `.vscode/mcp.json`, khoá `servers`; Claude Desktop `<AppSupport>/Claude/claude_desktop_config.json`, chỉ stdio. **Chưa kiểm trên máy Windows thật** (T-007) |
| Cài skill (`SkillInstaller`) | `vercel-labs/skills` 1.11.0 `src/agents/definitions.ts`, `docs/agents.md`, `src/skills/hash.ts`, `src/skills/sanitize.ts`, `src/lock/local.ts`, `src/lock/file.ts`, `src/agents/installer.ts`, MIT, commit `1fce3040` | Thư mục skill: Claude Code `.claude/skills` / `$CLAUDE_CONFIG_DIR\|~/.claude` + `skills`; Codex `.agents/skills` / `~/.agents/skills`; Cursor `.agents/skills` / `~/.cursor/skills`; VS Code (GitHub Copilot) `.agents/skills` / `~/.copilot/skills`; Claude Desktop không có. Chạy thật `npx -y skills@1.11.0 add <src> --skill '*' -a codex -y --copy` trên mẫu có CRLF, file nhị phân, tên tiếng Việt, `metadata.json`, `.git`, `__pycache__`: hash `02fe8547…617e` và `skills-lock.json` **khớp từng byte** với Toolbox |
| Plugin Claude Code (`ClaudePluginClient`) | Chạy thật Claude Code 2.1.351: `claude plugin install\|update\|uninstall\|list --json` với marketplace cục bộ | Kết quả một dòng JSON `{command, outcome, plugin, pluginId, scope, message, failureCode?}`, mã 1 khi lỗi (`not_found`, `not_installed`); phạm vi dự án ghi `.claude/settings.json` `enabledPlugins`. Lệnh do marketplace khai báo phải người xác nhận rồi chạy lại với `--accept-command <sha256>` (theo `--help`; **chưa chạy thật** nhánh này) |
| Phân loại lỗi kiểm sức khoẻ (`HealthChecker`) | MCP C# SDK 2.4.1: sự kiện log `TransportMessageParseFailed` (dòng stdout không phải JSON-RPC), `StandardErrorLines`, thông báo "MCP server process exited unexpectedly" / "The transport was closed." | Mẫu thông báo cổng bận: Node `EADDRINUSE`, Python `Address already in use`, Windows WSAEADDRINUSE 10048 |

## 7. Tham khảo giao diện: StellarHub (người dùng yêu cầu, 2026-12-17)

- Repo: `estebanarosemena/StellarHub` (commit `539ff2e`), app điều khiển PC (Python + pywebview), **GPLv3**.
- Theo ADR-014 D12 (chỉ MIT/Apache/BSD), **không chép mã, CSS, ảnh, logo hay bộ màu thương hiệu** (coral `#FF7A66` + ice `#9ED6FF`, mark hành tinh, bầu trời sao là cam kết thương hiệu của họ trong `PRODUCT.md`). Chỉ học **nguyên tắc** trong `DESIGN.md`/`PRODUCT.md` rồi tự làm bằng Avalonia.
- Nguyên tắc đáng lấy (đối chiếu với §5 của plan ở P3):
  - **Dock dưới** thay sidebar; mỗi "module" một header giống nhau (tiêu đề + một dòng mô tả trái, hành động phải), thanh tab ngay dưới.
  - **Một công thức kính** cho mọi khung (panel, sheet, palette, toast): nền tối có ánh sáng nhẹ từ trên, viền 1 px, viền sáng trên cùng, bóng lệch xuống; không glow màu, không blur nền diện rộng.
  - **Màu nhấn dùng cho đúng một thứ mỗi màn**: hành động chính hoặc mục cần người dùng. Màu trạng thái (ok/warn/bad) chỉ khi mang nghĩa. Ba bậc chữ (nội dung, phụ ~7:1, metadata ≥ 4,5:1).
  - **Chữ**: một mặt chữ hiển thị chỉ từ 15 px trở lên, mặt chữ thân cho phần còn lại; thang cỡ cố định (11,5/12,5/13,5/15/17/21/28); số liệu dùng chữ số đều; sentence case, không chữ IN HOA, không emoji trong UI.
  - **Bo góc và khoảng cách theo token** (5/9/14/22/pill; 4/8/14/18/26); có preset mật độ và góc.
  - **Trạng thái rỗng là một component** (hình nhỏ + tiêu đề một dòng + giải thích ngắn + một nút), không bao giờ là câu trơ trọi.
  - **Toast có làn riêng** (góc dưới phải), không đè nội dung.
  - **Chuyển động**: ease-out cho xuất hiện, 83–250 ms cho control, ≤ 500 ms cho lớp; không nảy; có mức "tối thiểu" tắt vòng lặp; chế độ nhẹ cho GPU yếu/pin.
  - **Sáng/tối theo hệ điều hành**, mỗi chế độ đạt WCAG AA (họ có test tương phản token); bố cục thiết kế cho 1100×700 và có bố cục gọn cho cửa sổ nhỏ.
  - **Thay đổi hệ thống phải xác nhận trước và hoàn tác được** (quarantine khi gỡ): khớp R-18 và sao lưu R-20 của Toolbox.
- Font họ dùng (Unbounded, Onest) là SIL OFL, ngoài danh sách giấy phép D12; nếu muốn dùng phải ghi lệch ở §11 khi làm P3.

## 8. Kết quả P4 (2026-12-17)

- **Khôi phục skill dự án**: `npx skills@1.11.0 --help` (chạy thật) có `install` — "Restore skills from skills-lock.json (alias: i)", tuỳ chọn `--dry-run`, `--frozen-lockfile`; và `add <package> --skill <tên>` để thêm một skill. "Cài đủ" của Toolbox (T-401) gợi ý đúng hai lệnh này khi không tự khôi phục được. Toolbox tự khôi phục nguồn `github` theo quy ước lock của `skills` (`source` = `owner/repo`, `sourceType` = `github`, README mục `skills-lock.json`) bằng `git clone --depth 1 https://github.com/<owner>/<repo>.git`.
- **Tin dự án** (R-33): lấy khái niệm "Workspace Trust" của VS Code (tin theo thư mục, chưa tin thì không chạy gì của dự án); không chép mã.
- **Mẫu `mise.toml` theo stack** (T-402): cú pháp task theo `jdx/mise` `docs/tasks/task-configuration.md` (`run`, `run_windows` — "On Windows, mise runs this instead of `run`", `depends` nhận mẫu như `lint:*`, `dir` mặc định `{{ config_root }}`); tên công cụ theo `registry/{dotnet,node,java,go,rust,maven,gradle}.toml`; cách ghi phiên bản theo `docs/lang/{node,java,go,rust,dotnet}.md` (`node@lts`, `java@lts`, `go@1.27`, `rust` = stable mới nhất, `dotnet@10`). Đã chạy thật `mise run build` (mise 2026.12.10, gói npm `@jdxcode/mise`) trên repo mẫu .NET, Go, Rust, Angular và monorepo.
- **CI** (`docs/continuous-integration.md`): `jdx/mise-action@v5` cài mise + công cụ của repo; mise có sẵn lệnh `mise generate github-action --write --task=ci` sinh workflow chạy `mise run ci` — T-406 dùng/chép theo lệnh này thay vì tự viết.
- **Phát hiện stack**: thuật toán chuyển từ v1 `WorkspaceDetector` (file đánh dấu, quét rộng trước, bỏ thư mục rác, hạn thời gian). File đánh dấu mới: `go.mod`, `Cargo.toml`, `pom.xml` có `spring-boot`, `build.gradle(.kts)` có `org.springframework.boot` hoặc `com.android.application/library`, `*.csproj` có `<UseMaui>true</UseMaui>` (các chuỗi này là định danh plugin/thuộc tính chính thức của Spring Boot, Android Gradle Plugin, .NET MAUI).
- **Chạy task từ Toolbox** (T-405): `mise run --help` của mise 2026.12.10 (chạy thật): `--skip-deps` "Run only the named tasks, not the tasks they depend on"; `--no-timings`; `--output interleave` (in thẳng, không tiền tố). Đã thử: **mọi thứ sau tên task là tham số của task** (`mise run b --skip-deps` in ra `B --skip-deps`), nên cờ phải đặt trước tên. Setting `trusted_config_paths` (`mise settings ls --all`) nhận từ biến môi trường `MISE_TRUSTED_CONFIG_PATHS` (đã kiểm: `MISE_TRUSTED_CONFIG_PATHS=/a/b mise settings get trusted_config_paths` → `["/a/b"]`). Đã thử trên Linux: mise đặt mỗi task trong nhóm tiến trình riêng; gửi SIGTERM cho mise thì mise thoát nhưng tiến trình con (`sleep`) sót lại, `Process.Kill(entireProcessTree: true)` của .NET cũng sót, nên Toolbox giết cả nhóm (`kill -KILL -- -<pgid>`, POSIX). Windows: chưa kiểm với mise thật.
- **Lớp chạy, quy tắc, nhờ agent đọc log** (T-405): chuyển từ v1 `StackRunner` (`ExecuteGraph`, `WaitLogLine`, hạn chờ mặc định 120 giây), `StackRules` (`RuleWatcher`, `LogAnalysis.BuildPrompt` coi log là dữ liệu), `AgentRunner` (`claude -p`, prompt qua stdin, hạn 5 phút); mẫu cổng trong log từ v1 `TaskHost.PortInOutput`.
- **Sinh GitHub Actions** (T-406): chạy thật `mise generate github-action --task=ci [--write]` (mise 2026.12.10): đầu ra cố định `on: workflow_dispatch, pull_request, push (tags "*", branches [nhánh git hiện tại])`, `concurrency` theo `github.workflow`-`github.ref`, job `ci` trên `ubuntu-latest`, `timeout-minutes: 10`, bước `actions/checkout@v7`, `jdx/mise-action@v5`, `run: mise run ci`; `--write` ghi `.github/workflows/ci.yml` và **thay file có sẵn**; bản in stdout thừa một dòng trống so với file. Chạy trong thư mục con thì mise không thêm thư mục làm việc. `jdx/mise-action` `action.yml` có input `working_directory` ("The directory that mise runs in"); bước `run` của GitHub Actions nhận `working-directory` (cú pháp workflow, `jobs.<job_id>.steps[*].working-directory`). Đã thử: `CI=true mise run ci` chạy được file chưa `mise trust`.
