# MVP Acceptance & Verification Plan

## 1. Acceptance philosophy

A feature is not accepted because:
- A button changes color.
- A simulated log appears.
- A mock Worker reports success.
- A YAML preview looks plausible.

A feature is accepted when its behavior is observable through repeatable tests and real execution evidence.

## 2. Core acceptance matrix

| ID | Requirement | Test/evidence |
|---|---|---|
| A-01 | Desktop Control Plane starts locally | Clean install/start test |
| A-02 | Server Control Plane starts | Deployment smoke test |
| A-03 | Worker enrollment requires approval | Pending → approved/rejected test |
| A-04 | Worker identity is unique and revocable | Identity/revocation integration test |
| A-05 | Background and Interactive contexts are distinct | Same Host, two Worker IDs test |
| A-06 | Worker reports capabilities | Snapshot persisted and queryable |
| A-07 | Remote process runs on target Worker | Host-side process evidence plus returned result |
| A-08 | stdout/stderr and exit code return | Integration test with known output/exit code |
| A-09 | Timeout/cancel are honest | Process termination result verified |
| A-10 | Duplicate dispatch is idempotent | Same Job ID sent twice, one process starts |
| A-11 | Disconnect reconciliation works | Drop connection during execution and reconnect |
| A-12 | Workspace graph validates | Valid/invalid fixture suite |
| A-13 | Workflow DAG validates | Cycle and missing dependency tests |
| A-14 | Workflow spans Workers | Multi-Worker end-to-end test |
| A-15 | Policy blocks unauthorized actions | Negative authorization tests |
| A-16 | Agent cannot self-approve | Principal boundary test |
| A-17 | Secret values are not leaked | Log/artifact/blueprint scan |
| A-18 | CLI/MCP use same policy boundary | API-level authorization parity tests |
| A-19 | Canvas reflects actual state | UI integration test against persisted state |
| A-20 | Worker overhead is acceptable | Idle and active resource benchmark |

## 3. Remote execution proof

For A-07, collect:
- Machine A Control Plane log with execution ID and selected Worker ID.
- Machine B Worker log with same execution ID.
- Process identity or equivalent OS evidence on Machine B.
- Returned stdout/stderr and exit code.
- Persisted execution record after Control Plane restart.

A screenshot alone is insufficient.

## 4. Failure-injection scenarios

- Worker disconnects before accepting a job.
- Worker disconnects after acceptance but before start event.
- Worker disconnects while process is running.
- Control Plane restarts after dispatch.
- Duplicate dispatch is received.
- Worker restarts with an unfinished local journal record.
- Job expires while queued.
- Cancellation arrives after process already exited.
- Worker protocol version is incompatible.
- Worker certificate is revoked.
- Artifact transfer is interrupted.

Each scenario must end in a truthful state, not an invented success/failure.

## 5. Performance baselines

Measure rather than assume:
- Control Plane idle memory.
- Worker idle memory in both contexts.
- Heartbeat and dispatch latency.
- Process startup overhead.
- Streaming throughput.
- Journal write overhead.
- CPU/memory under one and multiple concurrent jobs.
- Artifact transfer throughput.

Initial targets should be agreed after a baseline is measured on representative hardware.

## 6. Test layers

- Unit: domain rules, state transitions, policy evaluation.
- Contract: JSON Schema, Protobuf compatibility, C#/Rust fixtures.
- Integration: database, Worker transport, adapter execution.
- Security: negative tests and boundary bypass attempts.
- End-to-end: Desktop, Server, remote Worker, workflow.
- Manual exploratory: interactive session and device-specific workflows.
