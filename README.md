# RoomFlow

A Windows 11 x64 application intended to send Windows system audio to selected AirPlay 2 receivers,
including an existing HomePod stereo pair and multiple rooms.

**In development. Real playback is not yet verified.** The current app discovers advertisements;
the audio engine and playback controls are unavailable.

- C#/.NET 10 with a bundled runtime.
- Planned receiver selection, individual/master volume and extra delay 0–1000 ms in 5 ms steps,
  adjustable during playback in both directions without pause, FLUSH, restart or a new session.
- Planned silent local speakers, routing recovery and minimise-to-tray; closing exits the app.
- No autostart, auto-connect or automatic reconnection.
- Discovery runs for at most 60 seconds; one compact control stops/restarts it. It must stop when
  minimised without affecting active audio. Real tray integration remains P06; no automatic minimising.
- English product UI, diagnostics, code comments/identifiers and tests, by the user's 2026-10-25
  decision. Receiver names remain exactly as supplied by the network/user. See
  [ADR 0006](docs/decisions/0006-english-product-language.md).

Start with [production requirements](docs/PRODUCTION.md), [stage contracts](docs/contracts/STAGES.md)
and [AGENTS.md](AGENTS.md). Persistent local coordination lives in
`C:\Git\RoomFlow-Coordination\STATE.json`; chat recollection is not the project record.

## Publication workflow

The coder implements/tests/commits locally and reports to the conductor, who assigns independent
review in a separate checkout. Corrections repeat locally until the exact source commit receives
APPROVED_FOR_PUBLICATION. The coder then writes a separate final handoff for that same full SHA.
Only the conductor publishes to the [private repository](https://github.com/mrklintan/RoomFlow),
handles PR/CI and merges after applicable final approval and gates. Source approval is separate
from stage acceptance. Every source/CI/lockfile change requires the local review and later handoff
sequence again. All user questions go through the conductor. See
[ADR 0004](docs/decisions/0004-local-review-before-publication.md).

## License and protocol

RoomFlow's own code is not currently licensed for external distribution. Third-party incorporation
requires a documented license/compatibility decision. OpenAir compiled in the first Windows research
run; its committed-lock rerun, license/native-codec questions and hardware support remain open. See
the [engine matrix](docs/development/P02-ENGINE-MATRIX.md). No production engine is selected.
The app is not Apple-certified. AirPlay is an Apple trademark. Public release requires a separate
decision and all final gates.
