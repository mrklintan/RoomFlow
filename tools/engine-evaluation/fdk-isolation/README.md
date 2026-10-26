# Compile-only OpenAir codec isolation

Historical status: **BOUNDED_COMPILE_ONLY_PASS** for the unchanged ALAC/FDK experiment on
RoomFlow98dad781d50ff10d3ea88ce7ee51c6c0b3345955, independently assessed2026-10-25T21:38:28Z.
[Actual run40235143442](https://github.com/mrklintan/RoomFlow/actions/runs/40235143442) compiled
both modes with immutable lock and no candidate execution. The ALAC graph/build inventory excludes
FDK; default AAC actually builds it. This disabled CLI is not a working sender or license/motor/
stereo/multiroom/live-delay acceptance. New MF-C01 source needs separate actual compile evidence.

Upstream: OpenAir `f874469faf8228f4620abc3cfd3fecc19907bb0a`. The original pristine checkout and
historical evidence are preserved. A new isolated local research checkout produced the patch;
its local commit is recorded in [research-manifest.json](research-manifest.json), not published
or used as a remotely fetchable source. CI fetches only the original exact upstream commit,
verifies the patch SHA-256, applies it and verifies all twelve normalized Git blobs plus the
unchanged upstream LICENSE. The root attributes disable patch text conversion.

## What the patch changes

- Adds optional AAC features through codec → RTP/client → TUI → CLI; default AAC remains enabled.
  All internal path edges use default-features=false and explicit feature propagation.
- Makes fdk-aac optional; gates its encoder/types, buffered transport/helpers and AAC-only tests.
  The original client test module is compiled with AAC only; no ALAC-only runtime tests are claimed.
- Retains the existing realtime ALAC library function as compile input. The no-default-features
  CLI exits with an explicit error before logging, capture, discovery or pairing. Buffered client
  API stubs return an error without reading the source or opening connections. TUI start paths
  log an explicit disabled error before pairing/launch. No executable is run in this experiment.
- Preserves upstream license/copyright notices and adds dated GPL-3.0-only research-change notices.
  This patch is research tooling outside the app build, not engine incorporation or redistribution clearance.

The compile target is package openair-cli with --no-default-features. It deliberately cannot be
used as a working audio CLI. The existing realtime library API has not been executed or accepted.

## Local evidence and concrete blocker

On the development Windows machine, cargo/rustc/rustup/cl were unavailable on PATH; the standard
Cargo location was absent and vswhere found no instance with the MSVC x86/x64 tools component.
No SDK/native tool was installed. Local evidence covers patch replay on a second fresh exact-pin
checkout, all twelve normalized blobs, unchanged LICENSE, whitespace, TOML/feature propagation
analysis and seventeen synthetic graph/inventory guard cases. It is not Cargo resolution or compilation.

## CI experiment, after reviewed publication

The conductor's publication of the approved source starts
[codec-isolation.yml](../../../.github/workflows/codec-isolation.yml) through a narrow push trigger:
only stage/p02-discovery-engine, and only changes to this workflow, fdk-isolation/**, the exact
OpenAir lock/provenance, Verify-PinnedLock.ps1 or root .gitattributes. Branch and path filters both
have to match. Changes only to ordinary docs outside the research directory, app or tests do not start the
experiment. This research README itself matches the directory glob and does trigger it. A job-level ref
guard also restricts manual runs to this stage branch. There is no main/tag/PR/schedule trigger.
workflow_dispatch is retained for future use, but it does not replace the push path.

Reason for the trigger repair: on published RoomFlow 417fcda, the conductor's command
`gh workflow run codec-isolation.yml --repo mrklintan/RoomFlow --ref stage/p02-discovery-engine`
returned HTTP404, 'workflow codec-isolation.yml not found on the default branch'. This is
GitHub's [workflow_dispatch default-branch discovery requirement](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#workflow_dispatch),
not a token/sandbox failure. The filtered push event uses the reviewed stage source; no bootstrap,
cherry-pick or early merge onto main is required. GitHub documents the
[combined branch/path filters](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax#onpushpull_requestpull_request_targetpathspaths-ignore).
The earlier exact-head push run above demonstrates hosted triggering for that revision. Each
new published revision still needs its own actual run/head verification.

The experiment still has two isolated windows-2025 jobs, ALAC-off and default-AAC positive control,
with unchanged pinned checkout/upload actions and read-only repository permissions.
They use the existing audited OpenAir lock/provenance and official Rust1.99.1 with runner MSVC.
Compilation executes ordinary build scripts/procedural macros; it never starts the candidate program.

Invoke-AlacProbe applies the checked patch before installing the pinned official CI toolchain.
It requires a fresh target directory and a new evidence directory, then captures:

1. Locked metadata filtered to x86_64-pc-windows-msvc, plus cargo tree -e normal,build for the selected
   package and feature mode. The ALAC check traverses active resolve edges from openair-cli, checks
   required workspace inputs and rejects reachable FDK/AAC features. An unused optional package in
   the full lock is not treated as an active dependency.
2. Actual locked release compilation, exit code and log. No successful result is written if
   compilation fails or the lock changes. ALAC logs must show release completion and no FDK;
   the default-feature positive control must actually compile fdk-aac-sys.
3. Hash/size/path inventory of fresh executable/library/compiler outputs and build-script output
   files; dumpbin /DEPENDENTS reads the produced PE without executing it. Missing selected binary,
   FDK paths or graph inconsistencies fail. PE imports alone do not establish absence of static code.
4. result.json only after all checks pass, with exact upstream/patch/toolchain, mode, build exit,
   unchanged lock and binaryExecuted=false. Artifacts contain logs/JSON/text/lock only; built programs,
   private LAN data and music are excluded. A failed workflow is a failed/incomplete experiment.

The graph validator has seventeen file-only positive/negative fixtures, including reachable FDK,
wrong target, active AAC, missing/dangling graph, FDK output, stale target and bad binary inventory.
These fixtures do not execute Cargo or candidate binaries. They run in each CI job before the probe.

Cargo documents [filtered metadata](https://doc.rust-lang.org/cargo/commands/cargo-metadata.html)
and [target/normal-build trees](https://doc.rust-lang.org/cargo/commands/cargo-tree.html). Their
outputs are complementary to actual compilation, not an exact linked-binary SBOM or legal audit.

## Next interpretation

Both jobs passing would support only this pinned compile-time separation and default-feature
compatibility. It would not select a motor or close LIC-01: the GPL/helper model, remaining native
notices/rights and an actual stereo/adapter path still need resolution. Any code/lock repair repeats
independent exact-source review and a subsequent final handoff before conductor publication.

If the ALAC graph or compilation fails, inspect the captured error and correct the smallest
specific gate/lock problem; never report static analysis as a successful build. Even a clean ALAC
probe lacks the current buffered multiroom/offset path. A separately reviewed replacement encoder
behind the existing raw AAC-LC/44100-stereo/1024-frame seam remains another bounded research route;
no replacement source, version or distribution permission is selected here. Do not fetch an
unlocked substitute or weaken stereo, shared timing, no-reconnect or continuous delay requirements.
Pairing/audio/routing are outside this experiment. The new explicit user continuation in
[ADR 0009](../../../docs/decisions/0009-continue-p03-after-p02.md) supersedes the old pause/nighttime
boundary: complete all P02 gates and actual merge before the conductor transitions to P03.
Concrete audible tests still need readiness for that particular test. This does not activate or
extend this compile-only experiment; its own qualification/assignment constraints remain.

The separate [MF-C01 research experiment](../mf-c01/README.md) retains buffered AAC with an
exclusive OS backend for type checking; original ALAC/FDK patches/guards here remain unchanged.
