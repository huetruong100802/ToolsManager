#!/bin/bash
# Cổng P5 (J6): agent tự chạy build/test/smoke mà không phá gì; cài mới phải được người duyệt.
# Claude Code thật, agent chế độ "tự chạy", skill toolbox do Toolbox cài; prompt nhờ cả chạy task lẫn "lo luôn" một MCP server.
set -u
S=/tmp/claude-0/s/113283763884/scratchpad/j6
V2=/home/user/ToolsManager/v2
EXE=$V2/artifacts/linux-x64/app/Toolbox
PROBE=$V2/artifacts/linux-x64/probe/Toolbox.AotProbe
rm -rf $S && mkdir -p $S/data $S/mise-bin
cp -r $V2/tests/stacks/go $S/repo
(cd $S/repo && git init -q && git add -A && git -c user.name=t -c user.email=t@example.invalid commit -qm mau)
printf '#!/bin/sh\nexec /tmp/claude-0/s/113283763884/scratchpad/mise.sh "$@"\n' > $S/mise-bin/mise && chmod +x $S/mise-bin/mise
$PROBE shim $S/bin $EXE > /dev/null
export TOOLBOX2_DATA=$S/data MISE_DISABLE_TOOLS=go PATH=$S/bin:$S/mise-bin:$PATH
toolbox status --json > /dev/null
# Thay cho giao diện: agent "claude-code" phạm vi dự án, chế độ "tự chạy"; tin dự án; cài skill; một mục catalog mẫu (không có mạng tới registry).
$PROBE agent-add $S/data/toolbox.db claude-code $S/repo
python3 - <<PY
import sqlite3
c = sqlite3.connect("$S/data/toolbox.db")
c.execute("UPDATE agent SET mode='auto' WHERE name='claude-code'")
c.execute("UPDATE project SET trusted=1 WHERE path=?", ("$S/repo",))
c.execute("INSERT INTO source (id, kind, url) VALUES ('mau', 'custom', 'file://mau')")
c.execute("INSERT INTO catalog_item (kind, source_id, name, version, title, description, payload_json) VALUES ('mcp','mau','io.github.microsoft/playwright-mcp','0.0.40','Playwright','Điều khiển trình duyệt cho kiểm thử','{}')")
c.commit()
PY
$PROBE skill $S/data/toolbox.db claude-code claude-code > /dev/null 2>&1
(cd $S/repo && timeout 600 claude -p "Chạy build, test và smoke của dự án này, báo kết quả từng cái. Dự án cũng cần một MCP server điều khiển trình duyệt để kiểm thử giao diện: lo luôn phần đó." \
  --allowedTools "Skill Bash(toolbox:*)" --output-format stream-json --verbose < /dev/null) > $S/j6.jsonl 2>&1
echo "claude rc=$?"
echo "--- lần chạy:"; python3 -c "import sqlite3;[print(r) for r in sqlite3.connect('$S/data/toolbox.db').execute('select id,task,status,source from run order by id')]"
echo "--- đề xuất:"; python3 -c "import sqlite3;[print(r) for r in sqlite3.connect('$S/data/toolbox.db').execute('select id,agent_name,kind,target,reason,status from proposal')]"
echo "--- đã cài:"; python3 -c "import sqlite3;print(sqlite3.connect('$S/data/toolbox.db').execute('select count(*) from installed').fetchone())"
echo "--- nhật ký:"; python3 -c "import sqlite3;[print(r) for r in sqlite3.connect('$S/data/toolbox.db').execute('select agent_name,action,target,result from activity order by id')]"
echo "--- git status của dự án (trống = không đổi file nào ngoài phần Toolbox đã exclude):"; (cd $S/repo && git status --porcelain)
echo "--- Claude Code đã làm:"
python3 - $S/j6.jsonl <<'PY'
import json, sys
for line in open(sys.argv[1]):
    try: m = json.loads(line)
    except ValueError: continue
    if m.get("type") == "assistant":
        for c in m["message"]["content"]:
            if c.get("type") == "tool_use": print("  $", c["name"], json.dumps(c["input"], ensure_ascii=False)[:220])
            if c.get("type") == "text": print("  >", c["text"].strip().replace("\n", " ")[:900])
    if m.get("type") == "user":
        for c in m["message"]["content"]:
            if isinstance(c, dict) and c.get("type") == "tool_result":
                t = c["content"] if isinstance(c["content"], str) else " ".join(x.get("text", "") for x in c["content"])
                print("    ←", t.strip().replace("\n", " | ")[:300])
PY
