# RoomFlow 1.0.40

Windows 11 x64, with its .NET Desktop runtime and pinned OpenAir/Media Foundation
host included. Install the per-user MSI and open RoomFlow from the desktop or
Start menu. The application is installed under LocalAppData/Programs/RoomFlow.
No SDK, separate .NET installation, virtual audio driver, autostart service or
scheduled watchdog is installed. This package is for the user's private local
use; it is not a public release or permission to redistribute the combined app.

## Before Start

The app scans for up to60seconds. Restart the scan manually when needed.
Receiver names need not be unique: identify the intended device. The user's
renamed Apple TV is ATV; Sony retains Vardagsrum. Existing HomePod pairs are
represented as one logical receiver when advertisements identify both members.
An identified physical speaker also appears as an explicit individual alternative,
including when only one member is discovered or group metadata disagrees. Selecting
an overlapping pair or individual alternative clears the earlier overlapping
choice; separate non-overlapping endpoints can be selected together. Start also
rejects overlap and stale or unresolved endpoints. Existing device pairing is never
changed. Selecting a still-paired HomePod endpoint does not prove independent
acoustic output or channel behavior. HomePod listening remains pending.

Room levels/delays and master are loaded for preview, using stable device/group
identity rather than a friendly name. Renaming a device does not intentionally
reset its settings. Selection, active sessions and connections are NEVER saved.
Every launch requires an explicit room selection and Start. Discovery refresh
updates names/observations without replacing controls edited in this run.

Review the requested effective level before Start:
`effective = round(individual * master / 100)`.
For25%effective use room100/master25. Saved settings may show a different level;
loading them does not change Windows or a receiver. Requested and engine-confirmed
levels are distinct. A TV may require its on-screen PIN setup; an existing saved
authorization is reused. Press Start normally: when PIN authorization is advertised
and no saved credential exists, the receiver's verified setup challenge opens the
PIN dialog, before Windows audio is changed. This is capability-based, including
non-Apple TVs such as Sony; compatibility still depends on the receiver's actual
supported protocol. PIN digits are visible and cleared when the dialog
closes; they are never saved or exported. Cancel, Stop, Exit or a changed target
cancels that Start. Rejected/corrupt saved credentials are not silently replaced or
retried with weaker authentication. Optional Set up receiver PIN remains available.
Screenless session-capable speakers do not universally require a PIN. Password/Home-only/user restrictions are not bypassed.

## Playback, Stop and Exit

Select the intended logical rooms, then Start. RoomFlow captures ordinary Windows
playback audio, not a microphone, and uses the bundled encrypted AirPlay path.
Keep using the player's normal Windows output. The app does not require its own
file player or inspect the user's music files. Streaming buffers add latency;
extra room delay is0-1000ms in5mssteps. The user reported ATV music, room/master
volume and live delay working in source18; this is not HomePod or multiroom proof.

During active forwarding, all active render outputs must advertise hardware mute
support. Unsupported coverage is rejected before a mute change. Stop ends remote
forwarding and restores changes owned by that session. If an output was already
muted before Start, restoring that baseline leaves it muted. Later user choices
are preserved. The earlier still-muted report is retained with unknown cause;
the user later confirmed normal Start/Stop mute and unmute working. No forced
unmute or guessed old-baseline recovery was introduced.

Minimize hides to the tray and pauses discovery; playback has an independent
lifetime. Open returns to the same window. Exit/X performs bounded cleanup and
exits even if cleanup cannot be confirmed. A routing-owning helper is not killed
to make Exit look successful. Pending restoration state is retained, with a notice
at next launch. Do not delete a restoration journal to dismiss a real failure.
Unavailable Windows audio RPC and simultaneous UI/helper loss are not covered by
an automatic-restoration guarantee. Check Windows output settings when prompted.

## Status and local diagnostics

The main row distinguishes absent signal, connection failure and observed delivery.
It does not claim that a successful write was heard. Expand Signal details for
cumulative input/nonzero/peak, encoded/sent units and fault stage. An earlier peak
is not an instantaneous level meter. Failures retain the last session's scalar
measurements; a new Start clears them. No automatic reconnect is attempted.

Save diagnostics writes a manually requested local JSON report to a NEW file.
The report includes safe stage/error enums, counts and build fingerprint. It
excludes receiver names/IDs/addresses, file paths, exception messages, PINs, keys,
packets and audio. Nothing is uploaded or automatically exported. Settings-save
problems are shown separately and do not interrupt the current audio session.

Preferences, DPAPI CurrentUser credentials and restoration ownership are separate
local application-state stores under this Windows user. Moving the extracted
folder does not remove them. Credentials are not portable between Windows users
or machines. The ZIP contains app/runtime/notices/manuals, not this private state.

See REQUIREMENT-STATUS.md for the exact distinction between implementation,
automated checks, user feedback and pending hardware qualification. Keep the
notices directory. No public distribution, cloud upload or release is included.

## Clock preparation diagnostics

If clock preparation times out, playback has not started and no acoustic result is
claimed. A manual scalar export retains member ordinals, observed clock presence,
up to three total/fresh offset samples, clock activity freshness (Announce or offset observation), qualification,
tracked clock count and preparation stage (0: gate snapshot, 1: timeout). No peer
address, device ID, clock UUID, raw timing packet, offset or audio is exported.
The current implementation has no verified per-member shared-group-clock evidence;
`sharedGroupClockEvidence=false` means it did not establish that relation. A missing
member's samples are not borrowed from another member. The gate remains unchanged.
A new explicit Start replaces previous attempt measurements; there is no retry.

## Receiver setup troubleshooting

When a TV shows a code but RoomFlow does not open PIN entry, save diagnostics after
the failed Start or optional setup action. A PIN is requested only after a valid
receiver challenge. The last setup attempt is exported even when no audio session
or room measurement exists: stage, HTTP status if observed, TLV error number if
returned, bounded transport issue, and whether the PIN request reached the app.
The code, response body, receiver identity/address, keys and exception text are
excluded. A new explicit setup/Start replaces old attempt data. The PIN
remains visible and is cleared on close. Actual Sony compatibility is not yet proven.

Clock diagnostics also include matched-source Sync/Follow_Up and unsupported
one-step Sync counts. An observed announcement alone is insufficient: each selected
physical peer still needs three fresh, distinct matched timing samples. Announced
source-to-grandmaster identity is now tracked explicitly; samples are never borrowed
from an unobserved member. One-step timing and receiver-dependent RECORD-before-clock
behavior remain unsupported/unverified; RoomFlow does not guess a fallback timeline.

`announceBindingFresh` is independent of clock activity and offset-sample freshness.
An expired source-to-grandmaster announcement can therefore leave three fresh samples
but still be unqualified; this timeout state is retained and exported normally.
Setup observations are also bound to the current issued request. If a later member
is cancelled or changes before its request, its attempt cannot inherit an earlier
member's success; verified credentials from the earlier member remain preserved.

## Window mode and HTTP response diagnostics

RoomFlow remembers whether its window was Normal or Maximized. Minimize-to-tray
keeps the last visible mode; Open restores that mode. Minimized is never saved,
and no position, selection or audio connection is restored automatically. Window
preference IO is best effort with bounded waits; failures use Normal at startup
and cannot delay audio cleanup or force a later window-mode change.

The setup export now distinguishes safe HTTP framing categories, parsed status,
response protocol/framing mode and whether a CSeq was parsed. It still contains
no raw headers, response bodies or private values. Source24's Sony log showed
InvalidFraming at PinStart but did not identify the exact response format.
Standard bodyless/interim, length-delimited, bounded chunked and EOF-delimited
HTTP formats are recognized. The AirPlay POST /pair-pin-start trigger has a narrow
HTTP200 header-only acknowledgement convention when no length/transfer encoding
is present. RoomFlow accepts that acknowledgement without waiting for socket EOF;
it grants no authorization. M2 must still supply a complete valid challenge before
the app asks for a PIN, and all proof/identity checks remain required. Other
unknown-length HTTP responses still wait for bounded EOF rather than guessing an
empty body. No reconnect or legacy-auth fallback was added.

If a receiver qualifies its clock but Start is rejected by a changed discovery
snapshot, the export includes an anonymous preparation checkpoint and target-change
category. It contains no device/address/TXT values. These comparisons remain strict;
the category identifies what changed without assuming an advertisement was harmless.
Retained room counters describe the last attempt; room.active is false after a
failed/stopped session, even if the last host frame described a prepared receiver.

The latest explicit Start also retains target-recheck failures that happen during
authorization, after authorization, or just before coordinator Start. These can
appear while the coordinator remains Idle/Ready: Windows audio never started.
A new explicit Start clears the prior preparation diagnosis and does not export
older coordinator room frames while its authorization is still pending.

## Setup success and a later Start failure

Saving receiver authorization does not start playback. A later Start uses the
existing saved authorization; it does not silently pair again or erase credentials.
The last explicit PIN setup result remains in diagnostics, labelled separately from
the current preparation failure. A verification failure asks you to check the code
without treating HTTP200 as a successful cryptographic exchange.

Preparation failures now retain a human-readable step even before room counters
exist. The export adds a bounded details object: actual last observed native or
managed stage, outcome, anonymous member ordinals, selected saved/session auth
counts, optional HTTP/TLV/framing category, and at most eight allowed cause kinds
and allowed error-code categories. Native progress belongs to the current prepare
request and remains available if the host closes or its deadline expires. These
observations identify preparation failure, not successful sound or restoration.
No raw exception text, stack, type name, HRESULT, PIN, credentials, address, header,
packet or audio is included. If the pipe breaks, the last received stage cannot
prove what the process did after that observation.

Preparation control errors also report parsed response protocol, framing and CSeq
presence. RTSP1.0 acknowledges zero-body control messages without Content-Length
under its standard rules; a real body still needs its declared length. Responses
must retain the expected CSeq and verified encryption. A non-success status such
as an unsupported command remains a failure, even if framing is valid. No automatic
retry, alternative authentication or receiver-setting change is attempted.

Buffered audio now requires advertised buffered/PTP support on every receiver.
The app waits for measured per-member foreign-clock or local-sender readiness;
it does not infer support from names or skip the gate for unknown models.
Diagnostics distinguish those roles and anonymous answered-probe freshness.
This source correction does not claim Sony/HomePod listening acceptance.

Source33 HomePod pair checkpoint: a shared advertised group name is shown when
both members agree. Pair membership and both physical sessions remain unchanged.
New per-member packetObservation counters distinguish actual own-clock OS send
submission, raw selected-peer UDP reception, envelope/type filtering and raw
Delay/Pdelay replies from strict readiness samples. These counters do not prove
arrival, lock, sound or L/R. Old exports without packetObservation are unavailable,
not measured zero. HomePod pair playback remains pending a user-owned test.

Source34 accepts valid extended audio-format ordinals above63, preserves explicit
format denials, and retains the last failed Start after Stop. The displayed last
failure is historical: current phase/cleanup/routing values remain authoritative.
A new Start clears prior attempt data; previous receiver telemetry is not borrowed
for a different target. Precise capability schema categories are included in local
manual diagnostics without response contents. HomePod playback remains unverified.

Source35 excludes only the documented receiver-session-active status bit from
preparation snapshot comparisons, including per-adapter aggregation. Genuine
access/capability/identity/endpoint changes remain guarded; raw advertisements
remain intact. Source34's user logs reached qualified clocks on both members and
then stopped at the catalog guard before audio/routing. Exact changed bit and
HomePod sound/LR remain unverified. User owns the next direct-folder launch.

Source36 keeps the preparation guards unchanged and adds decisive anonymous
changed-property observations when they reject Start. Manual diagnostics retain
this bounded table through Stop: aggregate/service scope, member ordinals,
presence/value class and public status masks distinguish field promotion/drop,
real status changes and harmless spelling. No raw identifiers/TXT values are
exported. No additional status bit is ignored. Source35 did not resolve the
actual user rejection; source36 needs a user-owned test to reveal the real delta.

Source37 separates runtime volume/feedback from each room's audio consumer while
keeping one RTSP owner and both-member volume confirmation. Stop closes all owned
sessions/workers/clocks and waits for the original engine to be reaped before a
fresh Start. It does not merely hide cleanup status. Cleanup counts distinguish
receiver acknowledgements from confirmed local closure; missing remote ACK is not
reported as received. Existing conditional Windows mute restoration remains.
User source36 pair sound is confirmed on both speakers; correct L/R and multiroom
acoustic sync remain unverified. Source37 stability requires the user's next test.

Source38 also prevents an already-finished faulted routing monitor from keeping
cleaned resources busy forever. Runtime failure remains distinct from confirmed
cleanup; a fresh Start is available once actual owners and routing are closed.

RoomFlow 1.0.40 disables automatic negotiation investigation files. Normal Start
and Stop do not create files under LocalAppData/RoomFlow/investigation. Manual
Save diagnostics remains available when you choose to export a report.
