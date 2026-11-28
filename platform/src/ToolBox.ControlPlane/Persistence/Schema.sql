CREATE TABLE schema_version(version INTEGER NOT NULL);
INSERT INTO schema_version(version) VALUES (1);
CREATE TABLE workers(id TEXT PRIMARY KEY, host_id TEXT NOT NULL, hostname TEXT NOT NULL, context TEXT NOT NULL,
  os TEXT, arch TEXT, worker_version TEXT, credential_hash TEXT NOT NULL UNIQUE, status TEXT NOT NULL,
  approved_by TEXT NOT NULL, created_at INTEGER NOT NULL, revoked_at INTEGER, last_seen_at INTEGER, last_pid INTEGER,
  capabilities_json TEXT, capabilities_at INTEGER);
CREATE TABLE enrollment_tokens(token_hash TEXT PRIMARY KEY, created_by TEXT NOT NULL, created_at INTEGER NOT NULL,
  expires_at INTEGER NOT NULL, max_uses INTEGER NOT NULL, used_count INTEGER NOT NULL DEFAULT 0);
CREATE TABLE enrollments(id TEXT PRIMARY KEY, poll_secret_hash TEXT NOT NULL, host_id TEXT NOT NULL, hostname TEXT NOT NULL,
  context TEXT NOT NULL, os TEXT, arch TEXT, worker_version TEXT, status TEXT NOT NULL,
  worker_id TEXT, created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL, decided_by TEXT, decided_at INTEGER);
CREATE TABLE executions(id TEXT PRIMARY KEY, requested_by TEXT NOT NULL, principal_kind TEXT NOT NULL, worker_id TEXT NOT NULL,
  action_id TEXT NOT NULL, action_version INTEGER NOT NULL, params_json TEXT NOT NULL, params_fingerprint TEXT NOT NULL,
  idempotency_key TEXT, state TEXT NOT NULL, state_reason TEXT, reconcile_from TEXT, policy_decision TEXT NOT NULL,
  policy_version TEXT NOT NULL, approved_by TEXT, timeout_seconds INTEGER NOT NULL, max_output_bytes INTEGER NOT NULL,
  expires_at INTEGER NOT NULL, created_at INTEGER NOT NULL, dispatched_at INTEGER, started_at INTEGER, ended_at INTEGER,
  exit_code INTEGER, pid INTEGER, stdout_bytes INTEGER NOT NULL DEFAULT 0, stderr_bytes INTEGER NOT NULL DEFAULT 0,
  truncated INTEGER NOT NULL DEFAULT 0, output_incomplete INTEGER NOT NULL DEFAULT 0, last_seq INTEGER NOT NULL DEFAULT 0,
  UNIQUE(requested_by, idempotency_key));
CREATE INDEX ix_executions_worker_state ON executions(worker_id, state);
CREATE INDEX ix_executions_created ON executions(created_at);
CREATE TABLE execution_events(execution_id TEXT NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, at INTEGER NOT NULL,
  data BLOB, PRIMARY KEY(execution_id, seq));
CREATE TABLE audit(id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, principal TEXT NOT NULL, kind TEXT NOT NULL,
  action TEXT NOT NULL, target TEXT, detail_json TEXT);
