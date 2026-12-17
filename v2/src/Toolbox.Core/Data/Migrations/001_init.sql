-- Schema v1 của Toolbox v2 (docs/plan-v2.md §4.2). Không sửa file này; thay đổi sau là script mới 00N_*.sql.

-- Nguồn catalog: registry chính thức, catalog riêng, repo skill, marketplace plugin.
CREATE TABLE source (
    id        TEXT PRIMARY KEY,
    kind      TEXT NOT NULL CHECK (kind IN ('registry', 'custom', 'git-skill', 'marketplace')),
    url       TEXT NOT NULL,
    last_sync TEXT,             -- mốc updated_since cho lần đồng bộ sau (ISO-8601 UTC)
    cursor    TEXT              -- con trỏ trang đang dở, để đồng bộ tiếp sau khi bị ngắt
);

-- Một mục trong catalog. payload_json giữ nguyên bản gốc (server.json, frontmatter, mục marketplace).
CREATE TABLE catalog_item (
    id           INTEGER PRIMARY KEY,
    kind         TEXT NOT NULL CHECK (kind IN ('mcp', 'skill', 'plugin', 'tool')),
    source_id    TEXT NOT NULL REFERENCES source (id) ON DELETE CASCADE,
    name         TEXT NOT NULL,
    version      TEXT,
    title        TEXT,
    description  TEXT,
    status       TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'deprecated')),
    payload_json TEXT NOT NULL,
    updated_at   TEXT,
    UNIQUE (source_id, kind, name)
);

-- Tìm kiếm toàn văn; bỏ dấu để "trinh duyet" khớp "trình duyệt".
CREATE VIRTUAL TABLE catalog_fts USING fts5 (
    name, title, description,
    content = 'catalog_item', content_rowid = 'id',
    tokenize = 'unicode61 remove_diacritics 2'
);
CREATE TRIGGER catalog_item_ai AFTER INSERT ON catalog_item BEGIN
    INSERT INTO catalog_fts (rowid, name, title, description) VALUES (new.id, new.name, new.title, new.description);
END;
CREATE TRIGGER catalog_item_ad AFTER DELETE ON catalog_item BEGIN
    INSERT INTO catalog_fts (catalog_fts, rowid, name, title, description) VALUES ('delete', old.id, old.name, old.title, old.description);
END;
CREATE TRIGGER catalog_item_au AFTER UPDATE ON catalog_item BEGIN
    INSERT INTO catalog_fts (catalog_fts, rowid, name, title, description) VALUES ('delete', old.id, old.name, old.title, old.description);
    INSERT INTO catalog_fts (rowid, name, title, description) VALUES (new.id, new.name, new.title, new.description);
END;

-- Đã cài hoặc đã nhận quản lý. catalog_item_id NULL với mục phát hiện trên máy không có trong catalog.
CREATE TABLE installed (
    id              INTEGER PRIMARY KEY,
    catalog_item_id INTEGER REFERENCES catalog_item (id) ON DELETE SET NULL,
    kind            TEXT NOT NULL CHECK (kind IN ('mcp', 'skill', 'plugin', 'tool')),
    name            TEXT NOT NULL,
    version         TEXT,
    hash            TEXT,
    install_path    TEXT,
    run_spec_json   TEXT,
    managed         INTEGER NOT NULL DEFAULT 1,
    installed_at    TEXT NOT NULL
);

CREATE TABLE project (
    id          INTEGER PRIMARY KEY,
    path        TEXT NOT NULL UNIQUE,
    trusted     INTEGER NOT NULL DEFAULT 0,
    last_opened TEXT
);

-- Đã ghi mục nào vào client nào, phạm vi nào. fingerprint để phát hiện bị sửa tay (R-22).
CREATE TABLE connection (
    id           INTEGER PRIMARY KEY,
    installed_id INTEGER NOT NULL REFERENCES installed (id) ON DELETE CASCADE,
    client       TEXT NOT NULL,
    scope        TEXT NOT NULL CHECK (scope IN ('user', 'project')),
    project_id   INTEGER REFERENCES project (id) ON DELETE CASCADE,
    written_at   TEXT NOT NULL,
    fingerprint  TEXT,
    CHECK ((scope = 'project') = (project_id IS NOT NULL))
);
CREATE UNIQUE INDEX connection_unique ON connection (installed_id, client, scope, ifnull(project_id, 0));

CREATE TABLE bundle (
    id   INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE
);
CREATE TABLE bundle_item (
    bundle_id    INTEGER NOT NULL REFERENCES bundle (id) ON DELETE CASCADE,
    installed_id INTEGER NOT NULL REFERENCES installed (id) ON DELETE CASCADE,
    PRIMARY KEY (bundle_id, installed_id)
);

-- Bí mật mã hoá DPAPI; agent chỉ thấy name.
CREATE TABLE secret (
    owner_id INTEGER NOT NULL REFERENCES installed (id) ON DELETE CASCADE,
    name     TEXT NOT NULL,
    blob     BLOB NOT NULL,
    PRIMARY KEY (owner_id, name)
);

CREATE TABLE health_check (
    id             INTEGER PRIMARY KEY,
    installed_id   INTEGER NOT NULL REFERENCES installed (id) ON DELETE CASCADE,
    at             TEXT NOT NULL,
    ok             INTEGER NOT NULL,
    tool_count     INTEGER,
    startup_ms     INTEGER,
    token_estimate INTEGER,
    error_code     TEXT,
    detail         TEXT
);

-- Quản trị agent (như v1; T-501 có thể thêm cột bằng migration).
CREATE TABLE agent (
    id               INTEGER PRIMARY KEY,
    name             TEXT NOT NULL UNIQUE,
    scope_project_id INTEGER REFERENCES project (id) ON DELETE CASCADE,
    mode             TEXT NOT NULL DEFAULT 'ask' CHECK (mode IN ('auto', 'ask', 'deny')),
    created_at       TEXT NOT NULL
);
CREATE TABLE proposal (
    id           INTEGER PRIMARY KEY,
    agent_id     INTEGER REFERENCES agent (id) ON DELETE SET NULL,
    kind         TEXT NOT NULL,
    payload_json TEXT NOT NULL,
    status       TEXT NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'approved', 'rejected')),
    created_at   TEXT NOT NULL,
    decided_at   TEXT
);
CREATE TABLE activity (
    id          INTEGER PRIMARY KEY,
    at          TEXT NOT NULL,
    agent_id    INTEGER REFERENCES agent (id) ON DELETE SET NULL,
    action      TEXT NOT NULL,
    detail_json TEXT
);

CREATE TABLE run (
    id         INTEGER PRIMARY KEY,
    project_id INTEGER REFERENCES project (id) ON DELETE CASCADE,
    task       TEXT NOT NULL,
    status     TEXT NOT NULL,
    started_at TEXT NOT NULL,
    ended_at   TEXT,
    log_path   TEXT
);
CREATE TABLE run_step (
    run_id     INTEGER NOT NULL REFERENCES run (id) ON DELETE CASCADE,
    task       TEXT NOT NULL,
    status     TEXT NOT NULL,
    started_at TEXT,
    ended_at   TEXT,
    exit_code  INTEGER,
    PRIMARY KEY (run_id, task)
);
