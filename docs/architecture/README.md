# ToolBox: Architecture & Delivery Plan

**Version:** 0.3  
**Status:** Working baseline for technical review, not yet an implementation contract  
**Purpose:** Turn the agreed product direction into an implementation-ready plan for human review and agent-assisted delivery.

## 1. Product intent

ToolBox is a general-purpose system for managing tools, composing workspaces, and orchestrating execution across local and remote machines.

> **Manage tools. Compose systems. Orchestrate execution.**

It is not merely a diagram editor, package installer, or MCP tool catalog. Its value is the connection between:
- **Tool Catalog:** what tools and capabilities exist, where they are installed, and which Worker can provide them.
- **Workspace:** how resources, services, devices, applications, and machines relate.
- **Workflow:** what should happen, in what order, under which policy, and on which Worker.
- **Execution:** what actually ran, where it ran, what it produced, and whether it succeeded.
- **Policy & Governance:** who may inspect, configure, request, approve, or execute actions.

## 2. Decision status

### Accepted
| Topic | Current decision |
|---|---|
| Canvas | Hybrid Workspace + Workflow |
| Execution | Local and remote; remote execution is in scope |
| Product scope | General-purpose, not limited to developer, PLC, or mobile scenarios |
| Control Plane | Both Desktop-hosted and Server-hosted profiles |
| Worker lifecycle | Both Background Service and Interactive Mode |
| Core technology | Hybrid .NET + Rust |

### Proposed, not yet frozen (P-002, P-003, P-005, P-007, P-009 are Accepted for G1; see DECISIONS.md)
- Monorepo for the initial development phase.
- .NET Control Plane; Rust Worker.
- gRPC bidirectional streaming + Protobuf for Worker communication.
- JSON Schema with JSON/YAML representations for Workspace and Workflow blueprints.
- SQLite for Desktop-hosted persistence; PostgreSQL is a candidate for Server-hosted deployment.
- CLI before MCP; Canvas after real execution is proven.
- Windows-first Worker implementation, with Linux support added when required.

Do not silently promote a proposal into a confirmed decision. Record changes through ADRs.

## 3. Architecture principles

1. **One policy boundary:** UI, CLI, API, and MCP are clients. They do not execute host commands directly.
2. **Control Plane owns orchestration:** workflow state, scheduling, authorization, approvals, and durable execution history.
3. **Worker owns host integration:** process execution, filesystem access, device adapters, local monitoring, and local recovery journal.
4. **Workspace and Workflow are different models:** topology describes what exists and how it relates; workflow describes what should happen.
5. **Typed graph, not arbitrary graph:** nodes and edges have explicit types and validation rules.
6. **Capabilities are discovered, then authorized:** discovery does not imply permission to use.
7. **Execution is evidence-based:** success requires a real adapter result, not a UI state transition.
8. **Local-first, remote-capable:** Desktop mode remains useful without a server; remote Workers connect outbound to a Server Control Plane.
9. **Security from the first vertical slice:** identity, authorization, validation, audit, and safe defaults are not a late-stage add-on.
10. **Small vertical slices:** validate the risky architecture before building a broad UI.

## 4. Document map

| Document | Purpose |
|---|---|
| `PRODUCT_SPEC.md` | Product scope, users, use cases, non-goals |
| `SYSTEM_ARCHITECTURE.md` | Runtime topology, deployment profiles, component responsibilities |
| `DOMAIN_MODEL.md` | Domain concepts, ownership, invariants, module boundaries |
| `WORKSPACE_MODEL.md` | Topology graph, node/edge types, schema and validation |
| `WORKFLOW_MODEL.md` | DAG, execution semantics, retries, approval pauses |
| `WORKER_PROTOCOL.md` | Control Plane ↔ Worker protocol and lifecycle |
| `EXECUTION_MODEL.md` | Job state machine, idempotency, logs, cancellation, recovery |
| `SECURITY_MODEL.md` | Principals, permissions, policy, trust boundaries, threat controls |
| `ADAPTER_CONTRACT.md` | How host capabilities become safe, testable adapters |
| `DEPLOYMENT_OPERATIONS.md` | Desktop/Server setup, Worker installation, upgrades, observability |
| `ROADMAP.md` | Milestones, dependencies, gates, sequencing |
| `MVP_ACCEPTANCE.md` | Testable release criteria and evidence requirements |
| `AGENT_IMPLEMENTATION_GUIDE.md` | Rules for Claude Code/Codex implementation workflow |
| `DECISIONS.md` | Decision register and unresolved questions |
| `ADR/` | Individual architecture decision records |

## 5. How to use this pack

1. Review `DECISIONS.md` and unresolved questions first.
2. Review product boundaries and architecture before choosing UI framework or expanding adapters.
3. Approve the first vertical slice in `ROADMAP.md`.
4. Ask the coding agent to produce an exact implementation plan: projects, files, contracts, tests, risks, and diff outline.
5. Approve one milestone at a time.
6. Require test output and execution evidence. A green mock UI is not acceptance evidence.

## 6. Source of truth

This pack captures the current agreed direction and the architecture proposal developed from it. It is not proof that any component exists in code. Any implementation must be validated against the repository and actual environment before the agent edits files.
