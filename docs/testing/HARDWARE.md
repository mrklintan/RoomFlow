# Hårdvaruprov och användaracceptans

## Mål och evidens

Primärmål är användarens två HomePod som redan är stereopar i Vardagsrum, visat som Högtalare Par i Apple Hem. De ska inte avparas. P02 har observerat två `AudioAccessory6,1` med samma `tsid`; råa mål-ID:n finns endast i lokal privat inventering. Annonsversion är inte automatiskt firmwareversion. Se [P02-inventeringen](P02-INVENTORY.md) för aktuell evidens och kvarstående bekräftelse. Övriga mottagare enligt PRODUCTION används endast när tillgängliga; Badrums Lilla HomePod är i bilden utan svar.

Varje prov sparar datum, appens fullständiga Git-SHA, paketets SHA-256, Windowsversion, motorversion, mottagarnas modell/firmware, relevanta krav-ID, steg, förväntat och faktiskt resultat samt vem som lyssnade. Hemligheter och råa nätverksuppgifter stannar lokalt. En maskinellt lyckad anslutning bevisar inte hörbart ljud eller rätt kanaler.

## Referensmusik

Användaren har uttryckligen godkänt följande lokala fil som testmusik:

`C:\Users\Admin\Dropbox\Musik 2026\ZipDJ\Robin_S.-Show_Me_Love__Luke_Alexander_Remix_-Original_Mix-82022382_pn.aif`

Filen spelas upp i en vanlig lokal Windows-spelare. RoomFlow fångar Windows systemljud. Filen får inte kopieras till repot, CI, diagnostikexport eller distributionspaket. Filen ska förbli oförändrad. Skapa inte automatiskt konverterade kopior eller bearbetat innehåll; om spelaren inte stöder AIFF väljs annan lokal spelare eller dokumenterad lokal lösning. Att filen finns och stöds är en kontrollpunkt, inte ett antagande.

Musikprovet är inte tillräckligt för L/R-verifikation. Använd en egen kort, ofarlig stereotestsignal med tydligt separat vänster/höger och låg nivå; meddela användaren före hörbar teststart. Ingen återkommande testuppspelning utan att det behövs.

## H01 – upptäckt och identitet (P02)

1. Kör diagnostik utan att ansluta högtalare.
2. Jämför annonser med Apple Hem och användarens inventering.
3. Bekräfta vilket logiskt ID som avser stereoparet och hur grupp/ledare/medlemmar faktiskt signaleras.
4. Bekräfta att offline-mottagare inte visas som aktivt tillgängliga och att mDNS/RAOP inte ger dubbletter.

## H02 – stereopar och systemljud (P03)

1. Bekräfta att användaren är beredd och att volymen är försiktig.
2. Välj endast Högtalare Par och starta manuellt.
3. Verifiera vänster/höger med testsignal och användarens hörsel.
4. Spela referensmusiken i Windows minst 10 minuter. Verifiera hörbart sammanhängande ljud, inga upprepade dropp och korrekt stopp.
5. Stoppa/starta upprepade gånger och kontrollera att nya sessioner fungerar.

## H03 – routing och återställning (P04)

1. Notera defaultenheter, relevanta roller och volymer före test.
2. Under referensmusik: fjärrljud hörs och laptop är tyst. Signal fångas trots tyst laptop.
3. Stop, Close och misslyckad anslutning återställer eget routingläge.
4. Döda processen och verifiera den beslutade återställningsvägen; nästa appstart får inte återansluta till AirPlay.
5. Ändra defaultenhet manuellt under sessionen och verifiera att RoomFlow inte skriver över användarens senare val.

## H04 – fler rum och volym (P05)

1. Välj stereoparet och ytterligare en verklig tillgänglig mottagare.
2. Spela samma systemljud över gemensam tidslinje. Verifiera båda och att parbalansen består.
3. Individuell 40/80 och master 50 ska ge beräknad 20/40; hör att rätt mottagare påverkas och att master 100 återför de individuella nivåerna.
4. Mät relativ synk med dokumenterad metod där möjligt. Hörselprov registreras separat. Påstå inte ett millisekundvärde utifrån subjektivt intryck.
5. Koppla bort en mottagare. Övriga ska fortsätta säkert, ingen automatisk återanslutning. Tapp av sista mottagare ska stoppa och återställa routing.

## H04D – live delay (P05D)

1. Spela referensmusiken kontinuerligt på minst två logiska mottagare, inklusive primärparet. Anteckna befintliga session-ID:n och grundsynk.
2. Användarens signalväg är AirPlay → Sony 75-tums BRAVIA 5 (2025) → HTS60.CEL/HT-S60. Välj TV:n som AirPlay-mål och behåll den nedströms ljudkedjan som sen referens. Lägg delay på snabbare mottagare. Exakt TV-ID/firmware och kabelväg ska dokumenteras; ljudlatensen måste mätas och inte härledas från modellnamnet.
3. Ändra en mottagare i 5ms-steg från 0 uppåt och nedåt medan användaren lyssnar. Verifiera faktisk förändrad relativ tid, rätt mottagare och bibehållen stereo.
4. Prova även 0→1000→0 samt snabba reglageändringar. Inget stopp, paus, FLUSH, nytt session-ID, omparning eller avsiktlig tyst lucka. Kontrollera mjuk övergång och skillnad mellan begärt/tillämpat värde.
5. Mät tillämpad extra delay med känd signal och bevara kontinuitets-/timingbevis. Användarens upplevda förbättring registreras separat. En reglageposition bevisar inte delay.
6. Bekräfta maxbegränsade buffertar, inga kommandoköer som växer och att senaste målvärdet vinner. Sparad delay per stabilt ID får inte leda till automatiskt speaker-val/anslutning efter omstart.

## H05 – GUI och livscykel (P06)

DISC-03/04: fånga lokalt en avgränsad discovery-paketspårning utan rådata i GitHub. Under aktivt ljud,
minimera till systemfält och kontrollera att discoveryfrågor/lyssnare stannat medan nödvändig ljudtrafik
och hörbart ljud fortsätter. Öppna och kontrollera en ny omgång om högst 60 s. Låt timeout passera med
fönstret öppet: fönstret ska förbli öppet, sökningen stanna, listan behållas och visas som tidigare observation.
Verifiera samma diskreta knapps spinner/stopp och omstartsikon/ny-60s, svenska tooltips/automation-namn
och tangentbord. Prova snabba klick/minimera/öppna utan dubbla lyssnare eller falskt offline för aktiva
ljudmottagare. Ingen automatisk scan efter timeout. Upprepa som P07-regression; mocks räcker inte här.

Minimera, Öppna från ikon, Stoppa från ikon, krysset och Avsluta prövas under verklig streaming. Efter Close: inget kvarvarande huvudprogram, ingen övergiven ikon, inga onödiga hjälpprocesser, återställd routing. Starta om appen och verifiera att ingen mottagare återansluts. Prova tangentbord och 100/150/200% skalning.

## H06 – drift och paket (P07/P08)

Två timmar musik med fler än en logisk mottagare. Prova nätverkstapp, sleep/resume, ändrad render endpoint och hjälpprocessfel. Testa self-contained paket på ren Windows 11 x64-miljö utan separat .NET-runtime. Dokumentera eventuell drivrutin, signeringsstatus och manuella installationssteg. Samla samtliga verkliga resultat före slutacceptans.
