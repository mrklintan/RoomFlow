# Etapper och leveranskontrakt

Language decision, 2026-10-25: the user requires English for all product UI, status/errors, tooltips/accessibility names, diagnostics, code identifiers/comments and tests. This supersedes earlier Swedish UI requirements. Preserve receiver names supplied by the user or network exactly. Historical review/handoff quotations remain unchanged; user coordination may remain Swedish. See [ADR 0006](../decisions/0006-english-product-language.md).

Varje etapp får egen PR. Konduktören tilldelar etapp, bas-SHA och scope skriftligt. Ingen roll får själv utöka ett kontrakt för att kunna sätta godkänt. Stödutfästelser får endast följa verifierad evidens.

Bindande arbetsordning enligt [ADR 0004](../decisions/0004-local-review-before-publication.md): kodbyggaren implementerar/testar/committar lokalt och lämnar arbetsnotis till konduktören. Konduktören skickar till oberoende lokal granskning och förmedlar rättningar tills exakt källa är godkänd. Först därefter skriver kodbyggaren slutlig publiceringshandoff för samma fulla SHA; sedan publicerar konduktören kod och PR till GitHub. Kodbyggaren pushar inte och hanterar inga PR:er. Alla användarfrågor går via konduktören. CI och slutliga etappgater verifieras efter publicering före merge. Varje källändring efter granskning kräver samma lokala loop och ny slutlig handoff före uppdaterad publicering.

Latest continuation decision, 2026-10-26: the user approved P03 after completed P02. Finish
exact local source review, subsequent same-SHA coder handoff, conductor publication, current-head
CI, independent final approval and actual P02 merge first. The conductor then transitions to P03
under its contract. The earlier mandatory pause-before-P03/nighttime restriction is superseded;
P02/LIC-01 gates remain. Concrete audible tests still need readiness for that particular test
through the conductor. No automatic connection/reconnection or public release. See
[ADR 0009](../decisions/0009-continue-p03-after-p02.md).

## P00 – produktionskontrakt och samordning

- Ägare: konduktör för dokument, oberoende granskare för prövning.
- Leverans: PRODUCTION, kravregister, etapper, arkitekturkontrakt, ADR, handoff/reviewmallar, hårdvaruprotokoll, AGENTS och lokal STATE/journal.
- Acceptans: senaste användarsvar finns korrekt återgivna; alla krav har verifiering/gate; ingen förväxling mellan krysset och minimera; inga antaganden om fungerande HomePod-stereo. Två rollchattar har sparade ID:n. Repo och arbetsmappar avgränsade.
- Kontroll: dokumentlänkar, kravspårbarhet, rolloberoende, faktisk GitHub-PR-head och praktiskt läsbar återstartsinstruktion.
- Utanför: ingen kodfunktion påstås genomförd. Ingen CI krävs ännu; dokumentgranskningen är P00-kontrollen.

## P01 – byggbar .NET-grund, gränssnitt och CI

- Indata: godkänd P00-kravbas (kod får förberedas på P00-head under granskning, men PR ska baseras på mergad main).
- Ägare: kodbyggare.
- Leverans: .NET 10 solution, Core/Application/WPF App, nödvändiga adapterskelett med uttryckligen ej implementerad funktion, tester och Windows-CI. Minimal engelsk app öppnas utan automatisk anslutning eller routing. Ingen fejkspeakerlista i normal körning.
- Kontrakt: PLAT-01, DIST-01 (publish), LIFE-03, LIFE-04 (grund), MEM-01, GOV-01.
- Acceptans: Release build och relevanta tester gröna, self-contained win-x64-publish genererat och runtimefiler verifierade. Testa volymmatematik och sessionens serialisering/avbrytning med uttryckliga testdubblar. `global.json` anger 10.0.402 med dokumenterad patch-rollforward. CI använder rätt .NET 10 feature-band/SDK för låsningen.
- Evidens: exakt SDK, restore/build/test/publish-kommandon och exitkoder samt filmanifest lokalt; CI-länk/resultat tillkommer efter konduktörens publicering och krävs före merge. Inga hemligheter. Distribution på ren maskin kvarstår till P08.
- Tillägg för DELAY-01: förbered validerad 0–1000 ms/5ms-modell och motor-/applikationsgränssnitt för liveändring. Testa gränser/kvantum; verklig audiotillämpning tillhör P05D och får inte påstås klar i P01.
- Stopp: ej byggbar grund eller otydliga ägargränser. Ingen verklig AirPlay eller tyst laptop får påstås.

## P02 – upptäckt, verklig inventering och motorbeslut

- Leverans: passiv mDNS/DNS-SD-upptäckt, parsade kapabiliteter, dubblett-/stereogruppsmodell, diagnostikkommando, licens- och motorjämförelse samt ADR med låsta källcommit-ID:n.
- Kontrakt: DISC-01/02, DISC-03/04 (testbar grund), GROUP-01 (inventering), LIC-01 (motorval).
- Upptäcktsgrund: fristående avbrytbar controller med TimeProvider och max 60 s per omgång; ingen automatisk återstart/minimering. Manuell stopp/omstart och paus/återöppning serialiseras, lyssnare städas, tidigare observationer skiljs från ljudmottagares tillstånd. Förbered en diskret gemensam spinner/omstartsknapp med engelska kommandon; verkliga trayhändelser prövas i P06. Detta får inte ändra ljudsession/RTSP/RTP/PTP/keepalive.
- Acceptans: riktiga annonser från användarens LAN jämförs med inventeringen. Tyst/felande mottagare visas korrekt och namnen från bilden hårdkodas inte. Inga parkopplingar enbart genom upptäckt. Identitet baseras på annonserade stabila ID:n, inte UI-namn.
- Motorval ska belägga Windowsbyggbarhet, licens/distribution, autentisering, stereo-/gruppinformation och timing. Om stereo inte kan identifieras sparas konkret blockerare; uppfinn inte ett par från två liknande namn.
- Bedöm även per-mottagare extra delay LIVE inklusive minskning utan sessionomstart. Startargument för statisk offset räcker inte; dokumentera nödvändigt adapter-/motorarbete och möjliga övergångsbegränsningar.
- Kodmässig upptäckt kan levereras om lokalt nätverk inte är tillgängligt, men LAN-/stereodelen förblir explicit öppen och kan inte ge påstående om verifierat stöd. P03 kan inte passera utan riktiga mål-ID:n.

Current P02 decision, 2026-10-26: [ADR 0008](../decisions/0008-private-openair-mf-engine.md)
selects the pinned OpenAir/MF route conditionally for the user's personal/private scope,
pending exact-source review. All five accepted direct-pair conditions accompany the choice.
LIC-01 is explicitly assessed for this audience; external delivery is neither approved nor
a hypothetical prerequisite now. Future own-code MIT is only a preference. Discovery/H01
limits remain; advertised grouping is not tested stereo. B-DELAY planning is sufficient,
B-ADAPTER's minimum contract accepted, and B-CODEC activation is not an automatic P02
prerequisite. Implementation/runtime qualification stays separately assigned. This decision
revision still needs new independent review, subsequent same-SHA coder handoff, conductor
publication/current CI and final P02 assessment before merge. It starts no P03 work.

## P03 – verkligt ljud till HomePod-stereoparet

- Leverans: parning, krypterad kontroll/ljudsession, WASAPI-systemljud, tidsstämplar, återutsändning/keepalive enligt motor och avbrytbar stoppkedja. Nycklar DPAPI.
- Kontrakt: SRC-01, PAIR-01, STEREO-01, SEC-01 (nycklar).
- Acceptans: användarens befintliga Högtalare Par i Vardagsrum spelar Windowsljud. Verklig L/R-separation verifierad, minst 10 minuter sammanhängande musik, Start/Stop upprepade gånger utan övergivna sessioner. Ingen ändring av HomePod-parbildning. Stöd för en enda fristående HomePod är inte tillräckligt.
- Referensmusik spelas i vanlig Windows-spelare, inte direkt till motorn. Se HARDWARE.md. Separat kort L/R-signal används för kanalkontroll på försiktig nivå.
- Hårdvarugate: användaren behöver lyssna. Om test väntar: lämna exakt kommando, paket, förväntat resultat och öppen status. Påstå inte slutförd P03. Protokolloberoende andra delsteg får tilldelas separat.

## P04 – tyst laptop och säker återställning

- Leverans: vald routinglösning, eventuell verifierad drivrutinsinstallation, atomisk routingjournal, ägarskapskontroll, watchdog/reparation och rollback vid partiellt fel.
- Kontrakt: ROUTE-01/02/03, LIFE-04 (routingtransaktion).
- Acceptans: fjärrmusiken hörs medan laptop är tyst; Stop och Close återställer tidigare routning; misslyckad anslutning lämnar inget ändrat. Kill-prov har testad återställningsväg. En extern ändring av defaultenhet skrivs inte över. Ingen automatisk AirPlay-återanslutning vid reparation.
- Drivrutin: dokumentera exakt utgivare/version/licens/signatur, installationsbehov och avinstallation; ingen ogrundad rätt att paketera en tredjepartsdrivrutin.

## P05 – multiroom och volym

- Leverans: flera valda logiska mottagare, gemensam tidslinje/timing, individuella nivåer och masterfaktor, återrapportering, avbrytning och felisolering.
- Kontrakt: MULTI-01/02, VOL-01/02/03, GROUP-01 (styrning), FAIL-01.
- Acceptans: Högtalare Par och minst en annan tillgänglig logisk mottagare spelar samma musik i synk. Individuell/mastervolym verifierad i verkligheten och matematiskt; stereobalans bevarad. Bortfall av en mottagare ger inget automatiskt återanslutningsförsök och tystar inte fungerande rum om säkert fortsatt spel är möjligt. Sista mottagare bort stoppar och återställer routing.
- Mätning: dokumentera mätmetod och resultat för synk; användarens hörselprov kompletterar men blir inte ett påhittat millisekundmått. Numerisk gate för slutrelease kräver faktisk mätning eller ett uttryckligt ändringsbeslut.

## P05D – individuell live delay och akustisk kompensation

- Eget ansvarsområde, egen PR efter P05; inte ett dolt tillägg i UI-etappen.
- Leverans: per-logisk-mottagare delaymodell, runtime-motorkommando, mjuk kontinuerlig övergång och status för begärd/tillämpad delay, lokalt sparade värden per stabilt ID.
- Kontrakt: DELAY-01/02/03/04.
- Acceptans: 0–1000 ms i 5ms-steg; riktiga musikprov med höjning, sänkning, 0→1000→0 och snabba upp/ned-ändringar utan paus eller omstart. Session/anslutning förblir samma, ingen FLUSH eller avsiktlig tyst lucka. Buffertar/kommandoköer är begränsade. Oförändrad mottagare och stereokanaler påverkas inte oavsiktligt.
- Akustisk kontroll: Sony-soundbar eller annan faktiskt sen mottagare hålls som referens; fördröj snabbare mottagare medan användaren lyssnar live och verifiera bättre samstämmighet. Modell och grundlatens mäts/inventeras, gissas inte.
- Verifiering: kontinuitets-/signalprov med känd ingång, exakta timestamps, motorlogg som bevisar inga nya sessioner och separat användarens lyssningsresultat. Faktisk förändring i relativ utsignal ska mätas; en lyckad setter eller UI-siffra räcker inte. Vid övergång skiljs requested/applied åt och faktisk övergångstid rapporteras.

## P06 – färdigt Windows-UI och systemfält

- Leverans: engelsk mottagarlista med kryssrutor, individuell och gemensam volym, vertikal individuell delaykontroll med 5ms-steg och numeriskt ms-värde, Start/Stop, användbar status/fel, tangentbord/tillgänglighet och systemfält.
- Kontrakt: MULTI-01 (UI), DELAY-01 (UI), DISC-03/04 (verkliga GUI-/nätverksprov), LIFE-01/02/03, UX-01, SRC-02.
- Discovery: minimera till systemfält stoppar samtliga discoveryfrågor/lyssnare; öppning får starta en ny 60s-omgång. Ingen automatisk minimering vid timeout. En enda diskret knapp har spinner och stoppa-kommando under sökning, omstartsikon och nytt-60s-kommando när avslutad/pausad, med engelska tooltips/tillgängligt namn. Ingen overlay eller separata stora scan-stop/restartknappar. Verifiera inga scanpaket i minimerat läge, inga dubbla loopar, kvarhållen historisk lista och oförändrat aktivt ljud.
- Acceptans: minimera gömmer till systemfält, Open återvisar samma fönster, krysset avslutar inklusive ägda hjälpprocesser och routing. Ingen autostart/autoanslutning/återanslutning. UI-start utan motor visar ärligt fel/ej tillgängligt. Ingen syntetisk speakerlista som normal körning. UI förblir responsivt under parning, stopp och nätverksfel. DPI/tangentbordsprov på riktig Windowsmiljö.

## P07 – robusthet, integritet och driftsprov

- Leverans: felinjektion, bounded buffers, diagnostik/export, sanering, resursstädning, återstart från handoff och verifierad kraschåterhämtning.
- Kontrakt: QUAL-01, OBS-01, SEC-01, ROUTE-02/03, FAIL-01, DISC-03/04 (regression), DELAY-04, MEM-02.
- Acceptans: två timmar verklig musik/multiroom utan oförklarliga avbrott eller drift; nätverksbyte/tapp, sleep/resume, ändrad ljudenhet och krasch hanteras med tydlig status, ingen autoåteranslutning. Loggar innehåller inte hemligheter eller ljud. En ny rollsession återupptar en avgränsad uppgift från filerna.

## P08 – distributionspaket och slutacceptans

- Leverans: self-contained win-x64 ZIP, eventuellt separat routinginstallationssteg, checksumma, versions- och beroendemanifest, licensnotices, användarhandbok, kända begränsningar och full kravmatris.
- Kontrakt: DIST-01 (slutprov), LIC-01 (distribution) och alla v1-krav stängda.
- Acceptans: start och uppspelning på Windows 11 x64 utan separat .NET-installation, godkänd användaracceptans på riktigt stereopar och flera rum, samtliga relevanta gater verifierade. Osignerat bygge märks som osignerat. Ingen publik release eller publicering av repot utan användarens beslut om distribution/licens.
- Slutstatus: konduktören verifierar mergad main-SHA och artefaktens ursprung. Projektet kan inte markeras produktionsklart med blockerad stereopar-/multiroom-/routinggate.

## Gemensam granskningsregel

Rapport per full lokal käll-SHA ska innehålla granskningsfas, krav-ID, PASS/FAIL/NOT_APPLICABLE/PENDING_CI/PENDING_HARDWARE med skäl, själv körda kontroller och fynd med fil/rad. Lokal granskning avslutas med `APPROVED_FOR_PUBLICATION`, `CHANGES_REQUIRED` eller `BLOCKED`; godkännandet gäller endast källan och öppnar för kodbyggarens efterföljande slutliga handoff. Det stänger inga väntande CI-/hårdvarugater.

Konduktören kontrollerar att publicerad PR-head överensstämmer med denna käll-SHA, review och slutlig handoff. Slutlig etapprapport `APPROVED` kräver tillämplig CI och etappacceptans; väntande krav som aktuell gate kräver får inte kallas godkända. Om källan är oförändrad kan granskaren komplettera gateevidensen i en ny rapport utanför branchen. Om källan ändras krävs ny lokal granskning och därefter slutlig handoff före publicering. Ett käll- eller etappgodkännande av P01 säger inget om verkligt AirPlay-ljud.
