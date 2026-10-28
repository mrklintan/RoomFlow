# Repository Guidelines

## Project Structure & Module Organization

RoomFlow targets Windows 11 x64 with C#/.NET 10. `RoomFlow.slnx` contains `src/RoomFlow.Core` (models/contracts), `RoomFlow.Application` (orchestration), `RoomFlow.AirPlay` (discovery/engine adapters), `RoomFlow.WindowsAudio` (capture/routing), and `RoomFlow.App` (WPF UI/XAML). Tests live in `tests/RoomFlow.Tests`; scripts and diagnostics in `tools/`; requirements, stage contracts, decisions and hardware protocols in `docs/`. Generated packages/evidence belong in ignored `artifacts/`.

## Build, Test, and Development Commands

Use Windows, PowerShell 7 and the SDK selected by `global.json`.

- `dotnet restore RoomFlow.slnx --locked-mode`: restore pinned dependencies.
- `dotnet build RoomFlow.slnx -c Release --no-restore`: build with warnings treated as errors.
- `dotnet test RoomFlow.slnx -c Release --no-build --no-restore`: run xUnit tests.
- `pwsh -File tools/Validate.ps1`: restore, build, test, publish self-contained win-x64, verify package/staging and smoke-test.
- `dotnet run --project src/RoomFlow.App`: launch for local UI development.

Network-opening smoke tests must use verified, stable `artifacts/run/win-x64/RoomFlow.App.exe` staging; follow `tools/Smoke-App.ps1`.

## Coding Style & Naming Conventions

Follow existing four-space indentation, file-scoped namespaces, PascalCase types/methods/properties and camelCase parameters/locals. Use nullable annotations and cancellable asynchronous APIs ending in `Async`. Keep UI text, diagnostics, identifiers/comments and tests English; preserve discovered receiver names. Compiler analyzers are enabled in `Directory.Build.props`; no repository formatter configuration currently exists.

## Testing Guidelines

Use xUnit `Fact`/`Theory`, descriptive behavior-based method names and requirement/evidence traits. Cover cancellation, cleanup, stale callbacks and repeated actions. No numeric coverage threshold is configured; satisfy the assigned stage contract. Mocks and passing builds never establish real AirPlay, stereo, routing or live-delay support.

## Commit & Pull Request Guidelines

History uses `feat:`, `fix:`, `build:` and stage-prefixed subjects. Use focused imperative commits and one work-package branch/PR. Existing P03 PR4 is the documented transition exception. Include requirement IDs, behavior, exact SHA, commands/results, evidence and remaining blockers using the PR template.

## Agent Workflow & Security

Read docs/ai/STATE.md first, then the assigned work/WP file and relevant role file.
Current workflow is AGENT-WORKFLOW.md and docs/ai/adr/0011-project-workflow.md.
Do not automatically read all production/contracts/ADRs, old coordination STATE, handoffs or archive.
Fresh independent reviewers must not read coder handoffs, chats or reasoning.
Model/effort is explicit per assignment: only low/medium/high; high only for the largest/most complex work.
Coder implements AND tests; reviewer verifies independently; conductor owns consolidated corrections/publication/merge.
Conductor advances authorized work/tests autonomously in a directly verified ordinary non-elevated terminal.
Only the exact CURRENT WP phase and reviewed dispatch authorize native work; a launcher is not execution authority.
For new WPs, approved unchanged coder result goes directly to conductor gates; no acknowledgement-only coder turn.
Monitor current receipts/CI every five minutes; no duplicate workers or repeated unaffected checks.
No source/static/CI approval substitutes for native/runtime/hardware proof; consumed once-only scopes stay consumed.
No secrets/music/raw LAN IDs/private archives in Git. Protect credentials with DPAPI.
Audible tests require Michael ready for that exact test. No permission/sandbox/account/executor bypass.
