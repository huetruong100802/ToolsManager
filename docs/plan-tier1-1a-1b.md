# Kế hoạch Bước 1A và 1B (Tầng 1)

Thiết kế nằm ở `docs/TECHNOTE-REARCH-V2.md`. Tài liệu này chỉ ghi file nào đổi, theo thứ tự nào, và kiểm bằng gì. Mỗi bước là một commit, và sau mỗi commit `dotnet test tests/Toolbox.Tests/Toolbox.Tests.csproj` phải xanh.

Nhánh làm việc: `feature/tier1-discovery`.

---

## 1A. Dọn tối thiểu (khoảng nửa ngày)

### 1A.1 Chuyển 3 file dùng WPF ra khỏi `Core/`

| File hiện tại | Chuyển tới | Namespace mới | Nơi phải sửa `using` |
|---|---|---|---|
| `src/Toolbox/Core/KeyRoute.cs` (`System.Windows.Input`) | `src/Toolbox/Ui/KeyRoute.cs` | `Toolbox.Ui` | `MainWindow.xaml.cs`, `tests/.../KeyRouteTests.cs` |
| `src/Toolbox/Core/Notifier.cs` (`System.Windows`, `Forms`, `Interop`) | `src/Toolbox/Ui/Notifier.cs` | `Toolbox.Ui` | `tests/.../NotifierTests.cs`, cùng nơi khởi tạo Notifier (grep `new Notifier`) |
| `src/Toolbox/Core/Theme.cs` (`System.Windows`, `Media`) | `src/Toolbox/Ui/Theme.cs` | `Toolbox.Ui` | `App.xaml.cs`, `MainWindow.xaml.cs`, `tests/.../ThemeTests.cs`, và XAML nào tham chiếu `core:Theme` (grep `clr-namespace:Toolbox.Core`) |

Chỉ chuyển file và đổi namespace, không sửa logic. Có thể dùng `git mv` để giữ lịch sử.

### 1A.2 Test kiến trúc `tests/Toolbox.Tests/ArchitectureTests.cs`

- Quét mọi `*.cs` dưới `src/Toolbox/Core` và `src/Toolbox/Mcp`. Test fail nếu có dòng `using System.Windows` hoặc chuỗi `System.Windows.` trong code.
- Tìm đường tới `src/` bằng cách đi ngược từ `AppDomain.CurrentDomain.BaseDirectory` cho tới khi gặp `Toolbox.slnx`. Đây là cùng cách các test quét mã nguồn bên Platform đang làm.
- Thêm một test thứ hai: `Core/Workspaces/StackRunner.cs` và `WorktreePreparer.cs` không được nhận thêm `public` method mới. Cách làm: so với danh sách chụp lại lúc 1A. **Không bắt buộc.** Chỉ làm nếu bạn muốn khoá cứng phần đóng băng bằng test. Nếu không thì luật này nằm trong technote.

**Điều kiện xong:** 745 test cộng test mới đều xanh. `dotnet build -c Release` vẫn ra đúng một exe. Chụp `tools/shoot.ps1` để chắc theme vẫn nạp được.

---

## 1B. Nguồn lệnh từ repo

Thứ tự được chọn để mỗi bước dùng được ngay và không phá bước trước.

### 1B.1 Nâng cấp catalog kiểu cộng thêm (làm trước, vì mọi preset mới đều cần)

- `ToolPresets.UpgradeOutdated`. Nếu bản trên đĩa là 4 và bản mặc định là 5:
  1. Sao lưu `catalog.json.v4.bak`.
  2. Giữ nguyên mọi phần tử của `tools` trong file người dùng.
  3. Thêm các `kind` mặc định còn thiếu.
  4. Ghi `schemaVersion: 5`.
  5. Bản cũ hơn 4 vẫn ghi đè như hiện nay.
- Viết JSON bằng `JavaScriptSerializer`, giống phần đọc. Nếu cần giữ đúng định dạng của người dùng thì chèn chuỗi vào trước `]` cuối của mảng `tools`. Chọn cách nào thì ghi lại trong commit.
- Test, đặt trong `ToolCatalogDataTests` hoặc một file mới `CatalogUpgradeTests.cs`:
  - v4 có một preset do người dùng sửa thì sau nâng cấp vẫn giữ preset đó và có thêm `make`.
  - v3 vẫn bị ghi đè và có `.bak`.
  - File không có `schemaVersion` thì không bị đụng tới.

### 1B.2 `SourceItem` và dạng nguồn mới

Trong `Core/Workspaces/ToolCatalog.cs`:

- Thêm `public sealed class SourceItem { Id; Command; Description; }`. `Command` null thì dùng `template` của nguồn.
- `SourceKind` thêm `Glob` và `Reader`. `Reader` là một bộ đọc viết bằng code, chọn theo tên: `launchSettings`, `composeServices`, `vscodeTasks`.
- Thêm `ValueSource.FromGlob(folders, patterns)` và `ValueSource.FromReader(name, files)`. Sửa `ValueSource.Create` và `ToolPresets.ParseSource` để nhận khoá JSON `glob` và `reader`. Kiểm cấu trúc ngay lúc đọc catalog, giống các khoá đang có.
- Thêm `ReadItems(workingDirectory, source)` trả `IReadOnlyList<SourceItem>`. `ReadSource` giữ nguyên chữ ký và trả về `ReadItems(...).Select(i => i.Id)`, nên `WorkspaceDetector`, `CapabilityImportWindow` và `OptionsFor` không phải sửa.
- `ActionsFor`: phần `ActionsFrom` dùng `ReadItems`. Template của variant là `item.Command ?? from.Template.Replace("{id}", item.Id)`. Thêm `Description` (có thể null) vào `ActionDef` để dùng cho bản đồ lệnh.
- **Lưu vào thư viện:**
  - `SuffixSource` (trong `ToolEntry.cs`) thêm `[DataMember] Reader`, `Glob`, `Folders` (đều `EmitDefaultValue = false`). Sửa `ToolPresets.ToSuffixSource` và `ActionsFromDef.From` theo.
  - Trộn ba chiều so theo canonical JSON của cả entry (`ToolStore.MergeFrom`), nên trường mới được trộn tự động. Test vẫn phải kiểm điều này.
  - `ToolEditWindow.BuildSuffixSource` phải coi nguồn có `Reader` hoặc `Glob` là nguồn "nâng cao" và giữ nguyên nó. Nếu không, mở rồi lưu tool trên GUI sẽ xoá mất nguồn.
- Bộ lọc an toàn:
  - `Id` qua `IsSafe`.
  - `Command` qua cùng luật với `command` của preset (không có `& | < > ^ " %` hay xuống dòng), trừ dấu nháy kép quanh đường dẫn chứa khoảng trắng. Cho phép dấu nháy kép chỉ khi bọc trọn một token.
  - Mục không qua được thì bỏ, không ném lỗi.

Test (`SourceItemTests.cs`):
- npm và angular ra action giống hệt trước khi đổi. Đây là test hồi quy, chạy trên snapshot `ActionsFor` hiện tại.
- Một tool có `Reader` được lưu, đọc lại, mở trên `ToolEditWindow` rồi lưu mà vẫn giữ nguồn.
- Trộn ba chiều: agent đổi `Reader`, GUI đổi `Name`, cả hai đều được giữ.

### 1B.3 Năm preset mới (chỉnh `catalog.default.json` lên `schemaVersion: 5`)

| kind | detect | actionsFrom | command |
|---|---|---|---|
| `make` | `Makefile`, `makefile`, depth 0 | `{"file":"Makefile","pattern":"^([A-Za-z0-9][A-Za-z0-9_.-]*)\\s*:(?!=)","template":"make {id}"}` | `make` |
| `scripts` | `scripts`, `tools` (thư mục), depth 0, `requireActions` | `{"glob":["*.ps1","*.cmd","*.bat"],"folders":["scripts","tools"]}` | không có |
| `dotnet-launch` | `Properties/launchSettings.json`, depth 3, `requireActions` | `{"reader":"launchSettings"}` | không có |
| `compose` | `compose.yaml`, `compose.yml`, `docker-compose.yml`, `docker-compose.yaml`, depth 0 | `{"reader":"composeServices"}` | `docker compose` |
| `vscode-tasks` | `.vscode/tasks.json`, depth 0, `requireActions` | `{"reader":"vscodeTasks"}` | không có |

Một số điểm cần sửa trong code:

- **Mẫu detect chứa `/`.** Hiện `FindMarker` chỉ nhận tên file. Phải cho phép đường dẫn con tương đối, nhưng vẫn cấm `..` và đường dẫn gốc như `ParseDetect` đang làm.
- **`make` và mô tả `##`.** Regex sẵn có không lấy được mô tả. Có hai cách: (a) để `make` dùng `reader: "makefile"` (code), hoặc (b) chấp nhận không có mô tả ở v1. **Đề xuất cách (b)** để giữ preset chỉ là dữ liệu. Mô tả bổ sung sau nếu dùng thử thấy cần.
- **`vscode-tasks`.** Lấy `cwd` từ `options.cwd` nếu nó là đường dẫn tương đối và không chứa `${`. Ngược lại dùng gốc. Task có `${...}` trong `command` (ví dụ `${workspaceFolder}`) thì chỉ thay `${workspaceFolder}` bằng `.`. Các biến khác làm task bị bỏ.

### 1B.4 Bộ đọc bằng code: `Core/Workspaces/SourceReaders.cs`

Ba hàm thuần đều nhận `(string root)` và trả `IReadOnlyList<SourceItem>`. Hàm không ném lỗi, gặp file hỏng thì trả danh sách rỗng.

- **`LaunchSettings`:**
  - Duyệt theo chiều rộng tới 3 cấp, bỏ qua các thư mục rác dùng chung với `WorkspaceDetector`. Chuyển danh sách này thành `internal static` để dùng chung.
  - Với mỗi `X/Properties/launchSettings.json`, lấy `profiles` có `commandName == "Project"`.
  - Id là `<tên thư mục project>:<profile>`. Lệnh là `dotnet run --project "<X tương đối>" --launch-profile "<profile>"`.
  - Profile `IIS Express` hoặc `Docker` thì bỏ.
- **`ComposeServices`:**
  - Quét theo dòng, bỏ comment `#`.
  - Tìm dòng `services:` ở cột 0. Thụt lề của dòng khoá đầu tiên sau đó (2 hoặc 4) là mức service. Lấy các khoá đúng mức đó cho tới khi gặp dòng khác rỗng ở cột 0.
  - Sinh `up` (`docker compose up`), `down`, và `up:<svc>` (`docker compose up <svc>`) cho tối đa 10 service.
- **`VsCodeTasks`:** hàm `StripJsonComments` bỏ `//`, `/* */` và dấu phẩy thừa, có xử lý chuỗi chứa `//`. Sau đó dùng `JavaScriptSerializer` và lọc như mục 1B.3.
- **`Glob`** (cho preset `scripts`):
  - Với mỗi folder trong `folders`, chỉ duyệt tới 2 cấp.
  - Id là tên file không có đuôi. Nếu trùng tên thì thêm folder làm tiền tố, ví dụ `tools.reset`.
  - `.ps1` chạy `pwsh -NoProfile -File "<rel>"`. Nếu không có `pwsh` thì dùng `powershell`, chọn lúc đọc bằng `Readiness.OnPath`. `.cmd` và `.bat` chạy thẳng `"<rel>"`.
  - Mô tả lấy từ dòng comment đầu tiên (`#`, `::`, `REM`) trong 5 dòng đầu, bỏ dòng `#!` và `#requires`.

Test (`SourceReadersTests.cs`), mỗi nguồn có ít nhất 3 ca: chuẩn, hỏng hoặc rỗng, và biên.
- launchSettings: có `IIS Express`, có 2 project, nằm sâu 4 cấp (không được lấy).
- compose: thụt 2 và 4 dấu cách, có block `volumes:` cùng mức, có comment, có hơn 10 service.
- tasks.json: có comment, có dấu phẩy thừa, có `//` trong chuỗi, có task kiểu `npm`, có task dùng `${file}`.
- Glob: trùng tên, có `#requires`, có file `.txt` (phải bị bỏ).

### 1B.5 `WorkspaceDetector`: depth 3 và hạn thời gian

- `ParseDetect` cho `depth` từ 0 tới 3.
- `Candidates` duyệt theo chiều rộng tới `depth`. `SkipFolders` thêm `target`, `.venv`, `venv`, `.next`, `out`, cùng mọi thư mục bắt đầu bằng `.` trừ `.vscode` và `.toolbox`.
- `Detect(folder, TimeSpan? budget = null)` mặc định 300 ms. Hết giờ thì dừng và đặt `DetectResult.Truncated`. Giữ overload cũ trả `IReadOnlyList<Detection>` cho `AddWorkspaceSheet` và `AddToolWindow`.
- Test:
  - `Detect` trên repo mẫu trả đúng 6 kind: npm, make, scripts, dotnet-launch, compose, vscode-tasks. Fixture không có `.sln`/`.csproj` ở gốc và không có `.git`, nên không được ra dotnet hay git.
  - Một thư mục có 2.000 thư mục con rỗng bị cắt trước 300 ms. Dùng budget nhỏ trong test để không phụ thuộc tốc độ máy.

### 1B.6 `CommandCategory` (`Core/Workspaces/CommandCategory.cs`)

- `Classify(string id, string command, string sourceKind)` tách token theo `[:\-_./\s]+`, chuyển về chữ thường, và so khớp theo bảng ở technote mục 3.3. Riêng `com\d*` là regex trên từng token.
- Test bảng (`[Theory]`):

| Đầu vào | Kết quả mong đợi |
|---|---|
| `compose:up` | run |
| `setup` | other, không phải run |
| `db:seed` | migrate |
| `dbg` | other |
| `test:e2e` | test |
| `COM3-monitor` | device |
| `lint` | test |
| `publish` | build |
| `reset.ps1` không khớp từ khoá nào | script |

### 1B.7 Readiness cho từng lệnh

Trong `Core/Workspaces/Readiness.cs`:

- `ReadinessIssue` thêm `Code` (string). `Check` hiện có điền `Code` cho từng loại: `missing_workspace`, `missing_tool:<id>`, `install_tool:<id>`, `missing_command:<program>`, `missing_path:<id>`, `broken_profile:<id>`, `broken_workflow:<id>`. Không đổi `Title`, `Detail` hay `Fix`, nên GUI không bị ảnh hưởng.
- `ForCommand(Workspace ws, ToolEntry tool, string cwd, VariableGroup group, Func<string,bool> commandExists)` trả về `(Status, Reason)`:
  - Kiểm thư mục chạy có tồn tại không → `missing_cwd:<rel>`.
  - Dùng lại `CheckTool`, lấy `Code` của issue đầu tiên làm lý do.
  - Với nhóm biến, nếu có biến `Secret` mà `Enc` rỗng → `missing_secret:<name>`. Nếu có biến thường mà `Value` rỗng → `missing_var:<name>`.
  - Dòng lệnh của mục có `Command` (từ `SourceItem`) thì kiểm `FirstToken` bằng `commandExists`. Đây là chỗ báo `make`, `docker`, `pwsh` chưa cài.
- Test: mỗi mã lý do một ca, với `commandExists` giả. Kiểm thêm rằng `Check` cũ cho ra `Title` như trước (hồi quy `ReadinessTests`).

### 1B.8 Golden test và đo thời gian

- Fixture `tests/Toolbox.Tests/Fixtures/sample-repo/` gồm:
  - `package.json` (2 script)
  - `Makefile` (3 target, có `.PHONY` và `_internal`)
  - `src/Api/Properties/launchSettings.json` (2 profile, 1 `IIS Express`)
  - `compose.yaml` (2 service, thụt 2 dấu cách)
  - `.vscode/tasks.json` (có comment, 1 task shell, 1 task npm)
  - `scripts/reset.ps1` (có comment mô tả)
  - `scripts/seed.cmd`
- Fixture phải được chép vào thư mục output. Đặt `CopyToOutputDirectory` trong `Toolbox.Tests.csproj`, hoặc để test chép sang `TempDir`. **Chọn cách chép sang TempDir** để chắc chắn không ghi vào repo.
- `GoldenDiscoveryTests`:
  - Chạy Detect, rồi với mỗi detection gọi `ActionsFor` và `Classify`.
  - Ghi ra dạng text ổn định, mỗi dòng là `kind|id|category|command`, rồi so với `Fixtures/sample-repo.expected.txt`.
  - Thêm một test đo: Detect cùng mọi `ActionsFor` trên fixture phải ≤ 150 ms ở lần chạy thứ hai, đã ấm. Ngưỡng trong test đặt rộng hơn (500 ms) để không chập chờn trên CI. Con số thật ghi vào commit.

### 1B.9 Tài liệu

- README, mục "Giới hạn đã biết":
  - Ghi rõ 5 nguồn mới chỉ có test tự động, chưa thử tay.
  - Ghi rằng tasks.json chỉ nhận task `shell` và `process`.
  - Ghi rằng Makefile chưa có mô tả.
- Cập nhật `docs/design.md`, phần nhận diện thư mục.

---

## Không nằm trong 1A và 1B

- `overview` mới của MCP thuộc 1C. 1B chỉ chuẩn bị `Description`, `Classify`, `ForCommand` và `Code`.
- `.toolbox/workspace.json` (1D) cần ADR trước.
- Relocate làm riêng.
- Workflow, Worktree và Platform không đụng tới.

## Rủi ro đã thấy

| Rủi ro | Cách giảm |
|---|---|
| Nâng cấp catalog làm mất chỉnh sửa của người dùng | Bước 1B.1 làm trước và có test riêng. Luôn có `.bak` |
| `ToolEditWindow` xoá nguồn mới khi lưu | Test ở 1B.2, và thêm `Reader`/`Glob` vào điều kiện "advanced" |
| Gắn nguồn vào `dotnet` làm mất `build`/`test` | Dùng kind riêng `dotnet-launch` |
| Quét depth 3 chậm trên monorepo | Hạn 300 ms, `SkipFolders`, và chỉ preset nào khai depth 3 mới quét sâu |
| Lệnh từ `tasks.json` hay script chứa ký tự nguy hiểm | Bộ lọc ở 1B.2. Mục không qua được thì bỏ |
| Workspace cũ không tự có preset mới | Chấp nhận. Người dùng bấm "Nhận diện lại" (`AddToolWindow`), hoặc agent dùng `attach`. 1C sẽ hiện gợi ý "có N nguồn lệnh chưa gắn" |

## Ước lượng

| Bước | Thời gian |
|---|---|
| 1A | 0,5 ngày |
| 1B.1–1B.2 | 1 ngày |
| 1B.3–1B.5 | 1,5 ngày |
| 1B.6–1B.8 | 1 ngày |
| **Tổng** | **khoảng 4 ngày làm việc** |

---

## Kết quả (2026-11-30)

1A và 1B đã xong trên nhánh `feature/tier1-discovery`. Có 829 test, tất cả pass. Quét repo mẫu mất 9 ms. Quét thử bằng `Toolbox.exe` trên 3 repo thật, mỗi repo 11–24 ms.

Những chỗ làm khác kế hoạch:

- **Bỏ test "khoá phần đóng băng" ở 1A.2.** Kế hoạch ghi việc này là không bắt buộc, nên luật đó chỉ nằm trong technote.
- **Bỏ test trộn ba chiều "agent đổi Reader, GUI đổi Name, giữ cả hai" ở 1B.2.** `ToolStore.MergeFrom` trộn theo cả entry, không theo từng trường: hai bên cùng sửa một tool thì bản của GUI thắng. Hành vi này có từ trước. Thay vào đó là test kiểm rằng `reader`/`glob` có mặt trong JSON chuẩn hoá mà phép trộn dùng để so sánh.
- **`dotnet-launch` nhận diện qua `*.sln`/`*.slnx`/`*.csproj`** (depth 1), rồi bộ đọc tự tìm `Properties/launchSettings.json` tới 3 cấp. Nhận diện trực tiếp theo `launchSettings.json` sẽ đặt thư mục chạy vào project đầu tiên tìm thấy và bỏ sót các project khác.
- **Bộ đọc `glob` làm ở 1B.2**, không phải 1B.4, vì `SourceKind.Glob` cần có cách đọc ngay khi khai báo.
- **Id sinh từ nhãn (launch profile, VS Code task) được bỏ dấu và chuyển chữ thường** bằng `Text.Fold`. Id của script và npm vẫn giữ nguyên tên gốc.
- **Task VS Code có `options.cwd` riêng bị bỏ qua**, chưa ánh xạ sang thư mục chạy.
- **`CommandCategory`:**
  - Lấy từ đầu tiên khớp, tính từ trái sang, thay vì xét theo thứ tự ưu tiên của nhóm. Nhờ vậy `up:db` là run.
  - `run` là từ yếu, chỉ dùng khi không có từ nào khác khớp, nên `run-tests` là test.
  - Thêm `e2e` vào nhóm test.
  - Chỉ truyền `command` cho mục có lệnh riêng.
- **`Readiness.ForCommand` chỉ báo `missing_secret`** khi biến secret chưa có giá trị trên máy này. Không báo `missing_var` cho biến thường để trống, vì nhóm biến không có khái niệm "bắt buộc".
- **Thêm `ToolEntry.IsSourceOnly`.** Tool chỉ là nguồn lệnh (`scripts`, `vscode-tasks`, `dotnet-launch`) không bị thư viện báo thiếu file.
- **Chưa đưa quét ra luồng nền ở GUI.** `AddWorkspaceSheet` và `AddToolWindow` vẫn gọi `Detect` trên luồng giao diện. Hạn 300 ms giữ cho việc này không treo lâu.

## Kết quả bước 1C (2026-11-30)

`overview` đã thành bản đồ lệnh, cùng nhánh `feature/tier1-discovery`. Có 861 test, tất cả pass. Phần lõi nằm ở `Core/Workspaces/CommandMap.cs`, không phụ thuộc MCP; `McpServer.Generic.cs` chỉ lọc, cắt và nhóm.

Những chỗ làm khác technote (mục 3.3):

- **Phiên toàn máy có thêm `overview`.** Technote nói chỉ agent toàn máy được xem thư mục chưa đăng ký, nhưng trước đây phiên toàn máy không có `overview`. Phiên này giờ có 6 công cụ: 5 công cụ thư viện cũ cộng `overview` bắt buộc `path`, chỉ để xem. Bộ 12 công cụ của phiên workspace không đổi.
- **Thư mục chưa đăng ký dùng id `detected:<kind>:<id>`**, không dùng `action:…`. Nếu dùng chung dạng `action:npm:dev`, agent gọi `run` sẽ chạy nhầm lệnh `dev` của binding `npm` ở gốc workspace. `run` từ chối rõ ràng mọi id `detected:…`. Phiên toàn máy vốn không có `run`.
- **Agent của workspace được dùng `path` cho thư mục con** của workspace (monorepo): chỉ xem, gợi ý `attach kind cwd`. Thư mục ngoài workspace thì bị từ chối như technote.
- **Thêm id `tool:<id>`** cho tool thư viện kiểu file (giả lập Modbus, VSPE…), chạy bằng `run type=tool`. Technote chỉ liệt kê `profile`, `stack`, `custom`, `action`. Thứ tự: profile, workflow, lệnh riêng, tool, action.
- **Bỏ action gốc** (lệnh trần kèm `{args}`, ví dụ `dotnet {args}`) khỏi bản đồ. Nó không nói gì thêm và vẫn chạy được bằng `run type=action kind=…`.
- **Thêm `suggestions`**: nguồn lệnh `WorkspaceDetector` tìm thấy trong repo mà workspace chưa gắn, để agent `attach`. Đây là gợi ý "có N nguồn lệnh chưa gắn" đã hẹn ở mục rủi ro của 1B.
- **Thêm mã `not_registered`** cho mục của thư mục chưa đăng ký mà không có lý do nào khác. Có lý do thật (thiếu `make`, thiếu `docker`) thì báo lý do thật.
- **Workflow không khớp nhóm nào thì xếp vào `run`**, vì workflow thường là "bật cả hệ thống".
- **Mô tả của action cần tham số bắt buộc** có thêm "(cần vals: …)", để agent biết phải truyền `vals` mà không phải gọi thêm.
- **`readinessSummary` gồm `ready`, `blocked` (số lệnh bị chặn) và `issues` (mã của `Readiness.Check`)**, thay vì tách "tool thiếu" và "biến thiếu".
