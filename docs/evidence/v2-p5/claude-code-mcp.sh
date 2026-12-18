#!/bin/bash
# T-502 bằng chứng: Claude Code thật (claude -p) gọi MCP server của Toolbox chạy run_task build trên dự án mẫu Go.
set -u
S=/tmp/claude-0/s/113283763884/scratchpad/t502
rm -rf $S/data $S/repo $S/bin && mkdir -p $S/data $S/bin
cp -r /home/user/ToolsManager/v2/tests/stacks/go $S/repo
printf '#!/bin/sh\nexec /tmp/claude-0/s/113283763884/scratchpad/mise.sh "$@"\n' > $S/bin/mise && chmod +x $S/bin/mise
DLL=/home/user/ToolsManager/v2/src/Toolbox.App/bin/Debug/net10.0/Toolbox.dll
export TOOLBOX2_DATA=$S/data MISE_DISABLE_TOOLS=go PATH=$S/bin:$PATH
dotnet $DLL status --json > /dev/null   # tạo cơ sở dữ liệu (migration)
# Thay cho thao tác ở giao diện: Cài đặt › Agent "claude-code" (phạm vi dự án, chế độ hỏi); Dự án › "Tin dự án này".
python3 - <<PY
import sqlite3, datetime
c = sqlite3.connect("$S/data/toolbox.db"); now = datetime.datetime.now(datetime.UTC).isoformat()
c.execute("INSERT INTO project (path, trusted) VALUES (?, 1)", ("$S/repo",))
pid = c.execute("SELECT id FROM project WHERE path = ?", ("$S/repo",)).fetchone()[0]
c.execute("INSERT INTO agent (name, scope_project_id, mode, created_at) VALUES ('claude-code', ?, 'ask', ?)", (pid, now))
c.commit()
PY
cat > $S/mcp.json <<JSON
{"mcpServers": {"toolbox": {"command": "dotnet", "args": ["$DLL", "mcp", "--agent", "claude-code"],
  "env": {"TOOLBOX2_DATA": "$S/data", "MISE_DISABLE_TOOLS": "go", "PATH": "$S/bin:$PATH"}}}}
JSON
ask() {
  (cd $S/repo && timeout 300 claude -p "Dùng tool MCP của toolbox: gọi run_task với task build cho dự án $S/repo. Không dùng công cụ nào khác. Báo lại nguyên văn kết quả tool (lỗi hay thành công) trong một câu ngắn." \
    --mcp-config $S/mcp.json --strict-mcp-config --allowedTools "mcp__toolbox__run_task" --output-format stream-json --verbose < /dev/null) > $S/$1.jsonl 2>&1
  echo "claude rc=$?"
}
ask lan1
echo "--- đề xuất sau lần 1:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select id,agent_name,kind,target,status from proposal').fetchall())"
# Thay cho nút "Cho chạy một lần" ở Của tôi › Cần chú ý.
python3 -c "import sqlite3;c=sqlite3.connect('$S/data/toolbox.db');c.execute(\"update proposal set status='approved', decided_at='2026-12-17T00:00:00Z' where status='pending'\");c.commit()"
ask lan2
echo "--- lần chạy:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select id,task,status,source from run').fetchall())"
echo "--- agent:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select name,mode,client_name,client_version from agent').fetchall())"
echo "--- nhật ký:"; python3 -c "import sqlite3;[print(r) for r in sqlite3.connect('$S/data/toolbox.db').execute('select agent_name,action,target,result from activity order by id')]"
# Lần 3: propose_install. Một mục catalog mẫu (thay cho đồng bộ registry, mạng ở đây không tới registry).
python3 - <<PY
import sqlite3
c = sqlite3.connect("$S/data/toolbox.db")
c.execute("INSERT INTO source (id, kind, url) VALUES ('mau', 'custom', 'file://mau')")
c.execute("INSERT INTO catalog_item (kind, source_id, name, version, title, description, payload_json) VALUES ('mcp','mau','io.github.microsoft/playwright-mcp','0.0.40','Playwright','Điều khiển trình duyệt cho kiểm thử','{}')")
c.commit()
PY
(cd $S/repo && timeout 300 claude -p "Dự án $S/repo cần MCP server điều khiển trình duyệt để kiểm thử giao diện. Dùng tool search của toolbox để tìm, rồi propose_install đúng tên tìm được (kèm lý do, project là $S/repo). Không dùng công cụ nào khác. Báo lại nguyên văn kết quả." \
  --mcp-config $S/mcp.json --strict-mcp-config --allowedTools "mcp__toolbox__search mcp__toolbox__propose_install" --output-format stream-json --verbose < /dev/null) > $S/lan3.jsonl 2>&1
echo "claude rc=$?"
echo "--- đề xuất sau lần 3:"; python3 -c "import sqlite3;[print(r) for r in sqlite3.connect('$S/data/toolbox.db').execute('select id,agent_name,kind,target,reason,status from proposal')]"
echo "--- đã cài:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select count(*) from installed').fetchone())"
