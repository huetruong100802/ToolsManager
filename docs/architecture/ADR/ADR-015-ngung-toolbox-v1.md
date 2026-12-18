# ADR-015: Ngừng phát triển Toolbox v1 khi v2 qua cổng P6

- Trạng thái: **Proposed** (2026-12-18). Bản nháp do agent soạn cho T-604 (`docs/plan-v2.md` §6 P6). **Người dùng quyết định**; chưa được chấp nhận.
- Liên quan: ADR-014 (Toolbox v2), `docs/plan-v2.md` §9 (trạng thái), `v2/README.md` (giới hạn đã biết).

## Bối cảnh

ADR-014 viết lại Toolbox thành v2 (.NET 10, Avalonia, NativeAOT, workflow trong `mise.toml`). Từ đó v1 (`src/Toolbox`) chỉ nhận sửa lỗi
"cho tới khi v2 qua cổng P6". Cổng P6 là "ngang bằng v1": J1–J7 đạt khi bấm tay (T-602), dữ liệu v1 thật nhập được (T-601), có bản phát hành (T-603).

Trạng thái lúc soạn (2026-12-18):

- T-601: xong bằng test tự động; **chưa thử trên dữ liệu v1 thật**.
- T-602: chưa làm (cần người dùng bấm tay trên Windows).
- T-603: job phát hành đã chạy thử đạt; **chưa có tag, chưa có Release**.
- v2 không chuyển được mọi thứ của v1 (§11 P6 của plan): biến nhóm, tool dựng sẵn của v1, preset, thử lại, xuất biến, chờ cổng, chạy nền và tự chạy lại khi đăng nhập.

## Phương án

1. **Ngừng v1 ngay khi P6 đạt**: v1 đóng băng (không sửa lỗi), README gốc giới thiệu v2, bản v1 cuối vẫn tải được ở Releases.
2. **Giữ v1 ở chế độ sửa lỗi một thời gian** (ví dụ 3 tháng) sau khi P6 đạt, để người dùng có workflow dùng phần v2 chưa có vẫn chạy được; sau đó đóng băng.
3. **Chưa ngừng**: v1 và v2 cùng phát hành tới khi v2 có đủ phần đang thiếu.

## Đề xuất của agent

Phương án 2. Phần v2 chưa có (biến nhóm, chờ cổng, chạy nền) là phần người dùng v1 hay dùng cho workflow dịch vụ; đóng băng ngay thì người đang dựa
vào chúng mất đường lui. Giữ hạn cố định để không thành hai sản phẩm song song lâu dài.

## Điều kiện trước khi chấp nhận

- T-602 có bảng kết quả J1–J7 bấm tay, đạt đích thời gian ở §1.
- T-601 chạy trên bản chép dữ liệu v1 thật, báo cáo không có mục bỏ qua nào người dùng cần mà không có cách thay.
- Có Release `v2.*` (T-603).

## Hệ quả (nếu chấp nhận)

- `CLAUDE.md`, README gốc: v2 là sản phẩm chính; v1 ghi rõ trạng thái.
- `release.yml`: job v1 chỉ còn chạy tay hoặc theo hạn đã chọn.
- Dữ liệu v1 không bị xoá; v2 vẫn đọc được để nhập lại.
