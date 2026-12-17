# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Two products, one repo

1. **Toolbox (WPF app)**: `src/Toolbox` plus `tests/Toolbox.Tests`, solution `Toolbox.slnx`. Shipped as a single ~1 MB `Toolbox.exe` on **.NET Framework 4.8**. This is the released product (tag `v*` triggers `.github/workflows/release.yml`).
2. **ToolBox Platform (G1 preview)**: everything under `platform/`, solution `platform/ToolBox.Platform.slnx`. It has a .NET 10 Control Plane, a Rust Worker, and the `tbx` CLI. It lives alongside the WPF app and does not replace it (ADR-005). The two share no code.

Pick the side first. The rules are different on each.

3. **Toolbox v2 (rewrite in progress, P0–P1 done, P2 done except the Claude Code run on a real machine, P3 done by automated tests only, P4 gate partly passed, P5 done on Linux with a real Claude Code run but never on Windows)**: `v2/` per ADR-014, solution `v2/Toolbox.slnx`. It is an agent toolkit manager: find, install, connect, check and compose MCP servers, skills, plugins and CLI tools per project, built on .NET 10 + Avalonia 12 + NativeAOT, with workflows in `mise.toml`. **Before any v2 work, read `docs/plan-v2.md` §0 and §9 and follow them.** Work only on the `T-…` task the status table allows. Do not add features outside the spec. Do not use an external API that has no source in `docs/research-v2-prior-art.md`. Log any deviation in §11 before acting. v1 (`src/Toolbox`) gets bug fixes only until v2 passes the P6 gate. Gate: `pwsh -NoProfile -File v2/scripts/verify.ps1` (test, NativeAOT publish, AOT checks, thresholds), also run by `.github/workflows/v2.yml`. Unlike v1, NuGet packages are allowed, but they must be AOT-compatible, MIT/Apache-2.0/BSD, and listed in `v2/THIRD_PARTY_NOTICES.md`. Set `AVALONIA_TELEMETRY_OPTOUT=1` when building.

## Commands

All commands run from the repo root. The environment is Windows, so use `pwsh`.

WPF app:
```powershell
dotnet build src/Toolbox/Toolbox.csproj -c Release          # -> src/Toolbox/bin/Release/net48/Toolbox.exe
dotnet test tests/Toolbox.Tests/Toolbox.Tests.csproj
dotnet test tests/Toolbox.Tests/Toolbox.Tests.csproj --filter "FullyQualifiedName~StackPlan"   # single class/test
pwsh -NoProfile -File tools/shoot.ps1                       # UI screenshots (light/dark/blank) via UI Automation, on a COPY of the data dir
```
Run against a throwaway data dir by setting `TOOLBOX_DATA=<dir>`. Never point manual runs at the real `%APPDATA%\Toolbox`. `Toolbox.exe --mcp` starts the stdio MCP server, and `--uninstall` unregisters the app.

Platform:
```powershell
pwsh -NoProfile -File platform/scripts/verify.ps1     # full gate: dotnet test, cargo test, cargo build, e2e E1–E18
pwsh -NoProfile -File platform/scripts/e2e.ps1        # e2e only; evidence in platform/artifacts/<ts>/evidence.md
pwsh -NoProfile -File platform/scripts/dev-up.ps1     # run CP + enroll one Worker; -Stop to stop. Do NOT pipe its output (the pipe hangs)
dotnet test platform/ToolBox.Platform.slnx --filter "FullyQualifiedName~ExecutionStateMachine"
pwsh -NoProfile -File platform/scripts/cargo.ps1 test -p toolbox-worker <test_name>
```
**Always run cargo through `platform/scripts/cargo.ps1`.** Do not call `cargo` directly. The wrapper picks the MSVC or GNU toolchain depending on whether the Windows SDK is installed (check with `-Probe`).

## WPF app architecture (`src/Toolbox`)

- **One exe, two modes.** With no arguments it opens the GUI. With `--mcp` it runs as a JSON-RPC stdio server (`Mcp/McpServer*.cs`). Both modes read and write the same JSON files in the data dir (`Core/DataDir.cs`): `tools.json`, `workspaces.json`, `agents.json`, `proposals.json`, `activity.jsonl`, `runs/*.log`.
- **No NuGet dependencies in the app.** Only assemblies that ship with .NET Framework 4.8 are allowed (`DataContractJsonSerializer`, `System.IO.Compression`, `Process`), so the output stays one exe with no DLLs next to it. Do not add package references to `Toolbox.csproj`. Tests may use xUnit and reach internals through `InternalsVisibleTo`.
- **Concurrent writers.** The GUI and the MCP agents write the same files. Every write takes the mutex `Global\ToolboxStore`. The GUI keeps a copy in memory and does a **three-way merge** (per entry and per field) against the version it last read before it saves. `StoreWatcher` (300 ms debounce) reloads the GUI when an agent changes something. Any new persisted field has to take part in that merge, or the GUI will overwrite agent edits. Each change to `tools.json` first writes a backup (`backup/`, last 50 kept) and a line in `changes.log` (source `gui` or `mcp`).
- **Library vs Workspace.** `ToolStore` and `ToolEntry` hold the machine-wide library. `Core/Workspaces/` holds per-project state. A workspace stores *bindings* to library tools, plus profiles, custom commands, **workflows** (`StackDef`/`StackStep` in `Workspace.cs`), variable groups and worktree config. In `StackRunner.cs`, `StackResolver` turns the stored step ids into concrete commands at run time, and `StackPlan` groups the steps into batches: steps run one after another, and consecutive steps with the same `Group > 0` run in parallel. Background runs go through `TaskHost`/`RunTracker`, which capture logs and detect ports. Workflow v2 (ADR-009): a workflow with `graph: true` or any `needs` uses `ExecuteGraph` (steps wait only for the earlier steps they list); everything else keeps the legacy batch path untouched. Steps can wait on a log line, carry their own timeout, export values via the `::toolbox-set-env::NAME=VALUE` line (declared names only, no secrets), and `onFail=stop` kills the tasks the run started. `StackStep.Clone()` is the one place that copies persisted step fields, so new step fields go there plus the editor, MCP, form and pack/import. ADR-010 adds a read-only run graph (`Views/StackGraphWindow.cs`, layout in `Core/Workspaces/StackGraphLayout.cs`) and partial runs (`StackRunner.StartTo`: the chosen steps plus everything they need, the rest `StepStatus.Skipped`, MCP `run` takes `to`); neither changes persisted data. ADR-011 then adds editing on the graph (`Core/Workspaces/StackGraphEditor.cs`), `StackDef.Presets` (named `to` + per-step profile `use`, run via `StartWith`/`StartPreset`, MCP `run preset`), `StackStep.Retry`/`RetryDelaySec`, and a timeline (`StackTimeline`). ADR-012 adds `StackDef.Rules` (`RuleWatcher` in `StackRules.cs`: on failed/slow/log → stop/note/agent; agent output is only a note), `LogAnalysis` (the agent prompt treats logs as data), and background runs (`Toolbox.exe --run-stack`, `DetachedRun.cs`: status file `runs/<id>.run.json`, stop file `.run.stop`, `DetachedMirror` is a `StackRun` fed by the file; GUI-only, MCP cannot start one or set `do=agent`). ADR-013 adds `StackDef.ResumeOnLogon` (GUI-only opt-in; `AutoResume.cs` registers an `HKCU\...\Run` value that runs `Toolbox.exe --resume-runs` at logon, which relaunches interrupted background runs from the start; custom `TOOLBOX_DATA` dirs get their own value name plus `--data-dir`; MCP and pack/import must never set it). New `StackDef` fields go through `StackDef.Clone()` plus editor, MCP, pack/import, and the form and old diagram sheets that rebuild a `StackDef`.
- **Agent governance** (`Core/Agents`, `Mcp/McpServer.Agents.cs`). Each MCP connection is a named agent with a scope (one workspace or the whole machine) and a run mode (auto, ask each time, or deny). An agent cannot edit or delete shared library tools directly. It files a *proposal*, and a human approves it in the GUI. Everything an agent does goes to `activity.jsonl`. The "ask" mode cannot keep an MCP call waiting, so the agent has to call again with the same command after a human approves it (`RunApprovals`).
- **MCP surface.** `McpServer.Generic.cs` provides the fixed set of 12 aggregate tools (`overview`, `search`, `get`, `save`, `delete`, `attach`, `run`, `logs`, `propose`, …). The set stays the same no matter how many profiles a workspace has. `McpServer.Setup.cs` holds the older per-feature tool names, which are kept for compatibility. `SessionRuns` stops the tasks a session started when that session ends.
- **Variable-group secrets** are encrypted with DPAPI and masked in logs. Agents only ever see variable *names*.
- Store and pack thresholds for agent registration (500 MB setup copy, 50 MB folder copy, Program Files means link) are in `Core/Library.cs` and `Core/AgentTools.cs`.

## Platform architecture (`platform/`)

- **Read first:** `docs/architecture/AGENT_IMPLEMENTATION_GUIDE.md`, the binding workflow for coding agents (evidence → design → patch plan → approval → implement → verify → evidence report), and `docs/architecture/ACCEPTANCE_G1.md`, which tracks status A-01…A-20.
- **Contract source of truth:** `platform/contracts/proto/toolbox/worker/v1/worker.proto`. C# code is generated by `Grpc.Tools` in `ToolBox.Contracts`, and Rust code by `protox` + `tonic-prost-build` in `worker/crates/worker-protocol`. The byte fixtures in `contracts/fixtures/*.binpb` are checked by tests on **both** sides. When the proto changes, regenerate the fixtures and keep both sides compiling.
- **Control Plane** (`ToolBox.ControlPlane`, ASP.NET Core): the HTTP API and dashboard on `127.0.0.1:7820`, and gRPC h2c for Workers on `:7821`. It binds to loopback only (ADR-006) and persists to SQLite. An execution moves through a 17-state machine (`Execution/ExecutionState.cs`), with each transition atomic in SQLite and written to an append-only audit. Policy `g1-1` lives in `Security`. Actions come from `Catalog/actions.json`.
- **Worker** (Rust, `worker/crates/toolbox-worker`): connects outbound, runs real processes inside a Job Object, and keeps a local journal. It also enforces its own allowlist (`worker/config/actions.default.toml`) as a second authority layer. Exit codes: 0 ok, 1 general, 2 config or not enrolled, 3 protocol mismatch, 4 rejected or revoked.
- **Guardrails that the tests enforce:**
  - UI, CLI and MCP call only the Control Plane API, never the Worker.
  - The Worker never touches the CP database or orchestrates workflows.
  - An agent cannot approve anything.
  - Nothing reaches `Succeeded` without a real result from the Worker.
  - Work with an uncertain outcome goes to `ReconciliationRequired` or `ManualReview` and is **never retried automatically**.
  - Credentials are stored only as SHA-256, and logs show at most 8 characters of a hash.
- **Workflow engine (G3, `ToolBox.ControlPlane/Workflows/`, ADR-007).** It sits *in front of* the execution engine. Each step attempt is one ordinary execution created via `ExecutionCoordinator.Submit` and cancelled via `CancelAsync`, with idempotency key `wf:{runId}:{stepId}:{attempt}`. `WorkflowCoordinator.TickAsync` runs in the same 500 ms loop as the execution tick (`ExecutionDispatcher`). Step state is derived only from the real execution state (`StepOutcome.From`), and run state only from step states. Only `Rejected`, `Expired` or "no eligible Worker" may be retried; `ManualReview` becomes `NeedsAttention` and is never retried. A source-scan test forbids `Workflows/*` from touching `ControlMessage`, `JobDispatch` or `SendAsync`. Workflow versions are immutable (`WorkflowStore` has no update or delete). Sample definition: `platform/contracts/workflows/diamond-demo.json`.
- **Schema migrations:** `Persistence/Schema.sql` is v1 and never edited. Later versions are append-only scripts in `Persistence/Migrations/00N_*.sql` (embedded resources) listed in `SqliteDatabase.Migrations`. Bump `SqliteDatabase.SchemaVersion` when adding one.
- Decisions go through ADRs in `docs/architecture/ADR/` and `DECISIONS.md`. Do not promote a "Proposed" decision to accepted without writing an ADR.

## Conventions

- User-facing text, code comments, docs and commit messages are in **Vietnamese**. Keep that. Commits use Conventional Commits with a scope, e.g. `feat(platform): …`, `fix(ui): …`. Work goes on `feature/*` branches and lands through a PR to `main`.
- Keep the README's "Giới hạn đã biết" (known limitations) section and `ACCEPTANCE_G1.md` honest. If something is covered only by automated tests and was never tried by hand, say so. Do not mark anything as Đạt (passed) without e2e or test evidence.
- `docs/plan-*.md` are the feature plans. `docs/design.md` holds the detailed design and progress. `docs/.phases-plan-*/` holds artifacts from an earlier automated phase runner. Treat those as history and do not edit them.
