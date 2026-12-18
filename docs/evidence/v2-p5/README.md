# Bằng chứng P5 (v2)

Ảnh chụp headless (Avalonia.Headless, `ScreenshotTests`), dữ liệu giả trong thư mục tạm. **Chưa bấm tay.**

| Ảnh | Việc | Nội dung |
|---|---|---|
| `cua-toi-de-xuat-{light,dark}.png` | T-501 | Của tôi › Cần chú ý: `claude-code` (phạm vi dự án, chế độ hỏi) xin chạy `run_task test` với ba nút Từ chối / Luôn cho lệnh này / Cho chạy một lần; `codex` đề xuất cài một MCP server kèm lý do, nút "Xem để cài" (mở Khám phá, không cài) |
| `cai-dat-{light,dark}.png` | T-501, T-504 | Cài đặt › Agent: hai agent (dự án / toàn máy, đang kết nối / chưa), chế độ chạy đổi tại chỗ, ô thêm agent với phạm vi mặc định là dự án đang mở; mỗi agent có chọn client và nút "Cài skill toolbox" (T-504) |

Luồng trên giao diện kiểm bằng `FlowTests.Agent_quan_ly_o_cai_dat_va_duyet_de_xuat_o_cua_toi`; quy tắc duyệt ở `AgentGovernanceTests`. Đề xuất trong ảnh được tạo thẳng bằng Core vì MCP server (T-502) chưa có.

## T-502

[`claude-code-mcp.md`](claude-code-mcp.md): Claude Code thật gọi `run_task build` (chờ duyệt rồi chạy xong) và `propose_install` (tạo đề xuất, không cài). Ảnh `cai-dat-*` có lệnh `… mcp --agent <tên>` dưới mỗi agent.

## T-503

[`claude-code-cli.md`](claude-code-cli.md): Claude Code thật (công cụ Bash) gọi lệnh `toolbox` trên PATH qua shim: `toolbox project`, rồi `toolbox run build --agent claude-code` (lần 1 mã 4 "Chờ duyệt", duyệt rồi lần 2 chạy `go build` mã 0).

| Ảnh | Việc | Nội dung |
|---|---|---|
| `cai-dat-lenh-toolbox-{light,dark}.png` | T-503 | Cài đặt › Lệnh toolbox trong terminal: đã cài shim, nút Cài lại / Gỡ, dòng nhắc thêm thư mục vào PATH (thư mục tạm của test) |

## T-504

[`claude-code-skill.md`](claude-code-skill.md): Claude Code thật được nhờ "chạy test" (không nhắc Toolbox), tự dùng skill `toolbox` do Toolbox cài vào `.claude/skills` của dự án và gọi `toolbox run test --agent claude-code` (chờ duyệt, rồi `go test` mã 0).

## Cổng P5 (J6)

[`j6-claude-code.md`](j6-claude-code.md): Claude Code thật, agent chế độ tự chạy, chạy build/test/smoke qua skill + `toolbox run`; yêu cầu "lo luôn" một MCP server chỉ tạo đề xuất chờ duyệt, không cài.
