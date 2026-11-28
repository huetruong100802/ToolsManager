# Implementation Roadmap

**Approach:** validate the architecture through vertical slices. Do not build the full Canvas before real execution works.

## Milestone overview

| Milestone | Goal | Exit gate |
|---|---|---|
| P0 | Foundation and contracts | Schemas, protocol fixtures, state model, dependency boundaries validate |
| P1 | Rust Worker foundation | Worker enrolls, authenticates, heartbeats, reports capabilities |
| P2 | Real remote process execution | Machine A executes a real allowlisted process on Machine B and receives evidence |
| P3 | Workspace and Tool Catalog | Typed topology and capability mapping persist and round-trip |
| P4 | Workflow engine | DAG runs across at least two Workers with history and recovery |
| P5 | Security and governance completion | Negative tests prove enforcement boundaries |
| P6 | Desktop and Server deployment | Both profiles install, start, upgrade, and recover |
| P7 | CLI, MCP, Hybrid Canvas | All clients use the same policy boundary; UI reflects real state |

Security work begins in P0 and is included in every milestone. P5 is consolidation and completion, not the first appearance of security.

## P0: Foundation & Contracts

### Work
- Create minimal monorepo structure.
- Define naming/versioning conventions.
- Define Workspace schema v1.
- Define Workflow schema v1.
- Define Tool/Action manifest v1.
- Define Worker protocol v1.
- Define execution state machine and event envelope.
- Define principal/resource/action vocabulary.
- Add C# and Rust contract fixtures.
- Add schema validation and dependency-boundary tests.
- Record unresolved decisions as ADRs.

### Exit criteria
- Representative Workspace and Workflow serialize/deserialize.
- Invalid DAG and invalid graph fixtures fail with useful errors.
- C# and Rust can read/write protocol fixtures.
- No circular project/module dependencies.
- Security invariants have tests or explicit test stubs for the next slice.

## P1: Rust Worker Foundation

### Work
- Worker bootstrap and configuration.
- Worker identity and local credential storage.
- Enrollment and approval handshake.
- TLS/mTLS connection.
- Hello/version negotiation.
- Heartbeat and health.
- Capability discovery baseline.
- Graceful shutdown and reconnect.
- Local journal skeleton.
- Windows Service mode.
- Interactive mode as a separate identity/context.

### CLI sketch
```text
toolbox-worker install-service
toolbox-worker start-service
toolbox-worker run --mode interactive
toolbox-worker status
toolbox-worker unregister
```

Exact command names and packaging remain subject to implementation review.

### Exit criteria
- Worker can enroll only through the approval flow.
- Control Plane shows correct Worker ID, Host ID, context, version, and health.
- Revocation blocks reconnection.
- Background and Interactive Worker are distinguishable.

## P2: Remote Process Execution (first end-to-end vertical slice)

### Work
- Define one allowlisted process action.
- Dispatch Job to selected Worker.
- Worker validates job locally.
- Start real process with argument array.
- Stream stdout/stderr.
- Return exit code and timestamps.
- Enforce timeout and cancellation.
- Persist events and result.
- Deduplicate Job ID.
- Add disconnect/reconnect reconciliation.
- Add security negative tests.

### G1 acceptance
- Control Plane runs on Machine A.
- Worker runs on Machine B.
- A requests a named allowlisted action.
- The process is demonstrably executed on B, not A.
- A receives real output and exit code.
- Execution history survives Control Plane restart.
- Worker reconnect does not duplicate the process.
- Unauthorized/expired/invalid jobs are rejected.

This milestone validates the riskiest architecture: remote connectivity, identity, protocol, execution lifecycle, and evidence.

## P3: Workspace & Tool Catalog

### Work
- Workspace CRUD and versioning.
- Typed nodes/edges and validation.
- Import/export.
- Tool definitions and action manifests.
- Installation/capability snapshots per Worker.
- Map Workspace resource references to Worker capabilities.
- Resource inspector API.

### G2 acceptance
- Workspace graph round-trips without data loss.
- Invalid edge types and missing endpoints are rejected.
- UI/API can explain which Worker provides a capability.
- Discovered capability is distinguishable from authorized action.

## P4: Workflow Engine

> **G3 slice (2026-11-28):** first cut described in `docs/plan-platform-g3.md` and ADR-007. Out of that slice: output mapping, conditions, loops, YAML, triggers, canvas.

### Work
- Workflow CRUD/versioning/publication.
- DAG validation and cycle detection.
- Sequential and independent parallel scheduling.
- Worker selection with deterministic reasons.
- Execution instances and step history.
- Timeout, cancellation, and bounded retry.
- Approval pause/resume.
- Recovery and reconciliation.

### G3 acceptance
- One Workflow executes across at least two Workers.
- Run references immutable Workflow and Action versions.
- Dependency ordering is correct.
- Worker disconnect is handled without blind duplicate execution.
- Timeline shows real events and results.

## P5: Security & Governance

### Work
- Principal/resource/action authorization matrix.
- Policy versioning.
- Risk classes.
- Approval lifecycle and expiry.
- Worker credential rotation/revocation.
- Filesystem boundary hardening.
- Secret provider integration.
- Audit append-only behavior.
- Rate/payload/concurrency limits.
- Security regression suite.

### G4 acceptance
- Negative tests prove each trust boundary.
- Agent cannot self-approve or bypass Control Plane.
- Worker cannot self-elevate.
- Revocation and expiry are enforced.
- Sensitive values do not leak into logs or blueprints.

## P6: Desktop + Server deployment

### Work
- Desktop host composition and local persistence.
- Server host composition and selected DB provider.
- Local API binding and authentication.
- Worker installation/upgrade.
- Enrollment UX/CLI.
- Configuration and diagnostics.
- Backup/restore and rollback instructions.
- Packaging and signed artifacts as appropriate.

### G5 acceptance
- Desktop profile works offline with local Worker.
- Server profile accepts remote Workers.
- Service and Interactive Worker coexist on one Host.
- Upgrade preserves identity and journal.
- Documented restore procedure is tested.

## P7: CLI, MCP, Hybrid Canvas

### Work order
1. CLI for inspect/status/request/approve/run/history.
2. MCP gateway exposing bounded operations.
3. Workspace topology Canvas.
4. Workflow editor/view.
5. Live execution overlay and timeline.
6. Worker inspector and policy inspector.

### G6 acceptance
- CLI, MCP, and UI call the same Control Plane boundary.
- MCP cannot bypass authorization or policy.
- Canvas reflects persisted state and real execution events.
- Workspace topology and Workflow DAG remain separate models.

## Recommended first implementation slice

Do not start with a full visual editor. Start with P0 foundations needed for the process slice, then P1/P2. The first demo should prove remote execution on a second machine.
