# RoomFlow: bindande arbetsregler

## Börja eller återuppta

1. Läs denna fil, `docs/PRODUCTION.md`, tilldelad etapp i `docs/contracts/STAGES.md` och `docs/contracts/REQUIREMENTS.md`.
2. Läs `C:\Git\RoomFlow-Coordination\STATE.json`, senaste relevanta handoff och granskningsrapport. Läs `docs/decisions/` innan ett arkitekturval ändras.
3. Kontrollera repo, checkout, branch, status, bas-SHA och tilldelat etapp-ID mot aktuell Git-verklighet. En chattuppgift kan vara gammal.
4. Återskapa nästa konkreta steg från sparade filer. Saknas fakta: markera dem som okända. Hitta inte på genomförda tester.

## Roller och behörighet

- Konduktör: äger etappordning, scope, utskick till kodbyggare/granskare och merge. Äger `STATE.json` och journalen.
- Kodbyggare: implementerar en tilldelad etapp, tester och handoff på egen branch; pushar och skapar/uppdaterar etappens PR. Får inte godkänna sig själv eller merga.
- Oberoende granskare: granskar aktuell PR-commit i egen checkout, bygger och kör relevanta tester själv, skriver kravspårbar rapport. Får inte ändra implementationen eller merga.
- Användaren har uttryckligen bett om dessa två separata Codex-chattar och löpande meddelanden från konduktören till båda. Barnchattar behöver inte meddela varandra eller konduktören; konduktören hämtar status och rapportfiler.
- Skapa inte fler agentroller eller chattar utan nytt behov och uttryckligt mandat.

## Ägarskap över filer och checkout

- Kodbyggarens repo: `C:\Git\RoomFlow`.
- Granskarens separata checkout: `C:\Git\RoomFlow-Review` (kan vara fristående klon). Ingen delad utcheckad branch.
- Beständigt samordningsarkiv: `C:\Git\RoomFlow-Coordination`.
- Kodbyggaren skriver `handoffs/` och granskarens roll skriver `reviews/` i samordningsarkivet. Filnamn innehåller etapp, UTC-tid och kort SHA. Skriv ny fil per revision; skriv inte över historik.
- Konduktören skriver `STATE.json`, `journal.md` och `MERGES.md`. Roller läser dessa men skriver inte över dem.
- Handoff och review ska finnas på disk före avslutad tur, kompaktion där möjligt, rollbyte, PR-ändring eller blockering.

## PR, granskning och merge

- En etapp per PR, branch `stage/pNN-kort-namn`. Alla produktionsändringar går via PR; endast initial tom repo-bootstrap till `main` är ett uttryckligt dokumenterat undantag.
- Håll scope tilldelat. Ingen direktpush av funktioner till `main`, ingen forcepush, ingen omotiverad omskrivning av historik.
- Granskaren anger `APPROVED`, `CHANGES_REQUIRED` eller `BLOCKED` och den fullständiga granskade head-SHA:n. Ej tillämpliga krav behöver skäl. Saknad hårdvaruevidens för ett krav som krävs i aktuell etapp kan inte kallas godkänt.
- Varje ändring av PR-head efter granskning kräver omgranskning av det nya läget. Granskningsrapporten lagras utanför kodbranchen för att inte själv ändra den godkända committen.
- Konduktören mergar endast om senaste granskningen godkänner aktuell head och etappens kontroller är gröna. Saknad CI är inte grönt. P00 är dokumentationsetapp och får verifieras med dess uttryckliga dokumentkontroller.
- GitHubs egen PR-approval från samma personliga konto kan inte användas som oberoende kontogodkännande. Oberoendet ligger i separata roller/checkouts och spårbar rapport; konduktören fattar mergebeslutet. Ange detta tydligt.
- Om en granskningsrunda hittar fel: konduktören skickar fynden till kodbyggaren, som korrigerar och uppdaterar handoff; granskaren prövar ny head. Fortsätt medan framsteg görs. Samma blockerare utan nytt underlag ska leda till konkret blockeringsrapport, inte ändlösa omtag.

## Produktkrav som inte får glida

- Windows 11 x64, C#/.NET 10; native motor tillåten. Runtime ska följa med publicerat paket.
- Endast Windows systemljud som ljudkälla i v1. Primärt hårdvarumål: Vardagsrum / Högtalare Par, två HomePod med vänster/höger.
- Kryssval av flera mottagare. Ett befintligt stereopar ska inte bli två oberoende monohögtalare.
- Per mottagare-volym samt gemensam volym. Val av mottagare och start kräver användaråtgärd.
- Per logisk mottagare/stereopar: extra delay 0–1000 ms i 5 ms steg, vertikalt reglage och numeriskt värde. Ändring tillämpas under pågående musik utan paus, omstart, FLUSH eller ny session, även vid minskning. Statiskt startargument är inte godkänt. Gemensam protokollklocka krävs fortfarande.
- Minimera gömmer fönstret till systemfältet. Krysset och Avsluta avslutar processen efter städning. Ingen autostart eller automatisk återanslutning.
- Laptopens högtalare är tysta under aktiv AirPlay. Ändrad ljudroutning ska återställas på stopp, fel och avslut, samt kunna repareras efter processkrasch.
- Återställd ljudroutning är inte samma sak som återanslutning till AirPlay.

## Teknisk ärlighet och gränser

- Testdubblar är tillåtna i tester och tydligt märkt utvecklingsläge, inte som bevis för nätverk, ljud eller högtalarstöd. Ingen UI-simulering får beskrivas som fungerande AirPlay.
- En anslutning via äldre RAOP ensam verifierar inte AirPlay 2 multiroom eller HomePod-stereopar.
- Kopiera inte tredjepartskod före licensgranskning och commit-pinning. Skript får inte ladda ned och köra okända binärer utan verifierad källa.
- Installera inte en drivrutin utan verifierad utgivare, licens, signering, tydligt installationsflöde och uppmätt återställning. Användaren tillåter att en drivrutin används; det är inte ett krav på en viss produkt.
- Logga inte ljudinnehåll, PIN, sessionsnycklar eller autentiseringshemligheter. Skydda sparade nycklar med Windows DPAPI.
- Ljudfångst som Windows blockerar för skyddat innehåll ska hanteras som en begränsning, inte kringgås.
- Följ sandboxregler. `C:\Git` och nätverk kan kräva `require_escalated`; tidigare sandboxfel bevisar inte att GitHub-token eller SDK saknas.
- Ingen produktionsklar release före alla slutgiltiga hårdvarugater. Oberoende delarbete får fortgå när en viss hårdvarukontroll väntar, men kravet och statusen får inte döljas.
