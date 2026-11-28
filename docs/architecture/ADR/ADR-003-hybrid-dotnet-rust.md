# ADR-003: Hybrid .NET Control Plane and Rust Worker

- **Status:** Accepted
- **Date:** 2026-11-27

## Context
Control Plane needs rich domain orchestration and application integration. Worker needs lightweight host integration, process supervision, and cross-platform runtime control.

## Decision
Use a hybrid .NET + Rust architecture:
- .NET owns Control Plane domain/application/API/policy/workflow/persistence.
- Rust owns Worker lifecycle, host integration, process supervision, local journal, and resource monitoring.

## Consequences
- Cross-language contracts must be versioned and tested.
- Rust Worker must not reimplement workflow orchestration.
- Control Plane must not absorb OS-specific adapter logic.
- Protocol compatibility fixtures are required in CI.
