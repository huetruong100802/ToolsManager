# Worker Protocol

**Proposed transport:** gRPC bidirectional streaming with Protobuf  
**Status:** Contract proposal; exact fields and compatibility policy require implementation review.

## 1. Goals

- Worker establishes an authenticated connection to Control Plane.
- Control Plane can dispatch bounded jobs.
- Worker reports acceptance, lifecycle events, logs, results, and capabilities.
- Connection can reconnect without blindly repeating work.
- Protocol versions can be negotiated and rejected safely.

## 2. Connection lifecycle

```mermaid
sequenceDiagram
  participant W as Worker
  participant C as Control Plane
  W->>C: Connect + authenticate
  W->>C: Hello(protocol, workerId, version)
  C->>W: HelloAck(accepted, negotiatedVersion)
  W->>C: CapabilitySnapshot
  loop Connected
    W->>C: Heartbeat + health
    C->>W: Job / Cancel / Config update
    W->>C: Accepted / Rejected
    W->>C: Execution events
    W->>C: Result
  end
  W--xC: Connection lost
  W->>W: Persist local journal
  W->>C: Reconnect + reconcile
```

## 3. Message envelope

Every message should carry, where applicable:
- Protocol version.
- Message ID.
- Worker ID.
- Correlation ID.
- Sequence number.
- Timestamp.
- Payload type.
- Authentication/session context at transport layer.

Do not rely on a client-supplied Worker ID as proof of identity. Bind identity to the authenticated connection.

## 4. Message families

| Message | Direction | Purpose |
|---|---|---|
| `Hello` | Worker → CP | Identity claim and supported protocol versions |
| `HelloAck` | CP → Worker | Authentication result and negotiated version |
| `Heartbeat` | Worker → CP | Liveness and basic health |
| `CapabilitySnapshot` | Worker → CP | Report supported capabilities and tool inventory |
| `JobDispatch` | CP → Worker | Deliver a bounded job |
| `JobAccepted` | Worker → CP | Worker accepted responsibility |
| `JobRejected` | Worker → CP | Worker rejected with structured reason |
| `ExecutionEvent` | Worker → CP | Started, output, progress, warning, state |
| `JobResult` | Worker → CP | Terminal outcome and result metadata |
| `CancelJob` | CP → Worker | Request cancellation |
| `ReconcileRequest` | CP → Worker | Ask for journal state after reconnect |
| `ReconcileResponse` | Worker → CP | Report known jobs and last sequence |
| `ConfigUpdate` | CP → Worker | Versioned non-secret configuration |

## 5. Job envelope

A job should include:
- Globally unique Job ID.
- Idempotency key.
- Action ID and exact action version.
- Input payload validated against action schema.
- Working directory reference constrained to allowed roots.
- Environment variable references, not secret values.
- Timeout and expiry.
- Output limits and artifact policy.
- Required Worker capability.
- Policy decision reference.
- Correlation and causation IDs.

Do not send arbitrary executable strings as the normal action contract.

## 6. Delivery semantics

The transport may deliver messages more than once. The application must provide idempotent handling:
- Worker records Job ID before starting execution.
- Duplicate dispatch for an active/completed Job ID returns existing state, not a second process.
- Worker journals state transitions locally.
- Control Plane stores received event sequence and deduplicates.
- Reconnect triggers reconciliation.
- A job with uncertain execution status is not automatically rerun.

Do not claim exactly-once execution. Design for at-least-once message delivery with idempotent processing and explicit uncertainty.

## 7. Protocol compatibility

- Worker and Control Plane negotiate supported protocol versions.
- Breaking changes increment major protocol version.
- Additive fields should use Protobuf-compatible evolution practices.
- Unknown fields should be safely ignored where possible.
- Unsupported required features cause explicit incompatibility, not silent downgrade.
- Maintain cross-language fixtures for .NET and Rust.
- CI validates serialization, compatibility, and representative message exchanges.

## 8. Security

- Remote Worker connects outbound over TLS; mTLS is the preferred candidate.
- Worker identity is bound to certificates/credentials and revocable.
- Certificate rotation and expiry are required operational capabilities.
- Replay protection uses message IDs, sequence numbers, expiry, and session binding as appropriate.
- Enforce message size, rate, and concurrent-job limits.
- Secrets are resolved locally or through a scoped secret provider; never broadcast to all Workers.
- Worker validates every job independently of Control Plane validation.

## 9. Local Desktop transport

The exact local transport is not frozen. Candidate options include loopback gRPC with mutual local authentication or OS-native IPC. Choose after measuring reliability, packaging complexity, and Windows service/session constraints.
