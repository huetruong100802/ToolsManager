# ADR-002: Separate Background and Interactive Worker Contexts

- **Status:** Accepted direction
- **Date:** 2026-11-27

## Context
Some tasks require machine-level background execution; others require access to a logged-in desktop session.

## Decision
Support both Background Service and Interactive Worker contexts as distinct Worker identities. A Host may run both.

## Consequences
- Each context has a separate Worker ID and credentials.
- Both may share a Host ID.
- Background Service is not assumed to access the interactive desktop.
- Interactive Worker is scoped to a user session and its available resources.
- Scheduling must consider execution context as a capability/constraint.
