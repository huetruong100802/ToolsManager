# Fixture marketplace plugin

- `claude-plugins-official.subset.json`: trích từ file thật
  `https://raw.githubusercontent.com/anthropics/claude-plugins-official/main/.claude-plugin/marketplace.json`
  (commit `03ee161f621d745fa84a4b88e935cebdbf446fd3`, lấy 2026-12-17; file gốc có 316 plugin, nguồn: `url` 161,
  `git-subdir` 99, đường dẫn chuỗi 55, `command` 1). Giữ nguyên các trường gốc của 8 plugin: plugin đầu tiên của mỗi
  loại nguồn, rồi các plugin có `tags`/`version`/`skills`. Bỏ trường `renames` (đổi tên plugin, không cần để hiển thị).
- `docs-sample.json`: file mẫu dựng theo tài liệu Claude Code (`code.claude.com/docs/en/plugin-marketplaces` và `plugins/marketplace-reference`, đọc 2026-12-17): ví dụ "Create a marketplace" và ví dụ nguồn `github` chép nguyên văn, cộng một plugin cho mỗi loại nguồn còn lại (`url`, `git-subdir`, `npm`, `archive`, `command`, tên trần dưới `metadata.pluginRoot`).
