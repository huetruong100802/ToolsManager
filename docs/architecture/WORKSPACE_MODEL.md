# Workspace Model

## 1. Purpose

Workspace is the canonical descriptive model of an environment. It represents resources and relationships, not executable step ordering.

Examples:
- API depends on database.
- Frontend calls API.
- Worker has `dotnet` installed.
- Android device is reachable through an Interactive Worker.
- PLC is connected through a gateway/serial adapter.
- Artifact is produced by a build action.

## 2. Graph structure

A Workspace is a versioned typed graph:
- Nodes represent resources or logical components.
- Edges represent typed relationships.
- Node and edge schemas are versioned.
- Unknown extension data must be handled according to schema compatibility rules.

## 3. Initial node types

| Node type | Required conceptual fields | Example |
|---|---|---|
| `host` | host reference, display name, labels | Windows workstation |
| `worker` | worker ID/reference, execution context | Background Worker |
| `tool` | tool ID/name, version constraint | `dotnet` |
| `service` | service name, endpoint reference, environment | API host |
| `application` | name, version, platform | Angular frontend |
| `database` | engine, logical name, connection reference | SQL Server DB |
| `device` | device type, identity/reference, connection profile ref | Android phone / PLC |
| `artifact` | artifact type, location/reference, checksum | Build output |
| `external-system` | system type, endpoint reference | Remote API |

The list is intentionally extensible. Do not create a node type for every vendor/product.

## 4. Initial edge types

| Edge type | Direction | Meaning |
|---|---|---|
| `depends-on` | A → B | A requires B |
| `calls` | A → B | A communicates with B |
| `hosted-on` | A → B | A runs on B |
| `installed-on` | Tool → Worker/Host | Tool installation location |
| `connected-through` | Device → Worker/Gateway | Device connectivity path |
| `produces` | Workflow/Action → Artifact | Output relationship |
| `consumes` | Action/Service → Artifact | Input relationship |
| `monitored-by` | Resource → Worker/Monitor | Monitoring relationship |

Edge semantics must be explicit. Avoid using generic `connected-to` for relationships that have different validation or execution meaning.

## 5. Example blueprint (illustrative)

```yaml
apiVersion: toolbox.io/workspace/v1
kind: Workspace
metadata:
  id: dev-lab
  name: Development Lab
spec:
  nodes:
    - id: workstation
      type: host
      name: Windows Workstation
      labels: [windows, development]
    - id: worker-interactive
      type: worker
      name: Interactive Worker
      properties:
        executionContext: interactive
    - id: dotnet
      type: tool
      name: dotnet
      properties:
        versionConstraint: ">=8.0"
    - id: api
      type: service
      name: Sample API
      properties:
        runtime: dotnet
    - id: database
      type: database
      name: Development SQL Server
  edges:
    - id: e1
      type: hosted-on
      from: worker-interactive
      to: workstation
    - id: e2
      type: installed-on
      from: dotnet
      to: worker-interactive
    - id: e3
      type: hosted-on
      from: api
      to: workstation
    - id: e4
      type: depends-on
      from: api
      to: database
```

This example is a conceptual schema illustration, not a final JSON Schema contract.

## 6. Validation rules

- Node IDs are unique within a Workspace version.
- Edge IDs are unique within a Workspace version.
- Every edge endpoint exists.
- Edge direction and endpoint node types must match the edge definition.
- Required properties must validate against the node type schema.
- Secret values must not be embedded; use secret references.
- A Worker node reference must resolve to an enrolled Worker or be explicitly marked as an external/unmanaged reference.
- Invalid or unknown node/edge types must produce actionable validation errors.
- Import must validate before persistence.
- Published versions are immutable; edits create a new draft/version.

## 7. Versioning and compatibility

- Workspace schema version is independent of Workspace content version.
- Content version increments on publication.
- Migrations must be explicit and testable.
- Import/export must preserve stable IDs and extension fields where supported.
- A client must not silently discard fields it does not understand when round-tripping a blueprint.

## 8. UI projection

Recommended views:
1. **Topology:** resources and typed relationships.
2. **Resource inspector:** selected node properties, capability links, health.
3. **Dependency view:** filtered view of `depends-on` and `calls`.
4. **Live overlay:** Worker health and latest execution markers, derived from live domain state.

The UI may visually combine these views, but must not merge Workspace and Workflow into one canonical graph.
