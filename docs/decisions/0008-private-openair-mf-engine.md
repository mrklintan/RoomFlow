# ADR 0008 — conditional OpenAir/MF choice for personal private use

Date: 2026-10-26. Decision recorded for independent exact-source review.
This is the actual scoped P02 engine/adapter decision; it is not final stage,
runtime, hardware, publication or merge approval. It supersedes ADR 0003's open
motor-choice disposition for this scope; its discovery decisions remain binding.

## Decision and audience

Choose the pinned **OpenAir/MF buffered route** as the conditional engineering base
for RoomFlow's Windows 11 x64 personal/private development and use by the user
alone. No engine is integrated or executed by this decision. Runtime suitability
must be qualified under separately assigned work before relying on it.

The user explicitly chose personal/private use on 2026-10-26 and wants to evaluate
how well it works before possibly letting others use it. Possible future MIT for
own code, with [QuickPlay](https://github.com/mrklintan/QuickPlay#MIT-1-ov-file) as the
user's reference, is a **preference, not a license selection**. No root license is
changed. OpenAir and its research modifications retain GPL-3.0-only. MIT for own
code would not itself make a covered combined delivery MIT. Resolve the actual
boundary, recipient/source rights and package before any later delivery to others;
do not switch engines or introduce an external-release gate into today's scope by
assumption. No public repository/app, external recipient, purchase or contact is
authorized. Private use is not a readiness instruction for playback.

## Locked inputs and actual evidence

| Input / evidence | Exact identity and bounded conclusion |
|---|---|
| OpenAir upstream | `f874469faf8228f4620abc3cfd3fecc19907bb0a`, GPL-3.0-only. |
| MF research source | `9446d2ce42680a39443c3876a56e3869f82e7019`, represented by the reviewed standalone [patch/manifest](../../tools/engine-evaluation/mf-c01/research-manifest.json); GPL notices retained. |
| MF patch SHA256 | `8AE978875BFBEE282145460142A2DBCD0DAB59ED2E1B322E5D691A9ACB86B661`. |
| Derived lock SHA256 | `2B0F1CC3CEDD72B1587BAC790F50BFC7BEAAAFDC5AE6EA663F2591E3C6E5CDC5`; one workspace edge to already locked windows 0.54.0; all 286 package versions/sources/checksums unchanged. |
| Derived provenance SHA256 | `444EB41325E4B5FBAFA759B00C20B6EE3E2CF92E7F3E5C240BE94A5C90093C8D`. |
| Windows binding source | windows 0.54.0, MIT OR Apache-2.0; archive `9252E5725DBED82865AF151DF558E754E4A3C2C30818359EB17465F1346A1B49`. This is not the OS encoder's license. |
| Actual MF-C01 build | [run 40243688946](https://github.com/mrklintan/RoomFlow/actions/runs/40243688946), RoomFlow `1da9ccd09acc9eb1eded2b7350b85f4c74097669`: MF/AAC/ALAC metadata/build 0/0, unchanged lock, no candidate execution. MF retains buffered source and MF features without reachable/compiled FDK in examined graph/tree/inventory; AAC is the FDK-positive control. Inactive entry/LTO means no working sender or full linked SBOM is established. |
| Stereo reference only | `lo-tech-systems/owntone-mini` `e9b058448b7d921ed048790b45614685fd13802b`; per-member source paths and first-person corroboration support the conditional contract below. Not a dependency, code transplant, Windows build or proof for the user's pair. |

The source/evidence head above precedes this document revision. It is not CI or
approval for a later head. Locks, notices, research sources and workflows are not
changed by this ADR. Historical controls remain controls; never package the
FDK-positive executable as the selected MF route.

Independent coordination reports, kept outside the source branch:

| Report ID / verdict | SHA256 |
|---|---|
| `P02-20261025T232906Z-1da9ccd-mf-ci-addendum.md`, PASS bounded actual compilation | `EEC9E7F673E740A48078C7450821C3E08B009A242CDC57AFE7F7327F2FD01CDF` |
| `P02-20261025T234620Z-1da9ccd-lic01-review.md`, ACCEPTED_AS_DECISION_UNDERLAY | `CBB164539774602C93D8D5009D49AA07E6CFEBCD4FF303D7CB74C8E1C0C5FD7C` |
| `P02-20261026T000550Z-1da9ccd-motor-feasibility-review.md`, ACCEPTED_AS_CONDITIONAL_RESEARCH_PLAN | `C177A5FFFE37CF6654F01072BEC9016A9CF40447A71CEAC0A63621063C5EC0FC` |
| `P02-20261026T002839Z-1da9ccd-B-STEREO-review.md`, ACCEPTED_AS_CONDITIONAL_TRANSPORT_CONTRACT; CLOSED_FOR_P02_PLANNING_ONLY | `332FA30A98217D992071D7051F7CFE113746159AAAC23AFFBD71A47530586968` |

Their precise conditions are adopted here. They do not approve this new source
revision or grant a final P02 verdict.

## LIC-01: explicit disposition for the present scope

For this decision, LIC-01's incorporation/use assessment concerns the user's own
private build/use; there is **no delivery to an independent recipient**. Preserve
pinned dependencies, original GPL/copyright and dated modification notices.
GPLv3 section 2 permits private non-conveyed modifications/use; it does not require
publishing private modifications. That is the basis for this private OpenAir fork
route, not a claim that all programs in a private repository are automatically one
license or that private visibility alone determines conveying/provider conditions.
The existing private repository/CI workflow is not an external app release.

Use the installed Windows MF component under the governing Windows terms; copy no
OS encoder DLL. The accepted review establishes no RoomFlow-specific fee, mandatory
rights-holder contact, purchase or lawyer engagement for the present use. No
application-specific statement found in public API documentation is itself proof
that an extra license is owed, or a blanket patent clearance. Private use cannot
create missing third-party rights. Reassess if a concrete new use/rights fact makes
it material; hypothetical external distribution is not today's P02 blocker.

Artifact-specific .NET 10.0.13 evidence in the accepted LIC01 review takes precedence
over a generic product-license-page inference: local `Microsoft.NETCore.App.Runtime.win-x64`
archive `C66885D464697BE75676B4D1FBCA38B8806F3AF01D65D27205B3F06ADD094444`
and `Microsoft.WindowsDesktop.App.Runtime.win-x64` archive
`AF044758D6BC23ECA96B60C9CE13B38F211C3E736EEF9458DE3CADBBD3E20FF2`
carry MIT license metadata/text; core third-party notices are present. This is not
signature validation or an audit of every eventual apphost/shipped native file.
Keep the exact accompanying licenses/notices. VC-runtime and full package contents
remain version/delivery-specific review work when actually packaged; no runtime
installer or redistribution is performed here.

This **reconciles**, rather than deletes, LIC-01's distribution wording: its current
motor-choice disposition is explicitly limited to personal/private use and is
submitted for independent acceptance with this ADR. External distribution rights
are not claimed verified. If anyone else is later to receive source/object code or
a package, first reassess the actual combined/helper boundary, GPL recipient and
corresponding-source obligations, any chosen own-code license, native/runtime
notices/permissions and material patent/OS terms. No future MIT promise, automatic
relicensing or user consent can override upstream rights. P08's actual package
audit and all current notice/pin duties remain. No FDK/OS-DLL shipping or root
license change is assumed.

## Direct-pair transport: all five accepted conditions

Choose **two separately authenticated physical-member sessions behind one existing
logical direct HomePod pair**, carrying identical complete stereo access units and
output positions on one physical presentation line. Each session owns its cipher/
nonce state; wire bytes need not match. Existing Home assignments govern L/R.
Neither names, order, igl/gid heuristics nor an application “leader” define channels.
Apple-TV proxy topology and leader-only delivery are not inferred from this choice.

1. **Pair transaction/barrier.** Resolve both stable members; prepare/authenticate
   both before pair-level success. Initial delivery needs a bounded pair barrier.
   The reference's any-success return and eventual release of one ready member
   are not RoomFlow stereo acceptance. Partial failure cleans up or reports an
   unavailable/degraded pair, never a silently successful standalone member. This
   is state/rollback policy, not physically atomic network delivery.
2. **Complete peers.** Build/register both member sessions before constructing
   peer lists, or update both complete lists before pair Start. Use bounded lists
   and one PTP/session owner. OpenAir's current self/local-only set_peers needs a
   sibling mapping. Do not copy reference visibility/gid-suffix heuristics into
   RoomFlow's reviewed identity/conflict model or treat phase comments as measurements.
3. **Exact common format/pipeline.** Qualify the same exact profile for both members
   before one logical audio pipeline. Current OpenAir/MF is 44.1 kHz AAC, type 103,
   bit 22 `audioFormat=0x400000`, 1024 frames, selector `0x16000000`; F24 is not format-id 24.
   The reference's 48 kHz format 23/per-device fallback can create different pipelines;
   that is not this pair contract. Unsupported common format must fail explicitly
   or use separately reviewed real adaptation, never relabeled bytes/silent fallback.
4. **Anchors/wire validation.** Define supported timing/connection fields, plist
   fraction/timeline widths, response validation and initial barrier. Reference
   signed 64-bit paths and RTSP-plus-in-band checks are qualification evidence, not
   proof that every field is mandatory or OpenAir is broken. Its default-zero
   status does not prove strict malformed-body handling. No blind dictionary patch
   or success claim from RTSP 200 alone is justified.
5. **Security/controls.** Common controller identity, distinct member peer records
   and session-key ownership, DPAPI, explicit cancel/errors, no plaintext/auth
   fallback and no automatic reconnect. The upstream plaintext environment bypass
   and non-fatal auth investigation paths must not be silent RoomFlow behavior.
   One logical delay/volume/stop trajectory governs both members; peer-timeline
   translation preserves one physical presentation line, not independent L/R offsets.

This closes only the missing planning-level mapping. Actual topology, identities,
common format/framing, authentication, peer/clock interoperability, stored-role L/R
and safe cleanup remain unverified on the user's pair.

## Minimum adapter and delay commitment

Adopt the accepted [adapter contract](../development/P02-ENGINE-ADAPTER-PLAN.md):
versioned bounded user-scoped IPC, one capture owner/common frame timeline,
explicit format/position/discontinuity metadata, stable logical/member identity,
DPAPI CurrentUser credential persistence, serialized cancellable lifecycle and
bounded control actors outside common audio pacing. No arbitrary file/tone v1
source, auto-connect/reconnect or automatic capture/routing handoff. Discovery
cancellation remains independent of audio RTSP/RTP/PTP/keepalive. Capability flags
remain false until the relevant runtime evidence exists.

Before ANY native activation, separately accept an owned disposable-helper/parent
hard-deadline design and the particular runtime assignment. Cooperative timeout
cannot interrupt a synchronous native call. Stop/failure attempts every receiver's
cleanup and joins/terminates owned workers with bounded reporting; a killed helper
does not prove remote teardown or isolate one room unless the layout actually does.
MF framing/ASC, priming/padding, audible sample/channel mapping, backpressure and
stop bounds must be qualified before treating the compiled backend as a working codec.

Accept the **substantial per-logical-output delay fork at planning depth**, not the
unchanged SetOffset setter/thin wrapper as DELAY-02/03 compliance. The credible
model keeps a common output clock while a bounded history supplies a continuous
per-logical read trajectory `q_i(m)=q0+m-d_i(m)` and persistent encoding. Both pair
members use that same trajectory. Do not add user delay in both content mapping
and anchor. Targets stay 0–1000 ms/exact 5 ms; at 44.1 kHz, 5 ms is 220.5 samples, requiring
fractional positioning rather than packet quantization. Use one latest target/
version per stable logical ID and honest requested/rendered/queued/scheduled versus
heard status; encoder counts/setter acknowledgement are not measured applied delay.

Algorithm/license, acceleration, numerical history/queue/resource budgets and
transition speed/music quality must be chosen/qualified before reliance. Rate-limit
illustrations are not accepted settling-time or quality compromises. No FLUSH,
pause, new session, restart or intentional gap is allowed for delay adjustments.
Full multiroom/volume and continuous 0–1000–0 ms/rapid-retarget/drift/load/acoustic
acceptance remain P05/P05D/P07; no DSP implementation is added to P02.

## Inventory, stage gates and consequence

Retain [H01's partial historical inventory](../testing/P02-INVENTORY.md): real
stable/group advertisements and logical projection do not prove current endpoints,
firmware, channel roles or stereo sound. No new scan or device confirmation is
claimed. Discovery implementation/tests are unchanged from the reviewed evidence
head; new source identity is bound by this revision's external work note.

| Item | Disposition in this decision |
|---|---|
| Actual Windows MF compile/graph/controls | Accepted bounded evidence for 1da9ccd, not runtime or CI for a later head. |
| LIC-01 motor-choice scope | Explicit private-use disposition above, for independent exact-source acceptance; no external distribution clearance or new purchase requirement. |
| B-STEREO | Accepted conditional transport contract; closed for P02 planning only with all five conditions retained. Actual L/R remains P03. |
| B-DELAY | P02 planning analysis sufficient; actual substantial fork and later continuity/quality gates retained. |
| B-ADAPTER | Accepted minimum planning contract; implementation is not another P02 prerequisite. Helper layout accepted separately before activation. |
| B-CODEC | Activation/decoding not an automatic P02 prerequisite; runtime viability remains mandatory before use under a separate assignment. |
| Final P02 | Requires independent review of this actual decision/source, subsequent same-SHA coder handoff, conductor publication, relevant current-head CI and final stage assessment before merge. Not self-approved here. |
| P03 and later | P03 continuation authorized after complete, actually merged P02 and conductor stage transition under ADR0009. Concrete audible tests need test-specific readiness. Fresh appropriate local targets, actual encrypted pairing/DPAPI/system-audio L/R, 10 minutes and repeated Start/Stop/cleanup; routing/multiroom/delay/tray/package gates stay in their assigned stages. |

This choice is an evidence-backed conditional development route for the stated
private scope, not a claim of a working production sender. If later qualification
fails, report the concrete issue and revise the route through the conductor;
do not relax the stereo, delay, security or lifecycle requirements.

The new direct user decision in [ADR 0009](0009-continue-p03-after-p02.md) authorizes
P03 continuation after independently final-approved, current-head-gated and actually
merged P02, at the conductor’s stage transition. It supersedes the former mandatory
pause/nighttime restriction. Concrete audible tests still need readiness for that
particular test through the conductor; native/helper qualification and actual P03
acceptance stay mandatory before use. This documentation revision activates nothing.
Future source/ADR/lock/CI corrections repeat the ordinary local review → subsequent
coder handoff → conductor publication loop. No new final publication handoff exists
for this revision before actual source approval.
