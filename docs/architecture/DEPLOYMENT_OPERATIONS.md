# Deployment & Operations

## 1. Deployment profiles

### Desktop-hosted
- Install Desktop Control Plane and local persistence.
- Install or launch local Worker contexts.
- Bind API to loopback by default.
- Protect local credentials and database files using OS-appropriate permissions.
- Allow remote Worker/server connection only when configured.
- Provide diagnostics for service vs interactive Worker availability.

### Server-hosted
- Deploy Control Plane behind TLS termination or with native TLS.
- Configure supported database provider.
- Configure artifact storage and retention.
- Configure Worker enrollment and approval.
- Monitor connected Workers, protocol versions, queue depth, and execution outcomes.
- Back up database and artifact metadata; define artifact backup separately.

## 2. Worker contexts

### Background Service
Suitable for:
- Process execution that does not require an interactive desktop.
- Build/test jobs.
- Background services and scheduled tasks.
- Host resource monitoring.
- Machine-level capability discovery where permissions allow.

Windows Services run in Session 0. Do not assume they can interact with the logged-in desktop, UI, or user-scoped applications.

### Interactive Worker
Suitable for:
- Desktop automation.
- ADB/scrcpy and user-session device workflows.
- Applications requiring an interactive login/session.
- User-scoped tools and credentials.

Treat this as a distinct Worker identity and permission scope.

## 3. Enrollment lifecycle

1. Generate short-lived enrollment token.
2. Worker presents token and machine metadata.
3. Control Plane validates token and records pending enrollment.
4. User/admin approves or rejects.
5. Worker receives identity credentials.
6. Worker negotiates protocol version.
7. Worker reports capabilities.
8. Control Plane marks it ready subject to policy.
9. Credentials can be rotated or revoked.

Do not auto-trust every Worker that can reach the endpoint.

## 4. Configuration

Separate:
- Host-level configuration.
- Worker identity/configuration.
- Control Plane profile.
- Workspace configuration.
- Action/adapter configuration.
- Secret references.

Do not place secrets in checked-in example YAML or ordinary diagnostic bundles.

## 5. Observability

Minimum metrics:
- Connected Worker count by state/context/version.
- Heartbeat age.
- Enrollment pending/approved/rejected.
- Queue depth and dispatch latency.
- Job acceptance latency.
- Execution duration and outcome.
- Reconciliation count and unresolved count.
- Output/artifact bytes.
- Policy denials and approval wait time.
- Worker CPU/memory/resource usage where available.

Minimum logs:
- Structured logs with timestamp, level, component, Worker ID, execution ID, correlation ID.
- No secret values.
- Clear distinction between Control Plane event and Worker-reported event.

## 6. Upgrade strategy

- Version Control Plane, Worker, protocol, and action definitions independently.
- Negotiate protocol compatibility.
- Support staged Worker upgrades.
- Define minimum supported Worker version.
- Preserve local journal across upgrade.
- Do not upgrade a Worker while it has an active job unless the upgrade policy explicitly handles it.
- Provide rollback or recovery instructions.

## 7. Backup and retention

Decide and document:
- Database backup frequency and restore objectives.
- Artifact retention and quota.
- Execution log retention.
- Audit retention.
- Worker journal retention.
- Workspace/Workflow export strategy.

These values are deployment policy decisions, not hard-coded product assumptions.

## 8. Resource budget

The Worker must be lightweight and measured on a modest Windows machine. Track:
- Idle CPU and memory.
- Connected idle memory.
- Memory during process streaming.
- Journal disk growth.
- CPU overhead of capability discovery.
- Impact of concurrent jobs.

Do not add always-on heavyweight services without a measured need.
