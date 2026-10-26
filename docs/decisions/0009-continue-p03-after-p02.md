# ADR 0009 — continue P03 after completed P02

Date: 2026-10-26. Status: binding direct user continuation decision relayed by conductor.
Supersedes the mandatory pause-before-P03 and nighttime restrictions in
[ADR 0007](0007-pause-before-p03.md). That decision remains historical evidence.

The direct user decision is: “Det är ny dag. approved för att köra vidare på p03 när p02 är klar”.
Its coordination record is
`C:\Git\RoomFlow-Coordination\messages\20261026-user-resume-P03-after-P02.md`.

Complete all ordinary P02 gates first: exact local source review and corrections, the coder’s
subsequent final handoff for the approved full SHA, conductor publication, relevant current-head
CI, independent final stage approval and actual P02 merge. A local ADR, source approval or old
CI result alone does not complete P02. The conductor then makes the stage transition and assigns
P03 work under its existing contract. No new general readiness question or overnight pause is
required before that transition; coder/reviewer do not start another stage independently.

Concrete audible playback still requires explicit readiness for that particular test through
the conductor. This is distinct from permission to continue the stage. Native/helper activation
requires its accepted ownership/parent-hard-deadline design and specific qualification assignment
before use. Pairing, security, stereo, system-audio, cleanup and later stage acceptance requirements
remain. No automatic connection/reconnection or public release is authorized.

Current use remains personal/private by the user alone. Possible future MIT for own code is not
a present license choice, external delivery decision or relicensing of third-party code; see
[ADR 0008](0008-private-openair-mf-engine.md). Do not add hypothetical public-release gates to
private P02 or waive actual third-party obligations.

Coder/reviewer remain local-only; the conductor alone publishes and merges after the gates.
All user questions go through the conductor. Historical reviews, handoffs and decisions remain
unchanged evidence. This documentation revision performs no P03 implementation, native activation,
LAN scan, pairing, capture or audible test and does not itself declare P02 accepted.
