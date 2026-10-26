# RoomFlow – produktionsdokument

Version 1.0, 2026-10-25. Produktägare: användaren. Konduktör: huvudchatten. Implementering och oberoende verifiering utförs av två separata chattar. Dokumentstatus: beslutad kravbas; implementation och hårdvarustöd är ännu inte verifierade.

Kravrevision 1.1: användarens tillägg om live-justerbar individuell delay är bindande och ingår i P05D som egen PR.

Arbetsordningsrevision 1.2, 2026-10-25: användarens direkta korrigering kräver lokal kodning → konduktör → lokal oberoende granskning/rättningsloop → kodbyggarens slutliga handoff efter källgodkännande → konduktörens GitHub-publicering → CI/etappgater → konduktörens merge. Kodbyggaren publicerar inte. Se [ADR 0004](decisions/0004-local-review-before-publication.md). Tekniska produktkrav och hårdvarugater ändras inte.

Discoveryrevision 1.3, 2026-10-25: ingen nätverksskanning när minimerad; högst 60 sekunder per skanningsomgång, ingen automatisk minimering eller återkommande scan. En gemensam diskret knapp stoppar pågående sökning eller startar en ny omgång. Se DISC-03/04 och [ADR 0005](decisions/0005-bounded-discovery-lifetime.md).

Language revision 1.4, 2026-10-25: English replaces Swedish in the product UI, diagnostics, code comments/identifiers and tests. Preserve receiver names exactly. Historical reports remain unchanged. See [ADR 0006](decisions/0006-english-product-language.md).

Historical stop revision 1.5, 2026-10-25: the previous pause-before-P03/nighttime restriction
in [ADR 0007](decisions/0007-pause-before-p03.md) is superseded by continuation revision 1.7 below.

Scope revision 1.6, 2026-10-26: current recipients are the user alone for personal/private
use. Possible future MIT for own code is a preference, not a current license, public-release
or sharing decision. Third-party terms remain. [ADR 0008](decisions/0008-private-openair-mf-engine.md)
records the conditional private OpenAir/MF route and scoped LIC-01 disposition for new
independent review. Reassess actual rights/package obligations before any delivery to others;
do not silently waive them or impose hypothetical external-release gates now. The scope answer
alone does not establish readiness for audible playback.

Continuation revision 1.7, 2026-10-26: the user approved P03 after P02 is complete. Finish exact
local review, subsequent same-SHA coder handoff, conductor publication, current-head CI,
independent final approval and actual P02 merge first. The conductor then transitions to P03
under its contract. The former mandatory pause/nighttime restriction is superseded. Concrete
audible tests still require readiness for that particular test through the conductor. No automatic
connection/reconnection or public release. See [ADR 0009](decisions/0009-continue-p03-after-p02.md).

## 1. Produkt och mål

RoomFlow ska låta användaren skicka allt vanligt uppspelningsljud från Windows 11 x64 till en eller flera AirPlay 2-mottagare på lokalt nätverk. Användaren väljer mottagare med kryssrutor och reglerar volym individuellt och gemensamt. Befintliga HomePod-stereopar ska behålla sin vänster/högerfunktion. Under aktiv överföring ska laptopens egna högtalare vara tysta.

Appen byggs i C#/.NET 10. En befintlig protokollmotor eller ett native hjälpprogram får användas efter teknisk verifiering och licensbeslut. Den distribuerade Windows-appen ska ha medföljande .NET 10-runtime; slutanvändaren ska inte behöva installera SDK eller .NET separat. Första distributionsformat är en portabel win-x64-mapp i ZIP. Om vald ljudroutning kräver en virtuell drivrutin krävs ett separat, tydligt installationssteg; den får inte påstås ingå genom att bara kopiera en DLL.

Varje logisk mottagare, inklusive ett stereopar, får dessutom individuell extra delay 0–1 000 ms i exakt 5 ms steg. Användaren ska kunna kompensera exempelvis Sony-soundbarens interna efterbehandling genom att fördröja de andra mottagarna. Justeringen ska höras live utan paus eller omstart.

## 2. Beslutade användarflöden

1. Användaren startar RoomFlow manuellt. Fönstret visas och nätverket söks i högst 60 sekunder, men ingen högtalare ansluts och ljudroutningen ändras inte. Timeout avslutar upptäckten utan att minimera fönstret; listan behålls och märks som tidigare observationer. Ingen automatisk återkommande sökning sker. En diskret gemensam knapp visar spinner medan sökning pågår och klick stoppar; när stoppad/klar visar samma knapp omstartsikon och klick startar en ny 60s-omgång. Tooltip och tillgängligt knapnamn anger aktuellt engelskt kommando. Inga separata stora stopp-/omstartsknappar för discovery eller framträdande overlay.
2. Tillgängliga mottagare visas med namn, typ, gruppinformation där den faktiskt kan hämtas och aktuell status. Ett HomePod-par exponeras som en logisk stereomottagare när protokollet ger tillräcklig information. Namn från Apple Hem är inte garanterat samma som mDNS-namn.
3. Användaren kryssar i en eller flera mottagare och trycker Start. Vid behov visas parkoppling/PIN. Inga externa mottagare kontaktas för parkoppling enbart därför att de upptäckts.
4. RoomFlow förbereder ljudroutning, bekräftar sessioner och börjar överföra. Lokalt uppspelningsljud ska inte höras samtidigt. Förberedelse får inte förväxlas med aktiv uppspelning.
5. Varje logisk mottagare har en volymkontroll och ett vertikalt delayreglage 0–1000 ms med 5 ms steg, numeriskt värde och tangentbordsstyrning. Gemensam volym påverkar alla aktivt valda mottagare enligt kontraktet nedan. Delay tillämpas live under musik, även när det minskas.
6. Stopp avslutar överföring, återställer routing och lämnar appen öppen. Bortkopplade mottagare återansluts endast efter en ny användaråtgärd.
7. Minimera-knappen gömmer fönstret till systemfältet och stoppar discoveryfrågor, sökloopar och lyssnare. Befintligt ljud och dess nödvändiga RTSP/RTP/PTP/keepalive fortsätter. Open från ikonen visar samma fönster och får starta en ny begränsad skanningsomgång. Snabba växlingar får inte skapa dubbla loopar; pausad discovery får inte ge falskt offline för aktiva ljudmottagare. Systemfältsmenyn innehåller Open, Stop audio och Exit. Ikonen har textbaserad status.
8. Stängningskrysset avslutar appen och dess ägda hjälpprocesser efter ljudstädning. Det är aldrig en genväg till att gömma appen. Ingen autostart, ingen anslutning vid nästa programstart och ingen automatisk återanslutning i v1.

Lokaliseringsspråk för v1: engelska enligt direkt användarbeslut 2026-10-25; tidigare svensk-UI-krav är ersatta. Kodidentifierare, tekniska kontrakt och JSON använder engelska för konsekvens. UI ska vara användbart med tangentbord, skärmläsare och Windows skalning 100–200 procent. Fel visas med konkret orsak och återhämtningsåtgärd.

## 3. Avgränsning

Ingår: stereo systemljud, vanlig LAN-anslutning, flera mottagare, HomePod-stereopar, volym, systemfält, återställning, diagnostik och self-contained distribution. Funktionen ska beskriva eventuell hörbar fördröjning ärligt; v1 lovar inte låg latens för spel, videosynk eller samtal.

Senare versioner: autostart, autoanslutning/återanslutning, egna sparade rumsgrupper, egen musikspelare, val av enskild källapp, ARM64, Windows 10, video/skärmspegling, EQ, molntjänst och fjärrstyrning. Live tillägg/borttagning av mottagare mitt i en session är inte ett fast v1-krav; om motorn inte klarar det används tydligt Apply/Restart-flöde som kräver användaråtgärd.

## 4. Målmiljö och inventering

Utvecklingsdatorn har .NET SDK 10.0.303 och 10.0.402 verifierat 2026-10-25. SDK-baslinjen väljs till 10.0.402 med explicit patch-policy i P01. Endast win-x64 är releaseplattform. Kompilatorer, NuGet-paket och native beroenden ska låsas och redovisas.

Användarens bild från Apple Hem visar:

| Rum | Namn i bilden | Typ/betydelse | Prioritet |
|---|---|---|---|
| Vardagsrum | Högtalare Par | Användaren bekräftar två HomePod, vänster och höger | Primär hårdvarugate |
| Vardagsrum | Apple TV | Användarbeteckning MQD22HY/A | Ytterligare mottagare |
| Martin rum | ATV | Korrigerad användarbeteckning MLNC2SZ/A | Ytterligare mottagare |
| Kök | Högtalare | Belkin Soundform AirPlay 2 Adapter; exakt SKU okänd | Ytterligare mottagare |
| Badrum | Lilla HomePod | Korrigerad användarbeteckning MY5H2DN/A; bilden anger Inget svar | Testas när tillgänglig |
| Sony-kedjan | BRAVIA 5 | 75 tum, 4K Mini-LED, 2025 enligt användaren; exakt tekniskt modell-ID okänt | TV:n är AirPlay-mål |

Användaren har bekräftat signalvägen AirPlay → Sony BRAVIA 5-TV → HTS60.CEL/HT-S60. Soundbaren är nedströms, inte en separat AirPlay-mottagare. Kabelväg och firmware är okända. TV/soundbar-kedjan används som sen akustisk referens i P05D/H04D när tillgänglig; övriga mottagare fördröjs under pågående musik.

P02:s passiva LAN-prov 2026-10-25 såg fyra fysiska identiteter: två `AudioAccessory6,1` med gemensamt `tsid`, en `AppleTV6,2` och en `SOUNDFORM AirPlay2 Adapter`. AirPlay/RAOP-annonserna gav tre logiska poster. Detta verifierar annonser, inte ljud, L/R-transport eller samtliga rum. Se [inventering och öppna kontroller](testing/P02-INVENTORY.md). Tidigare sannolika serienummer utelämnas från repo och export.

Bilden är en inventeringskälla, inte bevis för nätverksåtkomst, firmware eller AirPlay-kompatibilitet. P02 ska läsa nätverksannonser och fastställa verkliga ID:n utan att ändra parkoppling, gruppering eller högtalarnamn. RoomFlow ska inte skapa eller upplösa HomePod-stereopar.

## 5. Systemarkitektur och ansvar

Förstahandsval för GUI är WPF på `net10.0-windows`, med NotifyIcon via Windows Forms och MVVM. Detta ger ett vanligt Windows-fönster och systemfält utan ytterligare GUI-runtime. Logik ska hållas utanför code-behind. GUI-teknik kan endast ändras genom ett dokumenterat ADR-beslut.

| Modul | Ansvar | Får inte äga |
|---|---|---|
| RoomFlow.Core | Mottagaridentitet, gruppmodell, sessionstillstånd, volymsemantik och kontrakt | COM, nätverk eller UI |
| RoomFlow.Application | Orkestrera användarkommandon, routingtransaktion och sessioners livscykel | Protokollspecifik kryptografi |
| RoomFlow.WindowsAudio | WASAPI, format/resampling, enhetsnotifieringar och routing/återställning | AirPlay-kryptering eller GUI |
| RoomFlow.AirPlay | Upptäckt, förmågor, parning och motoradapter | UI eller godtyckliga ljudenhetsändringar |
| RoomFlow.EngineHost | Vid behov native process/DLL och versionssatt IPC | Obegränsad åtkomst till användarens filer |
| RoomFlow.App | Engelska vyer, kommandon, tillgänglighet och systemfält | Direkt nätverks- eller ljudimplementation |
| RoomFlow.Tests | Kravtester, felinjektion, protokollfixtures och livscykel | Att utge mocks för hårdvarubevis |
| tools/diagnostics | Upptäckt, sanerad rapport, hårdvaruprov | Hemligheter eller automatisk högtalaranslutning |

Grundkontrakt dokumenteras i `docs/architecture/INTERFACES.md`. Ett gemensamt fångat ljudflöde med en gemensam tidslinje distribueras till mottagarna. Att starta separata oberoende sändarprocesser utan delad klocka är inte godkänd multiroom.

En separat ReceiverDelay-funktion äger användarens extra offset per logisk mottagare, över gemensam protokolltiming. Motorn ska stödja runtime-ändring av denna offset och rapportera begärd respektive tillämpad delay. UI får inte äga ljudbufferten eller starta om sessioner för att realisera reglaget.

## 6. AirPlay-motor: tidig teknisk gate

AirPlay 2 har inte en fritt publicerad normativ Apple-specifikation. Vi använder offentlig Apple-dokumentation för officiella egenskaper och tydligt markerad reverse-engineerad dokumentation för interoperabilitet. Ett projekt som nämner AirPlay 2 är inte automatiskt bevis för stereopar eller synkroniserad multiroom.

Kandidater granskas innan motorval låses:

- AirplayFox: C#/.NET, MIT enligt repo. Projektet anger prov mot en HomePod mini, inte verifierat HomePod-stereopar eller PTP-multiroom. Kan vara referens för Windowsljud/parning efter kod- och licensgranskning.
- OpenAir: Rust, GPL-3.0 enligt repo, Windowsljud och rapporterad buffered multiroom. Den lästa statusrapporten anger HomePod som ännu otestad. Därför inte antagen lösning för stereoparet.
- airplay2-rs: Rust, GPL-3.0 enligt repo, alpha och instabilt API; uppger PTP/multiroom-prov mot HomePod mini och Samsung-TV. Windows och befintligt stereopar behöver egen verifiering.
- OwnTone: referensimplementation för AirPlay 1/2 multiroom, men inte en direkt Windowsmotor.

P02 levererar en jämförelse med låsta commit-ID:n, licenser, byggbarhet, parkoppling, krypterad audio, PTP/tidslinje, stereoidentifiering och praktiska begränsningar. Beslut sparas som ADR. Välj inte ett GUI före ett fungerande protokollunderlag och kalla sedan protokollet färdigt. Tekniskt oberoende UI/routingarbete får fortsätta med kontraktsadapter, men releasegaten kvarstår.

Motorvalet måste dessutom bedöma live extra delay 0–1000 ms per mottagare. Ett offset-värde som bara läses vid sessionsstart uppfyller inte kravet. Om mottagaren inte kan ändra presentationsankare kontinuerligt behöver sändaren hantera separata mottagarbuffertar och mjuk tidsanpassning.

## 7. Ljud och routning

Vanligt systemljud fångas med WASAPI loopback på en bestämd render endpoint. Format måste hanteras explicit (exempelvis 48 kHz float till av mottagaren accepterad stereoformat), med kontinuerlig resampling och buffring utan oändligt växande köer.

Det är inte tillräckligt att muta den fysiska endpointen och anta att loopback-signalen är opåverkad. P04 ska välja och verifiera en metod som ger både hörbart fjärrljud och tysta lokala högtalare. En virtuell render endpoint kan användas om dess drivrutin/licens/distribution godkänns. Ett påstående om portabel app innebär inte portabel drivrutinsinstallation.

Routningsändring är en transaktion: spara ursprungliga endpoint-ID:n och relevanta roller/volymer, skriv en atomisk återställningsjournal, förbered målet, fånga ljud, och markera aktivt först när hela kedjan fungerar. Vid fel rullas egna ändringar tillbaka. Återställ aldrig över en senare ändring som användaren gjort själv; jämför att aktuell inställning fortfarande ägs av RoomFlows transaktion.

Normalstopp, stängning, Windowsavslut, förlorad sista mottagare och fel i motorn ska återställa lokalt ljud. En krasch kan inte förutsättas köra finally; krav på återhämtning ska uppfyllas med separat övervakare eller beständig journal och synligt reparationsflöde. Återställning vid nästa start får aldrig innebära automatisk återanslutning till AirPlay.

## 8. Volymkontrakt

UI visar 0–100. Varje aktiv logisk mottagare har en individuell nivå. Den gemensamma kontrollen är en gruppfaktor 0–100 och ändrar alla aktiva mottagares effektiva volym samtidigt utan att förstöra deras individuella nivåer: `effective = round(individual * master / 100)`.

Exempel: individuellt 40 och 80, master 50 ger 20 och 40. Master tillbaka till 100 ger 40 och 80. Ett stereopars interna vänster/högerbalans ändras inte. Visa tydligt både reglagets roll och effektiv nivå. Master påverkar inte okryssade mottagare. Verklig ändring bekräftas från motorn eller redovisas som väntande/fel; UI får inte visa bekräftad volym enbart för att reglaget flyttats. Externa volymändringar kräver en dokumenterad mappning och får inte skapa återkopplingsloop.

Första ljudtestet görs på konservativ nivå och med användaren beredd. Appen får inte tvinga alla högtalare till 100 procent vid start. Volymvärden sparas lokalt, men mottagare är inte förvalda eller återanslutna när appen startas.

### 8.1 Live delay och akustisk synk

- Range 0–1000 ms, giltiga värden 0, 5, 10 … 1000. Varje logisk mottagare har ett oberoende värde; ett stereopars båda kanaler får samma extra delay och parbalansen bevaras.
- Delay betyder extra fördröjning utöver gemensam AirPlay-buffring och protokollsynk. Det kan kompensera sena mottagare genom att fördröja andra, men inte ta bort soundbarens interna latens. Sony-modellen behöver inte identifieras för att reglaget ska fungera generellt.
- Ändring uppåt och nedåt ska höras medan uppspelningen fortsätter. Ingen paus, stopp/start, FLUSH, ny anslutning, ny parkoppling eller avsiktlig tyst lucka får användas som implementation.
- Förändrad lagrad ljudmängd kräver en mjuk övergång, exempelvis begränsad tidsanpassning eller motsvarande kontinuerlig metod. Krävs en övergångstid ska begärt och faktiskt tillämpat värde visas separat tills de sammanfaller. Dokumentera och mät hur lång tid stora ändringar tar; lova inte omedelbart hopp till 1000 ms utan signalprov.
- Buffertar ska ha fast gräns som rymmer extra maxdelay plus definierad övergångs-/jittermarginal. Snabba reglageändringar ska sammanslås mot senaste målvärde och inte skapa obundna kommandoköer.
- Minska delay får inte lösas med hörbart avbrott eller genom att godtyckligt kapa ljudblock. Förändringen ska testas för klick, kanalordning, avbrott och synk mot oförändrade mottagare.
- Värdet får sparas per stabil mottagaridentitet lokalt utan att spara aktivt val eller återansluta vid nästa start. Ingen negativ delay och ingen dold gruppändring.

P05D är egen etapp och PR för detta ansvar, med riktiga lyssningsprov under kontinuerlig referensmusik och motorloggar som visar bibehållen session.

## 9. Tillstånd och återhämtning

Appnivå: Idle → Discovering/Ready → Preparing → Streaming → Stopping → Ready, med Recovering/Faulted där orsak kräver det. Mottagarnivå: Discovered, Selected, Pairing, Connecting, Streaming, Disconnected, Unavailable, Failed. Använd entydiga tillstånd, avbrytningsstöd och en serialiserad sessionstransaktion för Start/Stop/Close.

Dubbelklick på Start ska inte skapa parallella sessioner. Stopp under parning eller anslutning ska avbryta allt. Om en mottagare försvinner fortsätter andra aktiva mottagare där säkert möjligt, den förlorade markeras och återansluts inte. Om alla försvinner stoppas routningen. En kraschad hjälpprocess ska inte lämna kvar tysta lokala högtalare utan återhämtningsväg.

## 10. Beständig projektkunskap och arbetssätt

Sanningskällornas ordning är: senaste uttryckliga användarinstruktion, sparad kravbas/ADR, aktuell kod+GitHub-status, verifierad evidens, handoff, chattreferat. Motstridigheter ska framgå och rättas i fil innan arbetet fortsätter på fel grund.

Varje etapp har ett ID, kontrakt, ägare, indata, utdata, verifiering och stoppvillkor. Kodbyggaren arbetar helt lokalt och skriver arbetsnotiser med branch, full SHA, ändringar, kommandon/resultat, faktiskt provad funktion och kvarstående arbete. Konduktören lämnar detta till granskaren, som verifierar exakt lokal commit i separat checkout. Kodbyggaren skriver slutlig publiceringshandoff först när konduktören återgett granskarens faktiska källgodkännande; den refererar rapporten och samma fulla SHA utan kodändring. PR kan därför ännu saknas vid denna handoff.

Samordningsfiler lagras i `C:\Git\RoomFlow-Coordination`: `STATE.json`, `journal.md`, `MERGES.md`, `handoffs/`, `reviews/`, `evidence/`, `messages/`. Båda chattarnas ID:n och roller sparas där. En ny session ska kunna återuppta från dessa filer utan att läsa hela tidigare konversationen. Relevanta avslutade handoff-sammanfattningar tas in i nästa PR under `docs/handoffs/`; hemligheter och råa LAN-data stannar lokalt.

Granskning sker mot en bestämd full lokal head-SHA före GitHub-publicering. Konduktören skickar konkreta fynd tillbaka till kodbyggaren och nya lokala commits till granskaren tills källan godkänts. Kodbyggaren och granskaren lämnar resultat till konduktören samt sparar filer; alla frågor till användaren går enbart via konduktören. Arbetsnotiser sparas under loopen, slutlig publiceringshandoff först efter godkännande. Historiska handoffs/avslag bevaras, men deras äldre kodar-pushroll gäller inte efter revision 1.2.

## 11. PR/CI och merge

Repo: `mrklintan/RoomFlow`, privat initialt eftersom publiceringslicens inte valts. QuickPlay används enbart för att identifiera personligt konto och påverkas inte. Lokal huvudcheckout: `C:\Git\RoomFlow`. Granskningscheckout: `C:\Git\RoomFlow-Review`.

P00 etablerade dokument, kontrakt och styrning med en minimal seed-commit på `main` som historiskt bootstrapundantag. Varje efterföljande etapp får egen lokal branch och, efter källgodkännande samt slutlig handoff, en PR som konduktören skapar. Endast konduktören får pusha, skapa/uppdatera PR och merga. Standard är squash merge med borttagen fjärrbranch efter godkänd merge, om inga beroenden hindrar. Konduktören verifierar merge-SHA och uppdaterar ledgern.

P01 etablerar CI på Windows: SDK-val, restore, Release build, kravtester och self-contained publish. Releaseartefakter innehåller verifierbara checksummor och beroendeförteckning. CI har minsta behörighet; PR-jobb använder inte produktionshemligheter. Lås relevanta paketreferenser och CI-actionversioner. Signering av distributerad binär är en separat tillgänglighetsfråga; osignerat bygge ska tydligt anges och får inte markeras som signerat.

Lokal källgranskning använder `APPROVED_FOR_PUBLICATION`, `CHANGES_REQUIRED` eller `BLOCKED` och full SHA. `APPROVED_FOR_PUBLICATION` gäller källans lokala granskning inför överföring till det privata repot, inte merge, slutlig etappacceptans eller publik release. CI och verkliga hårdvarugater kan då vara uttryckligen väntande; de får inte markeras godkända. Efter detta godkännande skriver kodbyggaren sin slutliga handoff utanför kodbranchen, med referens till granskningsrapporten och exakt samma SHA. Konduktören verifierar båda före push/PR.

CI körs efter denna publicering och är en ytterligare kontroll. Merge kräver slutlig oberoende rapport `APPROVED` för samma aktuella head, gröna relevanta CI-kontroller och uppfyllda etappgater. Om CI eller senare verifiering kräver källändring återgår arbetet till lokal kodning → konduktör → omgranskning → nytt källgodkännande → ny slutlig handoff innan konduktören publicerar den nya headen. Även dokumentation och genererad beroendelåsning omfattas. Slutlig review/handoff får inte själv ändra källcommitten.

Hårdvarutester som tillhör senare etapp kan stå som kommande; hårdvarubevis som hör till aktuell gate får inte ersättas av mocks. Avgränsade delimplementationer får mergas med uttryckligt dokumenterade begränsningar endast när etappkontraktet redan tillåter det, utan att slutproduktens status ändras. Källgodkännande sänker inga stereo-, multiroom-, live-delay-, routing- eller slutacceptanskrav.

## 12. Kvalitet och verifiering

Kravmatris: `docs/contracts/REQUIREMENTS.md`. Etapper: `docs/contracts/STAGES.md`. Hårdvaruprotokoll: `docs/testing/HARDWARE.md`. Varje test har krav-ID och evidensklass: automatiskt, protokoll/integration, maskinellt hårdvaruprov eller användarens lyssningsprov.

Målvärden för release, som ännu inte är uppmätta: hitta annonserande mottagare inom 10 sekunder på normalt lokalt nätverk; normalt Stop/Close inom 5 sekunder; volymrespons normalt inom 1 sekund; inga obundna buffertar; 2 timmar stabilt ljudprov; inga hörbara ekon mellan rum vid lyssningsprov och där mätning kan genomföras högst 20 ms skillnad mellan separata rum. Ett numeriskt synkmål utan mätning markeras inte PASS. Nätverkets och mottagarnas begränsningar ska redovisas.

Slutleverans kräver verkligt vänster/högertest på Högtalare Par, verkligt flerumstest, tyst laptop, återställning efter normalstopp och fel, systemfält/stängning och start på en maskin utan separat .NET-installation. Inga öppna blockerande eller höga fel får finnas. Medel/låga kvarvarande fel dokumenteras med praktisk påverkan.

## 13. Säkerhet och integritet

Allt ljud stannar på lokalt nätverk. Ingen telemetri eller molnuppladdning som standard. Spara inte fångat ljud. Spara parningsnycklar med DPAPI CurrentUser och begränsade filrättigheter. Sanera loggar från PIN, hemligheter och fullständiga identifierare vid export. Supportexport är manuell och visar innehåll innan användaren delar den.

Brandväggsregler ska avgränsas till nödvändiga portar/program och privata nätverksprofiler. Hårdkoda inte mottagarens RTSP-port från ett exempel. Hantera otillförlitliga mDNS/TXT/plist/RTSP-data med storleksgränser, timeouts och validering. Appen körs normalt utan administratör; eventuell drivrutinsinstallation är ett separat privilegierat steg.

## 14. Risker och beslutspunkter

| Risk | Konsekvens | Hantering |
|---|---|---|
| Ingen kandidat klarar befintligt HomePod-stereopar | Kärnkrav blockerat | Tidig P02/P03-gate, bevis före stödutfästelse |
| Separata strömmar driver isär | Falsk multiroom | Gemensam tidslinje, PTP/protokolltiming, långa verkliga tester |
| Mutad endpoint ger även tyst loopback | Inget fjärrljud | Verifierad routing, inte antagande |
| Appkrasch lämnar virtuell defaultenhet | Datorn tyst | Journal, ägarskapskontroll och separat återställningsväg |
| Tredjepartslicens förhindrar planerad paketering | Distribution blockerad | Licensinventering och explicit ADR före inbyggnad |
| Firmware ändrar protokoll | Kompatibilitetsfel | Versionsinventering, sanerade fixtures, fel som inte autoåteransluter |
| Hem-appens namn/grupper saknas i mDNS | Felaktiga UI-grupper | Läs riktiga ID:n och egenskaper; uppfinn inte rumstillhörighet |
| AI tappar kontext | Kravglidning | Diskbaserade kontrakt, full SHA och handoff vid varje övergång |

## 15. Etappöversikt

P00 styrning och produktionsdokument → P01 byggbar grund och CI → P02 upptäckt, kapabiliteter och motorbeslut → P03 verklig stereoöverföring till primärmålet → P04 tyst lokal dator och återställning → P05 multiroom och volym → P05D live delay per mottagare → P06 färdigt UI och systemfält → P07 robusthet/diagnostik → P08 self-contained paket och slutacceptans. Detaljkontrakt avgör exakt vad som kan godkännas och när.

P03 är den första avgörande verkliga hårdvarugaten. Om den väntar på användaren får P04/P06s protokolloberoende delar byggas på egna avgränsade PR:er. P05s faktiska synk och P08 får inte godkännas med saknat P03-bevis. Ingen ska kalla projektet färdigt enbart för att kod kompilerar.

## 16. Källor och verifieringsnivå

Lästa 2026-10-25. Projekten nedan är primärkällor till sina egna påståenden, inte oberoende hårdvarubevis för RoomFlow.

- Apple MFi: https://mfi.apple.com/en/how-it-works
- Microsoft WASAPI loopback: https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording
- .NET self-contained distribution: https://learn.microsoft.com/en-us/dotnet/core/deploying/
- Inofficiellt sändarprotokoll: https://github.com/lmcgartland/airplay2-rs/blob/master/AIRPLAY_2_SPEC.md
- AirPlay 2 Internals: https://emanuelecozzi.net/docs/airplay2
- AirplayFox: https://github.com/priteshkedar789/airplay-fox
- OpenAir: https://github.com/Antoinenz/OpenAir och https://github.com/Antoinenz/OpenAir/blob/main/STATUS.md
- airplay2-rs: https://github.com/lmcgartland/airplay2-rs
- OwnTone: https://github.com/owntone/owntone-server
- Beständig projektkunskap i Codex: https://developers.openai.com/blog/run-long-horizon-tasks-with-codex
