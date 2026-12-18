# Repo mẫu theo stack (T-402)

Mỗi thư mục là một dự án nhỏ của một stack, dùng cho test `StackDetectorTests` và job CI `stacks` (chạy `mise run build` thật).
`mise.toml` trong mỗi thư mục là **bản vàng**: đúng nội dung `StackTemplates.Render` sinh ra; test so từng byte, CI chạy chính file đó.

- `dotnet`, `go`, `rust`, `angular` (tạo bằng `ng new --minimal`): build thật trên CI.
- `spring-maven`, `spring-gradle`, `android`, `maui`: chỉ đủ file để phát hiện stack và sinh mẫu (không build trên CI: cần JDK/Android SDK/workload MAUI).
- `monorepo`: .NET ở `api/`, Go ở `worker/`.

`Directory.Build.props` và `Directory.Packages.props` ở đây chặn cấu hình của `v2/` (cảnh báo thành lỗi, quản lý gói tập trung) để dự án mẫu giống dự án người dùng.
