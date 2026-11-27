# Agent Implementation Guide (Claude Code / Codex)

## 1. Goal

Use the coding agent to reduce incorrect implementation and rework, not merely to maximize code generation speed.

The agent must gather repository evidence, map dependencies, identify exact files/contracts/tests, propose a bounded diff, and wait for approval before implementation.

## 2. Required workflow

### Phase A: Evidence gathering
Before proposing code changes:
- Inspect repository structure and existing conventions.
- Identify existing projects, dependencies, build/test commands.
- Search for similar implementations.
- Inspect current contracts and configuration.
- Identify platform constraints.
- Distinguish observed facts from assumptions.
- Do not duplicate an existing capability without evidence.

### Phase B: Design and impact analysis
Produce:
- Goal and non-goals for the slice.
- Current behavior and evidence.
- Proposed behavior.
- Exact projects/files likely to change.
- New contracts/types/API endpoints.
- Dependency impact across Control Plane, Worker, clients, and tests.
- Data migration implications.
- Security implications.
- Failure/recovery behavior.
- Build/test plan.
- Risks and unresolved questions.

### Phase C: Patch plan
Before editing, show:
- Ordered implementation steps.
- Expected file-level diff.
- Compatibility implications.
- Acceptance criteria.
- Rollback strategy where relevant.

Wait for explicit human approval.

### Phase D: Implementation
- Implement one vertical slice.
- Prefer minimal changes and reuse established patterns.
- Do not create speculative abstractions.
- Do not silently change public contracts.
- Do not broaden scope.
- Keep generated code and schema sources synchronized.
- Add tests with implementation.

### Phase E: Verification
Run the narrowest relevant tests first, then broader tests:
- Formatting/lint.
- Unit tests.
- Contract tests.
- Integration tests.
- Security tests.
- Build/package.
- End-to-end smoke where available.

Do not claim a test passed unless it was actually run and its result inspected.

### Phase F: Evidence report
Report:
- Files changed.
- Behavior implemented.
- Tests run and exact outcomes.
- Known limitations.
- Deviations from approved plan.
- Security considerations.
- Follow-up items.
- Evidence proving real execution where applicable.

## 3. Architecture guardrails

- UI and MCP never call Worker directly.
- Worker never accesses Control Plane database.
- Workspace and Workflow remain separate models.
- Tool Catalog does not execute tools.
- Workflow engine does not call OS APIs.
- Rust Worker does not reimplement workflow orchestration.
- Agent requests do not imply approval.
- Discovered capability does not imply permission.
- No arbitrary shell execution by default.
- No automatic retry of uncertain non-idempotent work.
- No fake execution success in production paths.

## 4. Change impact checklist

For every change, inspect impact on:
- Domain model.
- API contracts.
- Protobuf contracts.
- Persistence/schema/migrations.
- Worker compatibility.
- Adapter behavior.
- Policy/permissions.
- CLI/MCP clients.
- UI projections.
- Observability/audit.
- Tests and fixtures.
- Packaging/configuration.

## 5. Definition of Done

A slice is done only when:
- Approved scope is implemented.
- Tests cover happy path and important negative paths.
- Contracts are versioned and validated.
- No known policy bypass is introduced.
- Logs/audit are sufficient to diagnose it.
- Documentation matches actual behavior.
- Build/test evidence is included.
- Any deviation is explicitly reported.
