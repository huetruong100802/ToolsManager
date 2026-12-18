# ADR-014: Toolbox v2, nơi tìm, cài, nối và ghép bộ công cụ cho agent

- Trạng thái: Accepted (2026-12-17) về hướng đi, theo yêu cầu người dùng ("viết ADR biến Toolbox thành lớp workflow nhiều stack… cho phép rewrite toàn bộ"). Các quyết định công nghệ D7, D8 chỉ chốt hẳn khi spike S0 trong `docs/plan-v2.md` đạt ngưỡng; không đạt thì dùng phương án dự phòng ghi trong từng mục và ghi lại ở cuối ADR này.
- Bằng chứng: `docs/research-v2-prior-art.md`. Kế hoạch và spec: `docs/plan-v2.md`.
- Liên quan: ADR-005 (Platform sống song song, không đổi), ADR-008 (workspace chia sẻ trong repo), ADR-009…013 (workflow v1, được chuyển đổi theo D6).

## Bối cảnh

Người dùng mất nhiều thời gian cho một việc lặp lại: tìm MCP server, skill, plugin, CLI phù hợp cho agent; cài đúng cách cho từng loại (npx, uvx, dnx, docker, file zip, URL từ xa); chép cấu hình vào từng client (Claude Code, Codex, Cursor, VS Code, Claude Desktop…), mỗi client một định dạng; không biết cái nào đang chạy được; và lặp lại tất cả cho từng dự án, từng stack (C#, Angular, Spring Boot, Android, MAUI, Go, Rust).

Toolbox v1 (WPF, .NET Framework 4.8) đã làm một phần: thư viện tool, workspace theo dự án, workflow dạng đồ thị, MCP server có kiểm soát agent, gắn vào Claude Code và Codex. Nhưng:

- v1 không tìm được gì ngoài máy. Người dùng phải tự biết tool, tự tải về.
- v1 bị trói vào .NET Framework 4.8, không NuGet (để giữ một exe), nên phải tự viết lại JSON, MCP, merge ba chiều; giao diện WPF khó làm hiện đại (Fluent của WPF vẫn là API thử nghiệm ở .NET 10).
- Workflow v1 chỉ chạy được trong Toolbox trên Windows; CI không chạy lại được cùng định nghĩa.
- Giao diện có nhiều màn, sidebar, sheet; người dùng muốn gọn hơn.

Nghiên cứu (`docs/research-v2-prior-art.md`) cho thấy các mảnh khác đã có người làm tốt và có giấy phép cho phép dùng lại: MCP Registry chính thức (danh bạ + định dạng `server.json`), UniGetUI (GUI trình quản lý gói, có cả extension Agent Skills, MIT, Avalonia + NativeAOT), mise (ghim công cụ + task chạy được ở CI, MIT), `vercel-labs/skills` (bảng đường dẫn skill của 80 agent, MIT), MCPM và Docker MCP Toolkit (mô hình "profile"), ToolHive (container hoá server, Apache-2.0).

## Quyết định

### D1. Định vị sản phẩm: một việc, làm cho gọn

Toolbox v2 là **trình quản lý bộ công cụ của agent trên máy**: *Tìm → Cài → Nối → Kiểm → Ghép*.

- **Tìm** MCP server, skill, plugin, CLI tool từ các nguồn đáng tin (D3) và từ những gì đã có trên máy.
- **Cài** bằng cơ chế sẵn có của từng loại (D2), có khoá phiên bản và hash.
- **Nối** vào các client agent bằng một lần bấm, theo dự án hoặc toàn máy (D4, D5).
- **Kiểm** rằng thứ vừa cài thật sự chạy: khởi động server, gọi `tools/list`, đếm tool, ước lượng token, báo lỗi rõ.
- **Ghép** các công cụ thành workflow build/test/smoke cho dự án, chạy được ở máy và CI (D6), và để agent gọi có kiểm soát (D9).

Mục tiêu đo được: từ lúc mở app tới lúc một MCP server mới chạy được trong Claude Code ≤ 60 giây và ≤ 3 thao tác, không mở file cấu hình nào bằng tay.

**Không làm** (người khác làm tốt rồi, ghi rõ để agent không trôi):

- Không làm GUI cho trình quản lý gói chung (winget, Scoop, npm…). Đó là việc của UniGetUI.
- Không làm runtime container, gateway hay proxy MCP. Đó là việc của ToolHive, Docker MCP Gateway.
- Không tự viết task runner cho CI, không làm dịch vụ CI. CI chạy `mise run`.
- Không làm thực thi từ xa, nhiều máy. Đó là ToolBox Platform (ADR-005), giữ nguyên.
- Không tự cài đặt giao thức MCP. Dùng SDK chính thức.

### D2. Uỷ quyền việc cài, không tự viết trình cài

Toolbox giữ **ý định** (manifest: muốn có gì) và **sự thật** (lock: đã cài gì, phiên bản, hash, đường dẫn), còn việc tải và cài giao cho công cụ chuẩn của loại đó:

| Loại | Cách cài | Ghi chú |
|---|---|---|
| MCP server `npm` / `pypi` / `nuget` / `cargo` | Lệnh chạy theo `runtimeHint` của `server.json` (`npx`, `uvx`, `dnx`…), ghim phiên bản | Runtime (Node, uv, .NET) được bảo đảm bằng mise |
| MCP server `oci` | `docker run` / `podman run` theo `server.json` | Chỉ khi có Docker/Podman; không tự cài Docker |
| MCP server `mcpb` | Giải nén vào thư mục của Toolbox, chạy theo `manifest.json`, form từ `user_config` | |
| MCP server từ xa (`remotes`) | Chỉ ghi URL vào client; đăng nhập do client lo | Phần lớn registry là loại này |
| Skill (`SKILL.md`) | Chép thư mục vào thư mục skill của agent, đường dẫn theo bảng của `vercel-labs/skills` | Hash tương thích `skills-lock.json` v2 |
| Plugin (Claude Code, Codex, Copilot) | Gọi CLI của chính agent (`claude plugin …`), như UniGetUI | Không tự duyệt lệnh shell của marketplace |
| CLI / SDK cho dev (node, java, go, rust, dotnet, gradle…) | mise (`mise use`) | Ghim trong `mise.toml` của dự án hoặc cấu hình mise toàn cục |
| App desktop cấp máy (Android Studio, VS Build Tools…) | winget / file `.winget` | Chỉ đề xuất lệnh, người dùng bấm chạy; cần quyền admin thì nói rõ |
| Tool riêng của người dùng (exe, script) | Như v1: liên kết hoặc chép vào thư viện | Nhập từ dữ liệu v1 |

Toolbox **không** tải binary từ URL tuỳ ý ngoài các đường trên.

### D3. Nguồn catalog

1. **MCP Registry chính thức** (`/v0.1/servers`, `version=latest`), đồng bộ tăng dần bằng `updated_since`, lưu đệm cục bộ để tìm offline.
2. **Catalog riêng** (của người dùng hoặc công ty): file hoặc URL cùng định dạng `server.json` (giống catalog tuỳ chỉnh của Docker và ToolHive).
3. **Nguồn skill**: repo git chứa `SKILL.md`; marketplace plugin (`marketplace.json`).
4. **Máy này**: những gì đã có (thư viện v1, server đã khai trong config các client, tool mise đã cài). Toolbox phát hiện và cho "nhận về quản lý" chứ không bắt cài lại.

Mỗi mục hiển thị nguồn gốc (namespace registry đã xác minh, repo, nhà phát hành) để người dùng tự đánh giá độ tin cậy.

### D4. Lớp kết nối client

Mỗi client là một adapter: phát hiện có cài không, đọc danh sách server/skill hiện có, ghi thêm, gỡ. Ưu tiên CLI chính thức của client khi có (`claude mcp add`), nếu không thì sửa file có cấu trúc (JSON/TOML) **chỉ đụng khoá của mình**, sao lưu trước khi ghi. Bảng đường dẫn skill chép từ `vercel-labs/skills/docs/agents.md` (MIT). Adapter Claude Code và Codex của v1 được chuyển sang.

Đợt đầu: Claude Code, Codex, Cursor, VS Code (Copilot), Claude Desktop. Mỗi adapter chỉ bật khi có test trên file cấu hình mẫu thật của client đó.

### D5. Bộ (profile) và dự án

- **Bộ** là một nhóm có tên gồm MCP server, skill, plugin (mô hình profile của MCPM và Docker MCP Toolkit). Ví dụ "Angular + .NET", "Android".
- **Dự án** là một thư mục repo. Dự án chọn một hoặc nhiều bộ, chọn client đích, và có workflow (D6). Áp dụng bộ cho dự án = ghi cấu hình dự án của từng client (`.mcp.json`, `.cursor/mcp.json`, `.vscode/mcp.json`, thư mục skill dự án).
- Phần chia sẻ được của dự án nằm trong repo: `.toolbox/project.toml` (bộ đã chọn, phiên bản ghim) + `.toolbox/lock.json`. Clone sang máy khác, mở Toolbox, bấm một nút là có đủ. Bí mật không bao giờ nằm trong repo (kế thừa ADR-008).

### D6. Workflow: mise là lớp chạy chung, Toolbox là trình sửa và lớp chạy giàu hơn

- Định nghĩa workflow của dự án nằm trong **`mise.toml` của repo** (tasks với `depends`, `wait_for`, `sources`/`outputs`, `timeout`, `run_windows`). Máy dev, CI và agent đều chạy `mise run <task>`; CI không cần Toolbox. Đây là câu trả lời cho "chạy giống nhau ở local và CI" và "có cache" (mise bỏ qua task có `sources` không đổi; `cache` của mise là thử nghiệm nên chỉ bật khi người dùng chọn).
- Toolbox là **trình sửa trực quan** của các task đó (đồ thị như ADR-010/011) và **lớp chạy cục bộ giàu hơn**: chờ dòng log báo sẵn sàng, quy tắc khi lỗi/chậm, nhờ agent đọc log, lần chạy nền, dừng các tác vụ đã bật (các tính năng ADR-009…013). Những thứ mise không có được lưu trong `.toolbox/flow.toml`, khoá theo tên task, và **chỉ có tác dụng khi chạy qua Toolbox**. Giao diện ghi rõ bước nào "chỉ chạy được đầy đủ trong Toolbox".
- Mẫu khởi đầu theo stack (C#/.NET, Angular, Spring Boot, Android/Gradle, MAUI, Go, Rust) là các file mẫu `mise.toml` + bộ công cụ đề xuất, Toolbox phát hiện stack (theo file `*.csproj`, `angular.json`, `pom.xml`/`build.gradle`, `go.mod`, `Cargo.toml`…) và đề xuất mẫu. Khung phát hiện tái dùng `ToolCatalog`/`Capabilities` của v1.
- Workflow v1 (`StackDef`) được chuyển một chiều sang `mise.toml` + `flow.toml`. Bước nào không chuyển được thì báo tên bước và lý do, không đoán.

### D7. Công nghệ (chốt sau spike S0)

- **.NET 10 (LTS tới 2028-11)**, C#, **Avalonia 12** với theme Fluent, **CommunityToolkit.Mvvm**, phát hành **NativeAOT** (exe + vài DLL native trong một thư mục, xem ghi chép sau spike). Lý do: đúng bộ UniGetUI đang phát hành trên cả ba hệ điều hành cho cùng loại app; giữ được C# để chuyển logic v1 (workflow, adapter client, catalog); Platform cũng là .NET.
- MCP: **SDK C# chính thức `ModelContextProtocol`** cho cả server của Toolbox lẫn client kiểm tra sức khoẻ.
- JSON bằng `System.Text.Json` với source generator (bắt buộc cho AOT); TOML bằng một thư viện hỗ trợ AOT (chọn trong S0, ghi lại tên và phiên bản).
- Trạng thái cục bộ (catalog đệm, lock toàn máy, lịch sử, nhật ký agent) trong **SQLite chế độ WAL** (`Microsoft.Data.Sqlite`). Lý do: GUI và các tiến trình MCP cùng ghi; WAL + giao dịch thay cho mutex + merge ba chiều tự viết của v1. File chia sẻ trong repo vẫn là văn bản (TOML/JSON) để review được.
- Bỏ quy tắc "không NuGet" của v1; thay bằng: mọi gói phải tương thích AOT, giấy phép MIT/Apache-2.0/BSD, ghi vào `THIRD_PARTY_NOTICES.md`.
- **Ngưỡng S0**: exe ≤ 60 MB, mở cửa sổ ≤ 1,0 s (máy người dùng, khởi động nóng), RAM lúc rảnh ≤ 150 MB, MCP server stdio của Toolbox chạy dưới AOT không cảnh báo trim. **Dự phòng** nếu AOT hỏng một thư viện bắt buộc: phát hành self-contained single-file có trim (không AOT); nếu Avalonia không đạt: WinUI 3 (chỉ Windows). Phải ghi lý do vào cuối ADR này trước khi đổi.

### D8. Giao diện: không sidebar, một thanh lệnh và ba "lăng kính"

- **Omnibar** ở đỉnh cửa sổ là lối vào chính (kiểu command palette của VS Code, Raycast): gõ để tìm trong catalog, trong máy, trong dự án; gõ lệnh ("cài playwright cho dự án này", "nối github vào codex"). Phím tắt toàn cục mở nó.
- Ngay dưới là **ba lăng kính** dạng segmented control, không phải sidebar: **Khám phá** (catalog), **Của tôi** (đã cài, bộ, client), **Dự án** (dự án hiện tại: bộ đã áp, workflow, chạy). Dự án hiện tại là một chip trên thanh tiêu đề, bấm để đổi.
- Kết quả là **danh sách thẻ mở tại chỗ**: bấm một thẻ thì nó nở ra (chi tiết, chọn client đích bằng chip, nút Cài & Nối) thay vì mở cửa sổ hay sheet mới.
- **Dải hoạt động** ở đáy: việc đang cài, đang chạy, lỗi cần xem; bấm thì nở lên thành bảng log. Không có hộp thoại modal trừ xác nhận nguy hiểm.
- Bàn phím trước tiên; mỗi thao tác có phím tắt; sáng/tối theo hệ thống; chữ Việt mặc định.
- Spec chi tiết và tiêu chí chấp nhận ở `docs/plan-v2.md` §5.

### D9. Bề mặt cho agent: CLI trước, MCP nhỏ, skill dạy cách dùng

- CLI `toolbox` (không dùng tên `tbx` vì đã thuộc Platform) cho mọi việc: `toolbox search|add|connect|check|run|status`. Agent có terminal thì gọi CLI.
- MCP server của Toolbox giữ ít công cụ (≤ 8, theo cách v1 đã gom 12 công cụ và theo bài học của Nx là bớt MCP khi CLI đủ): tìm, xem, đề xuất cài, chạy task, đọc log, trạng thái.
- Kèm một skill `SKILL.md` dạy agent khi nào dùng lệnh nào. Toolbox tự cài skill này vào client người dùng chọn.
- Giữ quản trị agent của v1: agent có phạm vi và chế độ chạy; **agent không tự cài code mới chạy được** (MCP server, plugin, CLI) — chỉ đề xuất, người duyệt trong GUI; mọi hành động vào nhật ký.

### D10. An toàn

- Cài MCP server hay plugin là cho code chạy với quyền người dùng. Trước khi cài hiển thị: nguồn, nhà phát hành, lệnh sẽ chạy, biến môi trường nó đòi. Không bao giờ tự duyệt lệnh shell do marketplace đưa (quy tắc của UniGetUI).
- Lock ghi phiên bản chính xác và hash; cập nhật là hành động có chủ đích, hiển thị khác biệt.
- Bí mật (token API mà server đòi qua `isSecret`) lưu bằng DPAPI trên Windows (như v1), về sau là keychain/secret service; client nhận qua biến môi trường lúc chạy, agent chỉ thấy tên biến.
- Dự án lạ: không chạy task của repo vừa clone cho tới khi người dùng tin dự án đó (tương tự `mise trust`).

### D11. Repo và cùng tồn tại

- Làm ngay trong repo này, thư mục `v2/` với solution riêng `v2/Toolbox.slnx`. Không tạo repo mới: cùng sản phẩm, cần đọc dữ liệu v1 để chuyển đổi, và các ADR workflow cũ là đầu vào. Nếu sau P3 thấy v2 chiếm hết repo, tách sang repo riêng bằng `git subtree split` (giữ lịch sử).
- v1 WPF tiếp tục được phát hành và sửa lỗi tới khi v2 qua cổng "ngang bằng" (P6 trong plan). Không thêm tính năng mới vào v1 trong thời gian này.
- v2 chuyển dữ liệu v1 một chiều (đọc `%APPDATA%\Toolbox`), không sửa dữ liệu v1.
- ToolBox Platform (`platform/`) không đổi.

### D12. Chính sách chép code

Được phép chép code có giấy phép MIT, Apache-2.0, BSD. Mỗi file chép giữ chú thích bản quyền gốc và thêm một dòng `Nguồn: <repo>@<commit>/<đường dẫn>`; ghi vào `v2/THIRD_PARTY_NOTICES.md`. Không chép code GPL/AGPL hay không rõ giấy phép. Ưu tiên dùng gói NuGet chính thức hơn chép.

## Hệ quả

- Người dùng có một nơi làm toàn bộ vòng Tìm → Cài → Nối → Kiểm → Ghép; CI dùng chung định nghĩa workflow qua mise mà không cần Toolbox.
- Toolbox phụ thuộc vào công cụ bên ngoài (mise, Node/uv/.NET cho launcher, Docker cho server OCI). Thiếu công cụ nào thì giao diện nói thiếu gì và đề xuất cài bằng mise/winget, không âm thầm hỏng.
- Phụ thuộc API registry ở v0.1 (đã đóng băng nhưng chưa GA). Lớp đọc registry tách riêng để đổi phiên bản.
- Mất tính năng "một exe ~1 MB" của v1; đổi lại bằng exe AOT tự chứa (ngưỡng ở D7).
- Các tính năng workflow giàu của v1 (chờ log, quy tắc, agent đọc log, chạy nền) không chạy trên CI; giao diện ghi rõ điều đó.
- Cần viết lại toàn bộ giao diện; logic lõi v1 được chuyển (chuyển mã, không chép nguyên do khác nền .NET).

## Giới hạn và việc chưa quyết

- Chưa kiểm: SDK MCP C# và thư viện TOML dưới NativeAOT; Avalonia 12 đạt ngưỡng RAM; định dạng chỉ mục skill trên website (UniGetUI có nhắc "well-known skills index", chưa đọc đặc tả). Tất cả nằm trong S0.
- macOS/Linux: kiến trúc cho phép nhưng không nằm trong phạm vi v2.0; chỉ Windows được kiểm.
- Remote cache của mise và thực thi từ xa: ngoài phạm vi.

## Ghi lại thay đổi sau spike

- **2026-12-17, spike P0 (T-002…T-006): giữ nguyên D7, không dùng phương án dự phòng.** Bản NativeAOT win-x64 trên runner CI Windows Server 2025: thư mục publish 48,9 MB, mở cửa sổ 152 ms (lần nóng), RAM rảnh 66 MB; MCP server stdio và client SDK 2.4.1, SQLite WAL + FTS5, Tomlyn chạy dưới AOT không cảnh báo trim. Một điều chỉnh: "một file" thành "một thư mục" (exe + 4 DLL native của Skia/HarfBuzz/ANGLE/SQLite), ngưỡng kích thước áp cho cả thư mục. Chi tiết và việc còn mở (đo trên máy người dùng, console cho CLI): `docs/plan-v2.md` §9, §11.
