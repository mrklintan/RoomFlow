# RoomFlow offline MF helper

RoomFlow modifications dated 2026-10-29 add three complete codec lifecycles,
validated actual PCM/media types, native sample timing/frame accounting, preserved
drain counts, schema2 measurements and a source-bound held execution contract.
The mf-r02 correction stops after the first measured numerical failure with raw
failed-cycle evidence and independent shutdown error. Inert hooks and a retained
descendant use the same helper bootstrap before COM/MF. No runtime qualification
is inherited from compilation or the earlier packages.
Upstream, research pins, original notices and GPL-3.0-only remain unchanged.

GPL-3.0-only. Approved OpenAir/MF source pins and original hashes are recorded in UPSTREAM-PROVENANCE.json; LICENSE is retained. Original OpenAir copyright notices remain. RoomFlow modifications dated 2026-10-27 add the separate supervised offline entry, binary permit/PCM protocol, OS decoder, measured alignment and bounded result. The MF encoder derives from the pinned research implementation with the separately identified RoomFlow extensions. No FDK or alternate engine is used. No Windows OS DLL is copied. Private use under ADR0008; no external-distribution or runtime qualification is claimed.
