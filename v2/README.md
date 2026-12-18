# Toolbox v2 (bản thử)

Toolbox v2 giúp tìm, cài, nối, kiểm và gom công cụ cho AI agent theo từng dự án: MCP server, skill, plugin và công cụ dòng lệnh, cho Claude Code, Codex, Cursor, VS Code và Claude Desktop. Workflow build/test/smoke của dự án nằm trong `mise.toml`, nên chạy được cả ở máy lẫn ở CI.

Đây là bản viết lại theo [ADR-014](../docs/architecture/ADR/ADR-014-toolbox-v2-agent-toolkit.md). Plan, spec và trạng thái từng việc ở [docs/plan-v2.md](../docs/plan-v2.md) (§9). **Toolbox v1 (`src/Toolbox`) vẫn là bản phát hành chính** cho tới khi v2 qua cổng P6.

## Cài

Tải `Toolbox-v2.x.y-win-x64.zip` và file `.sha256` ở trang Releases (tag `v2.*`), kiểm hash, giải nén vào một thư mục rồi chạy `Toolbox.exe`. Bản publish NativeAOT gồm `Toolbox.exe` và vài thư viện native đi kèm (SkiaSharp, HarfBuzzSharp, SQLite), nên giữ cả thư mục. Không cần cài .NET.

- Dữ liệu: `%APPDATA%\Toolbox2` (đổi bằng `TOOLBOX2_DATA`). Tách hẳn khỏi dữ liệu v1 (`%APPDATA%\Toolbox`).
- Lệnh `toolbox` trong terminal: Cài đặt › "Lệnh toolbox trong terminal" › **Cài lệnh toolbox** (ghi `toolbox.cmd` vào `%LOCALAPPDATA%\Toolbox2\bin` và thêm thư mục đó vào PATH của người dùng; mở lại terminal để thấy).
- Chuyển từ v1: Cài đặt › Dữ liệu › **Nhập từ Toolbox v1**. Toolbox chép dữ liệu v1 rồi chỉ đọc bản chép, ghi báo cáo `report.md` liệt kê mục đã chuyển và mục bỏ qua kèm lý do.

## Dùng

- **Khám phá**: tìm trong registry MCP chính thức và các nguồn thêm (catalog riêng, repo skill, marketplace plugin), cài và nối vào nhiều client một lần. Thiếu biến hay thiếu runtime thì thẻ báo đúng chỗ thiếu.
- **Của tôi**: những gì đã cài, lệch hoặc mất ở client nào, kiểm sức khoẻ, đề xuất của agent chờ duyệt.
- **Dự án**: `project.toml` (bộ công cụ dự án cần), nút *Cài đủ cho dự án này*, sơ đồ workflow sửa được từ `mise.toml`, chạy task, sinh GitHub Actions gọi `mise run ci`. Dự án phải được bạn **tin** thì Toolbox mới chạy task hay cài theo file của dự án.
- **Agent**: thêm agent ở Cài đặt › Agent (phạm vi dự án hoặc cả máy, chế độ tự chạy / hỏi / cấm). Agent gọi `toolbox run <task> --agent <tên>` hoặc MCP `toolbox mcp --agent <tên>`; agent **chỉ đề xuất cài**, bạn duyệt. Nút *Cài skill toolbox* ghi skill hướng dẫn agent dùng các lệnh này vào thư mục skill của client.

```text
toolbox search <từ> [--kind mcp|skill|plugin] [--sync]
toolbox show <tên>
toolbox add <tên> [--client a,b] [--project <thư mục>]     # bí mật lấy từ biến môi trường cùng tên hoặc hỏi ẩn
toolbox status | check <tên> | remove <tên>
toolbox project [init|sync] [thư mục]
toolbox run <task> [--wait <giây>] [--hold] [--agent <tên>]
toolbox logs [id] [--tail <số dòng>]
toolbox mcp [--agent <tên>]
```

Mã thoát: 0 xong, 1 lỗi hoặc task lỗi, 2 sai cú pháp, 3 bị từ chối, 4 chờ duyệt hoặc đã gửi đề xuất, 124 hết giờ, 130 Ctrl+C. Mọi lệnh nhận `--json`.

## Cho người phát triển

```powershell
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
dotnet test v2/Toolbox.slnx
pwsh -NoProfile -File v2/scripts/verify.ps1      # cổng: test, publish NativeAOT, kiểm chức năng dưới AOT, đo ngưỡng
```

- .NET 10, Avalonia 12, NativeAOT. Gói NuGet phải chạy được dưới AOT, giấy phép MIT/Apache-2.0/BSD và có trong [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- CI: `.github/workflows/v2.yml` (verify trên Windows, `mise run build` thật trên Ubuntu).
- Phát hành: đẩy tag `v2.*` (ví dụ `v2.0.0-beta.1`). Job `v2` trong `.github/workflows/release.yml` chạy cổng verify, publish win-x64 với số phiên bản lấy từ tag, rồi đăng zip + sha256. Tag có hậu tố (`-beta`, `-rc`) thành bản thử.

## Giới hạn đã biết

Phần này nói thẳng những gì **chỉ mới có test tự động hoặc chỉ chạy trên Linux, chưa ai bấm tay trên Windows**. Chi tiết và bằng chứng ở `docs/plan-v2.md` §9 và §11.

- **Chưa ai bấm tay giao diện.** J1–J7 (tìm và cài, áp bộ công cụ, đọc lỗi, máy mới, workflow, agent, chuyển từ v1) mới được kiểm bằng test headless lái giao diện thật và ảnh chụp. Kiểm thử chấp nhận bấm tay (T-602) chưa làm.
- **Claude Code thật chỉ mới chạy trên Linux** (MCP, lệnh `toolbox`, skill, J6). Trên Windows, đường mise/MCP/CLI/shim/skill có kiểm dưới NativeAOT trong CI nhưng chưa chạy với agent thật. J1 với Claude Code ngoài một phiên Claude Code chưa thử.
- **Nhập từ v1** chưa thử trên dữ liệu v1 thật. Không chuyển: biến nhóm (chỉ ghi tên vào báo cáo; giá trị vẫn nằm mã hoá trong dữ liệu v1), bước dùng tool dựng sẵn của v1 hoặc hậu tố từ bảng khả năng, preset, thử lại, xuất biến, quy tắc `stopdeps`/`run`, tự chạy lại khi đăng nhập. v2 chưa chờ cổng: bước v1 "chờ cổng" thành bước không chờ, báo trong báo cáo.
- Từ giao diện chỉ cài được MCP server; skill và plugin xem được, cài bằng CLI.
- **Phiên bản theo nơi** (mỗi dự án một bản, khoảng `^`/`~`/`latest`, `bundle:`, `outdated`/`update`/`prune`, kiểm cập nhật skill) mới có test tự động trên Linux với registry giả; chưa thử hai dự án hai bản với Claude Code, Codex hay Cursor thật. Client nào dùng bản nào khi máy này và dự án cùng tên khác bản: chỉ Claude Code có tài liệu; Codex, Cursor, VS Code chỉ cảnh báo. Kiểm skill so hash nội dung với nguồn, chưa theo commit; skill toàn máy chưa kiểm. `.mcpb` chưa cài được nên chưa có thư mục theo bản.
- Bản phát hành là một thư mục (khoảng 58 MB trên Windows, zip khoảng 25 MB), không phải một file exe như v1, và **chưa ký số** (Windows SmartScreen có thể cảnh báo).
- Chỉ nhắm Windows 10/11 x64. Bản Linux dùng cho CI và kiểm thử, không phát hành.
