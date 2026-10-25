# ADR 0003 – verklig upptäckt och öppen motorgate

Datum: 2026-10-25. Status: föreslaget P02-beslut för oberoende granskning. Ingen produktionsmotor vald.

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
   med exakt sparad lockfile; ny körning med den nu committade låsningen återstår.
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
metadata/source/checksum review and no line-ending conversion. A new committed-lock native run is
PENDING after this revision's independent approval and subsequent final handoff; only the conductor
updates PR3 and runs CI. The earlier ff52899 approval/handoff do not approve this new source.
Every later source/lock fix repeats the same loop. Read actual buildExitCode, not workflow colour.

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
