-- Schema v2 (G3, ADR-007): workflow, version bất biến, run, bước và từng lần thử. Chỉ thêm bảng, không sửa bảng v1.
CREATE TABLE workflows(id TEXT PRIMARY KEY, name TEXT NOT NULL, created_by TEXT NOT NULL, created_at INTEGER NOT NULL);
CREATE TABLE workflow_versions(workflow_id TEXT NOT NULL, version INTEGER NOT NULL, definition_json TEXT NOT NULL,
  definition_sha256 TEXT NOT NULL, published_by TEXT NOT NULL, published_at INTEGER NOT NULL,
  PRIMARY KEY(workflow_id, version));
CREATE TABLE workflow_runs(id TEXT PRIMARY KEY, workflow_id TEXT NOT NULL, workflow_version INTEGER NOT NULL,
  inputs_json TEXT NOT NULL, requested_by TEXT NOT NULL, principal_kind TEXT NOT NULL, idempotency_key TEXT,
  state TEXT NOT NULL, state_reason TEXT, cancel_requested_by TEXT, created_at INTEGER NOT NULL, ended_at INTEGER,
  UNIQUE(requested_by, idempotency_key));
CREATE TABLE workflow_run_steps(run_id TEXT NOT NULL, step_id TEXT NOT NULL, position INTEGER NOT NULL, state TEXT NOT NULL,
  state_reason TEXT, attempt INTEGER NOT NULL DEFAULT 0, scheduling_since INTEGER, started_at INTEGER, ended_at INTEGER,
  PRIMARY KEY(run_id, step_id));
CREATE TABLE workflow_step_attempts(run_id TEXT NOT NULL, step_id TEXT NOT NULL, attempt INTEGER NOT NULL,
  execution_id TEXT, worker_id TEXT, selection_json TEXT NOT NULL, created_at INTEGER NOT NULL,
  PRIMARY KEY(run_id, step_id, attempt));
CREATE INDEX ix_runs_state ON workflow_runs(state);
CREATE INDEX ix_runs_created ON workflow_runs(created_at);
