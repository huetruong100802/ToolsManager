# Kế hoạch: cải thiện workflow của Toolbox (Tầng 2, giai đoạn W1–W4)

Cập nhật 2026-11-30. Thiết kế đã chốt ở `docs/architecture/ADR/ADR-009-workflow-v2.md`; file này chia việc thành giai đoạn để làm và kiểm. Nhánh: `feature/workflow-v2` (tách từ `feature/run-tab-readiness`, nên PR sẽ kéo theo commit `f4db3fd` nếu nhánh đó chưa vào `main`).

## Mục tiêu

Workflow chờ được dịch vụ không mở cổng, có hạn chờ riêng từng bước, chạy được các nhánh độc lập song song theo phụ thuộc thật, truyền được giá trị lúc chạy, và dọn tiến trình sau khi lỗi. Workflow đã có chạy y hệt như trước.

**Hoàn thành khi:** cả bốn giai đoạn đã xong, toàn bộ test pass (gồm 875+ test cũ), README và ADR phản ánh đúng phần đã làm và phần chưa thử tay, và đã commit.

## Quy tắc chung

- Không thêm NuGet vào `Toolbox.csproj`. Không đụng `platform/`.
- Mọi trường mới `EmitDefaultValue = false`, có test "file cũ đọc được" và "file không dùng tính năng không đổi byte".
- Đường chạy cũ (`graph` tắt, không có `needs`) không đổi hành vi. Bộ test `StackRunnerTests`, `StackParallelTests`, `StackRunFromTests` phải xanh mà không sửa.
- Mỗi giai đoạn kết thúc bằng test xanh. Hai test chạy tiến trình hay hỏng ngẫu nhiên (xem `plan-tier1-next.md`): chạy lại riêng trước khi tìm lỗi.

## W1. Chờ theo log và hạn chờ riêng

Dữ liệu và chạy:
- `WaitKind.Log`; `StackStep.WaitLog`, `StackStep.TimeoutSec` (`waitLog`, `timeout`).
- `TaskHost.LineReceived(TaskInfo, string)`.
- `StackResolver.Resolve`: kiểm `waitLog` không rỗng, lệnh không chạy ở cửa sổ riêng, `timeout` trong 0–86400.
- `StackRunner`: nhánh `WaitKind.Log`, hạn chờ theo bước cho `port`, `log`, `exit`.

Phía người dùng:
- `StepEditRow`: kiểu chờ "Chờ dòng log", ô chuỗi, ô hạn chờ. `StackEditSheet.xaml` hiện các ô này.
- `StackDiagram.Clone` và `WorkspacePack` chép trường mới.
- MCP: `ParseSteps`, mô tả công cụ, `get type=stack`, `list_setup`.

Nghiệm thu:
- Test chạy thật: bước in "READY" sau 1 giây thì bước kế chỉ bắt đầu sau đó; không in thì lỗi sau `timeout`.
- Test tác vụ dùng lại (bộ đệm chưa đầy và đã đầy).
- JSON đi-về, file cũ đọc được, bước hỏng nêu đúng lý do.

## W2. Phụ thuộc giữa bước (đồ thị)

- `StackStep.Id`, `StackStep.Needs`, `StackDef.Graph`; `StackPlan.IsGraph`, `StackPlan.Validate(StackDef)` (id, trỏ về trước, cấm `group`, id đúng ký tự).
- `StackRunner`: đường chạy đồ thị. Bước sẵn sàng khi mọi `needs` đã Done; chạy song song các bước sẵn sàng; lỗi thì không bật thêm, bước đang chờ chạy nốt. "Chạy lại từ bước N": bước < N coi như xong.
- `WorkspaceEditor.CheckStack`, `Readiness` và `CommandMap` báo workflow hỏng khi `Validate` lỗi.
- Form: hộp "Chạy theo phụ thuộc", ô "Chạy sau bước". Workflow đồ thị mở bằng form, không mở bằng sơ đồ.
- MCP: `id`, `needs`, `graph`.

Nghiệm thu:
- Test `Validate`: id trùng, trỏ tới bước sau, trỏ tới chính mình, trỏ tới id không có, `group` cùng `graph`.
- Test chạy thật: kim cương A → (B, C) → D; B chậm hơn C thì D vẫn chờ B; nhánh độc lập không chờ nhau.
- Test bước lỗi ở một nhánh: nhánh kia chạy nốt, D không chạy.
- Test hồi quy: bộ test cũ không sửa.

## W3. Truyền giá trị giữa bước

- `StackStep.Exports`; bộ đọc dòng `::toolbox-set-env::TÊN=GIÁ_TRỊ`; kiểm tên và giá trị (ADR-009 D5).
- `StackRunner`: thu giá trị bằng `LineReceived` đăng ký **trước** khi bật tác vụ; bước có `exports` chỉ xong khi đủ tên; trộn vào `Spec.Env` của bước sau, nhóm biến thắng khi trùng.
- Form: ô `exports`. MCP: `exports`.

Nghiệm thu:
- Test chạy thật: A in `::toolbox-set-env::URL=http://localhost:5000`, B ghi `%URL%` ra file, đúng nội dung.
- Test từ chối: tên không khai báo bị bỏ qua; giá trị có `&` hoặc `%` thì bước lỗi; tác vụ thoát mà thiếu tên thì lỗi.
- Test nhóm biến thắng khi trùng tên.

## W4. Dọn khi lỗi và hoàn thiện tài liệu

- `StackDef.OnFail` (`keep` | `stop`); `StackRun` dừng tác vụ do lần chạy bật khi kết thúc Failed (không dừng khi Cancelled, không đụng tác vụ dùng lại).
- Form: ô "Khi lỗi". MCP: `onFail`.
- README: tính năng, mục MCP, "Giới hạn đã biết". `docs/architecture/DECISIONS.md`: P-011. `CLAUDE.md`: một dòng về workflow của app WPF.
- Cập nhật mục "Kết quả" cuối file này.

Nghiệm thu:
- Test `stop`: bước 1 bật tác vụ nền, bước 2 lỗi, tác vụ nền bị dừng. Test `keep`: còn chạy. Test tác vụ dùng lại không bị dừng.
- `dotnet test` toàn bộ xanh; `dotnet build -c Release` xanh.
- Chụp màn hình form mới bằng `tools/shoot.ps1` hoặc UI Automation nếu chạy được trên máy này; nếu không thì ghi rõ là chưa chụp.

## Rủi ro

| Rủi ro | Cách giảm |
|---|---|
| Đường đồ thị làm hỏng workflow cũ | Hai đường chạy tách nhau; chọn đường theo `IsGraph`; bộ test cũ là hàng rào |
| Test chạy tiến trình ngẫu nhiên hỏng | Dùng `[Collection("ChayTienTrinh")]`, lệnh ngắn, hạn chờ rộng, và `Eventually` thay vì `Sleep` |
| Bỏ sót dòng log khi output dồn dập | Đăng ký `LineReceived` trước khi bật tác vụ; quét bộ đệm cho tác vụ dùng lại |
| Trường mới bị mất khi sửa bằng sơ đồ | `StackDiagram.Clone` chép đủ; test đi-về |
| Giao diện chưa chạm tay | Ghi vào "Giới hạn đã biết" của README, không ghi Đạt |

## Kết quả (2026-11-30)

| Giai đoạn | Commit | Trạng thái |
|---|---|---|
| W1 chờ dòng log, hạn chờ riêng | 84be25a | Xong, test tự động |
| W2 phụ thuộc `needs`, nhánh song song | 78feb3e | Xong, test tự động |
| W3 `exports` giữa các bước | 2551d00 | Xong, test tự động |
| W4 `onFail`, chia sẻ gói, tài liệu | commit W4 | Xong, test tự động |

Kiểm tay: dùng UI Automation trên Toolbox.exe thật với dữ liệu tạm (`TOOLBOX_DATA`): mở form sửa, thấy đủ ô mới (Khi workflow lỗi, Chạy theo phụ thuộc, Dòng log chứa, Hạn chờ, Xuất biến, Chạy sau bước), bật tắt `graph` không đổi số bước, bấm Chạy hiện trạng thái từng bước, bấm Dừng. Trong lần thử đó bước API "chờ dòng log" bị dừng thì ghi "tác vụ đã thoát mà chưa xuất API_URL" (đã sửa thành báo "bị dừng"). Người dùng chưa tự bấm thử.

Ghi chú cho 1D (`.toolbox/workspace.json`, ADR-008): khi làm phải mang đủ `graph`, `onFail` và các trường bước mới (`waitLog`, `timeout`, `id`, `needs`, `exports`); `StackStep.Clone()` là chỗ chép.

## Giai đoạn giao diện U1–U2 (ADR-010, 2026-11-30)

Sau W1–W4, phần giao diện theo artifact "Workflow theo chặng" được làm một phần. Thiết kế ở `docs/architecture/ADR/ADR-010-workflow-graph-ui.md`.

| Giai đoạn | Nội dung | Trạng thái |
|---|---|---|
| U1 | `StackGraphLayout` (bố cục cột/làn, có test), `StackGraphWindow` (canvas WPF, trạng thái sống 500 ms, panel chi tiết, mở log), nút **Sơ đồ** trên thẻ workflow | Xong; test bố cục tự động, đã mở và bấm bằng UI Automation |
| U2 | `StackRunner.StartTo`, `StepStatus.Skipped`, "Chạy tới bước này" kèm xem trước khi rê chuột, MCP `run to` | Xong; test chạy tiến trình thật và qua MCP |

Chưa làm (cần ADR riêng): sửa trực tiếp trên sơ đồ (nối dây, panel thay form), đổi profile theo bước và preset, quy tắc "Khi… thì…" kèm agent, timeline nhiều giờ, lần chạy sống qua lúc đóng app. Dây nối hai bước cách xa nhau có thể đi sau nút ở cột giữa. Người dùng chưa tự bấm thử sơ đồ.

## Giai đoạn U3–U6 (ADR-011, 2026-11-30)

| Giai đoạn | Nội dung | Trạng thái |
|---|---|---|
| U3 | Sửa trên sơ đồ (`StackGraphEditor`, panel sửa, Lưu/Huỷ), `StackDef.Clone` | Xong; test logic, đã bấm bằng UI Automation (đổi phụ thuộc, thêm bước, lưu, đọc lại file) |
| U4 | `StackDef.Presets`, `StartWith`/`StartPreset`, chọn profile theo bước, chọn và xoá preset, MCP `run preset` và `save presets`, chia sẻ gói | Xong; test chạy tiến trình thật và MCP; đã bấm chạy preset và đổi profile bằng UI Automation |
| U5 | `StackStep.Retry`/`RetryDelaySec`, `WithRetry` trong bộ chạy, ô trên panel sửa | Xong; test chạy thật (lỗi lần đầu rồi thành công, hết lượt, không khai báo, người dùng dừng) |
| U6 | `StackTimeline`, nút Dòng thời gian, `StepProgress.StartedAt/FinishedAt` | Xong; test tính toán và ghi giờ, đã xem bằng UI Automation |

Phần còn lại làm ở U7–U9 bên dưới.

## Giai đoạn U7–U9 (ADR-012, 2026-11-30)

| Giai đoạn | Nội dung | Trạng thái |
|---|---|---|
| U7 | `StackDef.Rules`, `RuleWatcher`, `StackRun.Notes`, cửa sổ Quy tắc, MCP `rules` (không đặt được `do=agent`), gói chia sẻ bỏ quy tắc agent | Xong; test chạy tiến trình thật (log→dừng, lỗi→agent giả, chậm→ghi chú) và MCP; đã bấm bằng UI Automation |
| U8 | `LogAnalysis` (lời nhắc coi log là dữ liệu), nút Nhờ agent phân tích log, xác nhận mỗi lần | Xong phần dựng lời nhắc và gọi hàm (test với hàm giả); chưa thử với `claude -p` thật, chưa bấm nút |
| U9 | `Toolbox.exe --run-stack`, `DetachedRuns`, `HeadlessRunner`, `DetachedMirror`, nút Chạy nền, gắn lại khi mở app, dừng bằng file | Xong; test gồm bật Toolbox.exe thật; đã đóng app lúc đang chạy nền, mở lại thấy tiếp và dừng được bằng UI Automation |

Bổ sung cùng đợt: sự kiện `exited` và việc `stopdeps` (tự dừng bước phụ thuộc khi dịch vụ gốc chết), `StepStatus.Stopped` (hết kẹt "đang chạy" sau khi dừng), sửa `AgentRunner.Resolve` chọn nhầm script sh của npm, đã gọi `claude -p` thật qua nút trên GUI.

Bổ sung tiếp: việc `run` (bật bước khác từ quy tắc), hiện lại kết quả lần chạy nền gần nhất trong 24 giờ khi mở Toolbox, tiến trình nền chờ agent xong mới thoát (`HasPendingWork`); quy tắc `agent` đã chạy với `claude -p` thật.

Thêm cửa sổ "Lần chạy nền…" (danh sách tối đa 30 lần, xem kết quả hoặc dừng).

U13: chạy lại lần chạy nền bị ngắt sau khi đăng nhập Windows (ADR-013, opt-in theo workflow, mục `HKCU\...\Run`; Task Scheduler không dùng được vì đòi quyền quản trị).

Chưa làm: chạy song song nhiều lần nền của cùng workflow; thử với đăng xuất/khởi động lại máy thật. Người dùng chưa tự bấm thử.
