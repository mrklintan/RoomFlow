# RoomFlow: bindande arbetsregler

## Börja eller återuppta

1. Läs denna fil, `docs/PRODUCTION.md`, tilldelad etapp i `docs/contracts/STAGES.md` och `docs/contracts/REQUIREMENTS.md`.
2. Läs `C:\Git\RoomFlow-Coordination\STATE.json`, senaste relevanta handoff och granskningsrapport. Läs `docs/decisions/` innan ett arkitekturval ändras.
3. Kontrollera repo, checkout, branch, status, bas-SHA och tilldelat etapp-ID mot aktuell Git-verklighet. En chattuppgift kan vara gammal.
4. Återskapa nästa konkreta steg från sparade filer. Saknas fakta: markera dem som okända. Hitta inte på genomförda tester.

## Roller och behörighet

- Konduktör: äger etappordning, scope, kontakten med användaren och utskick till kodbyggare/granskare. Sköter all GitHub-publicering, PR och merge enligt ordningen nedan. Äger `STATE.json`, journalen och `MERGES.md`.
- Kodbyggare: implementerar och testar lokalt på egen branch, sparar lokala commits och arbetsnotiser samt lämnar resultatet till konduktören. Skriver slutlig publiceringshandoff först efter granskarens faktiska godkännande av exakt källcommit. Får inte pusha, skapa/uppdatera PR, godkänna sig själv eller merga.
- Oberoende granskare: granskar den av konduktören tilldelade lokala källcommitten i egen checkout före GitHub-publicering, bygger och kör relevanta tester själv och skriver kravspårbar rapport. Får inte ändra implementationen, pusha, hantera PR eller merga.
- Konduktören förmedlar kodbyggarens resultat till granskaren och fynd tillbaka till kodbyggaren. Alla frågor till användaren går enbart via konduktören; kodbyggare och granskare rapporterar till konduktören och samordningsfilerna.
- Skapa inte fler agentroller eller chattar utan nytt behov och uttryckligt mandat.

Denna rollfördelning följer användarens direkta korrigering 2026-10-25, dokumenterad i [ADR 0004](docs/decisions/0004-local-review-before-publication.md). Den ersätter äldre instruktioner om kodbyggarens push/PR-roll. Tidigare avslag, handoffs och granskningar bevaras som historik och ger inget nytt publiceringsmandat åt kodbyggaren.

## Ägarskap över filer och checkout

- Kodbyggarens repo: `C:\Git\RoomFlow`.
- Granskarens separata checkout: `C:\Git\RoomFlow-Review` (kan vara fristående klon). Ingen delad utcheckad branch.
- Beständigt samordningsarkiv: `C:\Git\RoomFlow-Coordination`.
- Kodbyggaren skriver arbets-/återstartsnotiser och slutliga handoffs under `handoffs/`; granskaren skriver `reviews/` i samordningsarkivet. Filnamn innehåller etapp, UTC-tid och kort SHA, innehållet full SHA. Skriv ny fil per revision; skriv inte över historik.
- Konduktören skriver `STATE.json`, `journal.md` och `MERGES.md`. Roller läser dessa men skriver inte över dem.
- Arbetsnotis/review ska finnas på disk före avslutad tur, kompaktion där möjligt, rollbyte eller blockering. En arbetsnotis under rättningsloopen är inte en slutlig publiceringshandoff. Den senare skrivs först efter källgodkännande, utanför kodbranchen och utan att ändra godkänd commit.

## PR, granskning och merge

- En etapp per PR, branch `stage/pNN-kort-namn`. Alla produktionsändringar går via PR; endast initial tom repo-bootstrap till `main` är ett uttryckligt dokumenterat undantag.
- Håll scope tilldelat. Ingen direktpush av funktioner till `main`, ingen forcepush, ingen omotiverad omskrivning av historik.
- Ordning: lokal implementation/test → kodbyggarens arbetsnotis till konduktören → oberoende lokal granskning → lokala rättningar via konduktören tills källan är godkänd → kodbyggarens slutliga handoff för samma fulla SHA → konduktörens push/PR → CI och återstående etappgater → konduktörens merge.
- Granskaren anger fas och full granskad SHA: `APPROVED_FOR_PUBLICATION`, `CHANGES_REQUIRED` eller `BLOCKED` vid lokal källgranskning. `APPROVED_FOR_PUBLICATION` godkänner källan för överföring till det privata repot; det är inte etappacceptans, merge eller release. Saknad CI/hårdvaruevidens markeras uttryckligt, aldrig PASS. Slutligt `APPROVED` för etappen kräver att dess tillämpliga gater är uppfyllda och dokumenterade.
- Varje källändring, även dokumentation, CI-fix eller beroendelåsning, kräver ny lokal commit, oberoende omgranskning och därefter ny slutlig handoff innan konduktören uppdaterar GitHub. Review och slutlig handoff lagras utanför kodbranchen och refererar samma fulla SHA. Ingen handoff-commit får flytta godkänd head.
- Konduktören verifierar att publicerad PR-head är den källgodkända committen med slutlig handoff. Merge kräver slutlig rapport `APPROVED` för aktuell head, gröna relevanta CI-kontroller och uppfyllda etappgater. Saknad CI är inte grönt. P00:s historiska dokumentkontroller är dess uttryckliga CI-undantag.
- GitHubs egen PR-approval från samma personliga konto kan inte användas som oberoende kontogodkännande. Oberoendet ligger i separata roller/checkouts och spårbar rapport; konduktören fattar mergebeslutet. Ange detta tydligt.
- Vid gransknings- eller CI-fel skickar konduktören fynd till kodbyggaren: lokal rättning/test → arbetsnotis → omgranskning → källgodkännande → ny slutlig handoff → konduktörens publicering. CI-resultat för gammal head godkänner aldrig ny kod. Fortsätt medan framsteg görs; upprepad blockerare utan nytt underlag ska dokumenteras konkret.

## Produktkrav som inte får glida

- Windows 11 x64, C#/.NET 10; native motor tillåten. Runtime ska följa med publicerat paket.
- Endast Windows systemljud som ljudkälla i v1. Primärt hårdvarumål: Vardagsrum / Högtalare Par, två HomePod med vänster/höger.
- Kryssval av flera mottagare. Ett befintligt stereopar ska inte bli två oberoende monohögtalare.
- Per mottagare-volym samt gemensam volym. Val av mottagare och start kräver användaråtgärd.
- Per logisk mottagare/stereopar: extra delay 0–1000 ms i 5 ms steg, vertikalt reglage och numeriskt värde. Ändring tillämpas under pågående musik utan paus, omstart, FLUSH eller ny session, även vid minskning. Statiskt startargument är inte godkänt. Gemensam protokollklocka krävs fortfarande.
- Minimera gömmer fönstret till systemfältet. Krysset och Exit avslutar processen efter städning. Ingen autostart eller automatisk återanslutning.
- Laptopens högtalare är tysta under aktiv AirPlay. Ändrad ljudroutning ska återställas på stopp, fel och avslut, samt kunna repareras efter processkrasch.
- Återställd ljudroutning är inte samma sak som återanslutning till AirPlay.
- Ingen discovery när minimerad till systemfältet; stoppa frågor/lyssnare utan att stoppa befintligt ljud. Varje scanomgång slutar efter högst 60 s utan automatisk minimering/återkommande scan. Samma diskreta knapp stoppar med spinner eller startar om med omstartsikon. Separat cancellation, historisk liststatus och inga dubbla loopar; DISC-03/04 och ADR 0005.

## Teknisk ärlighet och gränser

- Testdubblar är tillåtna i tester och tydligt märkt utvecklingsläge, inte som bevis för nätverk, ljud eller högtalarstöd. Ingen UI-simulering får beskrivas som fungerande AirPlay.
- En anslutning via äldre RAOP ensam verifierar inte AirPlay 2 multiroom eller HomePod-stereopar.
- Kopiera inte tredjepartskod före licensgranskning och commit-pinning. Skript får inte ladda ned och köra okända binärer utan verifierad källa.
- Installera inte en drivrutin utan verifierad utgivare, licens, signering, tydligt installationsflöde och uppmätt återställning. Användaren tillåter att en drivrutin används; det är inte ett krav på en viss produkt.
- Logga inte ljudinnehåll, PIN, sessionsnycklar eller autentiseringshemligheter. Skydda sparade nycklar med Windows DPAPI.
- Ljudfångst som Windows blockerar för skyddat innehåll ska hanteras som en begränsning, inte kringgås.
- Följ sandboxregler. `C:\Git` och nätverk kan kräva `require_escalated`; tidigare sandboxfel bevisar inte att GitHub-token eller SDK saknas.
- Ingen produktionsklar release före alla slutgiltiga hårdvarugater. Oberoende delarbete får fortgå när en viss hårdvarukontroll väntar, men kravet och statusen får inte döljas.

## Product language — direct user decision, 2026-10-25

Use English for all UI text, status/errors, tooltips, accessibility names, diagnostics, code identifiers/comments and tests. Earlier Swedish-UI requirements are superseded by [ADR 0006](docs/decisions/0006-english-product-language.md). Preserve user/network receiver names exactly and historical review/handoff quotations. Coordination with the user remains Swedish.

## Latest continuation decision — direct user decision, 2026-10-26

The user approved continuing P03 when P02 is complete. Finish exact local source review, the
coder’s subsequent same-SHA final handoff, conductor publication, current-head CI, independent
final stage approval and actual P02 merge first. Then proceed to P03 under its contract at the
conductor’s stage transition. The previous mandatory pause BEFORE P03 and nighttime restriction
are superseded; historical evidence remains. Concrete audible playback still needs explicit
readiness for that particular test through the conductor. No automatic connection/reconnection
or public release is authorized. Coder/reviewer remain local-only; all user questions go through
the conductor. See [ADR 0009](docs/decisions/0009-continue-p03-after-p02.md).
