# System Architecture

**Status:** Proposed baseline

## 1. Logical architecture

```mermaid
flowchart TB
  subgraph Clients
    UI[Desktop / Web UI]
    CLI[CLI]
    MCP[MCP Gateway]
    API[HTTP API]
  end

  subgraph CP[Control Plane]
    Auth[Identity & Authorization]
    Workspace[Workspace Module]
    Catalog[Tool Catalog]
    Workflow[Workflow Engine]
    Policy[Policy Engine]
    Scheduler[Worker Scheduler]
    Exec[Execution Coordinator]
    Obs[Observability & Audit]
    Store[(Persistence)]
  end

  subgraph Workers[Worker fleet]
    W1[Worker A: Background]
    W2[Worker A: Interactive]
    W3[Worker B: Remote]
  end

  UI --> API
  CLI --> API
  MCP --> API
  API --> Auth
  Auth --> Workspace
  Auth --> Catalog
  Auth --> Workflow
  Workflow --> Policy
  Workflow --> Scheduler
  Scheduler --> Exec
  Exec --> Obs
  Workspace --> Store
  Catalog --> Store
  Workflow --> Store
  Policy --> Store
  Obs --> Store
  Exec <--> W1
  Exec <--> W2
  Exec <--> W3
```

The diagram is logical. It does not prescribe process boundaries for every module. Avoid premature microservices.

## 2. Deployment profiles

### 2.1 Desktop-hosted

```mermaid
flowchart LR
  User[User Session] --> UI[Desktop UI]
  UI --> CP[.NET Control Plane]
  CP --> DB[(Local SQLite)]
  CP <-->|localhost / local IPC| IW[Interactive Worker]
  CP <-->|authenticated local channel| BW[Background Worker]
  CP -. optional outbound connection .-> Remote[Remote Control Plane / Workers]
```

Characteristics:
- Single-user/local-first operating mode.
- Control Plane and persistence run on the user's machine.
- Local Worker can execute without a server.
- Bind local API to loopback by default.
- Interactive Worker runs in the logged-in user session.
- Background Worker is a distinct service identity/context.
- Remote connectivity is optional.

### 2.2 Server-hosted

```mermaid
flowchart LR
  Clients[UI / CLI / MCP / API] --> CP[Server Control Plane]
  CP --> DB[(Server Database)]
  CP --> Art[(Artifact Storage)]
  W1[Remote Worker A] -->|outbound TLS stream| CP
  W2[Remote Worker B] -->|outbound TLS stream| CP
  W3[Remote Worker C] -->|outbound TLS stream| CP
```

Characteristics:
- Multi-user shared Control Plane.
- Workers establish outbound authenticated connections.
- No requirement for inbound connectivity to Worker hosts.
- Server persists execution state and audit events.
- Artifact storage is separate from transient event streaming.
- Server database provider is still a decision to confirm; PostgreSQL is a candidate.

### 2.3 Shared code, separate composition

Desktop and Server should be two composition roots over shared application/domain modules. Do not fork business rules between profiles.

## 3. Component ownership

| Component | Owns | Must not own |
|---|---|---|
| UI | Presentation, user interaction | Policy decisions, direct host execution |
| API | Request validation, transport, auth integration | Domain orchestration duplication |
| MCP Gateway | Tool exposure and argument mapping | Direct Worker connection or policy bypass |
| Control Plane | Domain state, authorization, policy, scheduling, workflow, audit | OS-specific process/device APIs |
| Worker | Host integration, local validation, process/device adapters, local journal | Workflow orchestration, Control Plane database |
| Adapter | One bounded capability implementation | Global authorization or workflow scheduling |
| Persistence | Durable records and migrations | Business policy hidden in SQL |
| Artifact store | Large output/artifact bytes | Secret storage by default |

## 4. Technology allocation

### .NET Control Plane
- Application/domain logic.
- HTTP API and client-facing contracts.
- Workflow orchestration and scheduler.
- Policy evaluation and approvals.
- Worker management and persistence.
- Audit and execution history.
- Desktop/Server host composition.

### Rust Worker
- Worker bootstrap and lifecycle.
- Host capability discovery.
- Process supervision and streaming.
- Filesystem boundary enforcement.
- Local execution journal and recovery.
- Resource monitoring.
- OS-specific integration and adapter hosting where justified.

Do not duplicate the workflow engine in Rust. The Worker receives bounded jobs and reports facts.

### Client applications
- Desktop shell technology is intentionally undecided.
- Web UI may be hosted separately or embedded.
- CLI should call the same HTTP/API boundary.
- MCP should wrap API operations and preserve caller identity.

## 5. Communication

| Link | Proposed mechanism | Notes |
|---|---|---|
| UI/CLI → Control Plane | HTTP API | Versioned request/response contracts |
| MCP → Control Plane | Internal API client | Must preserve principal and authorization context |
| Control Plane ↔ Worker | gRPC bidirectional stream + Protobuf | Authenticated, reconnectable, versioned |
| Blueprint import/export | JSON + YAML representation | JSON Schema validation |
| Artifact transfer | Chunked transfer | Checksum, quota, retention |
| Local Desktop ↔ Worker | Local authenticated channel | Exact transport to be selected |

## 6. Module dependency rules

- Workspace does not depend on Workflow.
- Tool Catalog defines tool/action/capability metadata; it does not execute processes.
- Runtime Manager belongs on Worker.
- Workflow does not call OS APIs.
- Execution Coordinator does not contain ADB/.NET/Docker-specific code.
- Policy is independent of UI and MCP.
- Worker Management is independent of UI.
- Worker does not query Control Plane database.
- No circular dependencies between domain modules.
- Cross-module communication uses explicit application contracts/events.

## 7. Repository layout proposal

```text
ToolBox/
  src/
    control-plane/
      ToolBox.Host.Desktop/
      ToolBox.Host.Server/
      ToolBox.Api/
      ToolBox.Application/
      ToolBox.Domain/
      ToolBox.Infrastructure/
      Modules/
        Workspace/
        ToolCatalog/
        Workflow/
        Execution/
        WorkerManagement/
        Policy/
        Observability/
    worker/
      toolbox-worker/
      worker-core/
      worker-protocol/
      runtime-manager/
      resource-monitor/
      adapters/
        process/
        filesystem/
        dotnet/
        node/
        http/
    clients/
      desktop-ui/
      cli/
      mcp-gateway/
    contracts/
      worker-protocol/
      workspace-schema/
      workflow-schema/
      tool-manifest/
  tests/
    control-plane-unit/
    control-plane-integration/
    worker-unit/
    worker-integration/
    protocol-compatibility/
    security/
    end-to-end/
  examples/
    development-workspace/
    mixed-lab/
    android-lab/
    industrial-lab/
  docs/
    architecture/
    adr/
    specifications/
    operations/
  tooling/
    build/
    test/
    packaging/
```

This is a starting proposal, not a requirement to create every project in the first commit. Create projects only when a real dependency or deployment boundary justifies them.

## 8. Scaling path

Start as a modular monolith for Control Plane. Separate services only when independent scaling, isolation, deployment, or team ownership has a measured need. Worker fleet can scale independently because it is already a distributed execution boundary.
