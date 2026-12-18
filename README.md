<div align="center">

# 🧰 Toolbox

**Một chỗ để tìm, chạy và chia sẻ mọi công cụ trên máy Windows của bạn.**<br/>
AI agent dùng được cùng bộ tool đó qua MCP, còn quyền duyệt vẫn ở tay bạn.

![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?logo=windows&logoColor=white)
![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4)
![Một file ~1 MB](https://img.shields.io/badge/Toolbox.exe-~1%20MB-2EA043)
![MCP](https://img.shields.io/badge/MCP-stdio-7C3AED)
![License](https://img.shields.io/badge/license-MIT-lightgrey)

[**Tải về**](https://github.com/huetruong100802/ToolsManager/releases/latest) ·
[Xem demo](#demo) ·
[Tính năng](#tính-năng-nổi-bật) ·
[Cho AI agent](#cho-ai-agent-dùng-chung-bộ-tool-của-bạn) ·
[Hướng dẫn chi tiết](docs/guide.md)

<br/>

![Toolbox: thư viện tool, workspace, workflow dạng sơ đồ và AI agent](docs/images/demo.gif)

<sub>Clip dài khoảng 1 phút, quay từ bản Release trên dữ liệu mẫu. [Xem bản MP4 nét hơn](docs/images/demo.mp4).</sub>

</div>

---

## Vì sao có Toolbox

Tool thường nằm rải rác: phần mềm trong `Program Files`, bản tải về trong `Downloads`, script do đồng đội hoặc AI agent tạo. Muốn dùng phải nhớ đường dẫn. Muốn gửi cho đồng đội thì phải nén tay, kèm lời dặn "cài cái này trước".

Toolbox gom tất cả vào một danh sách:

- **Đăng ký ở đâu cũng được.** Kéo thả file hoặc thư mục, hoặc chọn từ app đã cài. File gốc của tool không bị sửa, và Toolbox không bao giờ xoá nó.
- **Chạy từ một chỗ.** Tìm không cần gõ dấu, bấm **Chạy**. Hoặc **Ctrl+K** từ bất kỳ trang nào.
- **Gửi cả bộ bằng một file.** `.toolbox` là file zip, người nhận chọn tool cần nhập.
- **Giao việc cho agent mà không mất kiểm soát.** Agent tìm, chạy và dựng workflow. Sửa hoặc xoá tool dùng chung chỉ là một đề xuất chờ bạn duyệt.

Toolbox là một file `Toolbox.exe` khoảng 1 MB, viết bằng WPF trên .NET Framework 4.8 có sẵn trong Windows. Không cần cài thêm gì, không cần quyền admin.

## Demo

Một lượt ngắn trong clip ở đầu trang, dùng dữ liệu mẫu (dự án "Acme Shop" gồm database, migrate, API, worker, web và smoke test):

| | |
|---|---|
| **1. Thư viện** | Tìm tool, ghim, chạy bằng một cú bấm. |
| **2. Workspace** | Trỏ vào thư mục dự án, Toolbox gợi ý lệnh đọc từ `package.json`, `Makefile`, `compose.yaml`, VS Code task… |
| **3. Workflow** | Bật cả stack dev: bước nào chờ cổng, chờ dòng log hay chờ thoát đều khai báo sẵn, nhánh độc lập chạy song song. |
| **4. Sơ đồ chạy** | Xem từng bước đổi màu theo thời gian thực, mở log, chạy tới một bước. |
| **5. Agent** | Xem agent đã làm gì, duyệt hoặc từ chối đề xuất sửa tool dùng chung. |

## Tính năng nổi bật

### 📚 Thư viện tool dùng chung

- Đăng ký bằng kéo thả, **+ Thêm tool**, hoặc **App đã cài…** (đọc shortcut Start Menu, kể cả shortcut MSI của Office).
- Tên và version điền sẵn từ file `.exe`. Tìm theo tên, mô tả, tag, không phân biệt dấu.
- Tool mất đường dẫn được đánh dấu ⚠, nút **Trỏ lại…** tự tìm theo tên file, dung lượng và SHA-256.
- Thư viện cả nghìn tool vẫn mở trong khoảng một giây (danh sách ảo hoá, icon nạp nền).

### 📦 Chia sẻ bằng một file `.toolbox`

- Chọn nhiều tool, bấm **Đóng gói**. Toolbox hiện tổng dung lượng và thư mục sẽ lấy trước khi nén, nên bạn không vô tình nén cả `Downloads`.
- Người nhận kéo thả hoặc double-click để nhập. Gói bị chặn nếu có đường dẫn thoát ra ngoài thư mục đích (zip-slip), và có cảnh báo khi chứa `.exe` hoặc script.
- App cần driver thì gửi kèm bộ cài (`pack=setup`). Bên nhận thấy thẻ **Chưa cài trên máy này** và nút **Cài đặt**. Toolbox không cài ngầm: UAC và các bước cài do người dùng tự bấm.

![Luồng đóng gói và nhập gói](docs/images/flow-pack-import.svg)

### 🗂️ Workspace theo từng dự án

- **+ Thêm workspace**, chọn thư mục. Toolbox quét `.sln`, `.git`, `angular.json`, `package.json`, `Makefile`, script, `launchSettings.json`, file compose và `.vscode/tasks.json`, rồi gợi ý lệnh kèm lý do. Lệnh đọc thẳng từ các file đó mỗi lần mở, không phải nhập lại.
- Lệnh hay dùng lưu thành **profile** (đúng tham số, đúng cổng). Tác vụ chạy ngầm, ghi log và tự bắt cổng từ output.
- **Nhóm biến** kiểu *Variable groups* của Azure DevOps: cùng một lệnh chạy với chuỗi kết nối A hay B. Secret mã hoá bằng Windows DPAPI và tự che trong log.
- **Worktree…** tạo git worktree mới, đưa file local không commit vào và chạy lệnh cài đặt.

### 🔀 Workflow dạng sơ đồ

Gom nhiều lệnh thành một chuỗi: bật database, chờ sẵn sàng, chạy migrate, rồi bật API và worker song song, cuối cùng chạy smoke test.

```mermaid
flowchart LR
    db["db<br/>chờ dòng log"] --> migrate["migrate<br/>chờ thoát"]
    migrate --> api["api<br/>chờ cổng 5055"]
    migrate --> worker["worker<br/>chờ dòng log"]
    api --> web["web<br/>chờ cổng 5173"]
    web --> smoke["smoke test"]
    worker --> smoke
```

- Mỗi bước chờ một **cổng**, một **dòng log** hoặc **tiến trình thoát**, có hạn chờ và số lần thử lại riêng. Bước chỉ chờ những bước nó thật sự cần.
- **Sơ đồ chạy**: nút đổi màu theo trạng thái, **chạy tới một bước** (chỉ chạy bước đó và những gì nó cần), dòng thời gian, sửa ngay trên sơ đồ.
- **Quy tắc "Khi… thì…"**: bước lỗi, chạy quá lâu hoặc in một dòng log nào đó thì dừng workflow, ghi chú, bật bước dọn dẹp, hoặc nhờ agent đọc log.
- **Chạy nền**: đóng Toolbox, workflow vẫn chạy. Mở lại sẽ thấy tiếp tiến độ.

### 🤖 AI agent qua MCP, có kiểm soát

- `Toolbox.exe --mcp` là MCP server qua stdio. Agent thấy **12 công cụ cố định** (`overview`, `search`, `get`, `save`, `run`, `logs`, `propose`…), nên workspace có 5 hay 500 profile vẫn vậy.
- Mỗi kết nối là một agent có **tên, phạm vi** (một workspace hoặc toàn máy) và **quyền chạy** (tự chạy, hỏi trước mỗi lần, hoặc không cho chạy).
- Agent tự thêm, sửa, xoá lệnh, profile, workflow **trong workspace**. Muốn sửa hoặc xoá tool dùng chung thì gửi **đề xuất**, bạn duyệt trong tab **Chờ duyệt** với giá trị cũ và mới.
- Mọi việc agent làm được ghi vào **Nhật ký**. Agent chỉ thấy *tên* biến trong nhóm biến, không bao giờ thấy giá trị secret.

### 🛡️ An toàn dữ liệu

- Sao lưu `tools.json` trước mỗi lần đổi (giữ 50 bản mới nhất), kèm `changes.log` ghi nguồn thay đổi là GUI hay MCP.
- GUI và agent cùng ghi dữ liệu nhưng không ghi đè nhau: mutex khi ghi, GUI trộn ba chiều theo từng trường.
- Cài vào máy không cần admin, gỡ như mọi app khác ở **Settings › Apps** (dữ liệu của bạn được giữ lại).

## Ảnh chụp

Tất cả ảnh chụp từ dữ liệu mẫu ("Acme Shop"), không phải dữ liệu thật.

| | |
|---|---|
| ![Trang chủ](docs/images/shot-home.png) | ![Thư viện](docs/images/shot-library.png) |
| **Trang chủ**: việc cần xử lý, lệnh chạy ngay | **Thư viện**: tìm không dấu, ghim, chạy |
| ![Workspace](docs/images/shot-workspace.png) | ![Sơ đồ chạy](docs/images/shot-graph.png) |
| **Workspace**: workflow và lệnh theo việc | **Sơ đồ chạy**: trạng thái từng bước theo thời gian thực |
| ![Dòng thời gian](docs/images/shot-timeline.png) | ![Agent chờ duyệt](docs/images/shot-agents.png) |
| **Dòng thời gian**: mỗi bước một thanh | **Agent**: đề xuất chờ duyệt, bạn quyết định |
| ![Nhật ký agent](docs/images/shot-agents-log.png) | ![Giao diện tối](docs/images/shot-dark.png) |
| **Nhật ký**: mọi việc agent đã làm | **Giao diện tối** và sáng |

## Bắt đầu trong 30 giây

**Yêu cầu:** Windows 10 bản 1903 trở lên hoặc Windows 11. Không cần cài thêm gì.

1. Tải `Toolbox.exe` từ trang [Release](https://github.com/huetruong100802/ToolsManager/releases/latest), hoặc dùng PowerShell:

   ```powershell
   iwr https://github.com/huetruong100802/ToolsManager/releases/latest/download/Toolbox.exe -OutFile Toolbox.exe
   .\Toolbox.exe
   ```

2. Kéo một file hoặc thư mục vào cửa sổ, hoặc bấm **+ Thêm tool** / **App đã cài…**.
3. (Tuỳ chọn) Bấm **Cài vào máy** trong banner: có shortcut Start Menu, double-click file `.toolbox` là nhập gói.

Muốn kiểm tra file tải về: so `(Get-FileHash Toolbox.exe).Hash` với `Toolbox.exe.sha256` cùng trang Release.

## Cho AI agent dùng chung bộ tool của bạn

1. Bấm **Kết nối agent…** (trong Thư viện, trang Agent, hoặc thanh của một workspace).
2. Chọn app agent: **Claude Code**, **Cursor**, **VS Code · Copilot**, **Claude Desktop**, **Codex CLI**, **Gemini CLI**, **Windsurf**, hoặc agent khác (Toolbox đưa sẵn cấu hình để bạn dán).
3. Bấm **Kết nối** ở workspace cần dùng.

Khi ghi file cấu hình của app khác, Toolbox chỉ thay mục `toolbox` của mình, giữ nguyên phần còn lại và để bản cũ ở `<file>.toolbox.bak`. Muốn tự khai báo:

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

Chi tiết về phạm vi, quyền chạy, duyệt đề xuất và danh sách công cụ: [docs/guide.md](docs/guide.md#kết-nối-ai-agent-mcp).

## Cho người phát triển

```powershell
git clone https://github.com/huetruong100802/ToolsManager.git
cd ToolsManager
dotnet build src/Toolbox/Toolbox.csproj -c Release     # -> src\Toolbox\bin\Release\net48\Toolbox.exe
dotnet test tests/Toolbox.Tests/Toolbox.Tests.csproj    # 1122 test xUnit, dùng thư mục tạm
```

- Cần .NET SDK (đã build và test với .NET SDK 10.0.401) và .NET Framework 4.8 targeting pack.
- App **không dùng NuGet**: chỉ assembly có sẵn trong .NET Framework 4.8, nên kết quả vẫn là một file exe.
- Phát hành: đẩy tag `v*` (ví dụ `git tag v1.0.0; git push origin v1.0.0`), workflow `.github/workflows/release.yml` sẽ test, build và tạo Release. Tag `v2.*` dành cho Toolbox v2, không phát hành v1.
- Chạy thử trên dữ liệu riêng: đặt `TOOLBOX_DATA=<thư mục>`, đừng trỏ vào `%APPDATA%\Toolbox` thật.
- Kiến trúc, định dạng dữ liệu và cấu trúc mã nguồn: [docs/guide.md](docs/guide.md#kiến-trúc), thiết kế chi tiết ở [docs/design.md](docs/design.md).

### Toolbox v2 (đang viết lại, bản thử)

Thư mục [v2/](v2/README.md) là bản viết lại theo [ADR-014](docs/architecture/ADR/ADR-014-toolbox-v2-agent-toolkit.md): .NET 10 + Avalonia + NativeAOT, quản lý MCP server, skill, plugin và công cụ cho agent theo từng dự án, workflow nằm trong `mise.toml`, nhập được dữ liệu v1. Chưa thay v1: v1 vẫn là bản phát hành chính cho tới khi v2 qua cổng P6. Cách dùng, phát hành (tag `v2.*`) và giới hạn đã biết: [v2/README.md](v2/README.md); plan và trạng thái: [docs/plan-v2.md](docs/plan-v2.md).

### ToolBox Platform (preview)

Thư mục [platform/](platform/README.md) chứa sản phẩm song song với app WPF: Control Plane (.NET) điều phối và Worker (Rust) chạy tiến trình thật, đang ở bản preview G1 trên một máy. G3 thêm workflow: một DAG có version, các bước độc lập chạy song song trên nhiều Worker, mỗi bước là một execution thật (`tbx wf run <id> --wait`, tab **Runs** trên dashboard; xem [docs/plan-platform-g3.md](docs/plan-platform-g3.md)). Hướng dẫn chạy và kiểm tra: [platform/README.md](platform/README.md). Trạng thái nghiệm thu: [docs/architecture/ACCEPTANCE_G1.md](docs/architecture/ACCEPTANCE_G1.md).

## Giới hạn đã biết

Phần này liệt kê thẳng những gì **chỉ mới được kiểm bằng test tự động hoặc UI Automation và chưa ai tự bấm tay**, cùng các giới hạn thiết kế. Toolbox vẫn đang phát triển, hãy đọc trước khi dùng cho việc quan trọng.

<details>
<summary><b>Xem toàn bộ danh sách giới hạn</b></summary>

- Bộ test (1122 test, chạy ngày 2026-12-01): một lần chạy toàn bộ có 1 test lỗi, `CapabilitiesTests.ActionsFor_LayLenhConTuBangKhaNang`, nhưng chạy riêng thì qua. Chưa tìm ra nguyên nhân (nghi phụ thuộc thứ tự hoặc môi trường máy).
- Ảnh và clip demo trong README quay từ bản Release bằng UI Automation (chuột và bàn phím thật) trên dữ liệu mẫu, không phải từ một phiên dùng thật.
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

</details>

Tiến độ chi tiết và các bước đã xong nằm ở [docs/design.md](docs/design.md#7-tiến-độ).

## Tài liệu

- [Hướng dẫn sử dụng](docs/guide.md): tính năng, cách dùng, kết nối agent, dữ liệu và sao lưu, kiến trúc.
- [docs/design.md](docs/design.md): thiết kế, định dạng dữ liệu, quy tắc đăng ký và tiến độ.
- [docs/architecture/ADR](docs/architecture/ADR): các quyết định thiết kế (workflow v2 là ADR-009 đến ADR-013).

## Giấy phép

Phát hành theo giấy phép [MIT](LICENSE).
