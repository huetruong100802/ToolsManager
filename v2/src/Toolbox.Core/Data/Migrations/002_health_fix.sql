-- v2: lưu bước sửa gợi ý của lần kiểm (HealthResult.Fix) để nút sửa J3 dùng được cả khi chưa kiểm lại trong phiên này.
-- Không chứa bí mật (HealthChecker không bao giờ đưa giá trị vào Fix).
ALTER TABLE health_check ADD COLUMN fix TEXT;
