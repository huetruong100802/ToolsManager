# ADR-004: Separate Typed Workspace and Workflow Graphs

- **Status:** Accepted direction
- **Date:** 2026-11-27

## Context
A single graph that mixes system topology and execution order becomes ambiguous. A service dependency is not the same thing as a workflow dependency.

## Decision
Maintain two canonical graph models:
- Workspace graph: descriptive topology and resource relationships.
- Workflow graph: prescriptive DAG of actions and dependencies.

The Canvas may show either graph and may overlay live execution state, but must not merge the underlying models.

## Consequences
- Separate schemas and validators.
- Workflow may reference Workspace resources.
- Workspace does not depend on Workflow.
- UI navigation and filters must preserve the distinction.
