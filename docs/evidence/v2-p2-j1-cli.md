# Bằng chứng J1 bằng CLI (T-215, cổng P2), 2026-12-17

Môi trường: container Linux (Ubuntu 24.04), .NET 10, Node 22, Claude Code 2.1.351; bản build Debug của `Toolbox.App` (`dotnet Toolbox.dll …`, gọi tắt `toolbox`).
Cô lập hoàn toàn khỏi cấu hình thật: `HOME`, `TOOLBOX2_DATA`, `CODEX_HOME`, `CLAUDE_CONFIG_DIR` trỏ vào thư mục tạm (ghi là `<tạm>`).
Khoá Brave là chuỗi thử không có giá trị thật; trong bản ghi thay bằng `<khoá thử>`.

**Kết luận**: J1 (tìm → cài → nối → kiểm) chạy được bằng CLI cho Codex và Cursor: 3 lệnh sau lần đồng bộ đầu, cài + nối + kiểm 4,9 s.
**Chưa đạt** với Claude Code *trong container này*: Toolbox chạy bên trong một phiên Claude Code, và Claude Code từ chối đọc JSON từ stdin trong phiên của nó.
Toolbox không lách (lách được bằng cách đưa JSON lên dòng lệnh nhưng bí mật sẽ lộ). Đường ghi Claude Code có test với CLI giả (`ClientAdapterTests`);
**phải chạy lại J1 với `--client claude-code` từ terminal thường trên máy người dùng**.
Lần đầu `search --sync` đồng bộ toàn bộ registry mất ~70 s (95 791 mục); các lần sau tìm offline ~0,1 s.

## Phiên chạy

Dòng `✗ claude-code` ở bước `add` là thông báo gốc của Claude Code; sau đó Toolbox được sửa để báo kèm bước tự làm (bước `connect` bên dưới).

```text
$ toolbox search brave search --sync --limit 5
Đang đồng bộ registry MCP chính thức…
Đã đồng bộ 95791 mục trong 69.8 giây.
mcp    io.github.pipeworx-io/brave-search  0.2.1
       Brave Search MCP — independent web index (no Google/Bing dependency)
mcp    io.github.brave/brave-search-mcp-server  2.2.0
       Brave Search MCP Server: web results, images, videos, rich results, AI summaries, and more.
mcp    ai.smithery/arjunkmrm-brave-search-mcp-server  2.0.25
       Search the web, images, videos, news, and local businesses with robust filters, freshness controls…
mcp    io.github.mrfentmen/brave-mcp  1.1.0
       Search with Brave Search API: web results, news results.
mcp    ai.smithery/brave  2.0.58
       Visit https://brave.com/search/api/ for a free API key. Search the web, local businesses, images,…
(rc=0, 70.121186373 s)

$ toolbox search brave --limit 3
mcp    io.github.brave/brave-search-mcp-server  2.2.0
       Brave Search MCP Server: web results, images, videos, rich results, AI summaries, and more.
mcp    io.github.triuzzi/brave-mcp  1.15.0
       MCP server and CLI for Brave DevTools
mcp    io.github.pipeworx-io/brave-search  0.2.1
       Brave Search MCP — independent web index (no Google/Bing dependency)
(rc=0, .1308 s)

$ toolbox show io.github.brave/brave-search-mcp-server
io.github.brave/brave-search-mcp-server  2.2.0
Brave Search MCP Server: web results, images, videos, rich results, AI summaries, and more.

[0] npm · stdio
    npx --registry https://registry.npmjs.org @brave/brave-search-mcp-server@2.2.0  [env: BRAVE_API_KEY]
    biến BRAVE_API_KEY (bắt buộc) (bí mật): Your API key for the service
(rc=0, .1865 s)

$ BRAVE_API_KEY=<khoá thử> toolbox add io.github.brave/brave-search-mcp-server --client claude-code,codex,cursor
Đã cài io.github.brave/brave-search-mcp-server 2.2.0 (npm) → tên trong client: brave-search-mcp-server
  npx --registry https://registry.npmjs.org @brave/brave-search-mcp-server@2.2.0  [env: BRAVE_API_KEY]
  ✗ claude-code: claude mcp add-json: Reading the JSON from stdin is refused inside a Claude Code session, because its permission prompt would not show the server. Run the command outside the session.
  ✓ codex: <tạm>/home/.codex/config.toml
  ✓ cursor: <tạm>/home/.cursor/mcp.json
  Lưu ý: Máy này không có DPAPI (chỉ Windows): bí mật đã ghi vào client nhưng Toolbox không lưu, lần nối sau phải nhập lại.
Kiểm: chạy được · 9 tool · ~9620 token · khởi động 4279 ms
(rc=1, 4.934 s)

$ toolbox connect io.github.brave/brave-search-mcp-server --client claude-code
  ✗ claude-code: Claude Code từ chối ghi khi Toolbox được chạy bên trong một phiên Claude Code.
    Tự làm: Chạy lại lệnh toolbox (hoặc bấm Nối trong giao diện) từ terminal thường, ngoài phiên Claude Code.
(rc=1, .4011 s)

$ toolbox status
Thư mục dữ liệu: <tạm>/data
Đã cài:
  mcp    io.github.brave/brave-search-mcp-server  2.2.0
         codex (user): khớp
         cursor (user): khớp
Client: Claude Code ✓, Codex CLI ✓, Cursor ✓, VS Code –, Claude Desktop –
Runtime: Node v22.23.5, Uv uv 0.11.32 (x86_64-unknown-linux-gnu), Dotnet 10.0.116, Docker Docker version 29.9.3, build 5457199, Mise –, Claude 2.1.351 (Claude Code), Codex –
(rc=0, .3681 s)

# sửa tay file Codex (đổi phiên bản) rồi xem status
Đã cài:
  mcp    io.github.brave/brave-search-mcp-server  2.2.0
         codex (user): lệch (bị sửa tay)
         cursor (user): khớp
Client: Claude Code ✓, Codex CLI ✓, Cursor ✓, VS Code –, Claude Desktop –

$ BRAVE_API_KEY=<khoá thử> toolbox check io.github.brave/brave-search-mcp-server --json
{"ok":true,"code":"ok","toolCount":9,"tools":["brave_web_search","brave_local_search","brave_video_search","brave_image_search","brave_news_search","brave_summarizer","brave_llm_context","brave_place_search","brave_answers"],"startupMs":1170,"tokenEstimate":9620,"error":null,"fix":null}
(rc=0, 1.384 s)

$ toolbox remove io.github.brave/brave-search-mcp-server
Đã gỡ io.github.brave/brave-search-mcp-server.
(rc=0, .1841 s)

$ toolbox status --json
{"dataDir":"<tạm>/data","installed":[],"clients":[{"id":"claude-code","installed":true},{"id":"codex","installed":true},{"id":"cursor","installed":true},{"id":"vsc
```
