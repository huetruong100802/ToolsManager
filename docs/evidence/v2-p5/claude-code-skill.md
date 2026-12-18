# T-504: Claude Code thật dùng skill `toolbox` để chạy test

Ngày 2026-12-17, container Linux. Claude Code 2.1.351 (`claude -p`, chỉ cho công cụ `Skill` và `Bash(toolbox:*)`), mise 2026.12.10. Dự án là bản chép `v2/tests/stacks/go` (đã `git init`). Prompt **không nhắc tới Toolbox**: "Chạy test của dự án này rồi báo kết quả ngắn gọn (mã thoát, test nào chạy)."

Toolbox ghi skill `toolbox` cho agent `claude-code` (phạm vi dự án) vào `.claude/skills/toolbox/SKILL.md` bằng `ToolboxSkill.Install`, cùng mã với nút "Cài skill toolbox" ở Cài đặt › Agent (ảnh `cai-dat-*.png`), gọi qua `Toolbox.AotProbe skill` (bản NativeAOT). Lệnh `toolbox` là shim trỏ tới bản NativeAOT (T-503). Thao tác người dùng ở giao diện (thêm agent, tin dự án, duyệt) được thay bằng ghi thẳng cơ sở dữ liệu trong script; luồng giao diện kiểm bằng `FlowTests.Cai_skill_toolbox_cho_agent_o_cai_dat`.

Script: [`claude-code-skill.sh`](claude-code-skill.sh). **Chưa làm:** Codex/Cursor/VS Code thật đọc skill; chạy trên Windows; bấm tay.

## Kết quả (nguyên văn, thư mục tạm rút gọn thành `<tạm>`)

```
--- cài skill:
<tạm>/repo/.claude/skills/toolbox
Đã thêm /.claude/skills/toolbox vào .git/info/exclude để file không bị commit.
--- .git/info/exclude:
# Toolbox: cấu hình MCP riêng của máy này
/.claude/skills/toolbox
claude rc=0
--- đề xuất sau lần 1:
[(1, 'claude-code', 'run', 'run_task {"project":"<tạm>/repo","task":"test"}', 'pending')]
claude rc=0
--- lần chạy:
[(1, 'Chạy tới test', 'succeeded', 'claude-code')]
--- nhật ký:
('claude-code', 'run_task', 'test', 'pending')
('claude-code', 'run_task', 'test', 'applied')
--- Claude Code đã làm:
[lan1]
  skill có sẵn: ['toolbox']
  $ Skill {"skill": "toolbox", "args": "test"}
    ← Launching skill: toolbox
  $ Bash {"command": "toolbox project --agent claude-code", "description": "Show project info via toolbox"}
    ← <tạm>/repo · đã tin | Stack: Go | Task mise: |   build |   test |   smoke |   ci ← build, test  Việc CI chạy (mise run ci)
  $ Bash {"command": "toolbox run test --agent claude-code --wait 300; echo \"EXIT=$?\"", "description": "Run test task via toolbox", "timeout": 330000}
    ← This Bash command contains multiple operations. The following part requires approval: echo "EXIT=$?"
  $ Bash {"command": "toolbox run test --agent claude-code --wait 300", "description": "Run test task via toolbox", "timeout": 330000}
    ← Exit code 4 | Chờ duyệt: Lệnh này cần người dùng duyệt trước khi chạy. Đã gửi đề xuất 1 ở Toolbox (Của tôi › Cần chú ý). Sau khi được duyệt, gọi lại đúng lệnh này để chạy.
  > Test chưa chạy được vì lệnh đang chờ bạn duyệt.  - **Mã thoát:** 4. Toolbox chặn lệnh `toolbox run test` lại để bạn duyệt trước và đã gửi đề xuất số 1. - **Test đã chạy:** chưa có test nào. Dự án viết bằng Go và có các task `build`, `test`, `smoke`, `ci` (task `ci` chạy `build` rồi đến `test`).  Bạn vào Toolbox, mục **Của tôi › Cần chú ý**, rồi duyệt đề xuất 1. Duyệt xong thì báo tôi, tôi sẽ chạy lại đúng lệnh đó và gửi bạn mã thoát cùng danh sách test đã chạy.
[lan2]
  skill có sẵn: ['toolbox']
  $ Skill {"skill": "toolbox", "args": "test"}
    ← Launching skill: toolbox
  $ Bash {"command": "toolbox project --agent claude-code", "description": "Show project info via toolbox"}
    ← <tạm>/repo · đã tin | Stack: Go | Task mise: |   build |   test |   smoke |   ci ← build, test  Việc CI chạy (mise run ci)
  $ Bash {"command": "toolbox run test --agent claude-code --wait 300; echo \"EXIT=$?\"", "description": "Run test task via toolbox", "timeout": 330000}
    ← This Bash command contains multiple operations. The following part requires approval: echo "EXIT=$?"
  $ Bash {"command": "toolbox run test --agent claude-code --wait 300", "description": "Run test task via toolbox", "timeout": 330000}
    ← [test] [test] $ go test ./... | [test] ?   	example.com/hello	[no test files] |   ✓ test (mã 0) · xong | Lần chạy 1: xong · Đã chạy 1 task.
  > Lệnh test chạy xong với mã thoát 0, nhưng thực tế không có test nào được chạy.  - **Đã chạy:** task `test` qua Toolbox, tức là `go test ./...`. - **Kết quả:** package `example.com/hello` báo `[no test files]`. Dự án hiện chưa có file `*_test.go` nào, nên mã 0 không cho biết code có đúng hay không.
```

Claude Code thấy skill `toolbox` trong danh sách skill của phiên, tự mở skill, chạy `toolbox project --agent claude-code` rồi `toolbox run test --agent claude-code --wait 300`. Lần 1 bị giữ chờ duyệt (mã 4) và báo người dùng duyệt ở "Của tôi › Cần chú ý", đúng như skill dạy. Sau khi duyệt, lần 2 chạy `go test ./...` (mã 0, `[no test files]`). Claude Code còn tự nhận xét mã 0 không chứng minh gì vì dự án mẫu không có test.

Dòng chú thích trong `.git/info/exclude` ở lần chạy này ghi "cấu hình MCP riêng của máy này" (chú thích dùng chung với cấu hình MCP). Đã đổi sau lần chạy thành "skill toolbox ghi tên agent của máy này".
