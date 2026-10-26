# P02 — discovery and local diagnostics

The application and diagnostic messages use English under
[ADR 0006](../decisions/0006-english-product-language.md). Receiver names remain unchanged.
After locked restore and Release build, use the stable diagnostic apphost from the repository root:

```powershell
.\tools\diagnostics\bin\Release\net10.0\RoomFlow.Diagnostics.exe scan --seconds 20 --output C:\Temp\roomflow-sanitized.json
```

The destination directory must exist and the file must be new. Optional --raw-output requires a new
file outside Git trees and reparse-point paths. Raw data contains names/addresses/IDs and must remain
local. The positive-allowlist sanitized export replaces private values, including model/software/group
values, with report-local aliases. Unknown TXT keys/values are omitted; known field names and group
relationships remain. The program never uploads reports. The command accepts 3–60 seconds; Ctrl+C
cancels and saves the observation. Exit 0 means scan/export finished with an available interface,
not audio support. Exit 2=arguments, 3=transport/interface, 4=export. Inspect all drop/error/limit counters.

## Application lifetime

ReceiverDiscoveryController owns separate cancellation and a 60-second deadline. One compact button
shows a spinner with **Stop network scan**, or a restart icon with **Restart network scan (60 seconds)**.
No recurring scan or automatic minimising. Pause/timeout keeps a historical list; restart begins a new
observation. P06 wires actual tray events to Pause/Resume. Discovery does not own active audio state.
Start/Stop playback remain disabled because engine integration is absent. Closing cancels and disposes
discovery sockets; final tray/UI acceptance remains P06. Never hardcode actual inventory values.

A delayed UI delivery cannot hold pause, deadline or close. Initial list clearing and changes are
awaited with cancellation. Dispatcher work receives the run token and wraps list mutations in
DiscoveryDelivery.TryApply, rejecting retired/cancelled runs. Callbacks queue work and promptly return
their Task; the guarded mutation is short/synchronous, with no waits, I/O or controller commands.
ADR 0005 and DiscoveryDeliveryTests cover R02, including stale list clearing after restart.

## Bounds and behavior

- IPv4 224.0.0.251 and IPv6 ff02::fb UDP5353 on active multicast adapters; scoped IPv6 link-local.
  Interface polling every second sends no questions. Initial query jitter is 20–120 ms. Retry backs
  off 1,2,4… to at most 3600 seconds; the app still stops at 60 seconds. Fresh dependencies are renewed
  at 80/85/90/95% TTL with 0–2% jitter. Known answers retain remaining TTL, require half the original
  TTL, omit cache-flush and use bounded TC continuation packets for long lists. No firewall changes.
- At most 9000 bytes/datagram,128 records,32 incoming questions,255 expanded-name bytes,128 pointer
  hops,4096 TXT bytes/64 keys. Names use strict UTF-8; binary TXT stays available locally. First
  case-insensitive TXT key wins. Invalid, truncated or oversized responses are rejected.
- At most256 queued datagrams,2048 cache records,256 advertisements;256 query batches/planning
  pass,16 interfaces and256 dependencies/interface;4096 retry and2048 renewal states. TTL cap one day.
  Statistics report errors/limits. Dropped combines rejected/oversized/queue loss without cause breakdown.
- Complete PTR→SRV→TXT→A/AAAA chains are required and interface data stays separate. TTL/goodbye/flush
  drive expiry. A lost interface is removed on the next check within a second during scanning. Network
  signature changes clear cache/retries; revision tags reject old queued packets. No ping/RTSP/audio
  reachability claim is made. A paused historical list is not an offline test.
- This is a bounded service browser, not a full Bonjour responder: no registration, legacy unicast,
  conflict advertisements or subtype browsing. IgnoredQueries counts ordinary incoming questions.
  Reverse-engineered feature bits40/41 and tsid/gid are advertisement evidence, not support guarantees.

## Verification and fixed smoke path

Validate performs locked restore/build/tests/publish/runtime checks and local WPF smoke; CI skips GUI.
Synthetic tests cover wire parsing/compression/bounds/fuzz, TTL/goodbye/flush, interface/scope, identity,
groups, exports, planning and lifetime. [LAN inventory](../testing/P02-INVENTORY.md) is separate
advertisement evidence. Neither doubles nor advertisements prove audio or listening acceptance.

Timestamped publish/evidence directories remain under artifacts/validation-<UTC>/. Smoke-App always
stages and starts artifacts/run/win-x64/RoomFlow.App.exe in its own checkout (C:\Git\RoomFlow, or
C:\Git\RoomFlow-Review for the reviewer). Diagnostics retains the stable tools/diagnostics/bin/Release/
net10.0/RoomFlow.Diagnostics.exe apphost. Avoid manual launches from new timestamped publish paths:
program-specific firewall access is tied to the exact executable path.

Smoke holds an exclusive file lock through staging/run, rejects an existing same-checkout app without
killing it, and validates the source/run manifest's exact file count/paths/sizes/SHA256. Only the fixed
run directory is cleared after containment/reparse checks. Previous evidence is never overwritten.
smoke-staging.json records source SHA, original publish, manifest/run/exe hashes; app-smoke.json records
the actual executable. Failed staging never launches the program. Test-SmokeStaging's seven StageOnly
fixtures test exact copy, stale/tampered/extra files, traversal, concurrent lock and evidence reuse;
they never execute fake binaries or open sockets. Real WPF smoke is separate. Scripts do not alter
firewalls, profiles or notifications and add no generic dotnet.exe rule. Stable paths avoid changing
program identity; user-managed network access rules still apply.
