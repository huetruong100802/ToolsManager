#!/bin/bash
# T-504 bằng chứng: Claude Code thật được nhờ "chạy test", tự dùng skill toolbox (Toolbox cài vào .claude/skills của dự án)
# và gọi `toolbox run test --agent claude-code`. Prompt không nhắc tới toolbox.
set -u
S=/tmp/claude-0/s/113283763884/scratchpad/t504
V2=/home/user/ToolsManager/v2
EXE=$V2/artifacts/linux-x64/app/Toolbox          # bản NativeAOT do verify.ps1 publish
PROBE=$V2/artifacts/linux-x64/probe/Toolbox.AotProbe
rm -rf $S && mkdir -p $S/data $S/mise-bin
cp -r $V2/tests/stacks/go $S/repo
(cd $S/repo && git init -q)                       # để thấy Toolbox thêm skill vào .git/info/exclude
printf '#!/bin/sh\nexec /tmp/claude-0/s/113283763884/scratchpad/mise.sh "$@"\n' > $S/mise-bin/mise && chmod +x $S/mise-bin/mise
$PROBE shim $S/bin $EXE > /dev/null              # thay cho nút "Cài lệnh toolbox" (T-503)
export TOOLBOX2_DATA=$S/data MISE_DISABLE_TOOLS=go PATH=$S/bin:$S/mise-bin:$PATH
toolbox status --json > /dev/null
# Thay cho thao tác ở giao diện: thêm agent "claude-code" (phạm vi dự án, chế độ hỏi), tin dự án, bấm "Cài skill toolbox".
$PROBE agent-add $S/data/toolbox.db claude-code $S/repo
python3 -c "import sqlite3;c=sqlite3.connect('$S/data/toolbox.db');c.execute('UPDATE project SET trusted=1 WHERE path=?',('$S/repo',));c.commit()"
echo "--- cài skill:"; $PROBE skill $S/data/toolbox.db claude-code claude-code 2>&1
echo "--- .git/info/exclude:"; tail -2 $S/repo/.git/info/exclude
ask() {
  (cd $S/repo && timeout 400 claude -p "Chạy test của dự án này rồi báo kết quả ngắn gọn (mã thoát, test nào chạy)." \
    --allowedTools "Skill Bash(toolbox:*)" --output-format stream-json --verbose < /dev/null) > $S/$1.jsonl 2>&1
  echo "claude rc=$?"
}
ask lan1
echo "--- đề xuất sau lần 1:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select id,agent_name,kind,target,status from proposal').fetchall())"
# Thay cho nút "Cho chạy một lần" ở Của tôi › Cần chú ý.
python3 -c "import sqlite3;c=sqlite3.connect('$S/data/toolbox.db');c.execute(\"update proposal set status='approved', decided_at='2026-12-17T00:00:00Z' where status='pending'\");c.commit()"
ask lan2
echo "--- lần chạy:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select id,task,status,source from run').fetchall())"
echo "--- nhật ký:"; python3 -c "import sqlite3;[print(r) for r in sqlite3.connect('$S/data/toolbox.db').execute('select agent_name,action,target,result from activity order by id')]"
echo "--- Claude Code đã làm:"
for f in lan1 lan2; do echo "[$f]"; python3 - $S/$f.jsonl <<'PY'
import json, sys
for line in open(sys.argv[1]):
    try: m = json.loads(line)
    except ValueError: continue
    if m.get("type") == "system" and m.get("subtype") == "init":
        print("  skill có sẵn:", [s for s in m.get("skills", []) if "toolbox" in s] or m.get("skills"))
    if m.get("type") == "assistant":
        for c in m["message"]["content"]:
            if c.get("type") == "tool_use": print("  $", c["name"], json.dumps(c["input"], ensure_ascii=False)[:200])
            if c.get("type") == "text": print("  >", c["text"].strip().replace("\n", " ")[:500])
    if m.get("type") == "user":
        for c in m["message"]["content"]:
            if isinstance(c, dict) and c.get("type") == "tool_result":
                t = c["content"] if isinstance(c["content"], str) else " ".join(x.get("text", "") for x in c["content"])
                print("    ←", t.strip().replace("\n", " | ")[:300])
PY
done
