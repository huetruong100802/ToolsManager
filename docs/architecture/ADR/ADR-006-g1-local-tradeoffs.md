# ADR-006: G1 local-only trade-offs

- **Status:** Accepted (G1 only, each item has a removal path)
- **Date:** 2026-11-27

## Decisions
- **Control Plane to Worker:** gRPC h2c on loopback. Worker identity is a 256-bit bearer credential issued by the Control Plane after approval; the Control Plane stores only its SHA-256. `workerId` is derived from the credential, never from a client-sent field.
- **Loopback guard:** the Control Plane refuses to start when configured to bind a non-loopback address, because there is no TLS yet. Removal path: TLS/mTLS milestone.
- **Client principals:** local API key with two default principals, `local-user` (Human) and `local-agent` (Agent).
- **No Machine B:** a "remote" Worker is a separate process with its own identity, data dir and socket connection. Evidence of running on the Worker: child `ppid` equals the Worker PID and differs from the Control Plane PID. A-07 is local-equivalent; two-machine G1 remains open and must be reported honestly in evidence.
- **Worker journal:** JSONL append with `fsync` before spawn.
- **Process tree kill:** Windows Job Object with `KILL_ON_JOB_CLOSE`, assigned right after spawn. The spawn-to-assign race is accepted and listed in known limitations.
- **Rust toolchain:** no crate needing a C compiler/asm (`ring`, `rustls`, `aws-lc-*`, bundled `rusqlite`, `openssl`, `zstd-sys`); tonic without TLS; journal is JSONL, not SQLite.
