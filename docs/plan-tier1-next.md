# Tầng 1 sau 1C: kế hoạch tiếp và bàn giao cho phiên sau

Cập nhật 2026-11-30, ngay sau khi PR #10 (`feature/tier1-discovery`, bước 1A–1C) được merge vào `main` (`4e0d9c2`).

## Đọc trước

1. `CLAUDE.md`: quy ước, lệnh build và test, luật trộn ba chiều.
2. `docs/TECHNOTE-REARCH-V2.md`: thiết kế Tầng 1. Lộ trình ở mục 5.
3. `docs/plan-tier1-1a-1b.md`: kế hoạch 1A–1B, và hai mục "Kết quả" ghi những chỗ làm khác technote.

`TECHNOTE.REDESIGN.md` ở gốc repo là bản gốc của người dùng. File này cố ý để ngoài git: không commit, không sửa.

## Trạng thái hiện tại

- `main` có đủ 1A, 1B và 1C, với 861 test pass.
- Hai test chạy tiến trình thỉnh thoảng hỏng ngẫu nhiên. Lỗi này có từ trước, không phải do 1A–1C:
  - `StackParallelTests.Run_HaiBuocCungNhom…`
  - `RunTrackerTests.Stop_…`

  Nếu một trong hai hỏng, chạy lại riêng test đó trước khi đi tìm lỗi.
- Phần đã có:
  - Nguồn lệnh mới: `make`, `scripts`, `dotnet-launch`, `compose`, `vscode-tasks`.
  - `CommandCategory` và `Readiness.ForCommand`.
  - `CommandMap` (`Core/Workspaces/CommandMap.cs`) và `overview` của MCP.
  - Id của bản đồ lệnh: `profile:`, `stack:`, `custom:`, `tool:`, `action:kind:id`, và `detected:` (chỉ để xem).
  - Phiên toàn máy có 6 công cụ: 5 công cụ thư viện cũ cộng `overview` (bắt buộc `path`).
- Phần đã thử tay: chạy `Toolbox.exe --mcp` ở phiên toàn máy trên repo mẫu, với `TOOLBOX_DATA` tạm, và quét 3 repo thật.
- Phần **chưa thử tay**:
  - Agent thật (Claude Code, …) dùng `overview` rồi `run` trong phiên workspace.
  - Các luồng GUI của 1B: "Nhận diện lại", sửa tool có nguồn `reader`/`glob`.

## Việc tiếp theo, theo thứ tự

### 1. Dùng thử lần 1: người dùng làm, agent hỗ trợ

Mục tiêu theo technote: dùng bản build thật 1–2 ngày trên 2–3 repo có tool thiết bị (Modbus, VSPE) và agent. Sau đó quyết định có cần 1D hay không.

Agent hỗ trợ bằng các việc sau:

- Build Release và đưa đường dẫn exe cho người dùng: `dotnet build src/Toolbox/Toolbox.csproj -c Release`.
- Đưa cho người dùng danh sách cần thử:
  - Phiên workspace: gọi `overview` một lần, xem mọi lệnh có đúng nhóm và đúng trạng thái không.
  - `run` bằng id lấy từ bản đồ.
  - Gọi `overview path=<thư mục con>` trên monorepo.
  - Phiên toàn máy: gọi `overview path=<repo chưa đăng ký>`.
  - Xem `suggestions` có gợi ý đúng nguồn chưa gắn không.
  - "Nhận diện lại" trên một workspace cũ.
- Ghi từng lỗi vặt thành một mục trong file này, ở mục "Lỗi từ dùng thử". Sửa trên nhánh `feature/tier1-polish`.
- Agent **không** tự chạy app trên `%APPDATA%\Toolbox`. Mọi lần chạy thử của agent phải đặt `TOOLBOX_DATA` trỏ vào scratchpad.

### 2. Relocate (mục 3.4 của technote): làm được ngay, không phụ thuộc dùng thử

Đề xuất nhánh `feature/tier1-relocate`.

1. **Chuẩn bị (đã kiểm 2026-11-30):** GUI hiện **không** ghi `Fingerprint`. Chỉ `Core/AgentTools.cs` gọi `Library.Fingerprint(path)` (`Core/Library.cs:115`). Bước đầu tiên là ghi fingerprint khi thêm hoặc sửa đường dẫn tool trên GUI:
   - Nơi tạo tool trên GUI: `AddToolWindow.xaml.cs`, `Views/LibraryView.xaml.cs`.
   - Nơi đổi đường dẫn tool: `ToolEditWindow`.
   - Tính fingerprint ngoài luồng UI, vì nó cần sha256.
   - `Fingerprint` đã là trường của `ToolEntry`, nên đã nằm trong JSON mà phép trộn so sánh. Cần có test chứng minh điều này.
2. Viết `Core/Relocator.cs`:
   - Tìm theo thứ tự: tên file → kích thước → sha256, chỉ tính hash cho vài ứng viên còn lại.
   - Chỗ tìm:
     - thư mục cha của đường dẫn cũ
     - `Program Files`, `Program Files (x86)`
     - `%LOCALAPPDATA%\Programs`
     - Downloads
   - Có `CancellationToken` và hạn thời gian.
   - Thiết kế để test được: truyền danh sách gốc tìm kiếm vào.
3. Xử lý kết quả:
   - Hash khớp: tự cập nhật `Path`, ghi `changes.log` và backup như mọi lần ghi `tools.json`.
   - Chỉ khớp tên và ProductName: hỏi người dùng.
   - Tool không có fingerprint: chỉ tìm theo tên, và luôn hỏi.
4. Chỗ gọi:
   - Nút trên GUI khi tool báo mất file.
   - Khi `Readiness` báo `missing_tool`. Chỉ gợi ý, không quét tự động lúc mở app.
5. Cập nhật README:
   - Thay bullet "Chưa tìm lại tool khi `path` bị mất bằng `fingerprint`".
   - Ghi rõ phần nào chưa thử tay.

#### Kết quả (2026-11-30, nhánh `feature/tier1-relocate`, chưa commit)

Đã làm, 875 test pass (thêm 14 test trong `RelocatorTests.cs`):

- `Library.FingerprintAfterEdit` quyết định fingerprint khi lưu trên GUI. `ToolEditWindow.OnSave` gọi nó qua `Task.Run`, nên mọi đường thêm hoặc sửa tool trên GUI đều có fingerprint: Thư viện, Thêm tool của workspace, sửa tool trong workspace, chọn app. Đường dẫn không đổi thì giữ fingerprint cũ, không đọc lại file. Đường dẫn mới chưa có trên máy thì cũng giữ fingerprint cũ.
- Test `FingerprintGhiTuGui_ThamGiaTronVoiThayDoiCuaAgent` chứng minh fingerprint tham gia phép trộn hiện tại (trộn theo entry).
- `Core/Relocator.cs`: `Find` (gốc truyền vào, hạn thời gian, `CancellationToken`, sâu 8 cấp, tối đa 5 lần hash, bỏ junction, `node_modules`, `.git`), `DefaultRoots`, `Apply` (đổi `Path`, `store=link`, lưu qua `ToolStore.Save` nên có backup và `changes.log`).
- Nút **Trỏ lại…** ở Thư viện: tìm trước. Khớp hash thì tự trỏ lại. Chỉ cùng tên thì hỏi Có/Không/Huỷ (Không mở hộp chọn file tại thư mục của ứng viên). Không thấy thì mở hộp chọn file như trước.
- Readiness `missing_path`: nút sửa đổi thành "Mở trong Thư viện", lời giải thích nhắc bấm **Trỏ lại**. Hint của MCP `overview` có thêm `missing_path`.

Làm khác kế hoạch:

- Kế hoạch ghi "khi `Readiness` báo `missing_tool`". `missing_tool` nghĩa là tool không còn trong thư viện, nên không tìm lại file được. Mã đúng cho trường hợp này là `missing_path`.
- "Chỉ khớp tên và ProductName: hỏi" chưa làm được đúng nghĩa. File cũ đã mất, và lúc đăng ký không lưu ProductName, nên không có gì để so. Hiện mọi trường hợp chỉ cùng tên đều hỏi, và hiện ProductName cùng phiên bản của file mới để người dùng tự nhận ra. Muốn so thật thì phải lưu ProductName vào `ToolEntry` lúc đăng ký. Đó là trường mới, nên nên làm sau khi đã có trộn theo trường.

Thử trên GUI (2026-11-30, agent dùng UI Automation với chuột thật, `TOOLBOX_DATA` tạm, bản Release):

- Khớp hash: tự trỏ lại ngay, không hỏi, có toast "đúng file cũ".
- Chỉ cùng tên: hộp hỏi Có/Không/Huỷ hiện đường dẫn, ProductName, phiên bản, dung lượng và ngày sửa. Chọn Có thì trỏ lại và ghi fingerprint của file mới.
- Không thấy: mở hộp chọn file tại thư mục gần nhất còn tồn tại. Huỷ thì giữ nguyên.
- `changes.log` có một dòng `gui update` cho mỗi lần trỏ lại, và `backup/` có thêm một bản cho mỗi lần.

Chưa thử: người dùng tự bấm, nhánh Không/Huỷ của hộp hỏi, nút "Mở trong Thư viện" từ ô báo lỗi của workspace.

### 3. ADR-shared-spec: viết nháp, người dùng duyệt

**Đã chốt (2026-11-30):** `docs/architecture/ADR/ADR-008-shared-workspace-spec.md` chuyển sang **Accepted**. Agent quyết định sau khi đánh giá UX trên app thật, theo uỷ quyền của người dùng. Tóm tắt:

- Thêm `key` vào `ToolEntry`. Mỗi máy gắn tool một lần, dùng cho mọi repo.
- Không có lớp đè Local. Giá trị riêng từng máy đi qua nhóm biến và `%NAME%`.
- Agent sửa mục Chung như mục Riêng, có ghi nhật ký và toast.
- Có chia sẻ workflow.
- Không thêm `${NAME}`.

Code 1D vẫn chờ dùng thử lần 1.

- Tạo `docs/architecture/ADR/ADR-008-shared-workspace-spec.md` với trạng thái **Proposed**. ADR này trả lời 7 câu ở mục 3.5 của technote.
- Không viết code 1D trước khi người dùng duyệt.
- Không tự chuyển ADR sang Accepted.
- Câu 1 (khoá tool chia sẻ được) kéo theo việc thêm trường vào `ToolEntry`. Trường mới phải tham gia trộn ba chiều.

### 4. 1D `.toolbox/workspace.json`

Chỉ làm sau khi ADR-008 được duyệt **và** dùng thử lần 1 kết luận là cần.

### 5. Gate 1

Thử tay mọi luồng GUI hiện mới chỉ có test tự động. Danh sách nằm ở mục "Giới hạn đã biết" của README. Chưa qua Gate 1 thì chưa mở Tầng 2.

## Việc còn treo và nợ nhỏ

- **Trộn theo trường cho `tools.json`: đã làm (2026-11-30, nhánh `feature/tier1-relocate`).** Người dùng đã chọn sửa code cho đúng tài liệu. Nay `ToolStore.MergeFrom` trộn theo từng trường khi cả GUI và agent cùng sửa một tool: trường chỉ agent đổi thì lấy của agent, trường GUI đã đổi thì giữ của GUI. Trộn sửa tại chỗ trên đối tượng của GUI. Danh sách các trường lấy bằng reflection trên `[DataMember]` của `ToolEntry`, nên trường thêm sau này (ví dụ ProductName cho Relocate) tự tham gia trộn. Có test chặn trường hợp sót trường (`ToolStoreFieldMergeTests.MoiTruongDuocLuuDeuThamGiaTron`). Giới hạn: trường danh sách hoặc đối tượng (`tags`, `suffixSource`, `setup`) được coi là một giá trị nguyên khối. Hai bên cùng sửa `tags` thì bản của GUI thắng, không gộp tag. Mới có test tự động, chưa thử với agent thật.
- Task VS Code có `options.cwd` riêng đang bị bỏ qua.
- `AddWorkspaceSheet` và `AddToolWindow` vẫn gọi `WorkspaceDetector.Detect` trên luồng UI. Hạn 300 ms giữ cho việc này không treo lâu. Nên chuyển ra nền khi tiện.
- Workspace cũ không tự có preset mới. Người dùng phải bấm "Nhận diện lại", hoặc agent dùng `attach` theo `suggestions` của `overview`.

## Lỗi từ dùng thử

Chưa có lỗi từ dùng thử thật. Hai lỗi dưới đây tìm thấy khi đánh giá UX cho ADR-008 (2026-11-30). Cả hai sửa trên `feature/tier1-polish`, không cần chờ 1D:

- **U1 (đã sửa 2026-11-30, `feature/tier1-polish`):** Readiness ghi "không còn trong thư viện" cả khi máy chưa từng có tool, và nút sửa chỉ là "Mở profile". Nay mỗi tool thiếu chỉ có một dòng "Máy này chưa có tool X", kể các profile và workflow đang dùng nó, và không báo lặp ở từng profile hay workflow. Nút **Gắn tool…** mở hộp chọn một tool trong thư viện hoặc đăng ký mới, rồi `WorkspaceEditor.ReplaceTool` trỏ binding, profile và bước workflow sang tool đó. Chưa có "Tìm trên máy theo tên file", vì binding hiện không lưu tên file; việc này để 1D làm cùng trường `file`.
- **U2 (đã sửa 2026-11-30):** mỗi nhóm biến đang được dùng mà còn secret chưa nhập có một dòng "Nhóm biến X cần nhập …", với nút **Nhập biến** mở tab Biến và đặt con trỏ vào ô giá trị của secret đầu tiên còn thiếu. Profile và workflow chỉ hỏng vì secret đó không bị báo lặp.

Cả hai đã thử trên GUI bằng UI Automation (chuột thật, `TOOLBOX_DATA` tạm, máy B giả lập), với các bước: gắn tool → lỗi biến mất và workspace trỏ đúng tool mới, rồi bấm Nhập biến → con trỏ vào ô "Giá trị secret". Người dùng chưa tự bấm. Luồng "Đăng ký tool mới…" trong hộp Gắn tool chưa được thử.

## Nhắc cho agent phiên sau

- Platform (`platform/`) không được đụng tới trong Tầng 1. Tầng 2 và 3 vẫn đóng băng.
- Mỗi bước nhỏ phải để app chạy được: thêm test, sửa, test xanh. Chỉ commit hoặc push khi người dùng bảo.
- Commit theo Conventional Commits, có scope, viết tiếng Việt. Làm trên nhánh `feature/*`, vào `main` qua PR.
- Không thêm NuGet vào `Toolbox.csproj`.
- Token GitHub của plugin MCP không có quyền tạo PR (lỗi 403), và máy không có `gh`. Push nhánh xong thì đưa người dùng link `.../pull/new/<nhánh>`, kèm tiêu đề và nội dung PR đã soạn.
- Định danh git truyền theo từng lệnh, không sửa git config:
  `git -c user.name=huetruong100802 -c user.email=117697171+huetruong100802@users.noreply.github.com commit …`
