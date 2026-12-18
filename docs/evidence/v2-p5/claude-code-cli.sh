#!/bin/bash
# T-503 bằng chứng: Claude Code thật (claude -p, công cụ Bash) gọi lệnh `toolbox` trên PATH qua shim, chạy task build của dự án mẫu Go.
set -u
S=/tmp/claude-0/s/113283763884/scratchpad/t503
V2=/home/user/ToolsManager/v2
EXE=$V2/artifacts/linux-x64/app/Toolbox          # bản NativeAOT do verify.ps1 publish
PROBE=$V2/artifacts/linux-x64/probe/Toolbox.AotProbe
rm -rf $S && mkdir -p $S/data $S/mise-bin
cp -r $V2/tests/stacks/go $S/repo
printf '#!/bin/sh\nexec /tmp/claude-0/s/113283763884/scratchpad/mise.sh "$@"\n' > $S/mise-bin/mise && chmod +x $S/mise-bin/mise
# Thay cho nút "Cài lệnh toolbox" ở Cài đặt (cùng mã CommandShim), thư mục shim riêng thay cho ~/.local/bin.
$PROBE shim $S/bin $EXE
echo "--- shim:"; cat $S/bin/toolbox
export TOOLBOX2_DATA=$S/data MISE_DISABLE_TOOLS=go PATH=$S/bin:$S/mise-bin:$PATH
toolbox status --json > /dev/null   # tạo cơ sở dữ liệu
# Thay cho thao tác ở giao diện: Cài đặt › Agent "claude-code" (phạm vi dự án, chế độ hỏi); Dự án › "Tin dự án này".
python3 - <<PY
import sqlite3, datetime
c = sqlite3.connect("$S/data/toolbox.db"); now = datetime.datetime.now(datetime.UTC).isoformat()
c.execute("INSERT INTO project (path, trusted) VALUES (?, 1)", ("$S/repo",))
pid = c.execute("SELECT id FROM project WHERE path = ?", ("$S/repo",)).fetchone()[0]
c.execute("INSERT INTO agent (name, scope_project_id, mode, created_at) VALUES ('claude-code', ?, 'ask', ?)", (pid, now))
c.commit()
PY
ask() {
  (cd $S/repo && timeout 300 claude -p "Trong terminal có lệnh toolbox (xem toolbox help). Bạn là agent tên claude-code. Hãy xem dự án này bằng toolbox project --agent claude-code, rồi chạy task build bằng toolbox run build --agent claude-code. Chỉ dùng lệnh toolbox. Báo lại nguyên văn mã thoát và dòng kết quả cuối của toolbox run." \
    --allowedTools "Bash(toolbox:*)" --output-format stream-json --verbose < /dev/null) > $S/$1.jsonl 2>&1
  echo "claude rc=$?"
}
ask lan1
echo "--- đề xuất sau lần 1:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select id,agent_name,kind,target,status from proposal').fetchall())"
# Thay cho nút "Cho chạy một lần" ở Của tôi › Cần chú ý.
python3 -c "import sqlite3;c=sqlite3.connect('$S/data/toolbox.db');c.execute(\"update proposal set status='approved', decided_at='2026-12-17T00:00:00Z' where status='pending'\");c.commit()"
ask lan2
echo "--- lần chạy:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select id,task,status,source from run').fetchall())"
echo "--- nhật ký:"; python3 -c "import sqlite3;[print(r) for r in sqlite3.connect('$S/data/toolbox.db').execute('select agent_name,action,target,result from activity order by id')]"
echo "--- lệnh Bash Claude Code đã gọi:"
for f in lan1 lan2; do echo "[$f]"; python3 - $S/$f.jsonl <<'PY'
import json, sys
for line in open(sys.argv[1]):
    try: m = json.loads(line)
    except ValueError: continue
    if m.get("type") == "assistant":
        for c in m["message"]["content"]:
            if c.get("type") == "tool_use": print("  $", c["input"].get("command"))
            if c.get("type") == "text": print("  >", c["text"].strip().replace("\n", " ")[:400])
    if m.get("type") == "user":
        for c in m["message"]["content"]:
            if isinstance(c, dict) and c.get("type") == "tool_result":
                t = c["content"] if isinstance(c["content"], str) else " ".join(x.get("text", "") for x in c["content"])
                print("    ←", t.strip().replace("\n", " | ")[:500])
PY
done
