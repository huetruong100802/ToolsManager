# TECHNOTE: Đóng cứng Tầng 1 của Toolbox (Core-First v2, bản đã đối chiếu với code)

Bản này sửa lại `TECHNOTE.REDESIGN.md` (bản gốc do agent ngoài viết) sau khi đối chiếu với repo ở commit `c7b5ad6`.
Bản gốc đúng hướng nhưng có chỗ thừa, chỗ trùng với code đã có, và vài chỗ sẽ gây lỗi. Mục 6 ghi lại những gì đã đổi so với bản gốc và lý do.

**Phạm vi:** app WPF Toolbox (.NET Framework 4.8, khoảng 48.000 dòng C#, 745 test xUnit). Không đụng tới ToolBox Platform (`platform/`).

**Mục tiêu:** Tầng 1 dùng được thật hằng ngày. Tầng 1 gồm thư viện tool, nhận diện thư mục, và bản đồ lệnh cho agent. Chỉ chừa sẵn một chỗ nối cho tầng sau.

## 0. Ràng buộc cứng

- Một file `Toolbox.exe` chạy trên .NET Framework 4.8. Không thêm NuGet, không có DLL đi kèm.
- Hiệu năng: thư viện 1.500 tool mở trong ≤ 1,5 s. Quét một thư mục trong ≤ 150 ms (repo mẫu), và có hạn cứng 300 ms để monorepo không làm treo app.
- 745 test hiện có phải pass. Nếu đổi contract thì sửa test có chủ đích và ghi rõ trong commit.
- Không sửa hay xoá file của người dùng. Giữ cơ chế sao lưu `tools.json` và `changes.log`.
- Quét thư mục chỉ được đọc, không ghi gì vào repo.
- Không phát triển thêm Platform trong suốt Tầng 1.

## 1. Đóng băng

| Phân hệ | Trạng thái | Quy tắc |
|---|---|---|
| Thư viện tool (`Core/ToolStore`, `Library`, `ToolEntry`) | Đang làm | Thêm tự tìm lại tool bị dời chỗ (mục 3.4) |
| Nhận diện và lệnh của tool (`Core/Workspaces/ToolPresets`, `ToolCatalog`, `WorkspaceDetector`) | Đang làm | Mở rộng bằng dữ liệu trước, chỉ viết code khi dữ liệu không đủ (mục 3.1) |
| Readiness (`Core/Workspaces/Readiness.cs`) | Đang làm | Mở rộng file đang có, không viết lớp thứ hai |
| MCP (`Mcp/`) | Đang làm | Giữ đúng 12 tool, chỉ nâng cấp `overview` (mục 3.3) |
| Workflow (`StackRunner`, `StackDef`) | **Đóng băng** | Chỉ vá lỗi gây crash. Không thêm truyền output, điều kiện, vòng lặp hay đa workspace |
| Worktree (`WorktreePreparer`) | **Đóng băng** | Không đụng tới |
| Quản trị agent (`Core/Agents`, proposal, chế độ chạy) | Bảo trì | Không thêm tính năng. Phải áp đúng luật cho lệnh tự phát hiện (mục 3.3) |
| UI WPF | Bảo trì | Chỉ sửa phần phục vụ Tầng 1. Không đại tu code-behind trong pha này |

**Ranh giới phụ thuộc:** `Core/**` và `Mcp/**` không được `using System.Windows*`. Một test quét mã nguồn giữ luật này.
Repo **không** dựng thêm tầng Application và không đổi namespace hàng loạt. MCP đọc store trực tiếp như hiện nay, và đó là quyết định có chủ đích: tầng mới không đem lại gì cho người dùng mà lại tạo ra diff rất lớn.

## 2. Mô hình hiện có cần hiểu trước khi sửa

Bản gốc giả định phải xây "Discovery Engine" từ đầu. Thực tế repo đã có sẵn khung:

- **Preset** trong `catalog.default.json` khai báo `detect` (file đánh dấu, độ sâu) và `actionsFrom` (đọc danh sách lệnh từ file trong repo theo `jsonPath` hoặc regex `pattern`).
- Khi gắn preset vào workspace, nó thành một **binding** (`ToolBinding`: `ToolId`, `Cwd`, `Args`). Mỗi tool có tối đa một binding trong mỗi workspace.
- `ToolCatalog.ActionsFor(workspace, binding)` đọc lệnh **trực tiếp từ repo mỗi lần gọi**. Ví dụ `npm` đọc `package.json` › `scripts`. Lệnh không bao giờ được lưu lại.
- MCP đã có `run type=action` để chạy những lệnh này.

Vậy "lớp Discovered" trong bản gốc chính là **các action của binding sinh từ preset**. Tầng 1 sẽ mở rộng khung này thay vì dựng song song một cơ chế thứ hai. Tên `Capability` đã được dùng cho bảng cờ đọc từ phần help của tool (`Capabilities.cs`), nên tài liệu này gọi các lệnh tìm được là **lệnh tự phát hiện** (`DiscoveredCommand`).

## 3. Thiết kế

### 3.1. Nguồn lệnh mới

**Thay đổi lõi:** hiện nay nguồn chỉ trả về một danh sách *tên*, rồi ghép vào một `template` chung. Một số nguồn cần trả về lệnh riêng cho từng mục (compose, launchSettings, tasks.json, script). Vì vậy nguồn sẽ trả về các mục có dạng:

```
SourceItem { Id, Command?, Description?, Cwd? }   // Command null thì dùng template của preset như cũ
```

`ReadSource` cũ vẫn giữ chữ ký (trả về `Id`) để không phá các nơi đang gọi. `ActionsFor` chuyển sang dùng bản trả về `SourceItem`.

| Nguồn | Cách làm | Ghi chú |
|---|---|---|
| `package.json` › scripts | **Có sẵn** | Không đổi |
| Makefile | **Chỉ dữ liệu:** preset `make` dùng `pattern` sẵn có | Regex `^([A-Za-z0-9][A-Za-z0-9_.-]*)\s*:(?!=)`. Loại `.PHONY` và target bắt đầu bằng `_` nhờ ký tự đầu. Mô tả lấy từ `##` cuối dòng |
| Script `*.ps1` / `*.cmd` / `*.bat` trong `scripts/`, `tools/` | Nguồn mới `glob` | Id = tên file, không có đuôi. Lệnh: `pwsh -NoProfile -File <đường dẫn tương đối>`, hoặc chạy trực tiếp với `.cmd`/`.bat`. Mô tả lấy từ comment trong 5 dòng đầu |
| `**/Properties/launchSettings.json` | Nguồn mới `launchSettings` (code) | **Preset riêng `dotnet-launch`**, không gắn vào preset `dotnet`. Lý do: `ActionsFor` trả về ngay khi tool có `actionsFrom`, nên gắn vào `dotnet` sẽ làm mất các lệnh con `build`/`test` đọc từ help. Mỗi project × profile cho một mục `Api:https`, chạy `dotnet run --project <dir> --launch-profile <name>`. Quét tối đa 3 cấp |
| `docker-compose.yml` / `compose.yaml` | Nguồn mới `composeServices` (code, quét theo dòng) | Sinh `up`, `down`, và `up:<service>` cho tối đa 10 service. Chỉ đọc khoá ở mức thụt lề đầu tiên dưới `services:`. Test cả thụt 2 và 4 dấu cách |
| `.vscode/tasks.json` | Nguồn mới `vscodeTasks` (code) | Bỏ comment `//`, `/* */` và dấu phẩy thừa trước khi parse. **Chỉ nhận task `type` là `shell` hoặc `process` và có `command` là chuỗi.** Task kiểu `npm` thì bỏ, vì nguồn npm đã có lệnh đó. Task có `dependsOn` cũng bỏ, vì Workflow đang đóng băng |

Mỗi nguồn mới là **một preset riêng**: `make`, `scripts`, `dotnet-launch`, `compose`, `vscode-tasks`. Như vậy preset đang có không đổi hành vi. Đây cũng là cách khung hiện tại vận hành: mỗi tool có tối đa một binding trong mỗi workspace.

Mọi `Id` vẫn phải qua `ToolCatalog.IsSafe`. Mọi `Command` phải qua cùng bộ lọc ký tự với `command` của preset.

### 3.2. Nhận diện thư mục

- Cho `detect.depth` nhận tối đa 3, vẫn theo thứ tự rộng trước. Thêm `target`, `.venv`, `venv`, `.next`, `out` vào danh sách thư mục bỏ qua.
- Dùng một `Stopwatch` chung cho mỗi lần `Detect`. Quá 300 ms thì dừng và trả `truncated`, không ném lỗi.
- **Nâng cấp `catalog.json` theo kiểu cộng thêm.** Hiện nay khi `schemaVersion` tăng, `UpgradeOutdated` ghi đè toàn bộ file của người dùng (có giữ bản sao `.bak`). Thêm preset mà vẫn làm vậy thì mọi chỉnh sửa của người dùng sẽ mất. Với bản 4 → 5: giữ nguyên mọi preset đang có trong file và chỉ thêm các `kind` mặc định còn thiếu. Bản cũ hơn 4 vẫn ghi đè như hiện nay.

### 3.3. Phân loại, Readiness và bản đồ lệnh trong MCP

**Phân loại (`CommandCategory.Classify`)** là hàm thuần. Nó **tách id và lệnh thành từng từ** theo `: - _ . / khoảng trắng` rồi mới so khớp, để tránh `com` khớp vào `compose`, `up` khớp vào `setup`, `db` khớp vào `dbg`.

| Nhóm | Từ khoá | Ghi chú |
|---|---|---|
| test | test, spec, check, lint, verify | Thứ tự trong bảng là thứ tự ưu tiên |
| build | build, compile, pack, publish, bundle | |
| migrate | migrate, migration, ef, db, seed | |
| run | dev, start, serve, run, watch, up | |
| device | modbus, com\d*, plc, serial, sim, flash | |
| script | | Mặc định cho mục từ nguồn `glob` |
| other | | Còn lại |

**Readiness** là phần mở rộng của `Readiness.cs`:
- Thêm `Code` máy đọc được vào `ReadinessIssue`: `missing_tool:<id>`, `missing_cwd:<path>`, `missing_var:<name>`, `missing_secret:<name>`, `missing_workspace`.
- Thêm `Readiness.ForCommand(...)` để tính trạng thái cho từng lệnh. Nó dùng lại `CheckTool` và `OnPath`, và không chạy process nào.
- Biến bị coi là thiếu khi nhóm biến mà profile dùng có biến secret chưa có giá trị.

**`overview` thành bản đồ lệnh.** Vẫn đúng 12 tool, không thêm tool mới.
- Tham số: `overview(category?, includeBlocked = true, path?)`.
- Kết quả gồm:
  - `readinessSummary` (tool thiếu, biến thiếu)
  - `commands` nhóm theo category. Mỗi mục có 5 trường: `id`, `source`, `desc` (≤ 100 ký tự), `status`, và `reason` (chỉ khi bị chặn).
  - Các trường đang có (`counts`, `pendingProposals`, `runMode`), giữ để không phá client cũ.
- Tối đa 50 mục. Thứ tự ưu tiên: profile, workflow, custom, rồi lệnh tự phát hiện. Quá 50 thì `truncated: true`.
- **Id ổn định** để `run` gọi được:
  - `profile:<id>`, `stack:<id>`, `custom:<id>`
  - `action:<toolId>:<actionId>`, map vào `run type=action` đang có
- **Thư mục chưa đăng ký** (`path` trỏ tới chỗ chưa có trong `workspaces.json`):
  - Chỉ agent phạm vi toàn máy mới được dùng.
  - Chỉ trả bản đồ để đọc (`registered: false`), lấy từ `WorkspaceDetector` và chạy ngay lúc gọi.
  - **`run` không chạy lệnh của thư mục chưa đăng ký.** Agent phải nhờ người dùng thêm workspace (qua GUI hoặc proposal). Như vậy phạm vi và chế độ hỏi trước không bị lách.
  - Agent bị giới hạn trong một workspace thì bị từ chối nếu `path` nằm ngoài workspace đó.
- Sửa chuỗi `instructions` của server và mô tả của `overview` cho khớp. Bỏ câu "không có công cụ nào liệt kê hết".

### 3.4. Tự tìm lại tool bị dời chỗ (độc lập, làm lúc nào cũng được)

- `Library.Fingerprint` có dạng `tên|kích thước|sha256`. **Lọc ứng viên theo tên file trước**, kích thước sau, và chỉ tính hash cho vài ứng viên còn lại.
- Chỗ tìm: thư mục cha của đường dẫn cũ, `Program Files`, `Program Files (x86)`, `%LOCALAPPDATA%\Programs`, Downloads. Chạy nền, có `CancellationToken`, và chỉ chạy khi người dùng bấm hoặc khi Readiness báo tool mất đường dẫn.
- Hash khớp thì tự cập nhật đường dẫn (có `changes.log`). Chỉ khớp tên và ProductName (thường do tool vừa lên bản mới) thì phải hỏi người dùng.
- **Cần kiểm tra trước:** GUI có ghi `Fingerprint` khi thêm tool không. Hiện chỉ thấy luồng agent (`AgentTools.cs`) ghi trường này. Tool không có fingerprint thì chỉ tìm được theo tên và luôn phải hỏi.

### 3.5. File cấu hình trong repo `.toolbox/workspace.json`: **cần ADR trước khi làm**

Ý tưởng ba lớp của bản gốc vẫn giữ: Discovered → Shared (trong repo) → Local (`%APPDATA%`). Nhưng phải chốt các câu hỏi sau trong một ADR trước khi viết code:

1. **Khoá tool chia sẻ được.** Profile hiện trỏ tới `ToolId`, là id trong thư viện của từng máy. File chia sẻ cần một khoá ổn định, ví dụ `dotnet`, `easymodbus-sim`. Như vậy phải thêm `Key` hoặc alias vào `ToolEntry`, viết migration, và cho trường đó tham gia trộn ba chiều. Bỏ `minVersion` khỏi v1.
2. **Sửa profile chung trên GUI thì ghi vào đâu?** Nếu Local chỉ được đè `args/cwd/env` thì nút "Sửa" sẽ phải ghi vào repo (cần người dùng xác nhận) hay tạo bản đè Local?
3. **Theo dõi file trong repo.** `git pull` đổi file bất cứ lúc nào, nên cần thêm watcher. Trộn ba chiều trong `%APPDATA%` **vẫn cần nguyên như cũ**, vì nó phục vụ việc GUI và agent cùng ghi. Tách lớp không thay thế được nó. Ý "rút gọn merge" trong bản gốc là sai.
4. **Ánh xạ workflow.** `StackStep` có `Kind/ActionId/VariantId/Group/Wait/Port`. Schema chia sẻ phải biểu diễn được bước chạy song song (`Group`), hoặc v1 chưa chia sẻ workflow.
5. **Không có `dependsOn` trong v1.** Trường bị bỏ qua sẽ khiến người dùng tưởng nó chạy. Khi cần thì tăng `schemaVersion`.
6. Cú pháp biến `${NAME}` phải trùng với cú pháp nhóm biến hiện có. `SharedSpecValidator` chặn đường dẫn tuyệt đối (`C:\`, `\\`, `%USERPROFILE%`), giá trị secret và agentId.
7. File cấu hình MCP của IDE (`.mcp.json`…) vẫn được thêm vào `.git/info/exclude` như hiện nay.

### 3.6. Chỗ nối cho tầng sau

Chỉ chừa **một** chỗ nối: `ICommandRunner`, tách từ `TaskHost`/`Runner` khi Tầng 3 thật sự cần. Trước lúc đó thì không tạo interface. Không có `dependsOn`, không có abstraction cho worker, gRPC hay DAG trong Toolbox.

## 4. Quy tắc làm việc cho agent

1. Mỗi bước nhỏ phải để app chạy được: thêm test, sửa, test xanh, commit. Không viết lại cả cụm.
2. Quét thư mục, tính fingerprint, đọc JSON lớn đều chạy ngoài luồng UI. Có hạn thời gian và có `CancellationToken`.
3. Golden test: thêm thư mục mẫu `tests/Toolbox.Tests/Fixtures/sample-repo` chứa đủ `package.json`, `Makefile`, `src/Api/Properties/launchSettings.json`, `compose.yaml`, `.vscode/tasks.json` (có comment) và `scripts/reset.ps1`. So kết quả nhận diện, action và `overview` với snapshot.
4. Cập nhật mục "Giới hạn đã biết" của README sau mỗi bước. Cái gì chỉ có test tự động thì ghi rõ "chưa thử tay".

## 5. Lộ trình

| Bước | Nội dung | Điều kiện xong |
|---|---|---|
| **1A — dọn tối thiểu** | Chuyển `KeyRoute`, `Notifier`, `Theme` ra khỏi `Core/`. Thêm test kiến trúc | 745 test pass. `Core/` và `Mcp/` không còn `System.Windows` |
| **1B — nguồn lệnh** | `SourceItem`. Preset `make` và `scripts`. Nguồn `launchSettings`, `composeServices`, `vscodeTasks`. Depth ≤ 3 và hạn thời gian. Nâng cấp catalog kiểu cộng thêm. `CommandCategory`. `Readiness.ForCommand` | Repo mẫu ≤ 150 ms. Mỗi nguồn có unit test cả trường hợp biên. Golden test pass |
| **1C — bản đồ lệnh MCP** | `overview` mới. Id ổn định. `path` chỉ đọc cho thư mục chưa đăng ký | Agent ở một repo chưa cấu hình gọi `overview` một lần là thấy hết lệnh và biết lệnh nào bị chặn. `run` từ chối thư mục chưa đăng ký |
| **Dùng thử lần 1** (1–2 ngày) | Dùng bản build thật trên 2–3 repo cùng tool thiết bị (Modbus, VSPE) và agent | Danh sách lỗi vặt đã sửa hết. Quyết định có cần 1D hay không |
| **ADR-shared-spec** | Trả lời 7 câu ở mục 3.5 | Bạn duyệt |
| **1D — `.toolbox/workspace.json`** | Đọc, ghi và validator theo ADR | Clone repo sang máy hoặc thư mục khác, Toolbox nhận ra cấu hình chung và báo thiếu binding hoặc secret |
| **Relocate** (độc lập) | Mục 3.4 | Đổi chỗ một `.exe`, Toolbox tìm lại được |
| **Gate 1 — dùng thử thật** | Thử tay mọi luồng GUI mới chỉ có test tự động: workspace, profile, duyệt đề xuất, chế độ hỏi trước, đóng gói `.toolbox` | Hết lỗi vặt mới được mở Tầng 2 |

**Tầng 2 và 3 vẫn đóng băng.** Điều kiện mở khoá giữ như bản gốc: có nhu cầu lặp lại thật về phụ thuộc giữa các lệnh, hoặc về điều phối giữa nhiều workspace hay nhiều máy.

## 6. Khác bản gốc ở đâu và vì sao

| Bản gốc | Bản này | Lý do |
|---|---|---|
| 1A tách namespace `Core.Registry/Discovery/...` và dựng tầng Application | Chỉ chuyển 3 file và thêm test kiến trúc | Chỉ 3 file trong `Core/` dùng WPF. Diff lớn không đem lại gì cho người dùng |
| Viết mới `ReadinessEvaluator` | Mở rộng `Readiness.cs` | File này đã có `ReadinessIssue` và `ReadinessFix` |
| `IWorkspaceScanner` song song với catalog | Mở rộng nguồn của catalog bằng `SourceItem` | Tránh hai cơ chế và tránh npm ra lệnh hai lần |
| Tên `Capability` | `DiscoveredCommand` | Trùng tên với `Capabilities.cs` |
| Phân loại theo chuỗi con | Tách từ rồi mới khớp | `com` khớp vào `compose`, `up` khớp vào `setup` |
| `overview` cho thư mục chưa đăng ký, không nói tới `run` | Thư mục chưa đăng ký chỉ được đọc | Tránh lách phạm vi và chế độ hỏi trước |
| Relocate khớp SHA-256 100% | Lọc theo tên trước, hash khớp thì tự cập nhật, chỉ khớp ProductName thì hỏi | Tool "bị dời chỗ" thường là tool vừa lên bản mới |
| `dependsOn` rỗng, `minVersion` trong schema v1 | Bỏ cả hai | Trường bị bỏ qua gây hiểu nhầm, và `minVersion` cần dò phiên bản |
| "Rút gọn logic merge nhờ 3 lớp" | Giữ nguyên trộn ba chiều | Nó phục vụ việc GUI và agent cùng ghi, không liên quan đến số lớp |
| 1D gộp shared spec với relocate | Tách riêng. Shared spec cần ADR | Hai việc không liên quan nhau |
| Thêm preset bằng cách tăng schemaVersion | Nâng cấp catalog kiểu cộng thêm | `UpgradeOutdated` ghi đè toàn bộ catalog của người dùng |
