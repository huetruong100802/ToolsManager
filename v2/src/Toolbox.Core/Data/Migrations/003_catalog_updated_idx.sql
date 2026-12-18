-- v2: chỉ mục cho danh sách mặc định "Mới cập nhật" của ống kính Khám phá (ORDER BY updated_at DESC LIMIT n).
-- Không có chỉ mục, mỗi lần mở app SQLite quét + sắp xếp toàn bộ catalog (~95k mục), tốn thời gian và bộ nhớ.
CREATE INDEX IF NOT EXISTS catalog_item_updated ON catalog_item (updated_at DESC, name);
