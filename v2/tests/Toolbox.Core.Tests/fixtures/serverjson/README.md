# Fixture server.json thật

Lấy nguyên trường `server` từ `https://registry.modelcontextprotocol.io/v0.1/servers?version=latest` ngày 2026-12-17
(toàn bộ 95 709 mục, chọn theo đặc điểm cần test). Không sửa nội dung.

| File | Server | Đặc điểm |
|---|---|---|
| `npm-secret-env.json` | `io.github.brave/brave-search-mcp-server` | npm, biến môi trường bí mật bắt buộc |
| `npm-runtime-args.json` | `ai.aquex/stage1` | npm, `runtimeArguments`, tham số named không giá trị |
| `npm-http-transport.json` | `ai.sosumi/sosumi` | gói npm chạy `streamable-http` cục bộ, kèm `remotes` |
| `pypi-arg-variables.json` | `aws.api.us-east-1.ecs-mcp/server` | pypi, tham số có `variables`, `registryBaseUrl` |
| `pypi-hint-python.json` | `io.github.AAAA-Nexus/aaaa-nexus-mcp` | pypi, `runtimeHint: python` (khác `uvx`) |
| `nuget-env-variables.json` | `com.devart/mcp-mysql` | nuget, biến môi trường ghép từ nhiều `variables` bí mật |
| `nuget-runtime-args.json` | `io.github.EvotecIT/officeimo` | nuget, `runtimeHint: dnx`, `runtimeArguments` |
| `oci-runtime-args.json` | `io.github.github/github-mcp-server` | oci, `runtimeArguments` có biến bí mật, kèm `remotes` có header |
| `remote-url-variables.json` | `ai.autorfp/mcp` | chỉ `remotes`, URL có biến chọn từ `choices` |
| `mcpb.json` | `ai.alchemyagent/alchemyagent` | mcpb có `fileSha256`, kèm `remotes` |
| `cargo.json` | `ai.qompass/bloch` | cargo (chưa hỗ trợ cài) |
