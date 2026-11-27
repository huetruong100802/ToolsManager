# Workflow Model

## 1. Purpose

A Workflow is a versioned DAG describing actions and dependencies. It is not a Workspace topology.

A Workflow step references an Action Definition and declares:
- Input mapping.
- Required capabilities.
- Optional Worker/label constraints.
- Dependencies.
- Timeout and retry policy.
- Approval requirement.
- Output mapping.

## 2. Conceptual structure

```yaml
apiVersion: toolbox.io/workflow/v1
kind: Workflow
metadata:
  id: build-and-test
  name: Build and Test
spec:
  inputs:
    repositoryPath:
      type: string
  steps:
    - id: build
      action: process.run-allowlisted
      actionVersion: 1
      requires:
        capabilities: [process.execute]
      inputs:
        actionId: dotnet.build
        workingDirectory: "${{ inputs.repositoryPath }}"
      timeoutSeconds: 900
      retry:
        maxAttempts: 1
    - id: test
      action: process.run-allowlisted
      actionVersion: 1
      dependsOn: [build]
      inputs:
        actionId: dotnet.test
        workingDirectory: "${{ inputs.repositoryPath }}"
      timeoutSeconds: 1200
      retry:
        maxAttempts: 1
```

Expression syntax above is illustrative only. Do not implement a general-purpose expression language in the first slice.

## 3. DAG rules

- Step IDs are unique.
- All dependencies reference existing steps.
- Self-dependency is invalid.
- Cycles are rejected.
- A step becomes eligible only when all dependencies have succeeded, unless an explicit future policy supports other conditions.
- Parallel execution is allowed for independent eligible steps, subject to concurrency/resource limits.
- Execution order is recorded, not inferred from visual position.

## 4. Scheduling

For each eligible step:
1. Resolve action definition and version.
2. Resolve required capabilities.
3. Apply explicit Worker pinning if present.
4. Filter Workers by enrollment, health, protocol compatibility, capability, labels, and policy.
5. Rank eligible Workers using deterministic rules.
6. Persist selection and dispatch.
7. If none qualify, produce a structured `NoEligibleWorker` outcome with reasons.

The scheduler must explain its selection and rejection reasons.

## 5. Retry and idempotency

Retries must be explicit:
- Default to one attempt.
- Retry only configured transient failure classes.
- Never retry an uncertain non-idempotent action automatically.
- Use an idempotency key scoped to the run/step/attempt.
- Record every attempt separately.
- Retry policy must define max attempts, delay/backoff, and eligible failure classes.

## 6. Approval pause/resume

An approval-required step:
1. Is evaluated by Policy.
2. If approval is required, transitions to `AwaitingApproval`.
3. Approval records principal, timestamp, request fingerprint, policy version, and expiry.
4. On approval, revalidate relevant context before dispatch.
5. On rejection/expiry, terminate or mark the step according to explicit workflow semantics.

Approval must not be reusable for a materially changed request.

## 7. Cancellation and timeout

- Workflow cancellation requests cancellation of running jobs.
- Cancellation is cooperative first; Worker enforces local timeout as a second boundary.
- A timeout does not prove the underlying process stopped. Worker must report termination outcome.
- If process termination cannot be confirmed, record an uncertain/needs-reconciliation condition.

## 8. Versioning

- Published Workflow versions are immutable.
- Runs reference an exact Workflow version and exact Action Definition versions.
- Editing creates a new draft.
- Historical runs remain interpretable after definitions evolve.

## 9. MVP limits

Do not initially implement:
- Loops.
- Arbitrary scripting/expression language.
- Dynamic workflow mutation during a run.
- Complex event-triggered orchestration.
- Cross-workflow transactions.

Start with sequential and independent parallel steps, explicit dependencies, timeout, cancellation, one-attempt default, and approval pause/resume.
