# P01 — buildable foundation

This guide describes the P01 foundation; current discovery behavior is documented in
[P02-DISCOVERY](P02-DISCOVERY.md). P01 established contracts, session lifetime, a WPF window and
Windows CI. Pairing, real audio, live delay and routing remain unimplemented. The product UI now
uses English by [ADR 0006](../decisions/0006-english-product-language.md), superseding the earlier
Swedish UI choice. Start/Stop remain disabled; Exit/close performs cleanup. Tray, responsive layout
and full DPI/keyboard/screen-reader acceptance remain P06.

## Build and verify

Windows 11 x64, .NET SDK 10.0.402 and PowerShell 7 are used locally. CI uses Windows Server 2025;
it does not replace Windows 11/clean-machine acceptance. From the repository root:

```powershell
pwsh -NoProfile -File tools/Validate.ps1
```

The script performs locked restore, Release build, xUnit tests, explicit self-contained win-x64
publish, runtime/PE inspection and local WPF startup/close smoke. Each run retains a new
`artifacts/validation-<UTC>/` directory. `artifacts/latest-validation.json` points to the last
successful run. Evidence includes commands/exit codes, SDK, TRX, full SHA-256 manifest, runtime
versions, package inventory and source SHA/dirty status. CI skips the GUI test explicitly.
The unsigned development package is not a final distribution. P08 requires Windows 11 without .NET.

`global.json` selects 10.0.402 with latestPatch, no prereleases: only newer 10.0.4xx patches, not a
new feature band. CI installs via global-json-file; Validate checks the SDK. Runtime follows its
pack and is recorded. SDK changes require a new build. NuGet test packages have exact versions,
committed packages.lock.json and --locked-mode. App modules have no external package references.
GitHub Actions use full commit pins. See [SDK policy](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json)
and [self-contained publishing](https://learn.microsoft.com/en-us/dotnet/core/deploying/).

## Boundaries and test evidence

- Core: immutable receiver/selection/audio-frame contracts, volume/delay, errors and service interfaces;
  no UI/network/COM references.
- Application: one pipeline per explicit Start. Concurrent starts share preparation. Stop/Close cancels
  preparation and awaits it before Stop/Restore. Cancelling a waiter does not cancel cleanup. Failed
  cleanup blocks new Start until explicit Stop retry; Close permanently rejects new starts.
- AirPlay/WindowsAudio: explicit unavailable adapters; no simulated success.
- App: MVVM/lifetime, no saved selection or autostart. Tests use labelled doubles, not speaker proof.

ISessionPipeline is the internal future engine/routing composition seam. Operations respect
cancellation; cleanup is idempotent after partial setup. A misbehaving engine's hard timeout/watchdog
and real-resource failures remain P04/P07. Volume uses round(individual*master/100), halves away
from zero; requested/confirmed levels differ and master changes preserve individual values.

## Delay contract

ReceiverDelay accepts only 0–1000 ms in exact 5 ms increments without rounding. DelayState separates
requested/applied/transition/error per stable receiver. IReceiverDelayController exists at application
and engine boundaries with cancellation. Adjustment, including decrease, must preserve ongoing audio
without pause/FLUSH/restart/disconnect/new session. ContinuousLiveDelay is false; unsupported calls
return LiveDelayUnsupported and are never emulated by reconnecting. Applied state requires actual
engine confirmation. Bounded queues retain the latest target and must not affect other receivers.
Real continuous audio belongs to P05D and the vertical/numeric UI to P06; see ADR 0002.

## Remaining gates

P01 automated evidence covers .NET/WPF publish, session lifecycle with doubles, volume mathematics,
delay validation/interfaces and governance. PLAT-01/DIST-01 still require P08 clean-machine tests;
LIFE-03/04 require later real UI/network/resource failures; VOL-02 real volume is P05; DELAY-01's
audio/UI portions are P05D/P06. MEM-01 applies at every transition and GOV-01 requires independent
review plus conductor-controlled publication/merge. No hardware gate, DPAPI implementation or
real routing/audio support follows from the foundation tests.
