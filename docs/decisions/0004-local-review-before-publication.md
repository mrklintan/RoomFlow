# ADR 0004 – lokal granskning, slutlig handoff och konduktörens publicering

Datum: 2026-10-25. Status: bindande direkt korrigering från användaren; dokumentändringen ska granskas
lokalt som del av P02. Beslutet ersätter tidigare kodbyggar-push/PR-roll, inte produktkraven.

Användaren anger att kodbyggaren gör arbetet och lämnar till konduktören, som skickar till granskaren.
Loopen fortsätter tills granskaren godkänt. Därefter skriver kodbyggaren handoff; först då skickar
konduktören till GitHub och mergar efter tillämpliga kontroller. Konduktören sköter kontakten med användaren.

## Ordning och ägare

1. Kodbyggaren implementerar, testar och committar lokalt på tilldelad branch. Arbets-/återstartsnotis med
   full SHA, diff, kontroller och öppna frågor lämnas till konduktören. Ingen push eller PR från kodbyggaren.
2. Konduktören förmedlar exakt lokal commit och kontrakt till oberoende granskare i separat checkout.
   Granskaren bygger/prövar själv och lämnar rapport till konduktören. Fynd går tillbaka till kodbyggaren
   via konduktören; rättningar och omgranskning fortsätter lokalt medan framsteg görs.
3. Granskaren anger `APPROVED_FOR_PUBLICATION` först när den tilldelade källan är godkänd vid lokal
   granskning. `CHANGES_REQUIRED` och `BLOCKED` är övriga utfall. Full SHA och kvarstående gater anges.
4. När konduktören återgett det faktiska källgodkännandet skriver kodbyggaren en **slutlig
   publiceringshandoff** som refererar godkänd rapport och samma fulla SHA. Den sparas utanför
   kodbranchen; den får inte ändra den godkända committen. Tidigare arbetsnotiser ersätter inte detta steg.
5. Konduktören verifierar review, efterföljande handoff och SHA, pushar koden och skapar/uppdaterar
   etappens PR i privata `mrklintan/RoomFlow`. CI körs först efter denna publicering som ytterligare kontroll.
6. Slutlig etapprapport `APPROVED` kräver relevanta gröna CI-kontroller för aktuell head och etappens
   tillämpliga acceptansgater. Konduktören verifierar underlagen, mergar och dokumenterar faktisk merge-SHA.

Alla frågor till användaren går enbart genom konduktören. Kodbyggaren/granskaren ändrar inte STATE,
journal eller MERGES och skriver inte på GitHub. Kodbyggaren godkänner inte sitt eget arbete.

## Vad källgodkännandet inte avgör

`APPROVED_FOR_PUBLICATION` avser källan inför överföring till privat repo. Det är inte godkänd CI,
etappacceptans, merge, distributionsrätt eller publik release. Väntande CI och hårdvaruprov redovisas
uttryckligen som `PENDING_CI`/`PENDING_HARDWARE`, aldrig PASS. Kraven på HomePod L/R, multiroom,
tyst laptop, återställning och live-delay 0–1000 ms i 5 ms steg åt båda håll utan paus/FLUSH/omstart/
ny session gäller oförändrat. En källa kan granskas före CI utan att slutgaten därmed passerats.

Etappkontraktets befintliga möjligheter till avgränsad delleverans gäller med tydliga kvarstående krav;
de utökas inte genom detta ADR. Ingen produktionsklar release med öppna slutliga hårdvarugater.

## Ändringar och fel efter publicering

Varje källändring efter granskning – även dokumentation, CI-konfiguration, genererad lockfile eller en
CI-fix – ger ny lokal commit och samma granskningsloop. Efter nytt källgodkännande skriver kodbyggaren
ny slutlig handoff, sedan publicerar konduktören. Ingen snabbfix direkt till GitHub får hoppa över loopen.
Oförändrad källa kan få kompletterande gateevidens i ny extern reviewrapport utan ny källcommit.

P02:s motorbyggexperiment följer samma ordning. Om en bootstrapkörning genererar OpenAir.Cargo.lock
återför konduktören den till kodbyggaren för lokal granskning/införande, ny commit och oberoende review
innan nästa publicering och --locked-körning. Ett grönt experimentjobb ersätter inte faktiskt byggresultat.

Tidigare pushavslag, tillståndsfrågor och handoffs bevaras oförändrade som historik. De ger inte den nya
kodbyggarrollen rätt att pusha. Den nya arbetsordningen dokumenterar användarens direkta korrigering;
den är inte en alternativ väg runt automatisk godkännandegranskning. Eventuellt nytt verktygsavslag ska
redovisas via konduktören, inte kringgås med annan agent, identitet eller metod.
