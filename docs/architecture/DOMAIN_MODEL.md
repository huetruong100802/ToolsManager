# Domain Model & Module Boundaries

## 1. Core concepts

| Concept | Meaning | Primary owner |
|---|---|---|
| Workspace | Versioned model of resources and their relationships | Workspace |
| Workspace Node | Typed resource reference within a Workspace | Workspace |
| Workspace Edge | Typed relationship between nodes | Workspace |
| Tool | A named software capability/package/runtime | Tool Catalog |
| Tool Installation | A tool instance discovered on a Worker | Tool Catalog / Worker Management |
| Capability | A machine-readable ability exposed by a Worker or adapter | Tool Catalog |
| Action Definition | A bounded, versioned operation that can be requested | Tool Catalog |
| Worker | An execution agent with identity and reported capabilities | Worker Management |
| Host | Physical/virtual machine identity grouping Worker contexts | Worker Management |
| Workflow | Versioned DAG definition | Workflow |
| Workflow Run | One requested execution of a Workflow version | Workflow / Execution |
| Job | A bounded unit dispatched to one Worker | Execution |
| Execution Event | Immutable observation of execution progress/outcome | Observability |
| Policy | Rule set for permitting, denying, or requiring approval | Policy |
| Approval | Explicit authorization of a specific request/context | Policy |
| Artifact | Output file or payload associated with an execution | Execution / Artifact storage |
| Principal | User, Agent, or Service Identity making a request | Identity/Auth |

## 2. Important distinctions

### Host vs Worker
A Host represents a machine. A Worker represents a runtime identity and execution context on that machine. A single Host may run:
- One Background Worker as a Windows Service.
- One Interactive Worker in the logged-in user session.

They must have distinct Worker IDs, credentials, capabilities, and permissions. They may share a Host ID.

### Tool vs Capability vs Action
- **Tool:** installed software or runtime, e.g. `dotnet`, `pnpm`, `adb`.
- **Capability:** what a Worker can do, e.g. `process.execute`, `filesystem.read`.
- **Action:** a bounded operation with a defined input/output contract, e.g. `dotnet.build` with project path and configuration.
- Tool discovery does not grant execution permission.

### Workspace vs Workflow
- Workspace is descriptive: what resources exist and how they relate.
- Workflow is prescriptive: what actions should execute and in what dependency order.
- Workflow may reference Workspace resources, but Workspace must not depend on Workflow.

## 3. Module responsibilities

### Workspace
- CRUD and versioning.
- Typed nodes/edges.
- Graph validation.
- Resource references and labels.
- Import/export.

### Tool Catalog
- Tool definitions and versions.
- Action definitions and schemas.
- Capability metadata.
- Installation discovery records.
- Compatibility requirements.
- Does not install or execute tools in the initial MVP.

### Worker Management
- Enrollment, approval, identity, revocation.
- Heartbeat and health.
- Capability snapshots.
- Labels and eligibility metadata.
- Worker lifecycle and version compatibility.

### Workflow
- Workflow definition/versioning.
- DAG validation.
- Dependency scheduling requests.
- Retry/timeout/approval configuration.
- Run lifecycle coordination.

### Execution
- Job dispatch and acceptance.
- Execution state machine.
- Cancellation and expiry.
- Event ingestion.
- Result reconciliation.
- Artifact references.

### Policy
- Principal/resource/action evaluation.
- Deny/allow/approval decisions.
- Policy versioning.
- Approval lifecycle.
- No UI dependencies.

### Observability
- Audit trail.
- Execution timeline.
- Worker health history.
- Correlation and diagnostic metadata.

## 4. Invariants

1. Every Worker has a unique identity and revocable credentials.
2. A capability being reported does not imply it is authorized.
3. Every execution request has a principal, target scope, action, and correlation ID.
4. Every dispatched job references a specific action definition/version.
5. A job is accepted by at most one Worker identity.
6. A terminal execution state cannot be silently overwritten.
7. A disconnected Worker does not imply the job failed or succeeded.
8. Non-idempotent jobs are not automatically retried after uncertain delivery.
9. Approval is bound to the request context and expires.
10. Secrets are referenced, not copied into blueprints or ordinary logs.
11. Workspace graph validation is deterministic.
12. Workflow graph is acyclic unless a future explicit loop construct is designed.

## 5. Suggested aggregate boundaries

Initial candidates:
- `Workspace` aggregate: nodes, edges, version.
- `ToolDefinition` and `ActionDefinition` aggregates.
- `Worker` aggregate: identity, state, reported capability snapshot.
- `WorkflowDefinition` aggregate: steps and dependency edges.
- `WorkflowRun` aggregate: run status and step/job references.
- `Execution` aggregate: job state and event sequence.
- `PolicySet` aggregate and `Approval` aggregate.

Do not over-split aggregates before transaction and concurrency needs are understood.

## 6. Domain events (candidate vocabulary)

- `WorkerEnrolled`
- `WorkerApproved`
- `WorkerRevoked`
- `WorkerHeartbeatReceived`
- `WorkerCapabilitiesReported`
- `WorkspaceCreated`
- `WorkspaceVersionPublished`
- `WorkflowPublished`
- `WorkflowRunRequested`
- `ExecutionRequested`
- `ExecutionApproved`
- `JobDispatched`
- `JobAccepted`
- `ExecutionStarted`
- `ExecutionOutputReceived`
- `ExecutionCompleted`
- `ExecutionLostContact`
- `ExecutionReconciled`

Events should be versioned and carry correlation/causation identifiers. Do not assume every event needs a message broker in the MVP.
