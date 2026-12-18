#!/bin/bash
# T-601 bằng chứng: nhập một thư mục dữ liệu v1 (JSON tự dựng theo khoá [DataMember] của v1) rồi chạy workflow vừa nhập bằng
# `toolbox run` với mise thật. Chưa phải dữ liệu v1 thật của người dùng.
set -u
S=/tmp/claude-0/s/113283763884/scratchpad/v1e
V2=/home/user/ToolsManager/v2
rm -rf $S && mkdir -p $S/v1 $S/proj/api $S/data $S/mise-bin
cat > $S/v1/workspaces.json <<JSON
{"workspaces":[{"id":"w1","name":"Demo","path":"$S/proj","color":0,"bindings":[],"customs":[{"id":"c1","label":"Api","commandLine":"sh -c 'pwd; echo READY; sleep 30'","cwd":"api"},{"id":"c2","label":"Build","commandLine":"echo build-ok"},{"id":"c3","label":"Test","commandLine":"sh -c 'echo test in \$(pwd)'"}],
"stacks":[{"id":"s1","label":"Dev","steps":[{"kind":"custom","action":"c2","wait":"exit"},{"kind":"custom","action":"c1","wait":"log","waitLog":"READY","timeout":20},{"kind":"custom","action":"c3","wait":"exit"}]}]}]}
JSON
printf '#!/bin/sh\nexec /tmp/claude-0/s/113283763884/scratchpad/mise.sh "$@"\n' > $S/mise-bin/mise && chmod +x $S/mise-bin/mise
sha_before=$(sha256sum $S/v1/workspaces.json)
dotnet run --project $V2/tests/Toolbox.AotProbe -- import-v1 $S/data/toolbox.db $S/v1 $S/data
echo "--- v1 không đổi:"; [ "$sha_before" = "$(sha256sum $S/v1/workspaces.json)" ] && echo giống
echo "--- mise.toml:"; cat $S/proj/mise.toml
echo "--- .toolbox/flow.toml:"; cat $S/proj/.toolbox/flow.toml
# Thay cho nút "Tin dự án này" ở giao diện.
python3 -c "import sqlite3;c=sqlite3.connect('$S/data/toolbox.db');c.execute('update project set trusted=1');c.commit()"
echo "--- toolbox run dev:"
cd $S/proj && TOOLBOX2_DATA=$S/data PATH=$S/mise-bin:$PATH timeout 120 dotnet $V2/src/Toolbox.App/bin/Debug/net10.0/Toolbox.dll run dev
echo "rc=$?"
