# ADR-009: Workflow của Toolbox: chờ theo log, phụ thuộc giữa bước, truyền giá trị, dọn khi lỗi

- **Trạng thái:** Accepted. Người dùng yêu cầu cải thiện workflow ngày 2026-11-30 ("goal: workflow improvement"), agent chốt thiết kế theo uỷ quyền đó. Muốn xem lại thì đưa về Proposed.
- **Ngày:** 2026-11-30
- **Phạm vi:** app WPF Toolbox (`src/Toolbox`), tương ứng Tầng 2 của `docs/TECHNOTE-REARCH-V2.md` mục 5 (Pha 2). Không liên quan ToolBox Platform: workflow engine G3 (ADR-007) là sản phẩm khác, không dùng chung code.
- **Nguồn:** `docs/TECHNOTE-REARCH-V2.md` Pha 2; `docs/plan-workflow-v2.md` (kế hoạch theo giai đoạn); `Core/Workspaces/StackRunner.cs`.

## Bối cảnh

Workflow (`StackDef`/`StackStep`) hiện chạy theo **đợt**: các bước liên tiếp cùng `Group > 0` chạy song song, bước không nhóm chạy riêng, và đợt sau chỉ bắt đầu khi mọi bước của đợt trước đã đạt điều kiện chờ (`wait`: `none`, `port`, `exit`).

Technote mở khoá Pha 2 với điều kiện "Tầng 1 đã ổn định qua sử dụng thực tế; tác giả hoặc ít nhất 3 người dùng có nhu cầu lặp lại về phụ thuộc giữa các lệnh". **Điều kiện này chưa được kiểm chứng** (dùng thử lần 1 và Gate 1 chưa xong, xem `docs/plan-tier1-next.md`). Người dùng chủ động yêu cầu làm workflow ngày 2026-11-30, nên ADR này mở băng có phạm vi hẹp và ghi rõ chỗ chưa kiểm chứng. Gate 1 vẫn còn mở và không bị thay thế bởi ADR này.

### Giới hạn thật của mô hình hiện tại

| # | Giới hạn | Hệ quả |
|---|---|---|
| L1 | Chỉ chờ được cổng mở hoặc lệnh thoát. Dịch vụ không mở cổng (worker, watcher, trình giả lập thiết bị) thì không có cách biết "đã sẵn sàng" | Người dùng chèn lệnh `timeout /t 10` làm bước chờ giả |
| L2 | Hạn chờ cổng là 120 giây cho mọi bước, chờ thoát thì không có hạn | Build treo thì workflow treo vô hạn; dev server nặng thì 120 giây không đủ |
| L3 | Chỉ có "tuần tự" và "đợt song song". Hai nhánh độc lập có độ dài khác nhau (API + DB sim, rồi web) phải chờ nhau ở ranh giới đợt | Khởi động chậm hơn mức cần thiết; không diễn tả được "web chỉ cần API, không cần DB sim" |
| L4 | Giá trị sinh ra lúc chạy (URL, cổng ngẫu nhiên, token tạm) không đi từ bước này sang bước sau | Phải ghi file trung gian bằng tay |
| L5 | Bước lỗi thì các tác vụ nền đã bật vẫn chạy tiếp (để xem log) | Lần sau chạy lại bị "trùng cổng" vì lần trước còn sót tiến trình |

## Quyết định

| # | Câu hỏi | Quyết định | Lý do | Xem lại khi |
|---|---|---|---|---|
| D1 | Chờ theo log | Thêm `wait: "log"` kèm `waitLog`: chuỗi con, **không phân biệt hoa thường**, tìm trong dòng output đã bỏ mã màu ANSI và đã che secret. Không dùng regex. Lệnh chạy ở cửa sổ riêng (`window`) không có log nên bước hỏng ngay lúc đối chiếu. Tác vụ được dùng lại mà bộ đệm log (2000 dòng) chưa đầy và không thấy chuỗi thì **vẫn chờ**; bộ đệm đã đầy mà không thấy thì coi là đã sẵn sàng (dòng cần tìm có thể đã trôi mất) | Substring đủ cho "Now listening on", "Compiled successfully", "ready in". Regex kéo theo ReDoS, thoát ký tự `(`, `.` và `[` trong log, và người dùng WPF không đọc được mẫu regex. Tìm trong output đã che secret vì đó là thứ duy nhất lưu trong bộ nhớ | Có nhu cầu bắt nhóm hoặc khớp nhiều dòng |
| D2 | Hạn chờ | Thêm `timeout` (giây) cho từng bước, áp cho cả `port`, `log` và `exit`. `0` hoặc thiếu: giữ mặc định cũ (cổng và log 120 giây, `exit` không hạn). Tối đa 86400. Hết hạn thì bước **lỗi**, nhưng **không tự dừng** tác vụ (xem D6 cho việc dọn) | Giữ nguyên hành vi của mọi workflow đã có. Không tự giết tiến trình khi hết hạn vì người dùng cần xem log của nó | Có nhu cầu "hết hạn thì tự dừng" riêng từng bước |
| D3 | Phụ thuộc giữa bước | Thêm `id` (tuỳ chọn) cho bước và `needs`: danh sách id bước phải **đạt điều kiện chờ của nó** trước khi bước này bắt đầu. Workflow ở **chế độ đồ thị** khi `graph: true` hoặc có bước nào có `needs`. Quy tắc chế độ đồ thị: (1) bước không có `needs` bắt đầu ngay khi workflow chạy; (2) `needs` chỉ được trỏ tới bước **đứng trước** trong danh sách, nên không có chu trình và danh sách luôn là một thứ tự topo; (3) `group` bị cấm; (4) id duy nhất, ký tự `a-z 0-9 _ -`, tối đa 40; (5) bước lỗi thì không bật thêm bước nào, các bước đang chờ dở chạy nốt rồi workflow dừng (giống ranh giới nhóm hiện nay). Workflow không có `graph` và không có `needs` chạy **y hệt trước**, bằng đường chạy cũ | Dữ liệu cũ không đổi nghĩa, nên không cần migration và test cũ là hàng rào hồi quy. "Chỉ trỏ về trước" biến phát hiện chu trình thành kiểm tra thứ tự, và làm "Chạy lại từ bước này" vẫn có nghĩa (các bước phía trước coi như xong). Điều kiện "đạt" của một cạnh là `wait` của chính bước được chờ, nên không cần ba loại cạnh riêng như technote: `afterSuccess` = `exit`, `waitForPort` = `port`, `waitForLogPattern` = `log` | Cần điều kiện khác nhau trên từng cạnh tới cùng một bước |
| D4 | Tên trường so với technote | Dùng `needs` ở **bước của workflow**, không dùng `dependsOn` ở profile như technote. `dependsOn` ở mức profile trong `.toolbox/workspace.json` (ADR-008 D5) vẫn **không hỗ trợ** và vẫn báo lỗi | Điều kiện chờ đã nằm ở bước; profile chạy riêng lẻ thì không có "bước trước" để chờ. Giữ hai tên khác nhau tránh nhầm hai ý nghĩa | Chia sẻ workflow qua 1D cho thấy cần phụ thuộc ở profile |
| D5 | Truyền giá trị giữa bước | Bước khai báo `exports`: danh sách tên biến. Khi chạy, dòng output có dạng `::toolbox-set-env::TÊN=GIÁ_TRỊ` mà TÊN **nằm trong `exports`** được ghi lại, và tất cả bước chạy **sau** bước đó (tổ tiên theo `needs`, hoặc mọi bước ở đợt trước trong chế độ cũ) nhận nó làm biến môi trường. Bước khai báo `exports` chỉ coi là xong khi đã thấy đủ các tên đã khai báo; tác vụ thoát mà thiếu tên thì bước lỗi. **Biến của nhóm biến thắng** nếu trùng tên. Giá trị tối đa 1024 ký tự, không có ký tự điều khiển và không chứa `& | < > ^ " %` (vi phạm thì bước lỗi, nêu rõ tên và ký tự). Không có biểu thức, điều kiện hay vòng lặp | Chương trình tuỳ ý in ra màn hình nên khai báo trước là cách duy nhất để một dòng log không tự ý đặt `PATH` hay `COMSPEC` cho bước sau. Lệnh nền chạy qua `cmd.exe /c`, nơi `%TÊN%` được mở rộng **trước** khi phân tích cú pháp, nên giá trị chứa ký tự đặc biệt của cmd sẽ chèn lệnh vào dòng lệnh của bước sau. Chặn các ký tự đó đóng lỗ hổng mà không cần cơ chế thoát ký tự | Có nhu cầu truyền giá trị chứa các ký tự bị chặn (chuyển sang file trung gian do Toolbox cấp) |
| D6 | Dọn khi lỗi | Thêm `onFail` ở workflow: `keep` (mặc định, như hiện nay) hoặc `stop`. `stop`: khi workflow kết thúc ở trạng thái **Failed**, dừng mọi tác vụ **do lần chạy này bật** (không đụng tác vụ dùng lại từ trước). Không áp cho `Cancelled`, vì người dùng đã tự dừng | Sửa L5 mà không phá thói quen xem log sau lỗi. Mặc định giữ nguyên | Người dùng muốn `stop` là mặc định |
| D7 | Giám sát sau khi chạy xong | **Không làm** "tự dừng các bước phụ thuộc khi bước gốc dừng" của technote. Workflow kết thúc là kết thúc: các tác vụ nền chạy tiếp độc lập, như hiện nay | Giám sát liên tục cần một tiến trình quản lý sống lâu hơn lần chạy, kéo theo trạng thái cần lưu và khôi phục. Đó là một tính năng riêng, chưa có nhu cầu thật được ghi nhận | Có nhu cầu thật, kèm ADR riêng. Cập nhật: [ADR-012](ADR-012-workflow-rules-background.md) thêm lần chạy nền và quy tắc theo dõi, nhưng chưa có "tự dừng bước phụ thuộc" |
| D8 | Giao diện | Form sửa workflow (`StackEditSheet`) thêm: kiểu chờ "Chờ dòng log" + ô chuỗi, ô hạn chờ, ô `exports`, hộp "Chạy theo phụ thuộc" (bật thì mỗi bước có ô "Chạy sau bước" nhập số bước, tự điền "bước ngay trước" khi bật cho workflow cũ để hành vi không đổi), ô "Khi lỗi". Workflow ở chế độ đồ thị **không mở bằng sơ đồ** (`StackDiagram`) mà mở bằng form, vì sơ đồ chỉ biểu diễn được đợt tuần tự và song song. `StackDiagram` giữ nguyên mọi trường mới khi sửa workflow cũ | Sơ đồ kéo-thả đồ thị là một việc lớn riêng (README đã ghi "chưa làm"). Form dùng số bước vì người dùng nhìn thấy số ở đầu mỗi dòng; lưu bằng id nên đổi thứ tự không làm sai tham chiếu | Có nhu cầu vẽ đồ thị |
| D9 | MCP | Không thêm công cụ MCP, vẫn 12 công cụ cố định. `save type=stack` (và `create_stack`, `update_stack`) nhận thêm `id`, `needs`, `waitLog`, `timeout`, `exports` ở bước và `graph`, `onFail` ở workflow. `get type=stack` trả đủ các trường đó. Agent sửa workflow theo đúng quyền hiện có (không qua đề xuất) | Theo nguyên tắc "số công cụ không đổi theo tính năng" của CLAUDE.md | — |
| D10 | Chia sẻ qua gói `.toolbox` và 1D | Gói chia sẻ chép đủ các trường mới. `.toolbox/workspace.json` (1D, chưa làm) dùng lại `StackDef`, nên các trường này đi theo. Validator của 1D phải kiểm `needs` trỏ về trước và `exports` hợp lệ như bộ kiểm của app | Một nguồn luật cho mọi đường vào | — |

## Bảo mật

- `exports` là đường duy nhất cho output của một tiến trình ảnh hưởng tới môi trường của tiến trình khác. Ràng buộc: tên khai báo trước, giá trị không có ký tự của cmd, nhóm biến thắng khi trùng tên, nên một tiến trình không thể đặt `PATH` hay đè một secret của nhóm biến.
- Giá trị export hiện trong log của chính bước tạo ra nó (nó in ra màn hình). **Không dùng `exports` cho secret.** README ghi điều này.
- `waitLog` chỉ đọc bộ đệm trong bộ nhớ, không đọc file log nên không có đường nào đọc file ngoài thư mục `runs`.

## Hệ quả

- `StackStep` thêm 5 trường tuỳ chọn, `StackDef` thêm 2. Tất cả `EmitDefaultValue = false`, nên file của người không dùng không đổi một byte.
- `TaskHost` thêm sự kiện `LineReceived` (có nội dung dòng). `LineAdded` hiện chỉ báo "có dòng mới", không đủ để chờ chuỗi mà không bỏ sót khi output dồn dập.
- Đường chạy cũ của `StackRunner` giữ nguyên. Đường đồ thị là mã mới; hai đường dùng chung `RunStep` và các hàm chờ.
- Phép trộn ba chiều của `workspaces.json` coi mỗi workflow là một khối, nên không cần đổi.
- README: bỏ chỗ nói workflow chỉ có tuần tự và đợt; thêm mục "Giới hạn đã biết" cho phần chưa thử tay.

## Chưa làm (cố ý)

- Sơ đồ kéo-thả cho đồ thị phụ thuộc (D8).
- Tự dừng bước phụ thuộc khi bước gốc dừng sau khi workflow đã xong (D7).
- Điều kiện, vòng lặp, thử lại, bước tuỳ chọn có thể lỗi, nhiều workspace. Technote vẫn cấm các mục này ở Tầng 2.
