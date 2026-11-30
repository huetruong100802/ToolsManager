# Toolbox

> Danh sách công cụ dùng chung cho Windows: đăng ký tool ở bất kỳ đâu, chạy từ một chỗ, đóng gói gửi đồng đội, và để AI agent tìm, chạy, đăng ký và sửa tool qua MCP.

![Platform](https://img.shields.io/badge/platform-Windows-0078D6)
![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4)
![MCP](https://img.shields.io/badge/MCP-stdio-7C3AED)

![Thư viện tool: mỗi dòng gọn với ghim, menu … và nút Chạy](docs/images/main-window.png)

Tool thường nằm rải rác: phần mềm trong `Program Files`, bản tải về trong `Downloads`, script do agent tạo. Bạn phải nhớ đường dẫn mới dùng được, và gửi cho đồng đội thì rất phiền. Toolbox gom tất cả vào một danh sách. Toolbox không sửa file gốc của tool, và không bao giờ xoá file gốc. Xoá một tool khỏi danh sách chỉ là xoá một dòng trong `tools.json`.

Toolbox là một file `Toolbox.exe` khoảng 1 MB, viết bằng WPF trên .NET Framework 4.8 có sẵn trong Windows. Người dùng không phải cài thêm gì để chạy.

---

## Mục lục

- [Tính năng](#tính-năng)
- [Bắt đầu nhanh](#bắt-đầu-nhanh)
- [Sử dụng](#sử-dụng)
- [Kết nối AI agent (MCP)](#kết-nối-ai-agent-mcp)
- [Dữ liệu và sao lưu](#dữ-liệu-và-sao-lưu)
- [Cấu trúc mã nguồn](#cấu-trúc-mã-nguồn)
- [Giới hạn đã biết](#giới-hạn-đã-biết)
- [Tài liệu liên quan](#tài-liệu-liên-quan)
- [Giấy phép](#giấy-phép)

## Tính năng

| Nhóm | Làm được gì |
|---|---|
| **Đăng ký** | Bấm **+ Thêm tool** hoặc kéo thả file/thư mục vào cửa sổ. Tên và thông tin version được điền sẵn từ file `.exe`. |
| | **App đã cài…**: chọn app từ shortcut Start Menu (có icon, tìm không cần gõ dấu). Shortcut MSI như Office được phân giải ra file `.exe` thật. |
| | Kéo thả file `.lnk` để đăng ký file mà shortcut trỏ tới. |
| **Quản lý** | Tìm theo tên, mô tả, tag (không phân biệt dấu), lọc theo tag. |
| | Double-click hoặc bấm ▶ để chạy. File `.ps1` được chạy qua `pwsh` hoặc `powershell`. |
| | Mở thư mục chứa tool, sửa, bỏ khỏi danh sách. Tool có đường dẫn không còn tồn tại được đánh dấu ⚠ kèm nút **Trỏ lại đường dẫn**. |
| **Đóng gói** | Tick nhiều tool, bấm **Đóng gói** để ra một file `.toolbox` (zip). Trước khi nén, Toolbox hiện tổng dung lượng và danh sách thư mục sẽ lấy, để không vô tình nén cả `Downloads`. |
| **Nhận gói** | Bấm **Nhận gói**, kéo thả, hoặc double-click file `.toolbox`. Chọn tool cần nhập, xử lý trùng `id` (thay thế, giữ cả hai, hoặc bỏ qua). |
| | Chặn file có đường dẫn thoát ra ngoài thư mục đích (zip-slip). Cảnh báo khi gói chứa `.exe` hoặc script. |
| **Bộ cài** | Gửi kèm file cài đặt (`pack=setup`) cho app cần driver. Bên nhận thấy thẻ cam **Chưa cài trên máy này** và nút **Cài đặt**. Toolbox không cài ngầm: UAC và các bước cài do người dùng tự bấm. |
| **AI agent (MCP)** | `Toolbox.exe --mcp` chạy MCP server qua stdio, không mở cửa sổ. Trong workspace agent thấy **12 công cụ cố định** (`overview`, `search`, `get`, `save`, `delete`, `attach`, `run`, `logs`, `propose`…), nên workspace có 5 hay 500 profile vẫn vậy. `overview` trả bản đồ lệnh theo nhóm, mỗi lệnh có id chạy thẳng bằng `run` và lý do nếu bị chặn. Agent thêm, sửa, xoá lệnh riêng, profile, workflow trong workspace tuỳ ý. |
| | Trang **Agent**: mỗi kết nối là một agent có tên, phạm vi (một workspace hoặc toàn máy) và quyền chạy. Agent muốn sửa hoặc xoá tool dùng chung thì gửi **đề xuất**, bạn duyệt ở tab **Chờ duyệt**. Tab **Nhật ký** ghi mọi việc agent làm. |
| **Workspace** | **+ Thêm workspace** và chọn một thư mục dự án. Toolbox quét `.sln`, `.git`, `angular.json`, `package.json`, `Makefile`, script trong `scripts/` và `tools/`, `Properties/launchSettings.json`, file compose và `.vscode/tasks.json` rồi gợi ý tool, kèm lý do bằng tiếng Việt. Lệnh đọc thẳng từ các file đó mỗi lần mở, không phải nhập lại. |
| | Mỗi workspace có một tab cho từng tool đã gắn, tab **Lệnh riêng** và tab **Workflow**. Mọi tool là một tool trong **Thư viện** (lệnh gốc hoặc file chạy), nên tool nào cũng có bảng lệnh (nút **Lệnh…**), chạy được lệnh gốc hoặc một lệnh, và tạo được profile. Nút **Thêm tool** cho chọn từ thư viện, nhận gợi ý từ thư mục dự án (.NET, git, Angular, npm, make, script, launch profile, Docker Compose, VS Code task), hoặc **Đăng ký tool mới…** bằng đúng form của Thư viện. Lệnh hay dùng lưu thành **profile** để chạy lại đúng tham số và cổng. |
| | Tab đầu tiên **Chạy** gom mọi workflow và profile của workspace, có ô tìm profile, bấm **Chạy** là chạy. Cột trái có ô tìm workspace (từ 6 workspace trở lên) và **Ghim lên đầu** (chuột phải vào workspace). |
| | Tác vụ chạy **ngầm**: ẩn cửa sổ, ghi log, tự bắt cổng từ output. **Trang chủ** và tab **Tác vụ** cho biết đang chạy gì; có **Xem log**, **Dừng**, **Chạy lại**. |
| | **Worktree…** tạo worktree mới, đưa các file local không commit (lockfile, file môi trường) vào và chạy lệnh cài đặt. |
| **Nhóm biến** | Tab **Biến** của workspace giống *Library › Variable groups* của Azure DevOps: tạo nhóm biến môi trường (có secret), gắn vào lệnh đã ghim để cùng một lệnh chạy với chuỗi kết nối A hay B. Secret mã hoá bằng Windows DPAPI, không xem lại được, tự che trong log. Agent chỉ thấy tên biến và gắn nhóm vào lệnh, không đọc được giá trị nào. |
| **Cài vào máy** | Không cần quyền admin. Copy vào `%LOCALAPPDATA%\Programs\Toolbox`, tạo shortcut Start Menu, gắn đuôi `.toolbox`, và ghi một mục trong **Settings › Apps › Installed apps** để gỡ như mọi app khác (`Toolbox.exe --uninstall`; dữ liệu của bạn được giữ lại). |
| **Thư viện lớn** | Thư viện cả nghìn tool vẫn mở trong khoảng một giây: danh sách ảo hoá, icon nạp nền và nhớ lại, file được kiểm ở luồng nền. Sắp xếp theo tên, dùng gần đây hoặc ghim trước; bấm **n tool không tìm thấy file** để chỉ xem tool lỗi, rồi **Trỏ lại…** để chọn lại file. Chuột phải vào một dòng để chạy, ghim, sao chép đường dẫn, sửa, xoá. |
| **Một cửa sổ** | Mở Toolbox lần nữa (hoặc double-click file `.toolbox`) khi app đang chạy thì cửa sổ đang mở được đưa lên trước và nhận file đó, không mở cửa sổ thứ hai. Cửa sổ nhớ vị trí và kích thước lần trước. |
| **An toàn dữ liệu** | Sao lưu `tools.json` trước mỗi lần thay đổi danh sách (giữ 50 bản mới nhất). Ghi nhật ký `changes.log` gồm nguồn (GUI hoặc MCP). Mọi lần ghi giữ mutex để không ghi chồng nhau. |

### Luồng đóng gói và nhập gói

![Luồng đóng gói và nhập gói: chọn tool, đóng gói, gửi đi, nhập gói, cài và chạy](docs/images/flow-pack-import.svg)

## Bắt đầu nhanh

### Yêu cầu

- **Để chạy:** Windows 10 bản 1903 trở lên hoặc Windows 11. Không cần cài thêm gì.
- **Tuỳ chọn:** PowerShell 7 (`pwsh`) hoặc Windows PowerShell nếu chạy file `.ps1`.
- **Để build:** .NET SDK (đã build và test với .NET SDK 10.0.401) và .NET Framework 4.8 targeting pack.

### Tải bản dựng sẵn

Không cần clone repo hay cài SDK. Tải `Toolbox.exe` từ bản [Release](https://github.com/huetruong100802/ToolsManager/releases/latest):

```powershell
iwr https://github.com/huetruong100802/ToolsManager/releases/latest/download/Toolbox.exe -OutFile Toolbox.exe
.\Toolbox.exe
```

Kiểm tra file tải về (tuỳ chọn): so `(Get-FileHash Toolbox.exe).Hash` với nội dung `Toolbox.exe.sha256` cùng trang Release.

Người bảo trì phát hành bản mới bằng cách đẩy tag: `git tag v1.0.0; git push origin v1.0.0`. Workflow `.github/workflows/release.yml` sẽ test, build và tạo Release.

### Build

```powershell
git clone https://github.com/huetruong100802/ToolsManager.git
cd ToolsManager
dotnet build src/Toolbox/Toolbox.csproj -c Release
# Kết quả: src\Toolbox\bin\Release\net48\Toolbox.exe
```

### Chạy

- Double-click `Toolbox.exe`, hoặc
- Bấm **Cài vào máy** trong banner để cài cho người dùng hiện tại. Sau đó mở Toolbox từ Start Menu.

### Chụp ảnh các màn hình

```powershell
pwsh -NoProfile -File tools/shoot.ps1                       # dữ liệu mẫu = %APPDATA%\Toolbox, ảnh ở %TEMP%\toolbox-shots
pwsh -NoProfile -File tools/shoot.ps1 -Source D:\mau -Out D:\anh
```

Script chạy `Toolbox.exe` với `TOOLBOX_DATA` trỏ vào **bản sao** của thư mục dữ liệu (không đụng dữ liệu thật), bấm từng trang và tab bằng UI Automation rồi lưu PNG ở thư mục ngoài repo. Mỗi lần chụp đủ hai theme (`light-*`, `dark-*`) và máy trắng (`blank-light-*`, `blank-dark-*`). Giữ cửa sổ Toolbox ở màn hình chính và đừng đụng chuột, bàn phím trong lúc chụp.

### Chạy test

```powershell
dotnet test tests/Toolbox.Tests/Toolbox.Tests.csproj
```

Bộ test xUnit gồm 745 test, bao phủ danh tính agent, đề xuất, nhật ký, bộ công cụ MCP gom, đóng gói, chạy tool, MCP server, workspace (phát hiện, cổng, workflow, worktree), thư viện, cài đặt, shortcut và kết nối Claude Code. Test dùng thư mục tạm, không dùng `%APPDATA%\Toolbox`.

## Sử dụng

### Đăng ký tool

1. Bấm **+ Thêm tool**, hoặc kéo file/thư mục vào cửa sổ.
2. Form điền sẵn tên. Thêm mô tả và tag, rồi bấm **Lưu**.
3. Với app đã cài, bấm **App đã cài…** và chọn app trong danh sách.

App nằm trong `Program Files` được gợi ý `pack=none`. Nếu muốn gửi kèm bộ cài, đổi sang **Kèm bộ cài** và chọn file cài đặt.

### Đóng gói và nhập gói

Đóng gói tạo một file `<tên>.toolbox` có cấu trúc như sau:

```
toolbox-pack.json      # các tool đã chọn, đường dẫn đổi thành đường dẫn tương đối
modbus-sim/…           # nội dung theo chế độ pack
vspe/SetupVSPE.msi     # pack=setup: chỉ có file bộ cài
```

Chế độ `pack` quyết định gói chứa gì:

| `pack` | Gói chứa | Dùng khi |
|---|---|---|
| `folder` (mặc định) | Cả thư mục chứa file | Tool portable |
| `file` | Chỉ file chính | Script đơn lẻ |
| `none` | Chỉ thông tin trong manifest | Người nhận tự cài app |
| `setup` | File bộ cài `.exe` / `.msi` | App cần driver, copy thư mục đã cài không chạy được |

### Chạy tool

Double-click hoặc bấm ▶. Nút **📁** mở thư mục chứa tool. Tham số mặc định (`args`) được dùng mỗi khi chạy, trừ khi agent truyền `args` khác qua MCP.

### Workspace

Workspace là một thư mục dự án, ví dụ repo Angular hoặc solution .NET. Bấm **+ Thêm workspace** ở cột trái, chọn thư mục, rồi nhận tool gợi ý hoặc bấm **+ Thêm tool** để gắn thêm. Mỗi lệnh có thể bấm **Lưu profile** để giữ lại cách chạy hiện tại, kèm tham số và cổng.

![Tab Workflow của workspace: thêm workflow, nhờ agent dựng hoặc dựng bằng sơ đồ](docs/images/workspace.png)

Tab **Workflow** gom nhiều lệnh thành một chuỗi, ví dụ bật API, chờ cổng mở, rồi mới bật web. Mở app là vào **Trang chủ**: việc cần bạn xử lý (đề xuất của agent chờ duyệt, tác vụ lỗi, thứ mất đường dẫn), thứ đang chạy, và chỗ để tiếp tục; lần đầu có ba bước làm quen. **Ctrl+K** tìm và chạy mọi thứ từ bất kỳ trang nào.

![Trang chủ: ba bước làm quen, thẻ từng workspace kèm lệnh chạy được](docs/images/overview.png)

#### Workflow nâng cao (workflow v2)

Thiết kế ở [ADR-009](docs/architecture/ADR/ADR-009-workflow-v2.md), kế hoạch ở [docs/plan-workflow-v2.md](docs/plan-workflow-v2.md). Workflow cũ không đổi gì; các tính năng dưới đây là tuỳ chọn, đặt trong **Sửa dạng danh sách** (menu ⋯ của workflow).

- **Chờ dòng log:** bước chọn *Chờ dòng log*, điền chuỗi cần thấy (so khớp chứa, không phân biệt hoa thường). Thấy dòng đó thì bước xong. Dùng cho dịch vụ không mở cổng.
- **Hạn chờ riêng** (giây, tối đa 86400) cho từng bước; quá hạn thì bước lỗi.
- **Chạy theo phụ thuộc:** bật ô *Chạy theo phụ thuộc*, mỗi bước ghi số các bước nó phải chờ ở ô *Chạy sau bước* (chỉ trỏ tới bước đứng trước). Bước để trống chạy ngay, nên các nhánh độc lập chạy song song. Workflow bật chế độ này sửa bằng dạng danh sách, không sửa bằng sơ đồ.
- **Truyền giá trị giữa bước:** ô *Xuất biến* khai tên biến (vd `API_URL`). Tác vụ in một dòng `::toolbox-set-env::API_URL=http://localhost:5000` thì các bước chạy sau nhận `%API_URL%`. Tên chưa khai báo bị bỏ qua. Giá trị không được chứa `& | < > ^ " %`, ký tự điều khiển, và dài tối đa 1024 ký tự; vi phạm thì bước lỗi. Nhóm biến thắng khi trùng tên. **Không dùng để truyền secret**: giá trị nằm trong log và trong danh sách tiến trình.
- **Khi workflow lỗi:** *Giữ các tác vụ đã bật để xem log* (mặc định) hoặc *Dừng các tác vụ do lần chạy này bật*. Lần chạy bị người dùng dừng, và tác vụ có sẵn từ trước, không bị đụng.
- **Chia sẻ:** gói `.toolbox` và nhập vào workspace mang đủ các trường trên.
- **MCP:** vẫn 12 công cụ. `save type=stack` nhận `graph`, `onFail` và mỗi bước nhận `waitLog`, `timeout`, `id`, `needs`, `exports`; `get type=stack` trả lại các trường đó, `run_status` hiện biến đã xuất.

#### Sơ đồ chạy và chạy một phần

Thiết kế ở [ADR-010](docs/architecture/ADR/ADR-010-workflow-graph-ui.md). Mỗi thẻ workflow có nút **Sơ đồ** (hoặc menu ⋯ › *Xem sơ đồ chạy…*). Cửa sổ sơ đồ vẽ các bước thành nút nối theo phụ thuộc, mỗi nhánh một làn; workflow theo đợt cũ cũng vẽ được. Trong lúc chạy, nút đổi màu theo trạng thái (chờ, đang chạy kèm thời gian, xong, lỗi) và dây sáng theo bước đã xong.

- **Chạy tới bước này:** bấm một nút rồi bấm nút cùng tên ở panel bên phải (hoặc chuột phải vào nút). Chỉ bước đó và các bước nó cần chạy; phần còn lại báo *không thuộc phần chạy* và không bị kiểm cổng hay thư mục. Rê chuột lên một nút để xem trước phần sẽ chạy (phần còn lại mờ đi).
- **Mở log** của bước từ panel. Sơ đồ chỉ xem và chạy; sửa workflow vẫn bằng form hoặc sơ đồ cũ (dấu +).
- **MCP:** `run type=stack` (và `run_stack`) nhận `to`: danh sách id hoặc số bước (bắt đầu từ 1); `run_status` trả `skipped` cho bước không chạy.

Thiết kế tiếp ở [ADR-011](docs/architecture/ADR/ADR-011-workflow-edit-presets.md):

- **Sửa trên sơ đồ:** nút **Sửa sơ đồ** trong cửa sổ sơ đồ. Bấm một bước để đổi điều kiện chờ, dòng log, hạn chờ, biến xuất, số lần thử lại, và tick các bước nó phải chờ; dời lên xuống, xoá, **+ Thêm bước** từ profile hoặc lệnh riêng. **Lưu** ghi vào workflow, **Huỷ sửa** bỏ thay đổi. Workflow theo đợt cũ được đổi sang phụ thuộc tương đương khi lưu (hành vi không đổi).
- **Đổi profile cho một bước:** chọn bước, chọn profile khác ở ô *Chạy bằng profile khác*, rồi chạy. Chỉ lần chạy đó đổi; workflow đã lưu không đổi. Bước giữ nguyên phụ thuộc, điều kiện chờ và biến xuất.
- **Preset:** **Lưu preset…** lưu cách chạy hiện tại (chạy tới bước đang chọn, các lần đổi profile) thành một cái tên; hộp chọn ở đầu cửa sổ chạy lại bằng **Chạy preset**. Agent dùng `run preset=<tên>`.
- **Thử lại bước lỗi:** mỗi bước có *Số lần thử lại* (0–5) và thời gian chờ giữa các lần. Mỗi lần thử lại dừng tác vụ cũ của bước rồi bật lại; người dùng dừng workflow thì không thử lại.
- **Dòng thời gian:** nút **Dòng thời gian** vẽ mỗi bước một thanh từ lúc bắt đầu đến lúc xong; trục co giãn nên lần chạy nhiều giờ vẫn vừa màn hình.
Thiết kế tiếp ở [ADR-012](docs/architecture/ADR/ADR-012-workflow-rules-background.md):

- **Quy tắc "Khi… thì…":** nút **Quy tắc…** trên cửa sổ sơ đồ. Mỗi quy tắc theo dõi một bước (hoặc mọi bước): bước lỗi, bước chạy quá N giây, hoặc log có dòng chứa một chuỗi; rồi dừng workflow, ghi chú, hoặc nhờ agent phân tích log, hoặc dừng các bước phụ thuộc, hoặc bật một bước khác (ví dụ bước dọn dẹp). Sự kiện gồm cả "tác vụ của bước thoát" (dịch vụ chết). Chạy một lần cho mỗi bước; ghi chú hiện ở panel bên phải của sơ đồ. Quy tắc không chạy lệnh mới.
- **Nhờ agent phân tích log:** nút ở bước đã chọn, hoặc quy tắc "Nhờ agent". Gửi tối đa 150 dòng cuối log cho lệnh agent trong Cài đặt (`claude -p` mặc định); Toolbox che secret của nhóm biến nhưng không che gì khác, và hỏi xác nhận mỗi lần bấm nút. Kết quả chỉ để đọc, Toolbox không làm theo nó.
- **Chạy nền:** nút **Chạy nền** bật một tiến trình `Toolbox.exe --run-stack` riêng. Đóng Toolbox không dừng nó; mở lại sẽ thấy tiếp tiến độ và ghi chú, dừng bằng nút **Dừng**. Tác vụ của lần chạy nền không hiện ở tab Tác vụ. Chỉ giao diện bật được; agent MCP không bật được, và không đặt được quy tắc "Nhờ agent".
- **MCP:** `save type=stack` nhận `rules` (`{name, step, on, match, after, do}`, `do` là `stop` hoặc `note`); `get` trả lại; `run_status` trả `notes`.
- **MCP (preset):** `save type=stack` nhận `presets` (`{name, to, use:[{step, profile}]}`) và mỗi bước nhận `retry`, `retryDelay`; `get` và `list_setup` trả lại. Gói `.toolbox` mang preset; khi nhập, phần đổi profile bị bỏ kèm cảnh báo vì id profile ở máy khác.

Tab **Chạy** là tab đầu của mỗi workspace: các workflow hiện kèm các bước, bên dưới là mọi profile (tìm theo tên). Workspace nhiều tool và profile thì không phải mở từng tab tool để tìm lệnh cần chạy.

![Tab Chạy: lệnh nhóm theo tool, mỗi dòng có Chạy, ghim và menu …](docs/images/workspace-run.png)

Cột trái giữ workspace theo thứ tự: ghim trước, còn lại theo tên. Chuột phải vào một workspace để ghim hoặc bỏ ghim.

### Nhóm biến

Cùng một lệnh có khi phải chạy với cấu hình khác nhau, ví dụ `dotnet run` với chuỗi kết nối Dev-A rồi Dev-B. Tab **Biến** (sau tab **Chia sẻ**) giữ các **nhóm biến** của workspace, bố cục theo Azure DevOps: danh sách nhóm ở trên (tên, mô tả, số biến, đang dùng, sửa lần cuối, ô lọc), editor ở dưới.

- **Tạo nhóm:** bấm **+ Nhóm biến**, đặt tên, bấm **Thêm** cho từng biến (tên và giá trị). Bấm biểu tượng khoá để đổi biến thành **secret**. **Lưu** (hoặc Ctrl+S) chỉ bật khi có thay đổi; rời trang hay đổi nhóm khi còn thay đổi chưa lưu thì Toolbox hỏi. **Nhân bản** chép nhóm (secret giữ nguyên bản đã mã hoá). Nhóm đang có lệnh dùng thì không xoá được, hộp thoại liệt kê các lệnh đó.
- **Secret:** mã hoá khi lưu bằng Windows DPAPI (tài khoản Windows hiện tại), file `workspaces.json` chỉ chứa chuỗi đã mã hoá. Sau khi lưu chỉ hiện `********` và nút **Đổi giá trị**; không có cách xem lại. Đổi secret về biến thường thì giá trị cũ bị xoá. Giá trị secret xuất hiện trong output hay log được thay bằng `***`.
- **Gắn vào lệnh:** ở tab **Chạy**, menu ⋯ của lệnh đã ghim › **Nhóm biến** chọn nhóm (hoặc **Bỏ liên kết**). Khi ghim lệnh mới, bước cuối có ô **Nhóm biến**. Lệnh có nhóm hiện một chip tên nhóm; chip vàng nghĩa là nhóm còn secret **Cần nhập** hoặc đã bị xoá, bấm chip để mở nhóm. Mỗi lệnh gắn tối đa một nhóm; workflow dùng lệnh đã ghim thì kế thừa nhóm.
- **Truyền vào tiến trình:** qua biến môi trường của tiến trình con, không qua tham số, không ghi file tạm. Biến của nhóm ghi đè biến cùng tên Toolbox kế thừa. Trong cấu hình .NET, biến môi trường thắng `secrets.json` và `appsettings`; chỉ tham số dòng lệnh mới thắng biến môi trường.
- **Chia sẻ:** gói chia sẻ kèm nhóm của các lệnh đã chọn, kèm tên biến và giá trị thường. Secret chỉ đi kèm tên; người nhận thấy **Cần nhập** và phải tự nhập.
- **Agent (MCP):** `search` hoặc `get` với `type=variablegroup` trả tên nhóm, mô tả, tên biến, cờ secret và đã có giá trị hay chưa, không bao giờ trả giá trị. Agent gắn hoặc bỏ gắn nhóm vào profile (`save type=profile` kèm `variableGroup`) và chạy `run type=custom` hoặc `type=action` kèm `variableGroup`, nhưng không tạo, sửa, xoá nhóm. Tắt **Cho agent dùng nhóm này** thì agent không thấy nhóm và không chạy được lệnh dùng nhóm đó.

## Kết nối AI agent (MCP)

`Toolbox.exe --mcp` chạy MCP server qua stdin/stdout theo JSON-RPC, không mở cửa sổ. Agent là bên ghi danh sách chính, còn người dùng chủ yếu quan sát, duyệt và sử dụng.

### Agent: đăng ký, quyền, duyệt

Mỗi lần bấm **Kết nối** (xem dưới) Toolbox tạo một **agent** trong `agents.json` và truyền `--agent <id>` cho MCP server. Trang **Agent** trên thanh trái có ba tab:

![Trang Agent: nhóm theo workspace, Toàn máy nằm ở mục nâng cao](docs/images/agents.png)

| Tab | Làm gì |
|---|---|
| **Agent** | Danh sách agent, trạng thái kết nối (hoạt động trong 2 phút gần nhất), phạm vi. Bấm **Quyền…** để chọn *Tự chạy profile, workflow và tool đã có* hoặc *Không cho chạy*, hoặc **Gỡ agent**. Quyền đọc lại mỗi lần agent gọi công cụ, nên đổi là có hiệu lực ngay, không cần kết nối lại. |
| **Chờ duyệt** | Đề xuất của agent sửa hoặc xoá tool dùng chung, kèm giá trị cũ và mới, lý do, và số workspace bị ảnh hưởng. **Duyệt** thì ghi vào thư viện (xoá thì gỡ tool khỏi mọi workspace), **Từ chối** thì bỏ. |
| **Nhật ký** | Mỗi việc agent làm (tạo profile, gắn tool, chạy…) và mỗi lần bạn duyệt hoặc từ chối. |

![Chờ duyệt: đề xuất sửa npm kèm giá trị cũ và mới](docs/images/agents-proposals.png)

Phạm vi và quyền:

| | Agent trong một workspace | Agent toàn máy |
|---|---|---|
| Lệnh riêng, profile, workflow, lệnh riêng của workspace | thêm, sửa, xoá tuỳ ý | không đụng |
| Thư viện tool | xem, gắn tool có sẵn, thêm tool mới | thêm, sửa, xoá |
| Sửa hoặc xoá tool dùng chung | chỉ gửi đề xuất cho bạn duyệt | trực tiếp |
| Chạy | theo quyền của agent | theo quyền của agent |

Agent trong workspace đăng ký lại một tool trùng đường dẫn thì chỉ được **gắn** tool đó vào workspace, không ghi đè tool dùng chung.

Kết nối cũ không có `--agent` vẫn chạy được như trước (không có quyền riêng). Trong chế độ workspace, sửa tool dùng chung luôn là đề xuất, kể cả khi chưa đăng ký agent.

### Kết nối một agent

1. Bấm **Kết nối agent…** (trong Thư viện, trang Agent, hoặc trên thanh của một workspace).
2. Cột trái: chọn app agent. App Toolbox không thấy trên máy hiện mờ, vẫn kết nối được (ghi cấu hình sẵn).
3. Bên phải: bấm **Kết nối** ở workspace cần dùng. Kết nối toàn máy nằm ở mục **Nâng cao**. Tên agent và quyền chạy áp dụng khi tạo agent lần đầu.

| Agent | Ghi vào đâu | Kết nối theo workspace |
|---|---|---|
| **Claude Code** | `claude mcp add` (scope `user` hoặc `local`, cần CLI `claude`) | scope `local`, riêng cho bạn, không ghi `.mcp.json` vào repo |
| **Cursor** | `~/.cursor/mcp.json` | `<repo>/.cursor/mcp.json` |
| **VS Code · Copilot** | `%APPDATA%\Code\User\mcp.json` (khoá `servers`) | `<repo>/.vscode/mcp.json` |
| **Claude Desktop** | `claude_desktop_config.json` (cả bản cài MSIX) | server riêng `toolbox-<tên workspace>` |
| **Codex CLI** | `~/.codex/config.toml` (`[mcp_servers.toolbox]`) | server riêng `toolbox-<tên workspace>` |
| **Gemini CLI** | `~/.gemini/settings.json` | `<repo>/.gemini/settings.json` |
| **Windsurf** | `~/.codeium/windsurf/mcp_config.json` | server riêng `toolbox-<tên workspace>` |
| **Agent khác** (Cline, Zed, JetBrains, Continue…) | Toolbox tạo agent rồi copy cấu hình `mcpServers` để bạn tự dán | như trên |

Khi ghi file của app khác, Toolbox chỉ thay mục `toolbox` của mình, giữ nguyên các server và cài đặt khác, và để bản cũ ở `<file>.toolbox.bak`. File có chú thích (`//`, JSONC) thì Toolbox không ghi đè để khỏi mất chú thích; bạn dán tay đoạn ở mục **Tự khai báo**. File cấu hình dự án mới tạo trong một repo git được thêm vào `.git/info/exclude`, vì nó chứa đường dẫn exe và id agent riêng của máy bạn.

Mỗi dòng cho biết trạng thái khai báo (*Chưa kết nối*, *Đã kết nối*, *Trỏ tới exe khác*, *Kết nối cũ*) và agent đã thực sự gọi tới Toolbox chưa. Lúc bắt tay MCP, Toolbox ghi tên và phiên bản app agent tự báo (`clientInfo`), nên ngay khi bạn mở lại app, dòng đó đổi thành *Agent đang hoạt động · cursor-vscode 1.7*. Trang **Agent** cũng hiện app của từng agent.

### Tự khai báo

Mục **Tự khai báo** trong cửa sổ có đoạn cấu hình đúng định dạng của app đang chọn (không kèm agent). Dạng phổ biến:

```json
{
  "mcpServers": {
    "toolbox": {
      "command": "C:\\path\\to\\Toolbox.exe",
      "args": ["--mcp"]
    }
  }
}
```

### Công cụ trong workspace (bộ gom, 12 công cụ)

Agent kết nối theo workspace thấy đúng bộ này trong `tools/list`. Công cụ nhận `type` (`profile`, `stack`, `custom`, `tool`, `library`) và `id`, rồi chuyển sang các công cụ cũ để dùng lại đúng luật kiểm tra. Số công cụ không đổi theo số profile.

| Tool | Làm gì |
|---|---|
| `overview(category?, includeBlocked?, path?)` | Bản đồ lệnh: profile, workflow, lệnh riêng, tool thư viện và lệnh tự phát hiện trong repo, nhóm theo `run`/`test`/`build`/`migrate`/`device`/`script`/`other`. Mỗi mục có `id` gọi thẳng bằng `run` (`profile:web`, `action:npm:dev`…), `status` là `ready` hoặc `blocked`, và `reason` dạng mã (`missing_command:make`, `missing_secret:KEY`…). Tối đa 50 mục, ưu tiên profile, workflow, lệnh riêng; quá thì `truncated`. Kèm `readinessSummary`, `suggestions` (nguồn lệnh trong repo chưa gắn) và số lượng, đề xuất đang chờ, quyền chạy như trước. `path` là thư mục con: chỉ xem, id dạng `detected:…`. |
| `search(type?, query?, limit?, offset?)` | Tìm theo từ khoá (không phân biệt dấu), có phân trang (mặc định 20, tối đa 100, trả `nextOffset`). `type=library` tìm cả thư viện, không trả đường dẫn. |
| `get(type, id)` | Xem đầy đủ một mục. Không trả đường dẫn máy. |
| `save(type, id?, …)` | Có `id`: sửa; không có: tạo. `type=tool` có `id` thì chỉ gửi đề xuất (kèm `reason`). |
| `delete(type, id)` | Xoá khỏi workspace. `type=tool` chỉ gỡ khỏi workspace, tool vẫn còn trong thư viện. |
| `attach(id` hoặc `kind)` | Gắn tool trong thư viện vào workspace (`id` hoặc `kind`, cả hai là Id tool). |
| `run(type, id?, …)` | Chạy profile, workflow, lệnh riêng, tool thư viện hoặc một lệnh (`type=action`). Nhận thẳng id của `overview` mà không cần `type`; từ chối id `detected:…`. Bị chặn nếu agent không có quyền chạy. |
| `logs(id, tail?)` | Log gần nhất của lần chạy do phiên này khởi chạy (mặc định 200 dòng). |
| `propose(change, id, reason?, …)` | Đề xuất `update` hoặc `delete` tool dùng chung. Chỉ có hiệu lực sau khi bạn duyệt. |
| `run_status`, `run_stop`, `prepare_worktree` | Như bảng "tên cũ" bên dưới. |

Các tên cũ (`list_setup`, `run_profile`, `create_profile`…) vẫn gọi được nhưng không còn được quảng bá trong chế độ workspace. Agent toàn máy vẫn thấy bộ công cụ thư viện dưới đây.

### Công cụ thư viện (agent toàn máy)

| Tool | Làm gì |
|---|---|
| `list_tools(query?, tag?, limit?, offset?)` | Tìm tool theo id, tên, mô tả, tag (không phân biệt dấu). Trả về đường dẫn và việc file còn tồn tại hay không. Kết quả vừa một trang (mặc định 100, tối đa 500) thì là mảng tool; nhiều hơn thì là `{ total, offset, tools, nextOffset, hint }` để agent thu hẹp hoặc đọc trang tiếp. |
| `run_tool(id, args?, wait?, timeoutSeconds?)` | `wait=false`: mở tool như người dùng bấm, trả PID. Dùng cho app GUI hoặc server giả lập. `wait=true`: chạy ẩn, trả exit code và stdout/stderr. Timeout tối đa 600 giây. Chỉ tool console (`.exe`, `.com`, `.bat`, `.cmd`, `.ps1`, `.py`) mới dùng được với `wait=true`. |
| `register_tool(name, path, id?, args?, description?, tags?, notes?, setupPath?)` | Đăng ký tool. Nếu `path` hoặc nội dung file trùng tool đã có thì cập nhật tool đó. `path` hỗ trợ biến môi trường `%ENV%`. |
| `update_tool(id, name?, path?, args?, description?, tags?, notes?)` | Sửa các trường được truyền vào. Trường không truyền thì giữ nguyên. |
| `unregister_tool(id)` | Bỏ tool khỏi danh sách. Không xoá file gốc và không xoá bản chép trong thư viện, nên vẫn khôi phục được từ sao lưu. |
| `overview(path, category?, includeBlocked?)` | Bản đồ lệnh của một thư mục repo, **chỉ để xem**. Thư mục chưa đăng ký: quét ngay lúc gọi, mọi mục `blocked`, id `detected:…`. Thư mục đã là workspace: bản đồ của workspace đó kèm `workspaceId`. Phiên toàn máy không có `run`; muốn chạy thì thêm workspace rồi kết nối agent với workspace đó. |

Quy tắc chọn kiểu lưu và chế độ đóng gói khi `register_tool` nằm trong [Dữ liệu và sao lưu](#dữ-liệu-và-sao-lưu).

### Công cụ workspace (tên cũ, vẫn gọi được)

| Tool | Làm gì |
|---|---|
| `list_setup` | Xem cấu hình chạy của workspace: tool và lệnh (action, biến thể, tham số), profile, workflow, lệnh riêng. |
| `run_profile` | Chạy một profile đã đặt tên, đúng tham số đã lưu. `waitReady=true`: chờ cổng của profile nghe được rồi mới báo xong. |
| `run_custom` | Chạy một lệnh riêng của workspace. Muốn chờ cổng thì truyền port và `waitReady=true`. |
| `run_stack` | Chạy một workflow: các bước theo thứ tự (hoặc theo `needs` nếu workflow bật `graph`), mỗi bước chờ theo cấu hình của bước (cổng, thoát hoặc dòng log). |
| `run_action` | Chạy một lệnh của tool trong workspace với tham số tuỳ ý, không cần profile. |
| `run_status` | Trạng thái một lần chạy hoặc một tác vụ: running, done, failed, stopped, exitCode, cổng và vài dòng log gần nhất. |
| `run_stop` | Dừng một lần chạy, hoặc một tác vụ do phiên MCP này khởi chạy. Tác vụ của phiên cũng dừng khi phiên kết thúc. |
| `prepare_worktree` | Tạo worktree mới của workspace và đưa file local (không commit) vào đó. |
| `create_*`, `update_*`, `delete_*` | Tạo, sửa, xoá profile, lệnh riêng và workflow. `delete_custom` từ chối nếu workflow còn dùng lệnh đó. |
| `set_worktree` | Cấu hình file local đưa vào worktree và lệnh cài đặt (`files=[]` hoặc `command=""` để xoá). |

> **Lưu ý bảo mật:** phạm vi, quyền chạy và duyệt đề xuất là rào chắn chống nhầm lẫn, không phải ranh giới bảo mật. Agent có quyền chạy shell vẫn có thể tự khởi chạy `Toolbox.exe --mcp` không kèm phạm vi, hoặc sửa file cấu hình của chính nó. Trong một workspace, agent có thể đăng ký, sửa, bỏ và chạy mọi tool đã gắn. `create_custom` cho agent lưu một dòng lệnh shell tuỳ ý vào workspace, và `run_custom` chạy dòng lệnh đó với quyền của bạn. Các rào thay thế là: mọi thay đổi đều được sao lưu và ghi nhật ký, và các app agent (Claude Code, Cursor, VS Code…) vẫn hỏi quyền trước mỗi lần gọi MCP tool theo cấu hình của bạn.

## Dữ liệu và sao lưu

Dữ liệu nằm ở `%APPDATA%\Toolbox\`:

```
tools.json                  # danh sách tool
library\<id>\…              # bản chép của tool có store=copy; setup\ nếu có bộ cài
backup\tools-<thời điểm>.json   # bản trước mỗi lần thay đổi danh sách, giữ 50 bản mới nhất
changes.log                 # mỗi thay đổi một dòng: thời gian, nguồn (gui/mcp), thao tác, id, tên
workspaces.json             # workspace: tool gắn vào, profile, lệnh riêng, workflow, cấu hình worktree, ghim
agents.json                 # agent đã kết nối: tên, phạm vi, quyền chạy, lần cuối hoạt động
proposals.json              # đề xuất sửa hoặc xoá tool dùng chung: chờ duyệt, đã duyệt, đã từ chối
activity.jsonl              # nhật ký việc của agent, mỗi dòng một JSON, giữ dưới 2 MB
runs\<taskId>.log           # log của tác vụ chạy ngầm, giữ tối đa 200 file mới nhất
settings.json               # giao diện, thứ tự sắp xếp Thư viện, vị trí cửa sổ
crash.log                   # lỗi không lường trước (kèm phiên bản và stack trace), gửi kèm khi báo lỗi
```

`tools.json` sửa tay bằng Notepad hay PowerShell (lưu kèm BOM UTF-8) vẫn đọc được.

Đặt biến môi trường `TOOLBOX_DATA` để dùng thư mục khác thay cho `%APPDATA%\Toolbox` (chạy thử, chụp ảnh, bản di động) mà không đụng dữ liệu thật.

Ví dụ một mục trong `tools.json`:

```json
{
  "id": "modbus-sim",
  "name": "Modbus TCP Simulator",
  "path": "C:\\Tools\\Modbus\\ModbusSimulator.exe",
  "description": "Server Modbus TCP giả lập để test client PLC",
  "tags": ["modbus", "plc", "testing"],
  "pack": "folder",
  "store": "link"
}
```

| Trường | Ý nghĩa |
|---|---|
| `store` | `link` (mặc định): `path` trỏ tới chỗ gốc. `copy`: `path` trỏ tới bản chép trong thư viện, không mất khi file gốc bị di chuyển hay xoá. |
| `fingerprint` | `<tên file>\|<dung lượng>\|<sha256>` của file chính. Dùng để nhận ra cùng một file khi đăng ký lại với đường dẫn khác, và để tìm lại file khi tool bị dời đi. Ghi khi agent đăng ký tool và khi thêm hoặc sửa đường dẫn trên GUI. |
| `notes` | Ghi chú của agent: cách dùng, lưu ý, lý do đăng ký. |
| `lastUsedAt`, `runCount` | Lần cuối chạy và số lần chạy qua MCP `run_tool`. |

Khi agent đăng ký tool, Toolbox chọn `store` và `pack` theo quy tắc sau (ngưỡng nằm trong `Core/Library.cs`):

1. **Có `setupPath`** (bộ cài đang có trên máy): chép bộ cài vào thư viện nếu không quá **500 MB**, đặt `pack=setup`, `store=link`.
2. **`path` nằm trong `Program Files`** (hoặc `Program Files (x86)`): app đã cài, không chép. Đặt `pack=none`, `store=link`, và cảnh báo để agent tìm bộ cài.
3. **Các trường hợp còn lại**: nếu thư mục chứa file không quá **50 MB** thì chép vào thư viện (`store=copy`). Lớn hơn thì giữ đường dẫn gốc (`store=link`).

## Kiến trúc

![Kiến trúc: GUI, tools.json, MCP server và agent](docs/images/architecture.svg)

- **GUI** và **MCP server** là cùng một file `Toolbox.exe`. Chạy không kèm tham số thì mở cửa sổ, chạy với `--mcp` thì là server stdio.
- Cả hai cùng đọc và ghi `tools.json`, và đều giữ khoá mutex `Global\ToolboxStore` khi ghi, nên hai bên không ghi file cùng lúc. Tuy vậy GUI còn giữ danh sách trong bộ nhớ, nên vẫn có thể ghi đè thay đổi của agent. Xem [Giới hạn đã biết](#giới-hạn-đã-biết).
- Agent kết nối qua stdio và gọi các [công cụ MCP](#công-cụ-mcp). `run_tool` chạy tool bằng `Process`: với `wait=false` thì mở tool như khi bạn bấm ▶, với `wait=true` thì chạy ẩn và trả output.

## Cấu trúc mã nguồn

```
src/Toolbox/                 # Toolbox.exe (WPF, net48)
  Core/                      # ToolEntry, ToolStore, Packer, PackageImporter, Runner, ToolDefaults, ClaudeCode
  Core/AgentTools.cs         # đăng ký, sửa, bỏ tool cho agent và quy tắc chọn store/pack
  Core/Library.cs            # ngưỡng dung lượng, chép vào thư viện, fingerprint
  Core/Workspaces/           # Workspace, WorkspaceStore, ToolCatalog, WorkspaceDetector, TaskHost, StackRunner, WorktreePreparer
  Core/Workspaces/SourceReaders.cs, BuiltinReaders.cs  # đọc lệnh từ repo: script (glob), launchSettings, compose, tasks.json
  Core/Workspaces/CommandCategory.cs, Readiness.cs     # nhóm việc của lệnh; lệnh có chạy được trên máy này không, kèm mã lý do
  Ui/                        # Theme, Notifier, KeyRoute: phần dùng WPF, tách khỏi Core (ArchitectureTests giữ ranh giới)
  Core/Agents/               # AgentStore, ProposalStore, ProposalApplier, ActivityLog
  Core/DataDir.cs            # thư mục dữ liệu, đổi bằng TOOLBOX_DATA
  Core/SingleInstance.cs     # một cửa sổ cho mỗi thư mục dữ liệu, chuyển file .toolbox cho bản đang chạy
  Core/CrashLog.cs           # ghi lỗi không lường trước vào crash.log
  ToolItem.cs, ShellIcon.cs  # dòng tool không đọc đĩa trên luồng giao diện; IconCache nạp icon ở nền
  Assets/toolbox.ico         # icon của app, vẽ lại bằng tools/make-icon.ps1
  Mcp/McpServer.cs           # JSON-RPC qua stdio
  Mcp/McpServer.Setup.cs     # công cụ workspace cũ: run_profile, run_stack, prepare_worktree…
  Mcp/McpServer.Agents.cs    # danh tính agent, quyền chạy, đề xuất, nhật ký
  Mcp/McpServer.Generic.cs   # bộ 12 công cụ gom: overview (bản đồ lệnh, Core/Workspaces/CommandMap.cs), search, get, save, delete, attach, run, logs, propose
  Mcp/SessionRuns.cs         # tác vụ do phiên MCP khởi chạy, dừng khi phiên kết thúc
  Views/                     # LibraryView, WorkspaceView, OverviewView, TasksView, AgentsView…
  *.xaml                     # MainWindow, ToolEditWindow, ImportWindow, AgentWindow, WorktreeSetupWindow…
tests/Toolbox.Tests/         # xUnit, tham chiếu trực tiếp project Toolbox
docs/
  design.md                  # thiết kế chi tiết và tiến độ (tiếng Việt)
  images/                    # ảnh minh hoạ cho README
```

Có một project duy nhất để build ra đúng một file exe, và test tham chiếu thẳng project đó. Chỉ dùng thư viện có sẵn trong .NET Framework 4.8 (`DataContractJsonSerializer`, `System.IO.Compression`, `Process`), nên không có DLL kèm theo.

## Giới hạn đã biết

- GUI và agent cùng ghi `tools.json` và `workspaces.json`: GUI trộn ba chiều (theo từng trường và từng mục) với bản đã đọc lần trước rồi mới ghi, nên không còn ghi đè thay đổi của agent. Với `tools.json`, khi hai bên cùng sửa một tool thì chỉ trường cả hai cùng đổi mới lấy bản của GUI. Trường danh sách như `tags` được tính là một giá trị, nên hai bên cùng sửa tag thì GUI thắng, tag không được gộp. Cơ chế này mới được kiểm bằng test tự động, chưa thử lâu dài với agent thật.
- Cửa sổ **Worktree…** và việc tạo, sửa, xoá workspace, profile, lệnh riêng, workflow trên GUI mới được kiểm bằng test tự động, chưa thử tay đầy đủ trên màn hình.
- GUI theo dõi `tools.json`, `workspaces.json`, `proposals.json` và `activity.jsonl` (debounce 300 ms) và tự cập nhật khi agent thay đổi. Thay đổi lớn cùng lúc có thể mất tới một giây mới hiện.
- Chưa có tab Lịch sử trên GUI. Xem thay đổi của agent ở `changes.log`.
- Bản tối ưu thư viện lớn đo với 1500 tool mẫu trên một máy (mở app từ khoảng 7–39 giây xuống khoảng 1,5 giây); chưa đo với tool nằm trên ổ mạng chậm. Luồng **một cửa sổ** đã thử với exe thật; `--uninstall` mới có test tự động cho phần registry, chưa chạy tay.
- **Tìm lại tool bị mất file** (`Core/Relocator.cs`): nút **Trỏ lại…** giờ tìm trước theo tên file, rồi dung lượng, rồi SHA-256. Chỗ tìm gồm thư mục cha quanh đường dẫn cũ, `Program Files`, `Program Files (x86)`, `%LOCALAPPDATA%\Programs` và Downloads, sâu tối đa 8 cấp, hạn 10 giây. Thấy đúng file cũ (khớp `fingerprint`) thì tự trỏ lại; chỉ thấy file cùng tên thì hỏi (hiện ProductName, phiên bản, dung lượng); không thấy thì mở hộp chọn file như trước. GUI giờ ghi `fingerprint` khi thêm hoặc sửa đường dẫn tool (tính ở nền). Phần tìm, ghi và trộn có test tự động. Ba trường hợp của nút đã được bấm trên GUI thật bằng UI Automation (chuột thật, `TOOLBOX_DATA` tạm): khớp hash tự trỏ lại, cùng tên hỏi rồi chọn Có, không thấy mở hộp chọn file. Người dùng **chưa tự bấm thử**. Nhánh Không và Huỷ của hộp hỏi, và nút "Mở trong Thư viện" ở workspace, cũng chưa thử. Giới hạn:
  - Tool đăng ký trước bản này chưa có `fingerprint` nếu thêm từ GUI, nên chỉ tìm được theo tên và luôn phải hỏi. Sửa lại tool (đổi đường dẫn) để Toolbox ghi `fingerprint`.
  - Không lưu ProductName lúc đăng ký, nên chưa so được ProductName của file cũ với file mới; ProductName chỉ hiện để người dùng tự nhận ra.
  - Không quét tự động lúc mở app, chỉ chạy khi bấm nút. Tool là thư mục không có `fingerprint`, chỉ tìm được file cùng tên với thư mục đó (thường là không thấy).
- **Workspace thiếu tool hoặc secret trên máy này** (thường gặp sau khi nhận gói hoặc đổi máy): ô Chưa sẵn sàng có một dòng cho mỗi tool thiếu, với nút **Gắn tool…** để chọn tool có sẵn hoặc đăng ký mới. Mọi profile và workflow đang dùng tool cũ sẽ trỏ sang tool vừa chọn. Mỗi nhóm biến còn secret chưa nhập có một dòng với nút **Nhập biến**, nút này mở thẳng ô cần nhập. Đã có test tự động, và đã bấm thử trên GUI bằng UI Automation. Người dùng chưa tự bấm. Chưa có cách tìm tool trên máy theo tên file (để 1D làm).
- Với `.bat` và `.cmd`, `cmd.exe` diễn giải chuỗi `args`. Mô tả tool nên ghi rõ tham số hợp lệ.
- **Chưa làm so với thiết kế cũ** (`docs/plan-v10.md`): sơ đồ workflow sửa trực tiếp (dấu +, kéo thả), khung log nằm dưới danh sách ở trang **Tác vụ**, và hoàn tác từng thay đổi lẻ của agent (hiện chỉ hoàn tác ngay trên thông báo).
- **Bản đổi giao diện (`docs/plan-ux-overhaul.md` và `docs/plan-ux-v2.md`)** được kiểm bằng test tự động (663 test) và ảnh chụp bằng `tools/shoot.ps1`; chưa chạy tay đủ các tiêu chí nghiệm thu. Chưa thử nút **AI thiết lập** với CLI agent thật (cần CLI cài sẵn). Tab Chạy ở cửa sổ 1320×860 ước hiện khoảng 11–12 lệnh không cần cuộn, chưa đo chính xác. Vẫn còn vài cửa sổ modal ngoài trang workspace: sửa tool, nhập prompt, Worktree, danh sách kiểm. `Toolbox.exe` lớn hơn bản trước khoảng 180 KB (vượt ngân sách 150 KB của plan cũ).
- Chế độ chạy của agent có *tự chạy*, *hỏi trước mỗi lần* và *không cho chạy*. Ở chế độ hỏi trước, agent gửi yêu cầu, GUI hiện thông báo ba nút (Cho chạy, Luôn cho lệnh này, Từ chối); agent phải gọi lại đúng lệnh để chạy, vì MCP không có cách giữ cuộc gọi chờ người dùng. Luồng này đã có test tự động, chưa thử tay với agent thật.
- Duyệt đề xuất chỉ có kiểu sửa hoặc xoá tool dùng chung. Chưa có kiểu "chỉ áp dụng cho workspace này".
- Cột trái xếp workspace theo ghim rồi theo tên, không còn theo thứ tự thêm.
- Trang **Agent**, tab **Chạy**, ô tìm và ghim workspace: phần dữ liệu và MCP có test tự động; giao diện mới chỉ dựng ra ảnh để xem, chưa thử tay đầy đủ (bấm Duyệt, Gỡ agent, ghim workspace).
- **Nhóm biến** (`docs/plan-env-sets.md`): chỉ thuộc một workspace, mỗi lệnh gắn một nhóm; chưa có nhóm dùng chung toàn máy, Key Vault hay phê duyệt trước khi chạy. Secret mã hoá theo tài khoản Windows nên không dùng lại được trên máy hoặc tài khoản khác. Lệnh chạy ở **cửa sổ riêng** không có log nên không che được secret nếu lệnh tự in ra. Secret chèn vào tham số bằng `%TÊN%` lộ trong danh sách tiến trình của máy. **Chạy lại** dùng giá trị biến lúc chạy lần đầu, không đọc lại nhóm. Đổi sang workspace khác khi nhóm đang sửa dở chưa có hộp thoại hỏi (đổi tab trong workspace thì có).
- **Nguồn lệnh từ repo** (`docs/TECHNOTE-REARCH-V2.md`, bước 1B): `make`, script, launch profile, Docker Compose và VS Code task mới có test tự động (golden test trên `tests/Toolbox.Tests/Fixtures/sample-repo`) và một lần quét thử trên 3 repo thật; chưa thử tay qua GUI và chưa chạy thật các lệnh sinh ra. Giới hạn hiện tại:
  - Workspace tạo trước bản này không tự có preset mới; phải nhận diện lại ở **Thêm tool**. Catalog `catalog.json` bản 4 được nâng lên bản 5 bằng cách chỉ thêm preset mới (giữ bản cũ ở `catalog.json.v4.bak`).
  - VS Code task chỉ nhận task `shell`/`process` tự đủ: bỏ task `npm`, task có `dependsOn`, task đổi `options.cwd`, task dùng biến `${...}` khác `${workspaceFolder}`.
  - Makefile chưa đọc mô tả `##`. Compose chỉ đọc file ở gốc workspace và tối đa 10 lệnh `up:<service>`. Launch profile chỉ nhận `commandName: Project`, tìm tới 3 cấp thư mục; preset `dotnet-launch` chỉ được gợi ý khi có `.sln`/`.slnx`/`.csproj` ở gốc hoặc một cấp dưới.
  - Lệnh đọc từ file trong repo bị bỏ nếu có ký tự điều khiển shell (`& | < > ^ %`), `{ }` hoặc xuống dòng; script `.ps1` chạy bằng `pwsh`, không có thì bằng Windows PowerShell kèm `-ExecutionPolicy Bypass` (chỉ cho tiến trình đó).
  - Phân loại lệnh và trạng thái từng lệnh giờ hiện cả ở GUI (tab **Chạy** và thẻ workspace trên **Trang chủ**), cùng nguồn với MCP `overview`. Quét có hạn 300 ms; hiện GUI vẫn gọi quét trên luồng giao diện.
- **Bản đồ lệnh MCP** (`overview`, bước 1C): có test tự động (`CommandMapTests` gồm snapshot repo mẫu, `McpOverviewTests`) và một lần chạy thật `Toolbox.exe --mcp` ở phiên toàn máy trên repo mẫu và repo này; chưa thử với agent thật (Claude Code, Cursor). Giới hạn:
  - Trạng thái `ready` chỉ nghĩa là chương trình, thư mục, tool và secret có mặt; không bảo đảm lệnh chạy thành công. Lệnh con của tool dựng sẵn (`dotnet build`…) chỉ có khi đã quét help của tool đó, nên máy mới cài có thể thấy ít lệnh hơn.
  - Mỗi lần gọi `overview` quét lại thư mục (tối đa 300 ms) để tìm `suggestions`. Tối đa 50 mục; workspace lớn hơn phải lọc theo `category` hoặc dùng `search`.
  - Thư mục chưa đăng ký chỉ xem được: phiên toàn máy không có `run`, và `run` từ chối id `detected:…`. Agent của một workspace chỉ xem được thư mục bên trong workspace đó.
  - Profile hỏi giá trị lúc chạy được kiểm với giá trị tạm, nên tham số sai kiểu (ví dụ cổng) chỉ lộ ra khi chạy thật.
- **Đợt sửa giao diện 2026-11-30** (nhánh `feature/run-tab-readiness`): tab **Chạy** nhóm lệnh theo việc (hoặc theo tool), mỗi lệnh bị chặn tự báo lý do và có nút sửa ngay trên dòng; ô Chưa sẵn sàng thu gọn còn một dòng. Thẻ workspace trên **Trang chủ** báo lệnh bị chặn giống vậy. **Thư viện** báo tool lệnh không có trên PATH và hiện lệnh hoặc tên file khi tool không có mô tả. **Tác vụ** và **Agent** có trạng thái trống kèm nút. Ba nút cài đặt ở thanh trái gom thành menu **Cài đặt**. **Cỡ chữ** phóng cả cửa sổ: tự động theo bề rộng (100% ở 1180, tối đa 140%), hoặc cố định 100–150% (Ctrl+= / Ctrl+- / Ctrl+0). Mới kiểm bằng test tự động và ảnh chụp `tools/shoot.ps1`; chưa ai bấm tay các nút mới (sửa trên dòng, Vẫn chạy, Theo tool, Chỉ lệnh chưa chạy được, menu Cài đặt). Menu chuột phải và tooltip không phóng theo cỡ chữ. Kiểm PATH chỉ theo PATH của chính Toolbox, nên lệnh có trong PATH của terminal khác vẫn có thể bị báo thiếu (vì vậy luôn có nút **Vẫn chạy**).
- **Workflow v2** (`docs/plan-workflow-v2.md`, ADR-009): logic chạy, kiểm tra, MCP, chia sẻ gói có test tự động (xUnit, gồm các test chạy tiến trình thật). Form sửa workflow đã được mở bằng UI Automation trên GUI thật (dữ liệu tạm): hiện đủ các ô mới, bật tắt *Chạy theo phụ thuộc* giữ nguyên số bước, bấm Chạy rồi Dừng. Người dùng **chưa tự bấm thử**; chưa thử tay với workflow nhiều nhánh lớn, và chưa thử với agent thật. Giới hạn:
  - Sơ đồ chạy (ADR-010) chỉ để xem và chạy, không kéo thả, không nối dây: workflow bật `graph` vẫn sửa bằng form. Sơ đồ cũ (dấu +) vẫn không vẽ được phụ thuộc. Không có `dependsOn` ở mức profile.
  - Sơ đồ chạy: dây nối hai bước cách xa nhau có thể đi phía sau nút ở cột giữa (bố cục không tránh giao cắt). Sửa trên sơ đồ bằng tick danh sách, chưa kéo dây hay kéo thả nút. Chưa có làn có tên. Quy tắc chỉ có bốn sự kiện (lỗi, chậm, log, thoát) và năm việc (dừng, dừng bước phụ thuộc, bật bước khác, ghi chú, nhờ agent); chưa có điều kiện kết hợp. Lần chạy nền chết khi đăng xuất hoặc khởi động lại máy, nhưng workflow bật "Chạy lại khi đăng nhập" (trong cửa sổ "Lần chạy nền…", mặc định tắt, ghi một mục `HKCU\...\Run`) được chạy lại từ đầu lúc đăng nhập (ADR-013, chưa thử với đăng xuất hay khởi động lại thật); mở lại Toolbox hiện lần chạy nền gần nhất trong 24 giờ, và nút "Lần chạy nền…" liệt kê các lần trước để xem lại hoặc dừng. Dòng thời gian chỉ cho lần chạy hiện tại, không lưu lịch sử.
  - Quy tắc, chạy nền và nhờ agent: đã bấm bằng UI Automation trên GUI thật (quy tắc báo chậm ghi chú; chạy nền rồi đóng Toolbox, tiến trình nền vẫn chạy, mở lại thấy tiếp và dừng được; cửa sổ quy tắc kiểm lỗi tên rỗng). Nút "Nhờ agent phân tích log" đã bấm với `claude -p` thật; quy tắc "Nhờ agent" tự động đã chạy với `claude -p` thật, cả qua tiến trình nền lẫn từ GUI (kiểm bằng UI Automation, người dùng chưa tự bấm). Lần chạy nền không sống qua đăng xuất hoặc khởi động lại máy, chỉ gắn lại lần đang chạy hoặc lần gần nhất trong 24 giờ (các lần khác xem qua "Lần chạy nền…"), và chỉ một lần chạy nền đang chạy cho mỗi workflow.
  - Sơ đồ chạy sửa, preset, đổi profile và dòng thời gian đã được bấm bằng UI Automation trên GUI thật (dữ liệu tạm); nút **Lưu preset…** (hộp nhập tên) chưa được tự động hoá, chỉ có test logic.
  - Sơ đồ chạy đã được mở và bấm bằng UI Automation trên GUI thật (dữ liệu tạm): bố cục, trạng thái đang chạy, xong, lỗi, rê chuột xem trước, chạy tới một bước. Người dùng chưa tự bấm thử.
  - Không có chuyển giá trị bằng tên nhóm secret; `exports` chỉ truyền chuỗi thường qua `%TÊN%`, nên không dùng cho secret.
  - Không giám sát sau khi chạy xong: dịch vụ chết sau đó không kích hoạt gì. `onFail=stop` chỉ áp dụng lúc workflow kết thúc lỗi.
  - Bản cũ của Toolbox mở file `workspaces.json` có trường mới sẽ lặng lẽ bỏ qua và ghi mất khi lưu lại.
- Luồng gói `setup` → nhập → **Cài đặt** chưa được kiểm thử tay trên GUI. Kết nối Claude Code đã thử với CLI thật ở scope `local`, chưa thử scope `user`.

Tiến độ chi tiết và các bước đã xong nằm ở [docs/design.md](docs/design.md#7-tiến-độ).

## ToolBox Platform (preview)

Thư mục [platform/](platform/README.md) chứa sản phẩm song song với app WPF: Control Plane (.NET) điều phối và Worker (Rust) chạy tiến trình thật, đang ở bản preview G1 trên một máy. G3 thêm workflow: một DAG có version, các bước độc lập chạy song song trên nhiều Worker, mỗi bước là một execution thật (`tbx wf run <id> --wait`, tab **Runs** trên dashboard; xem [docs/plan-platform-g3.md](docs/plan-platform-g3.md)). Hướng dẫn chạy và kiểm tra: [platform/README.md](platform/README.md). Trạng thái nghiệm thu: [docs/architecture/ACCEPTANCE_G1.md](docs/architecture/ACCEPTANCE_G1.md).

## Tài liệu liên quan

- [docs/design.md](docs/design.md): thiết kế, định dạng dữ liệu, quy tắc đăng ký và tiến độ.

## Giấy phép

Phát hành theo giấy phép [MIT](LICENSE).
