# Product Specification

**Status:** Working baseline  
**Product:** ToolBox

## 1. Problem statement

Tools, machines, services, devices, and automation workflows are often managed in separate places. A developer or operator must manually understand:
- Which tools are installed on which machine.
- Which machine can reach a device or service.
- Which resources depend on one another.
- Which actions are safe to run automatically.
- What actually happened during an execution.
- Whether a failure came from a missing capability, a dependency, a policy denial, or the target system.

ToolBox aims to make these relationships explicit and provide a controlled execution path across local and remote environments.

## 2. Product proposition

ToolBox combines five connected capabilities:

1. **Discover:** identify Workers, tools, versions, capabilities, devices, and health.
2. **Model:** represent machines, services, tools, devices, and dependencies in a Workspace.
3. **Compose:** define repeatable workflows over those resources.
4. **Execute:** dispatch validated work to an eligible Worker and collect real results.
5. **Govern:** enforce identity, permission, policy, approval, audit, and resource constraints.

## 3. Primary user roles

| Role | Needs | Typical permissions |
|---|---|---|
| Workspace Owner | Define workspace topology and workflows | Inspect, Configure, Request, Approve within assigned scope |
| Operator | Run approved workflows and inspect results | Inspect, Request, Execute where policy permits |
| Administrator | Enroll Workers, configure trust and system settings | Administer |
| Agent | Discover capabilities and request bounded actions | Explicitly granted Inspect/Request; no self-approval |
| Service Identity | Perform system-to-system operations | Narrow, non-interactive permissions |

An Agent is a principal, not a trusted administrator. Its requests are evaluated under the same policy boundary as other clients.

## 4. Core use cases

### UC-01: Discover a machine
- User installs or launches a Worker.
- Worker enrolls and obtains a distinct identity.
- Control Plane approves or rejects enrollment.
- Worker reports OS, architecture, version, health, and capabilities.
- Control Plane records discovered capabilities separately from granted permissions.

### UC-02: Execute a process remotely
- User or Agent requests a named, allowlisted action.
- Control Plane authenticates the principal and evaluates authorization/policy.
- A compatible Worker is selected.
- Worker validates the job locally and executes it.
- Logs, exit code, timestamps, and final state return to Control Plane.
- Execution history is persisted.

### UC-03: Model a Workspace
- User creates nodes for machines, services, tools, devices, and artifacts.
- User connects them with typed relationships.
- Workspace validation catches invalid endpoints and incompatible edge types.
- The UI renders the topology without treating it as an executable workflow.

### UC-04: Compose a Workflow
- User creates a DAG of steps.
- Each step references an action/capability contract.
- Dependencies, inputs, outputs, timeouts, retry policy, and approval requirements are validated.
- The workflow engine schedules eligible steps.

### UC-05: Run across multiple Workers
- Workflow steps target capability requirements, not hard-coded machine names unless explicitly pinned.
- Scheduler selects Workers based on capability, labels, health, policy, and constraints.
- Execution history preserves the Worker actually selected.

### UC-06: Inspect and recover
- User inspects state transitions, logs, artifacts, and Worker health.
- If a Worker disconnects, Control Plane marks the execution as uncertain until reconciled.
- It must not blindly rerun a non-idempotent action.

## 5. Scope

### In scope
- Desktop-hosted and Server-hosted Control Plane profiles.
- Local and remote Workers.
- Background Service and Interactive Worker contexts.
- General-purpose typed Workspace topology.
- Tool/capability catalog.
- Workflow DAG and execution history.
- Process adapter as the first real adapter.
- CLI and HTTP API.
- MCP gateway after the policy/API boundary is stable.
- Hybrid Canvas: topology view, workflow view, and live execution overlay.
- Security, audit, approval, and Worker revocation.

### Explicit non-goals for initial MVP
- A universal visual programming language.
- Arbitrary shell execution as the default action model.
- Full cloud orchestration platform or Kubernetes replacement.
- Multi-region Control Plane federation.
- Automatic installation of every discovered tool.
- Full PLC/industrial protocol suite in the first milestone.
- Full desktop remote-control product.
- A Canvas that is treated as the source of truth for execution state.
- Agent self-approval or Worker self-elevation.

## 6. Product success measures

| Measure | Evidence |
|---|---|
| Remote execution is real | Process starts on Worker B; output and exit code are returned |
| Local mode works offline | Desktop Control Plane + local Worker function without remote server |
| Worker loss is safe | Disconnect does not trigger blind duplicate execution |
| Workspace is useful | Typed graph can be saved, loaded, validated, and versioned |
| Workflow is deterministic | DAG validation and execution history explain ordering and outcomes |
| Policy is enforceable | Negative tests prove denied actions cannot reach the Worker |
| UI reflects reality | Canvas status derives from persisted domain/execution state |
| Agent integration is bounded | MCP/CLI cannot bypass API authorization and policy |

## 7. UX principles

- Make machine, Worker, and execution identity visible.
- Distinguish **discovered**, **available**, **authorized**, and **healthy**.
- Show why a Worker was or was not eligible.
- Make approval a first-class pause/resume state.
- Present logs and artifacts as execution evidence.
- Avoid a single overloaded graph: topology and workflow are separate views.
- Never use color alone to communicate execution state.
