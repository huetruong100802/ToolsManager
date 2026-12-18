# ADR-016: Phiên bản công cụ theo nơi dùng (máy này, từng dự án), học cách của pnpm

- Trạng thái: **Accepted** (2026-12-18). Phần còn lại người dùng giao làm nốt ("cụ thể là chưa làm phần nào thì làm cho xong", plan §11
  "lần 6"); các chỗ lệch ghi ở mục "Lần 6" ngay dưới.
  Lịch sử: **Accepted một phần** (2026-12-18). Bản nháp do agent soạn theo câu hỏi của người dùng: "có bản cập nhật thì sao, muốn đổi version thì sao,
  hai dự án dùng chung nhưng khác version, chung version, máy này; nên tham khảo kiểu pnpm".
  Cập nhật 2026-12-18 (plan §11 "lần 4"): người dùng giao giải quyết "có phiên bản mới", nên **bước 1 và 2** của "Thứ tự làm" đã làm trong
  giới hạn một bản mỗi máy: kiểm/hiện/áp cập nhật ở Khám phá và Của tôi; "Cài đủ" lấy đúng bản lock qua `/versions/{version}`.
  Cập nhật 2026-12-18 (plan §11 "lần 5"): **người dùng chấp nhận "mỗi dự án một bản riêng"** và cách cài/chọn/quản lý bản "tương tự các tool
  của IDE" ("lam tiep di cai ma moi du an mot ban rieng"). Đã chấp nhận và đã làm: **D1**, **D2** (có lệch, xem dưới), **D4**, **D6** phần "một nơi"
  và "mọi nơi đang ở bản này", **D7**. Còn **Proposed**: D3 (khoảng, `latest`), D5 (CLI `outdated`), D6 "mọi nơi" và "lên trong khoảng", D8, D9,
  D10, D11. Lệch so với văn bản bên dưới:
  - D2: không cần migration. Bảng `installed` chưa có ràng buộc duy nhất theo tên (`001_init.sql`), nên một tên có nhiều dòng; mỗi dòng là một
    bản kèm giá trị biến, dùng ở một hay nhiều nơi qua `connection`. Giá trị biến gắn với dòng chứ không với (tên, nơi): khi tách một nơi sang
    bản khác thì chép giá trị và bí mật sang dòng mới; cài bản mới cho một nơi thì lấy giá trị từ dòng cùng tên đã có. Kết quả như D2 muốn:
    đổi bản không phải nhập lại. Thư mục theo bản cho `.mcpb` chưa làm.
  - Đổi bản một nơi đang dùng chung dòng thì tách nơi đó sang dòng mới; nơi là người dùng duy nhất của dòng thì đổi tại chỗ. Chọn một bản đã cài ở
    nơi khác cho nơi chưa có thì nối dùng chung dòng đó (như kho chung của pnpm). Đổi bản sang một bản đã có ở nơi khác thì vẫn tạo dòng mới
    (chưa gộp), không sai nhưng tốn một dòng.
  - D4: "Cài đủ" không đệm `server.json` vào catalog (như lần 4).
  - Câu hỏi mở về bản nào thắng đã có nguồn cho Claude Code (research §10), xem mục "Câu hỏi mở".
- **Lần 6 (2026-12-18), đã làm D3, D5, D6, D8, D9, D10, D11 và các giới hạn của lần 5.** Lệch so với văn bản bên dưới:
  - D2: thư mục theo bản cho `.mcpb` mới có hàm đường dẫn (`ToolboxPaths.PackageDir` → `packages/<tên>/<bản>/`); **v2 chưa cài `.mcpb`**
    (cách cài này báo "chưa hỗ trợ"), nên chưa có gì dùng nó. Đổi sang một bản đã có ở nơi khác giờ **gộp** vào dòng đó khi cùng cách cài và
    cùng giá trị biến (dòng cũ không còn nơi nào thì xoá); khác giá trị thì vẫn tách dòng riêng. Gỡ (thẻ, CLI) chỉ bỏ nơi đang xem; Của tôi
    vẫn gỡ cả dòng (mỗi thẻ ở Của tôi là một dòng, ghi "dùng ở …").
  - D3: khoảng theo node-semver (research §11): `^`, `~`, `latest`, bản thử chỉ khớp khi gốc khoảng cũng là bản thử cùng [major, minor, patch].
    Có registry thì "Cài đủ" giải khoảng theo danh sách bản (`/versions`), không thì dùng bản catalog nếu hợp. Lock còn hợp khoảng thì giữ.
    Đổi bản ghi lại `project.toml` giữ toán tử (`^1.0.0` lên 2.0.0 thành `^2.0.0`), lock chưa có mục thì thêm.
  - D5: CLI `toolbox outdated [--offline] [--all-rows] [--json]` (thoát 1 khi có nơi cũ). Giao diện không có bảng cột riêng: Của tôi đánh dấu
    "Có bản X" theo từng dòng và ghi "dùng ở …"; Khám phá ghi bản theo nơi. Không tự chạy sau mỗi lần đồng bộ.
  - D6: CLI `toolbox update <tên> [--project | --all] [--latest]`: máy này lên bản catalog; dự án khai khoảng thì lên bản cao nhất hợp khoảng,
    khai đúng bản thì cần `--latest`. Thẻ có "Cập nhật" (mọi nơi dùng dòng này), "Chỉ {nơi}" (khi dòng dùng chung) và "Mọi nơi" (khi nơi khác
    ở bản cũ khác); cả ba lên bản catalog (không giải khoảng ở thẻ). `propose_install` nhận `version` (CLI `--pin`); duyệt thì thẻ mở với
    bản đó chọn sẵn.
  - D8: `version = "bundle:<tên>"` lấy bản bộ ghim; bộ không có trên máy thì dùng bản lock và ghi chú. Của tôi › Bộ có "Cập nhật bộ (N)":
    cập nhật dòng của bộ, dự án nối dòng đó ghi lock, `project.toml` giữ `bundle:`. Đổi riêng một dự án khỏi bản của bộ thì dự án rời bộ
    (ghi bản chính xác). Không liệt kê riêng các dự án theo bộ chưa nối dòng đó: "Cài đủ" ở dự án đó thấy "Khác bản".
  - D9: "Dọn bản không dùng (N)" ở Của tôi và `toolbox prune [--dry-run]`: dòng MCP không nối ở đâu, không trong bộ, không trùng (tên, bản)
    trong `lock.json` của dự án máy này biết (dự án đã mở hoặc từng nối). Gỡ như "Gỡ" (xoá file Toolbox quản lý); không đụng cache npm/uv/docker.
  - D10: kiểm skill bằng **hash nội dung** (như `skills check` so `computedHash`), không theo commit: lấy nguồn (clone nông GitHub hoặc thư mục
    cục bộ), tính hash skill cùng tên, so với `skills-lock.json`. Skill sửa tay thì báo, không ghi đè. "Kiểm cập nhật skill" ở lăng kính Dự án,
    cập nhật cần tin dự án. Skill toàn máy chưa kiểm. Plugin: không đổi (Claude Code tự quản).
  - D11: không thêm gì: "Có bản X" của server từ xa dùng `UpdateDiff` sẵn có (URL, header, biến).
- Liên quan: ADR-014 (Toolbox v2), `docs/plan-v2.md` R-16, R-17, R-21, R-30, R-32, §4.2, §4.4, §11 P4 (mục "Phiên bản"),
  `docs/research-v2-prior-art.md` §1 (API registry), §9 (pnpm).

## Bối cảnh: v2 đang làm gì với phiên bản (đọc mã ngày 2026-12-18)

1. **Một bản cho cả máy.** Bảng `installed` (lock máy) có một dòng cho mỗi tên; `McpSetup.InstallAsync` từ chối cài lần hai
   ("đã cài (phiên bản X). Gỡ trước rồi cài lại."). Kết nối của máy này và của mọi dự án đều trỏ vào dòng đó, nên **hai dự án không thể dùng
   hai bản khác nhau**, và dự án không thể khác bản với máy.
2. **Lệnh chạy đã ghim bản**: `npx -y <gói>@<bản>`, `uvx <gói>==<bản>`, `dnx <gói>@<bản>`, `docker run <ảnh>:<bản>` (`RunSpecBuilder`).
   Toolbox không tự tải gói npm/PyPI/NuGet/OCI; bytes nằm trong cache của npm, uv, dotnet, docker, vốn đã dùng chung giữa các nơi.
   Chỉ `.mcpb` và skill là thư mục do Toolbox chép.
3. **R-17 (cập nhật) mới có ở Core**: `UpdateDiff.Compare` và `Lifecycle.ApplyMcpUpdateAsync` có test, nhưng giao diện và CLI **chưa kiểm,
   chưa hiện, chưa áp** cập nhật; trạng thái "Có cập nhật" của §5.4 chưa có. Nút "Nhập lại giá trị" là chỗ duy nhất gọi `ApplyMcpUpdateAsync`.
4. **Lock dự án chưa thật sự khoá**: catalog chỉ giữ bản mới nhất, nên "Cài đủ" cài bản catalog dù `lock.json` ghi bản khác (§11 P4,
   chỉ báo "Dự án ghi bản X, catalog có Y").
5. **Registry có bản cũ**: `GET /v0.1/servers/{name}/versions` và `/versions/{version}` (research §1). Gọi thật 2026-12-18:
   `io.github.brave/brave-search-mcp-server` trả 55 bản (`2.2.0` có `isLatest`, `2.1.5`, `2.1.3`…), lấy riêng `2.1.5` được (HTTP 200).

## pnpm làm thế nào (nguồn: research §9)

- **Kho địa chỉ theo nội dung**: mỗi bản lưu một lần trên đĩa, dự án nào dùng thì liên kết vào; dự án khác bản thì kho có cả hai bản,
  cùng bản thì dùng chung.
- **Khai và khoá tách nhau**: `package.json` khai khoảng (`^1.2.0`), `pnpm-lock.yaml` khoá bản chính xác. CI dùng `--frozen-lockfile`:
  cài đúng lock, không sửa lock.
- **`pnpm outdated`**: cột Current / Wanted (mới nhất hợp khoảng) / Latest; `-r` cho mọi dự án, cột *Dependents* chỉ ra dự án nào đang ở bản
  nào khi chúng khác nhau.
- **`pnpm update`**: mặc định trong khoảng đã khai; `--latest` vượt khoảng; `pnpm up foo@2` lên/hạ về bản chỉ định; ghi lại cả khai báo lẫn lock.
- **Catalog**: một chỗ khai bản dùng chung (`catalog:` trong `package.json`), sửa một dòng là mọi dự án theo; catalog có tên cho nhóm cần bản khác.
- **Toàn máy**: `pnpm add -g` cài riêng, không dính dự án nào.
- **`pnpm store prune`**: xoá bản trong kho không dự án nào còn dùng; vô hại, cần lại thì tải lại.

## Quyết định đề xuất

**D1. Nơi dùng là đơn vị phiên bản.** Có hai loại nơi: *máy này* (như `pnpm add -g`) và *từng dự án* (như `package.json` của dự án).
Trong một nơi, mỗi công cụ đúng một bản (mọi client của nơi đó dùng cùng bản). Khác nơi thì khác bản được.

| Tình huống | Sau ADR này |
|---|---|
| Máy này dùng bản A | Cấu hình chung của client ghi lệnh ghim A |
| Dự án X và Y cùng bản A | Một dòng bản A trong kho, hai nhóm kết nối trỏ vào; cập nhật một chỗ hay từng chỗ đều được |
| Dự án X bản A, dự án Y bản B | Hai dòng trong kho; mỗi dự án ghi lệnh ghim bản của nó vào cấu hình dự án và `lock.json` |
| Máy này bản A, dự án X bản B | Như trên; Claude Code mở dự án dùng bản B (research §10), client khác chưa có nguồn, xem "Câu hỏi mở" |

**D2. Kho nhiều bản.** `installed` thành một dòng cho mỗi (loại, tên, bản, cách chạy). `connection` trỏ vào đúng dòng bản. Thư mục do Toolbox
chép theo bản (`packages/<tên>/<bản>/` cho `.mcpb`). Migration mới chỉ thêm (quy tắc §4.2). Giá trị biến (kể cả bí mật DPAPI) gắn với
(tên công cụ, nơi dùng) chứ không với dòng bản, để đổi bản không phải nhập lại.

**D3. Khai và khoá.** `project.toml` `[[mcp]] version`: mặc định **bản chính xác** (`"2.1.5"`); cho phép khoảng (`"^2.1"`, `"~2.1"`, `"latest"`)
và `"bundle:<tên bộ>"` (D8). `lock.json` luôn là bản đã giải. Máy này: khai và khoá cùng nằm trong SQLite.
*Lý do mặc định là bản chính xác (khác mặc định `^` của pnpm)*: một bản MCP server mới có thể đổi danh sách tool và lượng token agent phải đọc;
R-17 yêu cầu "chỉ cập nhật khi người dùng bấm".

**D4. "Cài đủ" = `--frozen-lockfile`.** Cài đúng bản trong `lock.json`, lấy `server.json` của bản đó qua `/versions/{version}` và đệm vào catalog;
không sửa file của repo (giữ quyết định §11 P4). Không có mạng và chưa đệm bản đó thì báo rõ, không âm thầm cài bản khác. Sửa lệch §11 P4 mục "Phiên bản".

**D5. Kiểm cập nhật = `pnpm outdated -r`.** Sau mỗi lần đồng bộ registry, so mọi nơi dùng với bản mới nhất (`isLatest`) và bản mới nhất hợp
khoảng đã khai. Của tôi › *Cần chú ý*: một hàng mỗi công cụ, cột *Đang dùng* / *Hợp khoảng* / *Mới nhất* / *Dùng ở*
(ví dụ "máy này 2.1.5 · shop-api 2.1.5 · web 2.0.0"). Khám phá: hàng đã cài có nhãn "Có bản 2.2.0". CLI `toolbox outdated [--json]`,
mã thoát 1 khi có mục cũ (như pnpm) để dùng trong CI.

**D6. Cập nhật = `pnpm update`.** Chọn phạm vi: *một nơi*, *mọi nơi đang ở bản này*, hoặc *mọi nơi*. Luôn hiện khác biệt trước (`UpdateDiff`:
bản, lệnh, biến mới bắt buộc, biến bị bỏ), người dùng bấm mới áp (R-17). Mặc định trong khoảng; nút thứ hai "lên mới nhất" (`--latest`).
Áp cho dự án thì ghi `project.toml` + `lock.json` (như pnpm ghi `package.json` + lock), rồi ghi lại cấu hình client và kiểm sức khoẻ (R-27).
Agent vẫn chỉ đề xuất (R-51): `propose_install` nhận thêm bản.

**D7. Đổi bản = `pnpm up foo@2`.** Thẻ có ô "Phiên bản": danh sách từ `/versions` (đánh dấu mới nhất, bản đang dùng ở đâu, bản `deprecated`).
Chọn bản cũ hơn là hạ bản; cùng luồng khác biệt và áp như D6. Hữu ích khi bản mới hỏng (J3).

**D8. Một bản chung cho nhiều dự án = catalog.** Bộ (R-30) ghim bản cho từng mục. Dự án khai `version = "bundle:web"` (như `catalog:`).
Cập nhật mục trong bộ một lần → Toolbox liệt kê dự án theo bộ, áp cho từng dự án (mỗi repo có diff `lock.json` riêng). Dự án cần bản khác
thì khai bản riêng, không theo bộ (như catalog có tên). Bộ nằm trên máy; máy khác vẫn "Cài đủ" nhờ `lock.json`.

**D9. Dọn kho = `pnpm store prune`.** Dòng bản không còn kết nối và không `lock.json` nào đã biết tham chiếu → nút "Dọn bản không dùng" xoá thư mục
Toolbox chép (`.mcpb`, skill). Không đụng cache của npm, uv, dotnet, docker (không phải của Toolbox); chỉ gợi ý lệnh dọn của từng công cụ
sau khi có nguồn cho lệnh đó (§0.3).

**D10. Skill và plugin.** Skill: bản là commit của repo nguồn; "có cập nhật" khi repo nguồn có commit mới; dự án ghim theo `skills-lock.json`
(hash, T-212). Plugin Claude Code: Claude Code tự quản bản qua `claude plugin`; Toolbox chỉ hiển thị.

**D11. Server từ xa** (`remotes`) không có bản trên máy; "cập nhật" chỉ khi `server.json` mới đổi URL, header hoặc biến.

## Câu hỏi mở (phải có nguồn trước khi làm phần liên quan)

- **Cùng tên server ở cả máy này và dự án** (đã có nguồn một phần, 2026-12-18): Claude Code dùng định nghĩa của phạm vi ưu tiên cao nhất, cả mục,
  không trộn trường; thứ tự Local, Project, User, Plugin, claude.ai connectors (research §10). Codex, Cursor, VS Code: **chưa có nguồn**; Toolbox
  chỉ cảnh báo "máy này dùng A, dự án X dùng B" và nói chưa có tài liệu, không khẳng định bản nào chạy (`Places.PrecedenceNote`).
- Registry trả `/versions` một lần (55 bản, `metadata.count`), chưa thấy phân trang; cần đọc `openapi.yaml` trước khi dựa vào.

## Phương án khác đã xét

1. **Giữ một bản cho cả máy** (như hiện tại, kiểu `npm -g`): đơn giản, nhưng không trả lời được "hai dự án khác bản" và "Cài đủ" vẫn không khoá.
2. **Mỗi dự án tự chép riêng, không có kho**: không biết "bản nào đang dùng ở đâu" nên không có `outdated -r`, không dọn được.
3. **Đề xuất**: kho nhiều bản + nơi dùng + khai/khoá + catalog bằng bộ, như trên.

## Thứ tự làm (nếu chấp nhận; số việc T-… gán khi đưa vào §6)

1. Kiểm và hiện cập nhật cho cách dùng hiện tại (D5 phần một bản mỗi máy, D6 "lên mới nhất"): **đã nằm trong spec** (R-17, §5.4), làm được
   không cần ADR này.
2. "Cài đủ" đúng bản lock (D4), đệm `server.json` theo bản.
3. Kho nhiều bản và nơi dùng (D1, D2), migration chỉ thêm, giữ dữ liệu cũ (mỗi dòng cũ thành bản của mọi kết nối hiện có).
4. Đổi bản và cập nhật theo phạm vi (D6, D7), CLI `outdated`/`update`.
5. Bộ ghim bản (D8).
6. Dọn kho (D9).

## Hệ quả (nếu chấp nhận)

- `docs/plan-v2.md`: R-16, R-17 viết lại theo D1–D6; §4.2 (bảng `installed`, `connection`, `secret`), §4.4 (`version` nhận khoảng và `bundle:`).
- `project.toml` cũ (bản chính xác) vẫn đúng nghĩa, không cần chuyển đổi.
- Thêm việc kiểm tay trên Windows: hai dự án hai bản cùng một client.
