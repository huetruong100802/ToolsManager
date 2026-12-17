-- T-501: quản trị agent chuyển từ v1 (agents.json, proposals.json, activity.jsonl). Trước bản này chưa có mã nào ghi
-- ba bảng agent/proposal/activity của 001, nên dựng lại cho đủ cột v1 (plan §11 P5).
DROP TABLE activity;
DROP TABLE proposal;
DROP TABLE agent;

-- Một agent (một kết nối MCP/CLI có tên). scope_project_id NULL: toàn máy.
CREATE TABLE agent (
    id               INTEGER PRIMARY KEY,
    name             TEXT NOT NULL UNIQUE COLLATE NOCASE,
    scope_project_id INTEGER REFERENCES project (id) ON DELETE CASCADE,
    mode             TEXT NOT NULL DEFAULT 'ask' CHECK (mode IN ('auto', 'ask', 'deny')),
    created_at       TEXT NOT NULL,
    last_seen_at     TEXT,
    client_name      TEXT,
    client_version   TEXT
);

-- "Luôn cho lệnh này" (v1 AllowRuns): lệnh chuẩn hoá chạy ngay, không hỏi lại.
CREATE TABLE agent_allow_run (
    agent_id INTEGER NOT NULL REFERENCES agent (id) ON DELETE CASCADE,
    print    TEXT NOT NULL,
    added_at TEXT NOT NULL,
    PRIMARY KEY (agent_id, print)
);

-- Đề xuất chờ người duyệt. agent_name giữ lại khi agent bị gỡ.
CREATE TABLE proposal (
    id           INTEGER PRIMARY KEY,
    agent_id     INTEGER REFERENCES agent (id) ON DELETE SET NULL,
    agent_name   TEXT NOT NULL,
    project_id   INTEGER REFERENCES project (id) ON DELETE CASCADE,
    kind         TEXT NOT NULL CHECK (kind IN ('install', 'run')),
    target       TEXT NOT NULL,
    payload_json TEXT NOT NULL DEFAULT '{}',
    reason       TEXT,
    status       TEXT NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'approved', 'rejected', 'used')),
    created_at   TEXT NOT NULL,
    decided_at   TEXT
);
CREATE INDEX proposal_status ON proposal (status, created_at);

-- Nhật ký việc của agent và quyết định của người dùng. Chỉ thêm; giữ 5000 dòng mới nhất.
CREATE TABLE activity (
    id          INTEGER PRIMARY KEY,
    at          TEXT NOT NULL,
    agent_id    INTEGER REFERENCES agent (id) ON DELETE SET NULL,
    agent_name  TEXT,
    project_id  INTEGER REFERENCES project (id) ON DELETE SET NULL,
    action      TEXT NOT NULL,
    target      TEXT,
    result      TEXT,
    detail_json TEXT
);
