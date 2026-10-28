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

History uses `feat:`, `fix:`, `build:` and stage-prefixed subjects. Use focused imperative commits and `stage/pNN-short-name` branches, one stage per PR. Include requirement IDs, behavior, exact SHA, commands/results, evidence and remaining blockers using the PR template.

## Agent Workflow & Security

Read [binding workflow](AGENT-WORKFLOW.md), `docs/PRODUCTION.md`, contracts, ADRs and coordination STATE before work. Coder works locally; conductor routes independent review, then obtains the coder’s subsequent final handoff before publishing. Every source change requires renewed review/handoff. Merge requires current-head final approval, green CI and stage gates. Never force-push or push features directly to main. After completed, independently approved and merged P02, proceed to P03 only at the conductor’s stage transition. The user’s 2026-10-26 continuation replaces the earlier pause; concrete audible tests still require readiness for that test. See [ADR 0009](docs/decisions/0009-continue-p03-after-p02.md).

Keep music, raw LAN identifiers and secrets local. Protect credentials with DPAPI. Audible tests require explicit user readiness.
