# P02 — bounded engine dependency and license review

Date: 2026-10-25. This records source evidence and unresolved distribution questions. It grants no
license clearance and selects no production engine. No native candidate program has been run.

## Exact input and lock audit

[CI run 40226348957](https://github.com/mrklintan/RoomFlow/actions/runs/40226348957) built pinned
sources on RoomFlow `ff52899f4a796b734d9e5d60f6fe2e4f538eaf1d`. Original `result.json`, `build.log`,
`dependencies.json`, compiler inventory and Cargo.lock are preserved outside the source branch.
[OpenAir provenance](../../tools/engine-evaluation/OpenAir.lock-provenance.json) records their hashes.

OpenAir's exact bootstrap lock has 286 packages: 13 workspace paths matching the pinned workspace,
273 crates.io entries with 64-digit checksums, no git/alternate-registry dependency, unique package
keys and resolvable dependency references. All 286 name/version/source tuples match captured
metadata. Every metadata package declares a license. These are manifest declarations; embedded
native licenses and actual linked output require separate inspection. Metadata includes platform
and development dependencies and is not a Windows binary SBOM. The next committed-lock build is pending.

airplay2-rs's unchanged upstream lock has 405 packages; metadata contains 362 of them and no package
outside the lock. The 43 lock-only optional/unresolved entries were not assigned licenses from
missing metadata. All 394 registry entries have checksums; 11 are workspace packages. Its build
failed before producing the selected library. No target-filtered distribution inventory is claimed.

## Concrete findings

| Component | Observed evidence | Required decision before incorporation/distribution |
|---|---|---|
| OpenAir workspace | Pinned Cargo.toml and metadata declare GPL-3.0-only; LICENSE contains GPLv3 | Determine the intended combined/helper distribution, corresponding source/build instructions, notices and compatible dependency/license choices. A separate process does not itself settle compatibility. |
| airplay2-rs workspace | GPL-3.0-or-later declared; Windows build fails | Resolve porting and distribution plan before considering this alternative. |
| OpenAir `fdk-aac` 0.8.0 → `fdk-aac-sys` 0.5.0 | Metadata says MIT for bindings. The checksum-verified sys crate contains a separate `aac/NOTICE`, and build.rs compiles the vendored C/C++ codec with cc | Treat the embedded FDK license as separate evidence. Assess compatibility with GPL-3.0-only, source/notice delivery and applicable AAC patent permissions. Until resolved, native packaging is blocked. |
| Other transitive crates | Metadata includes MIT/Apache alternatives, BSD/ISC/Zlib and Unicode terms; non-Windows entries also occur | Produce a target/features/linked-output inventory, choose permitted alternatives, preserve actual license/NOTICE texts and review MSVC runtime/native redistribution before shipping. Metadata alone is insufficient. |

The exact sys archive was read without executing it:
`https://static.crates.io/crates/fdk-aac-sys/fdk-aac-sys-0.5.0.crate`, SHA-256
`24516D2611506D5CB1833555ADC75F6BAF9FE2706B9C13E6FC33A6B22C51CA83`, matching the lock checksum.
Its `aac/NOTICE` SHA-256 is `95EC80DA40B4AF12AD4C4F3158C9CFB80F2479F3246E4260CB600827CC8C7836`;
build.rs SHA-256 is `C0A1D406C37C4BF4F67CE0DB067402F83B811A105AA6F68FC54320695F10B19B`.
The notice requires retained license/source availability and includes a separate patent-permission
condition. The [upstream FDK notice](https://github.com/mstorsjo/fdk-aac/blob/master/NOTICE) provides
context; the audited crate bytes, not moving upstream HEAD, are the version-specific evidence.

Possible investigation paths are a compatible encoder/source license choice, an applicable rights
grant, or a different protocol codec only if the actual receivers accept it. None is implemented or
approved here. Do not assume that a successful build, local research, MIT binding metadata, private
repository or helper-process boundary closes LIC-01. Engine source has not entered the RoomFlow app;
only the experiment lock and provenance are committed in P02.
