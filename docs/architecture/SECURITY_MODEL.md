# Security Model

**Security is part of the first vertical slice, not a later hardening phase.**

## 1. Trust boundaries

1. Untrusted clients: UI, CLI, Agent, external API callers.
2. API/MCP gateway: authentication, request validation, caller identity propagation.
3. Control Plane: authorization, policy, approval, scheduler, durable state.
4. Worker connection: authenticated, revocable transport.
5. Worker runtime: local validation, adapter constraints, sandbox/restriction.
6. Host resources: processes, files, devices, network, credentials.

The Worker must not trust a job merely because it arrived over an authenticated connection. It validates action, schema, expiry, path, limits, and local policy.

## 2. Principal types

- `User`
- `Agent`
- `ServiceIdentity`

Every request must preserve the originating principal. A gateway service identity must not erase the user/agent identity unless an explicitly audited delegation model is implemented.

## 3. Resource and action model

Resources:
- Workspace
- Worker
- Tool/Action Definition
- Device
- Execution
- Artifact
- Secret reference

Actions:
- Inspect
- Configure
- Request
- Approve
- Execute
- Administer
- Revoke

Requesting an execution and approving/executing it are distinct permissions.

## 4. Permission rules

- Agent cannot approve its own request.
- Agent cannot grant itself permissions.
- Worker cannot self-elevate.
- Enrollment does not equal approval.
- Capability discovery does not equal execution permission.
- A user may request an action but policy may require approval.
- Approval is scoped to the exact action, inputs, target, and relevant policy version.
- Revocation prevents future dispatch and invalidates active credentials as soon as practical.

## 5. Execution risk classes

| Class | Examples | Default posture |
|---|---|---|
| Read | Inspect version, list capabilities | Allow if principal has Inspect |
| Build/Test | Compile, run tests in approved workspace | Allow/approval according to workspace policy |
| Process control | Start/stop service or process | Approval or narrow allowlist |
| Modify | Write/delete files, change configuration | Approval; restricted roots |
| Device control | Send command to PLC/device, flash device | Explicit approval and device-specific policy |
| Admin | Install service, elevate, change firewall/system settings | Administrator-only, separate flow |

These are starting categories, not a final risk-scoring algorithm.

## 6. Enforcement layers

1. API authorization.
2. Policy evaluation in Control Plane.
3. Worker-side job validation.
4. OS-level restrictions and least privilege.

A failure in one layer must not be treated as permission by another layer.

## 7. Filesystem safety

- Canonicalize paths.
- Restrict operations to configured roots.
- Reject traversal and disallowed absolute paths.
- Account for symlinks/reparse points and time-of-check/time-of-use races.
- Avoid following links outside allowed roots.
- Use safe file creation semantics and atomic writes where appropriate.
- Test Windows path edge cases, UNC paths, junctions, device paths, and case normalization.
- Do not trust a path merely because the Control Plane validated it earlier.

## 8. Remote transport

- TLS for all remote connections.
- mTLS is preferred for Worker identity.
- Credential/certificate rotation and revocation.
- Expiring enrollment tokens.
- Replay resistance and sequence validation.
- Rate limits and payload limits.
- Explicit protocol version negotiation.
- No inbound Worker port requirement for normal operation.

## 9. Secrets

- Store references in Workspace/Workflow definitions.
- Resolve only for the authorized execution context.
- Scope secret access to principal, Worker, action, and duration.
- Do not serialize secret values into YAML, logs, MCP output, event payloads, or ordinary artifacts.
- Redact known secret values from output.
- Define whether secrets are resolved on Control Plane or Worker for each provider.

## 10. Audit

Record:
- Principal and delegated identity if applicable.
- Requested action and target.
- Input fingerprint (not raw secrets).
- Policy decision and policy version.
- Approval identity/context.
- Selected Worker.
- Execution state transitions.
- Start/end and result metadata.
- Revocation and administrative changes.

Audit records should be append-only from the application perspective. Retention and tamper-resistance requirements remain to be decided.

## 11. Minimum negative tests

- Unauthenticated client cannot request execution.
- Agent cannot approve own request.
- Agent cannot dispatch directly to Worker.
- Revoked Worker cannot reconnect successfully.
- Expired job is rejected.
- Worker rejects unsupported action version.
- Path traversal and symlink escape are rejected.
- Unauthorized device-control action is rejected.
- Duplicate Job ID does not start a second process.
- Secret values do not appear in persisted logs/artifacts.
