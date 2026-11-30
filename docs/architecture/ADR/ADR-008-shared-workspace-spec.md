# ADR-008: Cấu hình workspace chia sẻ trong repo (`.toolbox/workspace.json`)

- **Trạng thái:** Accepted. Quyết định do agent đưa ra sau khi đánh giá UX, theo uỷ quyền của người dùng ngày 2026-11-30. Muốn xem lại thì đưa về Proposed.
- **Ngày:** 2026-11-30
- **Phạm vi:** app WPF Toolbox (Tầng 1, bước 1D). Không liên quan ToolBox Platform.
- **Nguồn:** `docs/TECHNOTE-REARCH-V2.md` mục 3.5 (7 câu hỏi), `docs/plan-tier1-next.md` mục 3.
- **Điều kiện làm code:** giữ nguyên điều kiện của kế hoạch. 1D chỉ bắt đầu khi dùng thử lần 1 kết luận là cần. ADR này chốt thiết kế, không mở khoá 1D.

## Bối cảnh

Hiện mọi cấu hình workspace (tool gắn, profile, lệnh riêng, workflow, nhóm biến) chỉ nằm trong `%APPDATA%\Toolbox\workspaces.json` của từng máy. Clone repo sang máy khác thì phải dựng lại từ đầu, hoặc gửi gói `.toolbox` qua tay.

Technote đề xuất ba lớp: Discovered (lệnh tự phát hiện, đã có từ 1B), Shared (file trong repo), Local (`%APPDATA%`).

### Đối chiếu với code (commit `e38e5b5`)

1. **Đã có định dạng workspace mang đi được.** `WorkspacePackData` (`Core/Workspaces/WorkspacePack.cs`) là phần workspace trong gói `.toolbox`. Nó đã bỏ đường dẫn máy, đổi `cwd` sang tương đối, và chỉ giữ tên secret. Các luật này đã có test.
2. **Tool được tham chiếu theo id thư viện** (`Profile.Kind`, `StackStep.Kind`, `LibraryBinding.ToolId`). Id của preset catalog (`npm`, `make`, `compose`…) đã ổn định giữa các máy. Id của tool tự thêm là slug sinh từ tên lúc tạo, có thể có hậu tố `-2`, nên chỉ đúng trên máy đã tạo nó.
3. **Không có cú pháp `${NAME}`, nhưng `%NAME%` đã chạy được.**
   - Lệnh nền chạy qua `cmd.exe /c` với môi trường đã có biến của nhóm biến, nên `%NAME%` trong **lệnh riêng** được mở rộng (`VariableRunTests`).
   - **Tham số thêm** của profile thì chặn ký tự `%` (`CommandBuilder.CheckExtraArgs`).
   - Profile có cặp **hỏi lúc chạy** (`ParamPair.Ask`).

## Đánh giá UX

Cách đánh giá: dựng hai thư mục dữ liệu tạm và chụp app thật (bản Release, `tools/shoot.ps1`).

- **Máy A (người tạo):** repo mẫu, tool thư viện EasyModbus Sim, 2 profile, 1 lệnh riêng, 1 workflow 3 bước có nhóm song song, nhóm biến có secret.
- **Máy B (người clone về):** cùng workspace, nhưng thư viện chưa có EasyModbus và secret chưa nhập. Đây là đúng trạng thái mà 1D sẽ tạo ra.

Những gì thấy được:

| # | Quan sát | Hệ quả cho thiết kế |
|---|---|---|
| O1 | Ô **Chưa sẵn sàng** của tab Chạy đã liệt kê đúng từng thứ thiếu, kèm nút sửa. Máy B thấy ngay profile và bước workflow nào hỏng | Không cần màn hình "nhập cấu hình" riêng. Nhận cấu hình chung là đổ mục vào workspace, rồi Readiness nói còn thiếu gì |
| O2 | Máy B nhận câu "Tool "easymodbus-sim" **không còn** trong thư viện", và nút duy nhất là **Mở profile**. Chữ "không còn" sai, vì máy B chưa bao giờ có tool này. Người dùng cũng không có đường nào để gắn tool. Gói `.toolbox` nhận về hiện cũng gặp đúng lỗi này | Phải có hành động **Gắn tool…**: chọn tool trong thư viện, tìm trên máy theo tên file, hoặc đăng ký mới. Hành động này cần một khoá để ghi nhớ lựa chọn (D1) |
| O3 | Thứ thực sự khác giữa các máy là cổng COM, chuỗi kết nối, mật khẩu. Nhóm biến đã giữ giá trị riêng từng máy, và `%NAME%` đã chạy trong lệnh riêng | Không cần lớp đè Local chung chung. Giá trị riêng của máy đi qua nhóm biến hoặc cặp hỏi lúc chạy (D2) |
| O4 | Tab **Chia sẻ** đã có sẵn cách chọn: tick workflow thì profile, tool và lệnh riêng nó dùng được chọn theo, và có khung "Gói sẽ có" | Đưa vào repo dùng lại đúng màn hình này, chỉ thêm một nút. Người dùng không phải học khái niệm mới (U4) |
| O5 | Máy A: secret chưa nhập thì chặn cả workflow, và nút sửa là "Mở profile" thay vì "Nhập biến". Trên máy B, sau mỗi lần clone **luôn** gặp trường hợp này | Nút sửa của lỗi thiếu secret nên mở thẳng tab Biến (U2). Đây là lỗi nhỏ có sẵn, sửa được không cần 1D |
| O6 | Agent hiện được tự do thêm, sửa, xoá profile, lệnh riêng và workflow trong workspace. Chỉ tool thư viện, thứ ảnh hưởng mọi workspace mà không ai thấy, mới phải qua đề xuất | Quyết định quyền của agent với file chia sẻ phải dựa trên rủi ro thật, không chỉ dựa trên chữ "chung" (D2) |

## Quyết định

| # | Câu hỏi | Quyết định | Lý do UX | Xem lại khi |
|---|---|---|---|---|
| D1 | Khoá tool chia sẻ được | **Thêm trường tuỳ chọn `key` vào `ToolEntry`.** Mỗi mục `tools` trong file chia sẻ có `key`, `name` (tên hiển thị) và `file` (tên file chính, chỉ để gợi ý). Thứ tự tìm trên máy nhận: preset catalog theo `kind` → tool có `key` → tool có `id` bằng giá trị đó. Không thấy thì Readiness báo "Máy này chưa có tool *EasyModbus Sim*" với nút **Gắn tool…**, gồm ba cách: chọn từ thư viện, **Tìm trên máy** (dùng `Relocator` theo `file`), hoặc đăng ký mới. Chọn xong thì Toolbox ghi `key` vào tool đó, nên **mỗi máy chỉ phải gắn một lần cho mọi repo**. Lúc đưa vào repo, tool chưa có `key` được ghi `key = id` để sau này đổi tên tool cũng không gãy. Người dùng không phải tự gõ `key`; trường này chỉ hiện ở phần nâng cao của form sửa tool. Không có `minVersion` | Nếu chỉ dùng `id`, máy B đã đăng ký tool tên "EasyModbus" (id `easymodbus`) thì không có cách nào khớp với `easymodbus-sim`, trừ khi đổi id, mà id thì không sửa được. Ánh xạ theo từng workspace thì bắt người dùng gắn lại ở mọi repo. Không dùng fingerprint làm khoá, vì tool lên bản mới là hash đổi | Cần ràng buộc phiên bản tool |
| D2 | Sửa mục chung ghi vào đâu | **Không có lớp đè Local trong v1.** Mỗi mục là **Chung** (nằm trong file của repo) hoặc **Riêng** (chỉ trên máy này). Sửa mục Chung thì ghi thẳng vào `.toolbox/workspace.json`. Form sửa luôn hiện dòng "Chung: lưu vào .toolbox/workspace.json, commit để đồng đội nhận". Không hỏi xác nhận mỗi lần lưu: file nằm trong git nên `git diff` và `git checkout` là cách xem và hoàn tác. Giá trị riêng của từng máy đi qua nhóm biến (giá trị luôn ở Local, secret mã hoá DPAPI) và `%NAME%` trong lệnh riêng, hoặc cặp hỏi lúc chạy. **Agent sửa mục Chung theo đúng luật như mục Riêng** (phạm vi, chế độ chạy), không phải qua đề xuất. Mỗi lần ghi có cờ `shared` trong `activity.jsonl`, và GUI hiện toast "Agent *X* đã sửa cấu hình chung (chưa commit)". Chỉ người mới được **tạo** file chia sẻ lần đầu, và chỉ người mới được chuyển mục Riêng thành Chung | Hộp hỏi "đè trên máy này hay sửa repo" mỗi lần lưu là ma sát, lại bắt người dùng hiểu khái niệm "bản đè" mà app chưa từng có. Hộp hỏi lặp lại thì người ta bấm qua theo thói quen, nên không bảo vệ được gì. Lớp đè còn sinh ra "bản đè mồ côi" khi upstream xoá mục. Đề xuất (proposal) tồn tại vì tool thư viện ảnh hưởng mọi workspace mà không ai thấy. File trong repo thì hiện trong git và qua review code, giống mã nguồn mà agent vẫn sửa hằng ngày. Bắt qua đề xuất sẽ làm cùng lệnh `save` lúc chạy lúc không, tuỳ mục đó là Chung hay Riêng | Dùng thử cho thấy cần đè tham số theo máy mà nhóm biến không giải quyết được |
| D3 | Theo dõi file trong repo | Mỗi workspace đang mở có một watcher trên `.toolbox/` (debounce 300 ms, như `StoreWatcher`). File đổi từ ngoài (`git pull`) thì tải lại, và hiện **banner nhẹ, không modal**: "Cấu hình chung vừa đổi: thêm 1 profile, sửa 1 workflow". GUI ghi file chia sẻ thì cũng đi qua đọc → trộn ba chiều theo mục (dùng lại `WorkspaceStore.MergeList`) → ghi, để không đè thay đổi vừa kéo về. **Trộn ba chiều trong `%APPDATA%` giữ nguyên** | Modal mỗi lần `git pull` sẽ cắt ngang công việc. Banner kèm tóm tắt đủ để người dùng biết vì sao danh sách đổi | — |
| D4 | Workflow | **Có chia sẻ workflow.** `StackStep` là danh sách phẳng, `group` chỉ là một số nguyên, nên ghi được nguyên vẹn. Bước trỏ tool bằng `key`. Workflow vẫn đóng băng: chỉ ghi và đọc định nghĩa, không thêm tính năng chạy | Ở máy A, "Chạy hết" là thứ đáng giá nhất để mang sang máy khác. Thiếu nó thì file chia sẻ chỉ còn nửa giá trị. Ghi ra file không phải là tính năng mới của Workflow | Workflow mở băng |
| D5 | `dependsOn` và trường lạ | Không có `dependsOn`. `schemaVersion: 1`. Trường đã biết là chưa hỗ trợ (`dependsOn`, `minVersion`) thì báo **lỗi**. Trường lạ khác thì báo **cảnh báo** trên ô Chưa sẵn sàng và trong `overview`. File có `schemaVersion` lớn hơn bản app hiểu thì chỉ báo "Cần Toolbox mới hơn" và không đọc | Trường bị lặng lẽ bỏ qua làm người dùng tưởng nó chạy | Tăng `schemaVersion` |
| D6 | Biến và validator | **Không thêm cú pháp `${NAME}`.** Dùng `%NAME%` đang chạy được trong lệnh riêng, và ghi rõ điều này trong README. Nhóm biến trong file chỉ có tên biến, giá trị mặc định của biến thường, và cờ secret. Validator **chặn (lỗi)**: giá trị hoặc `enc` của secret, agentId, đường dẫn nằm trong thư mục người dùng của máy tạo (`C:\Users\<tên>\…`), `cwd` thoát khỏi repo (`..`), id rỗng hoặc trùng (`WorkspacePackData.Validate`). Validator **cảnh báo**: đường dẫn tuyệt đối khác, đường dẫn UNC. **Cho phép** `%USERPROFILE%`, `%LOCALAPPDATA%` và các biến môi trường khác, vì chúng tự đúng trên từng máy | Cú pháp thứ hai cho cùng một việc sẽ làm người dùng phải chọn. Technote đề nghị chặn `%USERPROFILE%`, nhưng chặn vậy là sai: đó chính là cách viết đường dẫn mang đi được. Thứ cần chặn là đường dẫn đã mở rộng, vừa làm lộ tên máy vừa không chạy được ở máy khác | Có nhu cầu tham số hoá tham số profile |
| D7 | File của IDE và agent | File MCP của IDE (`.mcp.json`…) vẫn vào `.git/info/exclude` (`JsonFileClient`). `.toolbox/workspace.json` là file **để commit**. Toolbox không tạo file nào khác trong repo, và quét thư mục vẫn chỉ đọc | — | — |

### Quyết định UX đi kèm

- **U1. Gắn tool thiếu.** Readiness đổi chữ thành "Máy này chưa có tool *X*" khi mục đến từ cấu hình chung hoặc từ gói. Nút sửa là **Gắn tool…** như ở D1. Sửa câu "không còn trong thư viện" cho đúng hoàn cảnh được ngay, không chờ 1D.
- **U2. Nút sửa lỗi thiếu secret** mở thẳng tab **Biến** và đặt con trỏ vào biến cần nhập, không mở profile. Sửa được ngay, không chờ 1D.
- **U3. Nhận cấu hình khi thêm workspace.** Thêm workspace mà thư mục có `.toolbox/workspace.json` thì `AddWorkspaceSheet` hiện "Repo có cấu hình chung: 2 profile, 1 workflow, cần 1 tool, 1 secret" và tự áp, không hỏi thêm. Workspace đã có từ trước mà file mới xuất hiện (sau `git pull`) thì hiện banner **Dùng cấu hình chung của repo** với nút Dùng / Để sau. Mục có cùng id thì lấy bản trong file, nhưng chỉ khi mục Local không khác bản đó. Khác thì giữ cả hai và đánh dấu trùng.
- **U4. Đưa vào repo.** Tab **Chia sẻ** thêm nút **Đưa vào repo** cạnh **Chia sẻ**, dùng cùng lựa chọn và cùng khung "Gói sẽ có". Lần đầu, nút này tạo file và hiện đường dẫn file kèm lời nhắc commit. Mục Chung có nhãn **Chung** ở tab Chạy và Workflow. Menu của mục có **Bỏ khỏi repo**: mục chuyển thành Riêng, giữ nguyên trên máy này.

### Định dạng

Định dạng dựa trên `WorkspacePackData`:

- Thêm `schemaVersion` và `tools` (`key`, `name`, `file`).
- Tham chiếu tool bằng `tool: "<key>"`.
- Bỏ `requiredKinds`, vì mọi khoá không giải được đều là tool thiếu.

Nội dung file dựng bằng `WorkspacePack.BuildData`, nên các luật bỏ đường dẫn máy và bỏ giá trị secret dùng chung với gói.

```json
{
  "schemaVersion": 1,
  "tools": [ { "key": "easymodbus-sim", "name": "EasyModbus Sim", "file": "EasyModbusServerSimulator.exe", "args": "-p 502" } ],
  "customs": [ { "id": "plc-com", "label": "PLC qua COM", "commandLine": "modpoll -m rtu -p none %PLC_COM% 1", "cwd": "." } ],
  "profiles": [ { "id": "api", "label": "API", "tool": "dotnet-launch", "action": "Api:https", "variableGroup": "dev" } ],
  "stacks": [ { "id": "full", "label": "Chạy hết", "steps": [ { "tool": "compose", "action": "up", "group": 1 }, { "profile": "api", "group": 1 } ] } ],
  "variableGroups": [ { "id": "dev", "label": "Dev", "variables": [ { "name": "PLC_COM", "value": "COM3" }, { "name": "DB_PASSWORD", "secret": true } ] } ]
}
```

Ví dụ trên minh hoạ định dạng, chưa phải schema chốt. Schema chốt khi làm 1D.

## Hệ quả

- Clone repo sang máy khác thì Toolbox nhận cấu hình chung, và ô Chưa sẵn sàng chỉ còn những việc riêng của máy: gắn tool (mỗi tool một lần cho mọi repo) và nhập secret. Đây là điều kiện xong của 1D.
- `ToolEntry` có thêm trường `key`, tự tham gia trộn theo trường (`ToolStore.PersistedFields`, test `MoiTruongDuocLuuDeuThamGiaTron`).
- Không có lớp đè Local, nên không có bản đè mồ côi và không phải trộn giữa các lớp. Đổi lại, muốn tham số khác nhau giữa các máy thì phải đặt nó vào nhóm biến hoặc cặp hỏi lúc chạy.
- MCP vẫn đúng 12 tool. `overview` thêm `shared: true` cho mục Chung, kèm cảnh báo của validator. Agent dùng `save` như cũ.
- Mỗi workspace đang mở thêm một watcher, phải tắt khi đóng workspace.
- U1 và U2 sửa được ngay trên nhánh `feature/tier1-polish`, không cần chờ 1D.

## Phương án đã loại

- **Lớp đè Local (bản nháp trước của ADR này):** sinh hộp hỏi hai lựa chọn mỗi lần lưu và sinh bản đè mồ côi. Nhu cầu thật (giá trị riêng từng máy) đã có nhóm biến lo.
- **Agent sửa file chia sẻ phải qua đề xuất:** làm cùng một lệnh lúc chạy lúc không. Rủi ro đã có git và review code che.
- **Chỉ dùng `id`:** không khớp được tool đã đăng ký dưới tên khác, và id không sửa được.
- **Schema riêng theo `WORKSPACE_MODEL.md`:** là mô hình của Platform, sẽ thành cơ chế thứ hai.
- **`.toolbox/local.json` trong repo:** tách dữ liệu máy ra hai nơi.
- **Cú pháp `${NAME}`:** trùng việc với `%NAME%` đang chạy được.
