# Initialization negatives - version 8 source candidate

Manifest v8 retains the ten root policies unchanged and versions all four initialization
policies because their case/accounting classification contract changes:

| Case policy | Required rejection | Creation attempts |
|---|---|---|
| AttributeFailure.NoReturnedRoot.v2 | Exact unsupported-attribute input below returns FALSE with immediate ERROR_NOT_SUPPORTED (50) or ERROR_INVALID_PARAMETER (87). | 0 |
| InheritanceFailure.NoReturnedRoot.v2 | Managed inherited-handle list differs from the verified parent handle; native0, no claimed OS rejection. | 0 |
| CreateFailure.FailedCreation.v2 | CreateProcess with the observed missing owned working directory returns FALSE; immediate native3/267. | 1 |
| ContainmentFailure.FailedAssociation.v2 | CreateProcess with sentinel JOB_LIST returns FALSE; immediate native6/87. Earlier attribute failure cannot substitute. | 1 |

## Unsupported-attribute input and rejection semantics

The attribute policy is limited to the package-pinned x64 environment
`Microsoft Windows NT 10.0.26200.0`. The recorded `UnsupportedAttributeInput` must show
key `0x7FFFFFFF`, flags0, an initialized attribute list, an eight-byte value equal to the
prepared private Job handle, and null reserved outputs. Actual Job/parent identity and
inheritance guards still precede this call. The native call receives those recorded values;
GetLastError is captured immediately after FALSE, before timestamp/callback operations.

The intended condition is rejection of this deliberately unsupported/invalid key, not a
single universal Windows error number. Microsoft's [UpdateProcThreadAttribute contract](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute)
specifies FALSE and GetLastError on failure but promises no particular error for an unknown
key. [Error definitions](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-)
identify 50 as unsupported request and 87 as invalid parameter. These two named rejection
categories are the bounded engineering policy for this exact input/site/build, not a claim
that either code is guaranteed across Windows versions. Access denied5, sizing probe122,
other nonzero errors, wrong site/key/flags/value/build, missing descriptor, unverified input,
or TRUE remain nonqualifying. The recorded native code is never rewritten. Unexpected
attribute acceptance still stops before CreateProcess. No global unsupported-API allowance
is introduced for other cases.

The original 7f110e3/v7 invocation returned FALSE/native50 and failed its frozen native87
contract. That original result, package and policy remain unchanged and nonqualified. v8
requires new exact-source/package review and a fresh separately assigned actual invocation;
fixtures and reinterpretation of old evidence cannot establish v8 runtime qualification.

## I01: unexpected successful creation

A TRUE return authenticates only the original returned process/thread handle origin. Both
handles are retained before metadata queries. The child remains suspended: no resume,
control exchange, PID lookup, rights expansion or assignment fallback. Existing original-handle
termination, independent identity/Job membership checks, first-stop clock, single-attempt
termination and cleanup-after-publication safeguards are unchanged. Termination BOOL/native
error, signalling, queried exit, Job emptiness, drained work and resource release remain
mandatory. Failure retains quarantine/incomplete evidence. Physical cleanup cannot qualify
an unexpected successful creation or replace a missing intended rejection.

## I02: measured no-root grammar

Require measured baseline0, post-rejection1 and final-empty2: stable successful queries,
cumulative0/active0/listed0/ledger0, no members, native query errors0, complete independent
empty coverage and matching bound standalone receipts. Failed PROCESS_INFORMATION is
unauthenticated and never a lookup target. No returned root does not prove no process ever
existed. Owner/observer exit arrays are empty and marked NotApplicable_NoRecordedIdentity;
both reference sets must be released before final-empty and resource release. No fabricated
RootExited or vacuous nonempty-root proof is allowed.

## I03: independent qualification, accounting and cleanup

`InitializationAssessment` separates `CaseFailure`, `WorkFailure`, `CleanupFailure` and
the recorded aggregate accounting status. Only their combined successful result qualifies
the case. A missing/mismatched fault or native error is a case rejection; it does not invent
an unexpected member or final cleanup failure. Work and final evidence are examined even
when the case fails. Actual snapshot/query/identity/lifetime/coverage failures retain their
status, phase and selected raw native error. A real post-rejection cumulative gap remains
visible alongside an unrelated native fault. A later final query/reference/budget failure
remains independent of the first work failure.

The collector latches actual work and cleanup failures separately and never feeds
`CaseFailure` into accounting status or `FinalAccountingRejection`. Existing first-cause
latches win over later diagnostic assessments. The original native initialization failure
remains on the fault record/owner result unless a real earlier work-accounting failure takes
precedence; that first failure and genuine later cleanup cause remain separately recorded.
Empty cleanup can therefore be complete while the intended case is not qualified.

Original monotonic20s setup/work, one3s first-stop cleanup including drains/references/final
acknowledgement/resources,30s owner/35s observer, capacities and acknowledgement limits remain.
Managed tests use DTOs/fake leases only. Validation with SkipAppSmoke and static packaging
do not establish native, MF, LAN, stereo or audio support. HashMismatch/H01, AclMismatch,
NestingFailure/N01 and all other held policies remain excluded.
