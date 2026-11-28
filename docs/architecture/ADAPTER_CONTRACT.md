# Adapter Contract

## 1. Purpose

Adapters are the Worker-side implementation boundary for host capabilities. The Control Plane should reason about action definitions and capabilities, not operating-system APIs or vendor-specific command details.

## 2. Layers

```text
Tool Catalog (Control Plane)
  └── Action Definition + input/output schema + required capabilities
        ↓
Execution Coordinator
  └── Bounded Job
        ↓
Worker Runtime
  └── Local validation + policy/limits
        ↓
Adapter Host
  ├── Process Adapter
  ├── Filesystem Adapter
  ├── HTTP Adapter
  ├── .NET Adapter
  └── Future device adapters
```

## 3. Action Definition

An Action Definition should declare:
- Stable action ID.
- Semantic version.
- Display name and description.
- Input schema.
- Output schema.
- Required capabilities.
- Risk class.
- Idempotency classification.
- Default timeout and maximum timeout.
- Required execution context (background, interactive, either).
- Supported OS/architecture.
- Output/artifact limits.
- Cancellation behavior.
- Secret requirements by reference.
- Compatibility metadata.

## 4. Adapter interface (conceptual)

```text
validate(actionDefinition, input, workerContext) -> ValidationResult
prepare(job, workerContext) -> PreparedExecution
execute(preparedExecution, eventSink, cancellation) -> ExecutionResult
cancel(executionHandle) -> CancellationResult
recover(journalRecord) -> RecoveryResult
```

This is a conceptual contract, not a committed Rust trait or .NET interface. Final shape should reflect the chosen Worker architecture.

## 5. Process Adapter v1

### Inputs
- Executable/action ID from an allowlist.
- Argument array.
- Working directory reference.
- Environment variables from an allowlist.
- Timeout.
- Output limit.
- Optional artifact declarations.

### Outputs
- Started timestamp.
- Ended timestamp.
- Exit code.
- stdout/stderr events.
- Termination reason.
- Artifact references.
- Structured error code/message.

### Required safeguards
- No shell string concatenation.
- Executable path resolved from trusted installation/configuration.
- Working directory constrained to allowed roots.
- Argument count/size limits.
- Environment allowlist.
- Process tree cancellation strategy.
- Timeout enforced locally.
- Output bounded and streamed.
- Job ID persisted before process start.
- Duplicate job detection.

## 6. Future adapter candidates

Do not implement these before the process execution slice is proven:
- Filesystem read/write.
- .NET build/test.
- Node/pnpm build/test.
- HTTP health check.
- ADB device discovery and commands.
- Serial/Modbus/PLC operations.
- Container runtime integration.

Each adapter requires its own action definitions, risk class, compatibility matrix, tests, and failure semantics.

## 7. Testing

For each adapter:
- Schema validation tests.
- Happy-path integration test.
- Invalid input tests.
- Permission denial tests.
- Timeout/cancellation tests.
- Output-limit tests.
- Worker disconnect/recovery tests.
- OS-specific path/process tests.
- Version compatibility tests.
