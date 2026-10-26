# ADR 0003 – verklig upptäckt och öppen motorgate

Date: 2026-10-25; scoped motor disposition superseded on 2026-10-26 by
[ADR 0008](0008-private-openair-mf-engine.md), pending review of that decision revision.
Discovery decisions remain binding. The motor investigation/earlier open-gate text
below is historical source evidence, not today's private-use selection or a runtime claim.

RoomFlow implementerar DNS-SD/mDNS direkt i den egna .NET-adaptern. Detta tillför inga NuGet- eller
native beroenden. UDP 5353 används enbart för frågor och svar på lokala multicastgrupper; inga RTSP-,
parnings-, volym-, ljud- eller routningsanrop görs. Normal appstart får söka enligt produktflödet.
Protokollunderlag: [RFC 6762](https://www.rfc-editor.org/rfc/rfc6762),
[RFC 6763](https://www.rfc-editor.org/rfc/rfc6763) och
[.NET ReceiveMessageFromAsync](https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets.socket.receivemessagefromasync?view=net-10.0).

Fysisk identitet följer annonserat MAC-format deviceid, alternativt giltigt RAOP-prefix. Namn och IP-adress
är aldrig stabil nyckel. Om inget sådant ID finns visas en uttryckligt tillfällig observation; beständiga
inställningar får inte bindas till den. AirPlay/RAOP dedupliceras över adaptrar endast med samma ID.
Konflikter bevaras och redovisas. Ursprungliga fulla gid/pgid/tsid och övriga gruppfält lagras lokalt utan
att korta sammansatta ID:n. Ett giltigt, icke-noll tsid hos stabilt identifierade AudioAccessory-enheter
ger en logisk grupp: två medlemmar = annonserat par, en = ofullständig, fler = konflikt.
Inget av detta sätter StereoConfirmed=true eller avgör transportledare/L/R-kanal från namnet.
Det egna LAN-provet gav två sådana medlemmar; [H01-underlaget](../testing/P02-INVENTORY.md) skiljer
denna observation från återstående fysisk bekräftelse och P03-ljudprov.

Parsern begränsar datagram, poster, namn, TXT, kompressionshopp och cache. Cachen är adapterbunden,
hanterar TTL, goodbye och cache-flush med en sekunds respit. Förlorade adaptrar tas bort vid nästa
sökcykel. Endast kompletta PTR/SRV/TXT/adresskedjor visas; frånvaro betyder inte bevisat avstängd enhet.
Detaljer och begränsningar finns i [utvecklarguiden](../development/P02-DISCOVERY.md).

Motorbeslutet är **öppet med konkreta blockerare**, inte ett antagande om OpenAir:

1. AirplayFox har byggts på Windows, men dess latency-setter återansluter och den granskade appvägen
   belägger varken HomePod-stereotransport eller gemensam multiroomtidslinje.
2. OpenAir har runtime SetOffset/SETRATEANCHORTIME, men ingen belagd kontinuerlig minskning, ingen
   requested/applied/transition och en obunden kommandobrevlåda. Livekällor aktiverar automatisk
   återanslutning. HomePod är otestad enligt dess STATUS. Windows CI bootstrap-build PASS (0),
   med exakt sparad lockfile; committed-lock rerun 40229298843 also passed (0), unchanged pinned lock.
3. airplay2-rs har användbara gruppfält och PTP-gruppkod, men ett ovillkorligt Unix-socket-API i
   ljudmodulen och ingen här verifierad användardelay. Kommentarer om HomePod/PTP är motstridiga;
   inga sådana påståenden uppgraderas till fungerande RoomFlow-stöd. Windows CI gav buildExitCode=101,
   tio Unix socket API/type-fel i airplay-audio/src/rtp.rs; metadata lyckades (0).
4. OwnTone är en Unixreferens och dess aktiva offsetsession ändras inte av den granskade settern.

Fulla källcommit-ID:n, licensfakta, autentisering/kryptering/timing och kodreferenser finns i
[motormatrisen](../development/P02-ENGINE-MATRIX.md). Ingen tredjepartsmotor eller källkod har lagts in
i produktappen. Licensfakta är identifierade; införande och distributionsvillkor, transitiva notices och
FDK-AAC måste granskas före paketbeslut. Hjälpprocess är inte i sig ett licensundantag.

Actual native experiment [40226348957](https://github.com/mrklintan/RoomFlow/actions/runs/40226348957)
ran on published RoomFlow ff52899f4a796b734d9e5d60f6fe2e4f538eaf1d, Rust 1.99.1,
`cargo build --locked --release --target x86_64-pc-windows-msvc`: OpenAir metadata/build=0/0;
airplay2-rs=0/101. No candidate program was executed. The exact generated OpenAir lock is now
saved under tools/engine-evaluation/OpenAir.Cargo.lock (SHA256
7566E5501E5BF24E892CA6A1F00F198A5DE3ED5AE2BC8B5FB4783BD5D75D4F86), with artifact provenance,
metadata/source/checksum review and no line-ending conversion. The subsequent
[committed-lock run 40229298843](https://github.com/mrklintan/RoomFlow/actions/runs/40229298843)
used RoomFlow `460309fed875b3370efa53111cf7ab3874a193de`: OpenAir metadata/build=0/0,
lockOrigin=RoomFlow pinned, lockUnchangedAfterBuild=true, provenance SHA256
6C2B6D691B99F9DC9C2460D078D3B6C4F07D3F6D96343E0CD85D29F68759FA23. airplay2-rs again
recorded 0/101 with unchanged upstream lock. Neither candidate program was executed.
The [audit receipt](../development/P02-ENGINE-LOCKED-RUN.json) binds original file hashes to those
results. This closes the compilation-with-committed-lock evidence gap for that OpenAir source/configuration;
it does not close license, adapter or hardware gates. No production engine is selected.
Windows CI40229304408/40229298783 succeeded for 460309f; new source/documentation commits still require
new independent local review, subsequent coder final handoff and current-head CI before merge.
Only the conductor publishes. Read actual buildExitCode, not workflow colour.

OpenAir is the first investigation candidate due to this Windows compilation result. It is not a
production choice: [native license findings](../development/P02-ENGINE-LICENSE-REVIEW.md) include
the separately licensed FDK codec embedded in MIT-labelled bindings; GPL compatibility, notices,
source delivery and patent permissions require a concrete resolution before incorporation or
distribution. [The bounded adapter plan](../development/P02-ENGINE-ADAPTER-PLAN.md) identifies
stereo transport, DPAPI credential replacement, system-loopback/PCM ownership, no-reconnect policy,
bounded IPC and continuous delay-decrease work. No full engine implementation enters P02.

Före P03 behövs verifierat Windowsbygge, godtagbar licens-/adapterplan, vald stereotransport och färsk
lokal målidentifiering. P05D kräver signal- och lyssningsprov 0→1000→0, bibehållna sessioner/kanaler,
begränsade buffertar, senaste-mål-hantering och uppmätt övergång. Bygge och lyckad setter ersätter inga
av dessa gater. Discovery och protokolloberoende kontrakt kan granskas separat inom P02-kontraktet.

## Codec/license investigation disposition

The pinned OpenAir CLI/client/codec manifests have no codec features; FDK and its native sys crate
are non-optional normal dependencies. Selecting realtime ALAC does not remove them at build time.
The shared buffered multiroom/offset path creates the FDK AAC encoder. The existing PCM SETUP enum
is not a wired client sender. Thus a supported flag/feature change cannot supply an FDK-free engine.
The [license investigation](../development/P02-ENGINE-LICENSE-REVIEW.md#mandatory-fdk-and-existing-codec-paths)
defines a bounded compile-only isolation probe, a separate protocol gap for ALAC/PCM, and the
alternative of reviewing a replacement buffered AAC encoder. Original isolation controls now have
bounded historical compile acceptance. The separate [MF-C01 prototype](../../tools/engine-evaluation/mf-c01/README.md)
retains buffered source for new type checking; its actual build is pending and no production engine is selected.

LIC-01 remains BLOCKED for incorporation/distribution: GPL-3.0-only/helper distribution terms,
embedded FDK conditions and patent permissions, actual native notices and linked-output inventory
need a documented resolution. User decisions, if needed, concern distribution terms/cost and the
choice of a concrete follow-up scope, routed through the conductor. User consent alone cannot grant
third-party rights. No user requirement is waived. P02 motor acceptance and P03 entry remain open;
the independent reviewer/conductor must explicitly assess these gates rather than treating a green
build or a documented blocker as final stage acceptance. Current stage progression follows
[ADR 0009](0009-continue-p03-after-p02.md): finish all P02 gates and actual merge before the
conductor transitions to P03. The former pause/nighttime boundary is superseded; concrete
audible tests still require readiness for that particular test through the conductor.
