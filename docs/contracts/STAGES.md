# Etapper och leveranskontrakt

Varje etapp får egen PR. Konduktören tilldelar etapp, bas-SHA och scope skriftligt. Ingen roll får själv utöka ett kontrakt för att kunna sätta godkänt. Stödutfästelser får endast följa verifierad evidens.

## P00 – produktionskontrakt och samordning

- Ägare: konduktör för dokument, oberoende granskare för prövning.
- Leverans: PRODUCTION, kravregister, etapper, arkitekturkontrakt, ADR, handoff/reviewmallar, hårdvaruprotokoll, AGENTS och lokal STATE/journal.
- Acceptans: senaste användarsvar finns korrekt återgivna; alla krav har verifiering/gate; ingen förväxling mellan krysset och minimera; inga antaganden om fungerande HomePod-stereo. Två rollchattar har sparade ID:n. Repo och arbetsmappar avgränsade.
- Kontroll: dokumentlänkar, kravspårbarhet, rolloberoende, faktisk GitHub-PR-head och praktiskt läsbar återstartsinstruktion.
- Utanför: ingen kodfunktion påstås genomförd. Ingen CI krävs ännu; dokumentgranskningen är P00-kontrollen.

## P01 – byggbar .NET-grund, gränssnitt och CI

- Indata: godkänd P00-kravbas (kod får förberedas på P00-head under granskning, men PR ska baseras på mergad main).
- Ägare: kodbyggare.
- Leverans: .NET 10 solution, Core/Application/WPF App, nödvändiga adapterskelett med uttryckligen ej implementerad funktion, tester och Windows-CI. Minimal svensk app öppnas utan automatisk anslutning eller routing. Ingen fejkspeakerlista i normal körning.
- Kontrakt: PLAT-01, DIST-01 (publish), LIFE-03, LIFE-04 (grund), MEM-01, GOV-01.
- Acceptans: Release build och relevanta tester gröna, self-contained win-x64-publish genererat och runtimefiler verifierade. Testa volymmatematik och sessionens serialisering/avbrytning med uttryckliga testdubblar. `global.json` anger 10.0.402 med dokumenterad patch-rollforward. CI använder rätt .NET 10 feature-band/SDK för låsningen.
- Evidens: exakt SDK, restore/build/test/publish-kommandon och exitkoder, CI-länk, filmanifest, inga hemligheter. Distribution på ren maskin kvarstår till P08.
- Tillägg för DELAY-01: förbered validerad 0–1000 ms/5ms-modell och motor-/applikationsgränssnitt för liveändring. Testa gränser/kvantum; verklig audiotillämpning tillhör P05D och får inte påstås klar i P01.
- Stopp: ej byggbar grund eller otydliga ägargränser. Ingen verklig AirPlay eller tyst laptop får påstås.

## P02 – upptäckt, verklig inventering och motorbeslut

- Leverans: passiv mDNS/DNS-SD-upptäckt, parsade kapabiliteter, dubblett-/stereogruppsmodell, diagnostikkommando, licens- och motorjämförelse samt ADR med låsta källcommit-ID:n.
- Kontrakt: DISC-01/02, GROUP-01 (inventering), LIC-01 (motorval).
- Acceptans: riktiga annonser från användarens LAN jämförs med inventeringen. Tyst/felande mottagare visas korrekt och namnen från bilden hårdkodas inte. Inga parkopplingar enbart genom upptäckt. Identitet baseras på annonserade stabila ID:n, inte UI-namn.
- Motorval ska belägga Windowsbyggbarhet, licens/distribution, autentisering, stereo-/gruppinformation och timing. Om stereo inte kan identifieras sparas konkret blockerare; uppfinn inte ett par från två liknande namn.
- Bedöm även per-mottagare extra delay LIVE inklusive minskning utan sessionomstart. Startargument för statisk offset räcker inte; dokumentera nödvändigt adapter-/motorarbete och möjliga övergångsbegränsningar.
- Kodmässig upptäckt kan levereras om lokalt nätverk inte är tillgängligt, men LAN-/stereodelen förblir explicit öppen och kan inte ge påstående om verifierat stöd. P03 kan inte passera utan riktiga mål-ID:n.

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

- Leverans: svensk mottagarlista med kryssrutor, individuell och gemensam volym, vertikal individuell delaykontroll med 5ms-steg och numeriskt ms-värde, Start/Stop, användbar status/fel, tangentbord/tillgänglighet och systemfält.
- Kontrakt: MULTI-01 (UI), DELAY-01 (UI), LIFE-01/02/03, UX-01, SRC-02.
- Acceptans: minimera gömmer till systemfält, Öppna återvisar samma fönster, krysset avslutar inklusive ägda hjälpprocesser och routing. Ingen autostart/autoanslutning/återanslutning. UI-start utan motor visar ärligt fel/ej tillgängligt. Ingen syntetisk speakerlista som normal körning. UI förblir responsivt under parning, stopp och nätverksfel. DPI/tangentbordsprov på riktig Windowsmiljö.

## P07 – robusthet, integritet och driftsprov

- Leverans: felinjektion, bounded buffers, diagnostik/export, sanering, resursstädning, återstart från handoff och verifierad kraschåterhämtning.
- Kontrakt: QUAL-01, OBS-01, SEC-01, ROUTE-02/03, FAIL-01, DELAY-04, MEM-02.
- Acceptans: två timmar verklig musik/multiroom utan oförklarliga avbrott eller drift; nätverksbyte/tapp, sleep/resume, ändrad ljudenhet och krasch hanteras med tydlig status, ingen autoåteranslutning. Loggar innehåller inte hemligheter eller ljud. En ny rollsession återupptar en avgränsad uppgift från filerna.

## P08 – distributionspaket och slutacceptans

- Leverans: self-contained win-x64 ZIP, eventuellt separat routinginstallationssteg, checksumma, versions- och beroendemanifest, licensnotices, användarhandbok, kända begränsningar och full kravmatris.
- Kontrakt: DIST-01 (slutprov), LIC-01 (distribution) och alla v1-krav stängda.
- Acceptans: start och uppspelning på Windows 11 x64 utan separat .NET-installation, godkänd användaracceptans på riktigt stereopar och flera rum, samtliga relevanta gater verifierade. Osignerat bygge märks som osignerat. Ingen publik release eller publicering av repot utan användarens beslut om distribution/licens.
- Slutstatus: konduktören verifierar mergad main-SHA och artefaktens ursprung. Projektet kan inte markeras produktionsklart med blockerad stereopar-/multiroom-/routinggate.

## Gemensam granskningsregel

Rapport per PR-head ska innehålla krav-ID, PASS/FAIL/NOT_APPLICABLE/PENDING_HARDWARE med skäl, själv körda kontroller, full SHA och fynd med fil/rad. `APPROVED` avser bara tilldelad etapp. Ett godkännande av P01 säger inget om att AirPlay redan fungerar.
