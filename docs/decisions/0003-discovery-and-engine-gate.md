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
   återanslutning. HomePod är otestad enligt dess STATUS. Dess Windowsbyggbarhet är ännu inte prövad här.
3. airplay2-rs har användbara gruppfält och PTP-gruppkod, men ett ovillkorligt Unix-socket-API i
   ljudmodulen och ingen här verifierad användardelay. Kommentarer om HomePod/PTP är motstridiga;
   inga sådana påståenden uppgraderas till fungerande RoomFlow-stöd.
4. OwnTone är en Unixreferens och dess aktiva offsetsession ändras inte av den granskade settern.

Fulla källcommit-ID:n, licensfakta, autentisering/kryptering/timing och kodreferenser finns i
[motormatrisen](../development/P02-ENGINE-MATRIX.md). Ingen tredjepartsmotor eller källkod har lagts in
i produktappen. Licensfakta är identifierade; införande och distributionsvillkor, transitiva notices och
FDK-AAC måste granskas före paketbeslut. Hjälpprocess är inte i sig ett licensundantag.

Det avgränsade Windows-CI-experimentet har förberetts med Rust 1.99.1, källcommit-pinning och
`cargo build --locked`. OpenAir saknar upstream lockfile och behöver en tydligt märkt bootstrapkörning,
vars lockfile sedan ska sparas och användas vid slutlig körning. CI väntar på lokal oberoende
källapproval, kodbyggarens efterföljande slutliga handoff och konduktörens publicering enligt ADR 0004.
Tidigare pushavslag och den äldre kodbyggar-pushrollen är historik; kodbyggaren publicerar inte.
En genererad lockfile kräver ny lokal commit, review och slutlig handoff före konduktörens uppdatering.
Ingen körning eller kandidatframgång påstås. Resultatfilens
buildExitCode, inte experimentjobbets gröna status, avgör om motorn byggde.

Före P03 behövs verifierat Windowsbygge, godtagbar licens-/adapterplan, vald stereotransport och färsk
lokal målidentifiering. P05D kräver signal- och lyssningsprov 0→1000→0, bibehållna sessioner/kanaler,
begränsade buffertar, senaste-mål-hantering och uppmätt övergång. Bygge och lyckad setter ersätter inga
av dessa gater. Discovery och protokolloberoende kontrakt kan granskas separat inom P02-kontraktet.
