# WP-001 pre-native recovery proposal - NOT execution authority
Michael ran the exact pinned R02 command manually. Result: STOP_PREFLIGHT_NO_LAUNCH; Invoked=false; elevated token.
A subsequent command hit the existing control guard at line12. Neither observation is native qualification.
Original control: C:\Users\Admin\Documents\Codex\2026-10-27\roomflow-kodbyggare-2\work\blocked-control-e4db9c2\Deadline\blocked-control-result.json
SHA256=5A19E7A5AFE76C9329B7D57F11498DB9250D847AEEC9BF81509F533145B656E2
Required facts: phase Preflight, no observer exit, OriginalIndex empty, no Deadline outputs/siblings, no invocation/preflight record.
Proposed recovery, only AFTER independent review and a fresh bounded conductor authorization:
1. Preserve the original control byte-for-byte at sibling blocked-control-result.preflight-elevated-20261028.json (CreateNew/no overwrite), verify full hash.
2. Revalidate its exact failure/no-invocation facts and absent runtime outputs, then MOVE the original control to a second unique preserved path if necessary; never delete or alter bytes.
3. Keep exact R02 runner, source, manifest, consumed Cancellation, lock/quarantine and runtime oracle unchanged.
4. Permit ONE explicitly recorded replacement from a directly verified ordinary non-admin terminal; any preflight failure stops again.
5. No automatic elevation/demotion, alternate sandbox executor or permission bypass. Human must open ordinary terminal normally.
6. Before the real runner, a local non-native token gate must refuse elevated launch, preventing another consumed preflight attempt.
This review decides whether recovery can be safe and exact required conditions; it MUST NOT perform it or execute native/token probes.
If unchanged runner/assignment identity would ambiguously reuse consumed native authority, return CHANGES_REQUIRED with a minimal new-attempt binding instead.
No automatic reset is granted by an Invoked=false label alone: inspect exact runner ordering and original control facts.
