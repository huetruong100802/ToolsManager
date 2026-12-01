# ADR-010: Giao diện workflow dạng đồ thị và chạy một phần

- **Trạng thái:** Accepted. Người dùng yêu cầu làm phần UI/UX của workflow (artifact "Workflow theo chặng", 2026-11-30: "implement phần đó cho tôi"); agent chốt phạm vi theo uỷ quyền đó. Muốn xem lại thì đưa về Proposed.
- **Ngày:** 2026-11-30
- **Phạm vi:** app WPF Toolbox. Tiếp nối ADR-009: D8 của ADR-009 ("sơ đồ kéo-thả đồ thị là việc riêng") được mở một phần ở đây; D7 (không giám sát sau khi chạy xong) **vẫn giữ nguyên**.
- **Nguồn:** artifact "Workflow theo chặng" (https://claude.ai/artifact/S238GjDStHsZZiUN1n7jmQ); `docs/plan-workflow-v2.md`; phản hồi của người dùng: workflow không chỉ là một đường thẳng, nhiều khi chỉ quan tâm một nhánh BE hoặc FE, thời gian chạy có thể nhiều giờ.

## Bối cảnh

ADR-009 làm xong động cơ (log, hạn chờ, `needs`, `exports`, `onFail`) nhưng workflow đồ thị chỉ xem và sửa được bằng form dạng danh sách, nên cái người dùng thấy vẫn là "một danh sách bước". Artifact đề xuất bốn thứ: (1) sơ đồ đồ thị có làn, trạng thái sáng lên khi chạy; (2) chạy một phần ("chỉ nhánh BE", "chạy tới bước này"); (3) đổi profile của một bước lúc chạy và lưu thành preset; (4) quy tắc "Khi… thì…" kèm agent, và lần chạy nhiều giờ sống qua lúc đóng app.

## Quyết định

| # | Câu hỏi | Quyết định | Lý do | Xem lại khi |
|---|---|---|---|---|
| D1 | Phạm vi đợt này | Làm **(1) sơ đồ xem** và **(2) chạy tới bước đã chọn**. Chưa làm (3) preset và đổi profile, (4) quy tắc và agent, lần chạy sống qua lúc đóng app | (1) và (2) không đổi dữ liệu lưu, nên không đụng bản trộn ba bên của GUI/MCP và không cần migration. (3), (4) đổi dữ liệu và kiến trúc, cần ADR riêng sau khi người dùng dùng thử sơ đồ | Người dùng dùng sơ đồ và nói cần tiếp |
| D2 | Sơ đồ | Cửa sổ **Sơ đồ chạy** (`StackGraphWindow`): vẽ bằng `Canvas` + `Path` của WPF, không thêm thư viện. Mọi workflow vẽ được: chế độ đồ thị dùng `needs`, chế độ cũ dùng phụ thuộc ngầm của đợt (`StackPlan.LegacyNeeds`). Bố cục tính ở `StackGraphLayout` (thuần, có test): cột = độ sâu dài nhất theo `needs`, làn = hàng; nút ưu tiên làn của bước nó chờ nên mỗi nhánh nằm trên một làn. **Chỉ xem và chạy, không sửa.** Sửa vẫn bằng form hoặc sơ đồ cũ | Sửa trên canvas (nối dây, kéo thả) là phần lớn nhất và rủi ro nhất; xem trước cho người dùng thấy hình dạng thật và trạng thái, rồi mới đầu tư sửa | Người dùng xác nhận hình dạng đúng và muốn sửa trên sơ đồ |
| D3 | Trạng thái sống | Cửa sổ đọc `StackRun` mỗi 500 ms (một `DispatcherTimer`, không đăng ký sự kiện) và chỉ đổi màu, chữ, thời gian đã chờ của nút; không dựng lại bố cục. Nút: chờ (viền xám), đang chạy (viền màu nhấn), xong (xanh), lỗi (đỏ), bỏ qua (mờ). Bấm nút mở panel bên phải: trạng thái, điều kiện chờ, hạn chờ, biến xuất, chờ bước nào, ghi chú, nút mở log | Bản dựng ngắn hơn và chắc hơn sự kiện đa luồng; 500 ms đủ cho thao tác nhìn | Cần cập nhật tức thì |
| D4 | Chạy một phần | `StackRunner.StartTo(ws, stack, mục tiêu)`: chạy các bước mục tiêu **và mọi bước chúng cần** (tổ tiên theo phụ thuộc); bước còn lại có trạng thái mới `Skipped` ("không thuộc phần chạy") và không chạy, không kiểm cổng, không kiểm thư mục. Dùng đường chạy theo phụ thuộc cho cả workflow cũ (phụ thuộc ngầm `LegacyNeeds`), nên chạy tới bước N của workflow đợt cũng đúng. Tác vụ đang chạy cùng khoá vẫn được dùng lại như mọi lần chạy. Thành công khi mọi bước trong phần chạy xong. `onFail`, `exports`, hạn chờ áp dụng như thường | Đúng yêu cầu "chỉ quan tâm một nhánh" mà không cần dữ liệu mới: nhánh là tập tổ tiên của đích | Cần lưu "phần chạy" thành tên (preset) |
| D5 | Xem trước phần chạy | Rê chuột lên một nút thì các nút **không thuộc** phần chạy tới nút đó mờ đi, panel ghi "Chạy tới đây = N bước" | Người dùng thấy ngay cái gì sẽ chạy trước khi bấm | — |
| D6 | MCP | Không thêm công cụ. `run` với `type=stack` nhận thêm `to`: danh sách id hoặc số bước (bắt đầu từ 1). Trạng thái trả `skipped` cho bước không chạy | Giữ 12 công cụ; agent cũng chạy được "chỉ nhánh API" | — |
| D7 | Không làm | Không đổi profile theo bước lúc chạy, không preset, không quy tắc "Khi… thì…", không bước agent, không lần chạy sống qua lúc đóng app, không timeline nhiều giờ. Ghi vào "Giới hạn đã biết" của README | Xem D1. Lần chạy sống qua lúc đóng app là thay đổi kiến trúc (cần tiến trình giám sát tách khỏi GUI), trái D7 của ADR-009 nên cần ADR riêng | Có ADR riêng |

## Hệ quả

- `StepStatus` thêm `Skipped` (cuối enum). Mã chỉ đọc trạng thái này (thẻ workflow, MCP) phải xử lý.
- Dữ liệu lưu trữ không đổi: file cũ và mới đọc lẫn nhau, bản trộn ba bên không cần sửa.
- Chưa ai bấm tay sơ đồ khi dựng ADR này; README ghi rõ phần kiểm bằng UI Automation và phần chưa kiểm.

**Cập nhật:** ADR-011 làm tiếp sửa trên sơ đồ, preset và đổi profile theo bước, thử lại bước lỗi và dòng thời gian. Quy tắc theo sự kiện khác, bước agent và lần chạy sống qua lúc đóng app vẫn chưa làm.
