# Thành phần bên thứ ba của Toolbox v2

Theo ADR-014 D12: chỉ MIT, Apache-2.0, BSD. Giấy phép lấy từ trường `license` trong nuspec của gói (kiểm 2026-12-17).

## Gói NuGet (phân phối cùng bản publish)

| Gói | Phiên bản | Giấy phép |
|---|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter | 12.2.2 | MIT |
| SkiaSharp (qua Avalonia) | 3.119.x | MIT |
| HarfBuzzSharp (qua Avalonia) | 8.3.1.x | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| ModelContextProtocol, ModelContextProtocol.Core | 2.4.1 | Apache-2.0 |
| Microsoft.Extensions.Hosting | 10.0.16 | MIT |
| Microsoft.Data.Sqlite | 10.0.16 | MIT |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.14 | Apache-2.0 (SQLite: public domain) |
| Tomlyn | 2.11.2 | BSD-2-Clause, Copyright (c) 2019-2026 Alexandre Mutel |
| System.Security.Cryptography.ProtectedData | 10.0.16 | MIT |

Gói chỉ dùng cho test (không phân phối): xunit.v3 (Apache-2.0), Avalonia.Headless.XUnit (MIT), Microsoft.NET.Test.Sdk (MIT).

## Cấu hình và mã tham khảo

| Nguồn | Giấy phép | Dùng ở đâu |
|---|---|---|
| UniGetUI `src/UniGetUI.Avalonia/UniGetUI.Avalonia.csproj` (Copyright (c) 2025 Martí Climent) | MIT | Các thuộc tính publish NativeAOT trong `src/Toolbox.App/Toolbox.App.csproj` (`PublishAot`, `AvaloniaUseCompiledBindingsByDefault`, `IncludeAvaloniaPublishSymbols`). Không chép mã C#. |
| MCP C# SDK, tài liệu "Getting Started" | Apache-2.0 | Cách dựng server stdio trong `src/Toolbox.Cli/Mcp/McpHost.cs` và client trong `src/Toolbox.Core/Health/HealthChecker.cs` |
| `vercel-labs/skills` (Copyright (c) 2026 Vercel, Inc.): `docs/creating-skills.md`, `src/skills/discovery.ts`, `src/skills/plugin-manifest.ts` | MIT | Danh sách thư mục chứa skill `src/Toolbox.Core/Catalog/Data/skill-containers.txt` (chép nguyên); quy tắc tìm skill trong `SkillDiscovery.cs` và `PluginManifest.cs` (viết lại bằng C# theo mã TypeScript) |
| MCP Registry `openapi.yaml` v0.1 (modelcontextprotocol/registry) | MIT / Apache-2.0 (dự án đang chuyển từ MIT sang Apache-2.0, theo `LICENSE` của repo, đọc 2026-12-17) | Kiểu dữ liệu `src/Toolbox.Core/Catalog/RegistryModels.cs` |
| VS Code `src/vs/platform/mcp/common/mcpManagementService.ts`, `mcpManagement.ts` (`microsoft/vscode`, commit `964c2976`, Copyright (c) Microsoft Corporation) | MIT | Cách dựng lệnh từ `server.json` trong `src/Toolbox.Core/Install/RunSpecBuilder.cs` (viết lại bằng C#) |
| MCPB SDK `src/shared/config.ts`, `test/config.test.ts` (`modelcontextprotocol/mcpb`, commit `d66d7328`) | MIT / Apache-2.0 (dự án đang chuyển giấy phép, theo `LICENSE` của repo) | `src/Toolbox.Core/Install/McpbInstaller.cs`; các ca test "SDK_" trong `McpbTests.cs` |
| `neondatabase/add-mcp` `src/agents.ts` (commit `36b2c27e`) | Apache-2.0 | Đường dẫn và định dạng mục của Cursor, VS Code, Claude Desktop trong `src/Toolbox.Core/Clients/JsonFileClient.cs` |
| `openai/codex` `codex-rs/config/src/mcp_types.rs`, `codex-rs/core/src/config/edit/document_helpers.rs` (commit `88157066`) | Apache-2.0 | Trường và thứ tự ghi bảng `[mcp_servers.*]` trong `src/Toolbox.Core/Clients/CodexClient.cs` (viết lại bằng C#) |
| `vercel-labs/skills` 1.11.0 (commit `1fce3040`): `src/agents/definitions.ts`, `src/skills/hash.ts`, `src/skills/sanitize.ts`, `src/lock/local.ts`, `src/lock/file.ts` | MIT | Thư mục skill theo client, hash `skills-lock.json` v2, tên thư mục, ghi lock trong `src/Toolbox.Core/Install/SkillInstaller.cs` (viết lại bằng C#) |
| `jdx/mise` `registry/*.toml`, `docs/cli/use.md` (commit `9ff1cda6`) | MIT | Tên tool trong lệnh cài đề xuất của `src/Toolbox.Core/Install/RuntimeProbe.cs` (chỉ là chuỗi lệnh, không chép mã) |
| Toolbox v1 (`src/Toolbox`, cùng repo) | cùng giấy phép repo | `ClaudeCodeClient`, `CodexClient`, `JsonFileClient`, `GitExclude`, DPAPI trong `SecretStore` chuyển từ v1 |
