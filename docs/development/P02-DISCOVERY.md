# P02 – upptäckt och lokal diagnostik

Kör från repoets rot efter `dotnet restore RoomFlow.slnx --locked-mode` och Release-build:

```powershell
dotnet run --project tools/diagnostics -c Release --no-build -- scan --seconds 20 --output C:\Temp\roomflow-sanitized.json
```

Målmappen måste finnas och filen vara ny. Valfri `--raw-output` kräver en ny fil utanför alla Git-träd
och sökvägar med reparse points. Rårapporten innehåller lokala namn, adresser och identifierare och får
inte delas eller läggas i repo/CI. Standardexporten ersätter alla sådana värden, inklusive model/software
och gruppvärden, med alias som bara gäller i den rapporten. Okända TXT-nycklar och deras värden utelämnas.
Grupprelationer och kända fältnamn behålls. Rapporten laddas aldrig upp av programmet.

Kommandot accepterar 3–60 sekunder; Ctrl+C avbryter och sparar aktuell observation. Exit 0 betyder
att skanning/export slutfördes med något anslutet mDNS-gränssnitt, inte ljudstöd. 2 = argument, 3 =
transport/gränssnitt, 4 = exportfel. Kontrollera statistik för bortfall, fel och kapacitetsgräns även vid 0.

Appen använder samma verkliga upptäckt vid start, med separat ReceiverDiscoveryController och 60s-deadline.
En diskret gemensam knapp visar spinner/stopp under scan och omstartsikon/ny-60s när avslutad. Ingen
automatisk minimering eller återkommande scan. Paus/timeout behåller listan märkt som tidigare observationer;
manuell omstart börjar en färsk lista. P06 kopplar verkliga trayhändelser till den testbara Pause/Resume-vägen.
Aktivt ljud har separat livscykel och påverkas inte av discoverykommandon. Listan visar annonserade logiska mottagare och
osäker gruppstatus, utan sparat val eller ljudanslutning. Start/Stop är fortsatt inaktiva eftersom
motorintegration inte ingår i P02. Stängning avbryter discovery och städar sockets; slutligt UI/systemfält
tillhör P06. Mottagaruppgifter får inte hårdkodas från den enskilda inventeringen.

Fördröjd UI-leverans får inte fördröja paus, 60s-deadline eller avslut. Controller väntar avbrytbart
både på ny observationslista och på ändringsleverans. Dispatcher får omgångens cancellation-token;
listmutationer sker dessutom via dess DiscoveryDelivery.TryApply, som avvisar sena uppdateringar
från avslutade omgångar. Callbacken ska bara köa arbete och returnera sin Task utan blockerande
väntan; mutationens korta synkrona del får inte anropa controllerkommandon. Se ADR 0005 och
DiscoveryDeliveryTests för syntetiska regressioner av R02, inklusive sen listnollställning.

## Gränser och beteende

- UDP IPv4 224.0.0.251 och IPv6 ff02::fb:5353 på aktiva multicastadaptrar. IPv6 link-local får scope-ID.
  Adapterkontroll varje sekund skickar inga frågor. Första frågan fördröjs slumpmässigt 20–120 ms.
  Frågeplaneraren använder initial fråga och exponentiell
  retry 1, 2, 4 … högst 3600 s för browse/obesvarade beroenden, separat från appens 60s-maxgräns.
  Färska kompletta poster återfrågas inte som beroenden förrän TTL-förnyelse vid 80/85/90/95 procent
  med 0–2 procent jitter. Known answers med minst halva ursprunglig TTL kvar följer relevanta frågor,
  med återstående TTL och utan cache-flush; långa svarlistor använder TC-markerade fortsättningspaket.
  Inga brandväggsändringar sker.
- Högst 9000 bytes/datagram, 128 resource records, 32 inkommande frågor, 255 bytes expanderat namn,
  128 kompressionssteg, 4096 bytes/64 TXT-nycklar. Strikt UTF-8 i namn, binära TXT-värden kodas lokalt.
  Första TXT-nyckeln vinner vid case-insensitive dubbletter enligt DNS-SD.
- Högst 256 väntande datagram, 2048 cacheposter, 256 projekterade serviceannonser. Begränsningar
  redovisas i statistik. Högst 256 frågebatcher per planeringsvarv, 16 adaptrar och 256 beroenden per
  adapter; högst 4096 retrytillstånd och 2048 RR-förnyelsetillstånd. TTL begränsas till ett dygn.
- Cachen kräver komplett PTR→SRV→TXT→A/AAAA och behåller varje adapters data separat. TTL/borttagning
  innebär att offlineenheter kan kvarstå tills deras annonser löper ut. Förlust av adapter tas bort inom
  nästa adapterkontroll inom en sekund under scan. Ändrad adapter/adresssignatur rensar gammal cache
  och retryplan, och gamla köade paket filtreras med nätverksrevision. Ingen reachability/ping/RTSP
  används för att hävda aktiv ljudtillgänglighet. Under paus är listan historisk, inte ett offlinetest.
- Implementationen är en begränsad tjänstebrowser, inte en full Bonjour-responder: ingen registrering,
  legacy-unicast-DNS, konfliktannonsering eller subtype-browsing. Known-Answer Suppression ingår. Trunkerade,
  överstora eller ogiltiga svar avvisas. Normala inkommande frågor räknas separat som IgnoredQueries.
- Bits 40/41 och tsid/gid är reverse-engineerade annonsuppgifter. Fält eller två matchande modeller
  garanterar inte stöd; osäkra identiteter och konflikter förblir uttryckliga.

## Verifiering

`tools/Validate.ps1` kör låst restore, Release-build, tester, self-contained publish, filmanifest och lokal
WPF-start/stängning. Windows-CI hoppar över GUI-provet. Nya syntetiska tester omfattar trådpaket,
kompression/bounds/fuzz, TTL/goodbye/flush, adaptergränser, IP-scope, deduplicering, grupper, export och
avbrytning. De är automatiska kodbevis. Det separata [LAN-underlaget](../testing/P02-INVENTORY.md)
är discoverybevis. Inget av dessa är ljud- eller användarlyssningsbevis.

## Fast lokal körsökväg för smokeprov

Varje publicering och dess evidens behålls i `artifacts/validation-<UTC>/`. Smoke-App startar däremot
alltid från `artifacts/run/win-x64/RoomFlow.App.exe` i respektive checkout: kodbyggarens fasta sökväg
är `C:\Git\RoomFlow\artifacts\run\win-x64\RoomFlow.App.exe`, granskarens motsvarighet ligger under
`C:\Git\RoomFlow-Review`. Diagnostikappens apphost ligger fortsatt i
`tools/diagnostics/bin/Release/net10.0/RoomFlow.Diagnostics.exe`. Starta inte manuellt från nya
tidsstämplade publishmappar; Windows programspecifika brandväggsregler följer den exakta exe-sökvägen.

Smoke-scriptet tar ett exklusivt fillås för staging och hela appkörningen. En redan körande RoomFlow
från samma checkout stoppar provet utan att processen dödas. Den verifierade publishfilförteckningen
kontrolleras mot källa och staging med exakt antal, sökväg, längd och SHA-256. Gamla runfiler rensas
endast i den fasta runmappen; omdirigeringar och sökvägar utanför den avvisas. Appen startas först efter
godkända hashkontroller. Tidigare evidens skrivs inte över. `smoke-staging.json` kopplar käll-SHA,
ursprungligt publishpaket, manifesthash, runpath och exe-hash; `app-smoke.json` anger faktiskt startad
exe. Om staging eller kontroll misslyckas startas inget program.

`Test-SmokeStaging.ps1` ingår i Validate, även i CI. Dess syntetiska fixturer kör bara `-StageOnly`:
korrekt kopia, gamla filer, ändrad fil, extra fil, path traversal, parallellt lås och oföränderlig
evidens. Detta öppnar inga sockets och är aldrig app-/hårdvarubevis. Det riktiga WPF-provet körs
separat lokalt. Scriptet ändrar inga brandväggsregler, nätverksprofiler eller Windowsnotiser och
skapar ingen generell regel för dotnet.exe. Den fasta sökvägen undanröjer byte av programidentitet
mellan prov; den garanterar inte nätverksåtkomst utan relevanta användarstyrda regler.
