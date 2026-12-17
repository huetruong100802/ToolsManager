-- T-502: lần chạy có thể do tiến trình MCP/CLI bật, không chỉ giao diện. Ghi pid tiến trình chủ để khi giao diện mở lại chỉ
-- đánh dấu "bị ngắt" những lần chạy mà tiến trình chủ đã tắt.
ALTER TABLE run ADD COLUMN pid INTEGER;
ALTER TABLE run ADD COLUMN source TEXT;
