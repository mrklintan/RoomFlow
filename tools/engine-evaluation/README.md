# Isolated Windows engine build experiment

This workflow compiles third-party sources only on `windows-2025`. It never runs the engine executables,
contacts the user's LAN, installs a driver or enters the RoomFlow application dependency graph.
`engine-evaluation.yml` pins each candidate commit. Rust 1.99.1 was verified against the official stable
channel manifest dated 2026-10-15 at https://static.rust-lang.org/dist/channel-rust-stable.toml.
The already-installed runner `rustup` obtains the exact compiler and verifies its distribution checksums.

OpenAir upstream has no Cargo.lock. The first explicitly marked bootstrap creates one and uploads it
with logs and dependency metadata. Before treating a subsequent result as the final reproducible
evaluation, save that lock here as `OpenAir.Cargo.lock`, inspect its source/checksum entries, and rerun.
The other candidate uses its upstream committed lock. Never infer a successful build from a green
research job: `evidence/result.json` records the **actual buildExitCode** and lock origin/hash.
Candidate failure is a useful recorded result. Failure to acquire the pinned toolchain or lock is a
workflow failure. No output binary is distributed by this workflow.

Current status: prepared, **not run**. Under ADR 0004, the coder works locally only. The conductor
publishes after independent local source approval and the coder's subsequent final handoff for the
same full commit. Earlier coder-push requests/rejections are historical. A generated lockfile returns
through local implementation, independent review and a new final handoff before the conductor updates
GitHub. No generated OpenAir lock or native build result exists yet. Do not close the engine
build gate until the above capture, pin, rerun and interpretation steps have been completed.
