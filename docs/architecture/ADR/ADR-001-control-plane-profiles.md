# ADR-001: Desktop-hosted and Server-hosted Control Plane Profiles

- **Status:** Accepted direction
- **Date:** 2026-11-27

## Context
ToolBox must support local-first usage and remote Worker execution across machines. A single deployment shape does not serve both equally well.

## Decision
Support two deployment profiles over shared Control Plane domain/application code:
- Desktop-hosted: local UI, Control Plane, local persistence, and local Worker integration.
- Server-hosted: shared Control Plane, server persistence, artifact storage, and remote Workers connecting outbound.

## Consequences
- Two composition roots/configuration profiles are required.
- Business rules must not fork between profiles.
- Local API defaults to loopback.
- Server profile requires remote authentication, TLS, Worker enrollment, and operational monitoring.
- This decision does not imply Control Plane federation or multi-region clustering.
