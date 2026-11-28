# ADR-007: Workflow engine for G3 (first slice of ROADMAP P4)

- **Status:** Accepted (G3 scope; each item lists what would revisit it)
- **Date:** 2026-11-28
- **Plan:** `docs/plan-platform-g3.md`

## Context
G1 proved a single execution: one action on one Worker, with policy, approval, timeout, cancel and reconcile. P4 asks for versioned DAG workflows that run across several Workers without blind duplicate execution. The risk is rebuilding the execution guarantees a second time inside a workflow engine.

## Decision
The workflow engine is a Control Plane module (`Workflows/`) that sits **in front of** the G1 execution engine. Each step attempt is one ordinary execution submitted through `ExecutionCoordinator.Submit`, and cancellation goes through `ExecutionCoordinator.CancelAsync`. The engine never sends messages to a Worker and `worker.proto` does not change.

| # | Topic | Decision | Revisit when |
|---|---|---|---|
| D1 | Format | JSON, shaped like `WORKFLOW_MODEL.md` §2. No YAML | P-004 is resolved |
| D2 | Dynamic values | Only whole-value `"${inputs.<name>}"`. No concatenation or expressions | Output mapping is designed |
| D3 | Failure | Dependents (direct and transitive) become `Skipped`; independent branches run to completion; run ends `Failed` | A `failFast` option is requested |
| D4 | Retry | Default 1 attempt, `maxAttempts` ≤ 3. Retry only when the process certainly did not run: execution `Rejected`, `Expired`, or no eligible Worker. Never retry `Failed`, `TimedOut`, `DispatchUncertain`, `ReconciliationRequired`, `ManualReview` | The catalog gains an idempotency flag |
| D5 | Publishing | Human only. Agents may validate, read and start runs; every step still goes through policy as that agent | P5 authorization matrix |
| D6 | Versioning | `POST /workflows` creates v1, `POST /workflows/{id}/versions` creates vN+1. Versions are immutable and store the SHA-256 of the canonical JSON. No drafts | An editor exists |
| D7 | Worker selection | Filter: Active, online session, provides action@version, matches `workerId` or `context` if declared. Rank: fewest in-flight executions, then `workerId` ordinal. Record every candidate with a reason. No candidate for `scheduleTimeoutSeconds` (default 30) → step `Failed` with reason `NoEligibleWorker` | Labels or resource limits are added |
| D8 | Parallelism | `maxParallel` per run, default 4, max 16 | Global concurrency limits (P5) |
| D9 | Idempotency | Each attempt is submitted with `idempotencyKey = wf:{runId}:{stepId}:{attempt}` under the run's principal, reusing the G1 UNIQUE constraint. After a crash the next tick finds the execution with `FindByIdempotency` | — |
| D10 | Uncertain outcome | Step whose execution ends `ManualReview` becomes `NeedsAttention`; its dependents are `Skipped`; the run ends `NeedsAttention` (terminal in G3) | A manual-resolution flow exists |

## Consequences
- Every G1 guarantee (policy, approval, honest state, no automatic re-run) applies to each step with no new execution code.
- The step state is derived only from the real execution state; the run state is derived only from step states.
- A step needing approval waits on the existing `POST /executions/{id}/approve`; there is no second approval path.
- "Two Workers" in G3 are two contexts on one host, so A-14 is local-equivalent. Machine B and TLS stay open.
- Schema version 2 adds tables only; a v1 database is migrated in place.
