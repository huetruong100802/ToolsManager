# Execution Model

## 1. Responsibility

Execution turns an authorized request into a real operation on a selected Worker and preserves enough evidence to explain the result.

## 2. State machine

```mermaid
stateDiagram-v2
  [*] --> Requested
  Requested --> PolicyEvaluating
  PolicyEvaluating --> Denied
  PolicyEvaluating --> AwaitingApproval
  PolicyEvaluating --> Queued
  AwaitingApproval --> Denied
  AwaitingApproval --> Queued
  Queued --> Dispatched
  Dispatched --> Accepted
  Dispatched --> DispatchUncertain
  Accepted --> Prepared
  Prepared --> Running
  Running --> Succeeded
  Running --> Failed
  Running --> CancelRequested
  CancelRequested --> Cancelled
  Running --> TimedOut
  DispatchUncertain --> ReconciliationRequired
  ReconciliationRequired --> Accepted
  ReconciliationRequired --> Running
  ReconciliationRequired --> Succeeded
  ReconciliationRequired --> Failed
  ReconciliationRequired --> ManualReview
```

The exact state set may be simplified for the first slice, but uncertainty must be represented explicitly.

## 3. State definitions

| State | Meaning |
|---|---|
| Requested | Request received and assigned an execution ID |
| PolicyEvaluating | Authentication/authorization/policy checks in progress |
| Denied | Request rejected before dispatch |
| AwaitingApproval | Explicit human approval required |
| Queued | Authorized and awaiting Worker selection/dispatch |
| Dispatched | Control Plane sent the job |
| Accepted | Worker accepted the job |
| Prepared | Worker validated and prepared execution context |
| Running | Adapter reports process/action started |
| Succeeded | Real adapter result confirms success |
| Failed | Adapter reports failure with evidence |
| CancelRequested | Cancellation requested, not yet confirmed |
| Cancelled | Worker confirms cancellation/termination |
| TimedOut | Timeout outcome confirmed or explicitly qualified |
| DispatchUncertain | Delivery/acceptance cannot be determined |
| ReconciliationRequired | Reconnect or journal inspection required |
| ManualReview | Automated reconciliation cannot safely decide |

## 4. Dispatch sequence

1. Authenticate principal.
2. Authorize request against resource/action.
3. Evaluate policy and approval requirement.
4. Validate Action Definition and input schema.
5. Select eligible Worker.
6. Persist execution record before dispatch.
7. Dispatch with Job ID/idempotency key/expiry.
8. Receive acceptance or rejection.
9. Persist ordered events and output references.
10. Persist terminal result.
11. Emit audit record and update UI projections.

## 5. Output and event handling

- Separate structured lifecycle events from stdout/stderr.
- Include stream sequence and timestamp.
- Apply output byte limits and truncation markers.
- Support streaming for live UX but persist enough information for later inspection.
- Large files become artifacts, not giant event payloads.
- Artifacts include checksum, size, media type, producer execution, retention metadata, and access policy.
- Redact secrets before persistence where possible; do not rely on redaction as permission to transmit secrets broadly.

## 6. Cancellation and timeout

- Cancellation is a request, not proof of termination.
- Worker must report whether the process was terminated, already exited, or could not be stopped.
- Local timeout enforcement protects against Control Plane disconnect.
- Control Plane must represent unknown termination honestly.
- Force termination policy is action-class-specific and auditable.

## 7. Recovery and reconciliation

Worker local journal should persist:
- Job ID and idempotency key.
- Action ID/version.
- Current state.
- Process identity where applicable.
- Start/end timestamps.
- Last emitted event sequence.
- Terminal result or uncertainty reason.

On reconnect:
1. Worker authenticates.
2. Control Plane sends reconciliation request or Worker reports journal snapshot.
3. Both sides compare known jobs and event sequence.
4. Missing events/results are replayed idempotently.
5. Unknown or ambiguous jobs become `ManualReview` or `ReconciliationRequired`.
6. Never rerun solely because the Control Plane did not receive a result.

## 8. First adapter: process execution

The first adapter should support only named, allowlisted actions:
- Executable identity/path.
- Argument array, not shell-concatenated command string.
- Working directory under allowed roots.
- Explicit environment allowlist.
- Timeout and cancellation.
- stdout/stderr streaming.
- Exit code.
- Resource/output limits.
- Process-tree handling appropriate to OS.
- Structured failure reasons.

Avoid unrestricted shell mode in the MVP. If a shell adapter is later introduced, it needs a separate threat model and stronger policy class.
