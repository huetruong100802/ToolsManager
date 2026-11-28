# ADR-005: Coexistence with the WPF app

- **Status:** Accepted
- **Date:** 2026-11-27

## Context
The repository already ships a WPF net48 app (`src/Toolbox`, `Toolbox.slnx`) with its own CI.

## Decision
The new platform is a parallel product under `platform/` with its own `ToolBox.Platform.slnx`. The WPF app stays unchanged. No code is shared with net48. Later integration (WPF calling the API, importing `tools.json`) belongs to another milestone.

## Consequences
- `src/`, `tests/`, `Toolbox.slnx` and `.github/` are not touched by G1.
- Platform projects target `net10.0`.
