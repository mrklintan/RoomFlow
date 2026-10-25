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

Kommandot accepterar 3–120 sekunder; Ctrl+C avbryter och sparar aktuell observation. Exit 0 betyder
att skanning/export slutfördes med något anslutet mDNS-gränssnitt, inte ljudstöd. 2 = argument, 3 =
transport/gränssnitt, 4 = exportfel. Kontrollera statistik för bortfall, fel och kapacitetsgräns även vid 0.

Appen använder samma verkliga upptäckt vid start. Listan visar annonserade logiska mottagare och
osäker gruppstatus, utan sparat val eller ljudanslutning. Start/Stop är fortsatt inaktiva eftersom
motorintegration inte ingår i P02. Stängning avbryter discovery och städar sockets; slutligt UI/systemfält
tillhör P06. Mottagaruppgifter får inte hårdkodas från den enskilda inventeringen.

## Gränser och beteende

- UDP IPv4 224.0.0.251 och IPv6 ff02::fb:5353 på aktiva multicastadaptrar. IPv6 link-local får scope-ID.
  DNS-frågor skickas var tredje sekund i högst 16 frågors paket. Inga brandväggsändringar sker.
- Högst 9000 bytes/datagram, 128 resource records, 32 inkommande frågor, 255 bytes expanderat namn,
  128 kompressionssteg, 4096 bytes/64 TXT-nycklar. Strikt UTF-8 i namn, binära TXT-värden kodas lokalt.
  Första TXT-nyckeln vinner vid case-insensitive dubbletter enligt DNS-SD.
- Högst 256 väntande datagram, 2048 cacheposter, 256 projekterade serviceannonser. Begränsningar
  redovisas i statistik. Högst 256 utgående frågor per sökcykel. TTL begränsas till ett dygn.
- Cachen kräver komplett PTR→SRV→TXT→A/AAAA och behåller varje adapters data separat. TTL/borttagning
  innebär att offlineenheter kan kvarstå tills deras annonser löper ut. Förlust av adapter tas bort inom
  nästa tresekunderscykel. Ingen reachability/ping/RTSP används för att hävda aktiv ljudtillgänglighet.
- Implementationen är en begränsad tjänstebrowser, inte en full Bonjour-responder: ingen registrering,
  legacy-unicast-DNS, known-answer suppression, konfliktannonsering eller subtype-browsing. Trunkerade,
  överstora eller ogiltiga svar avvisas. Normala inkommande frågor räknas separat som IgnoredQueries.
- Bits 40/41 och tsid/gid är reverse-engineerade annonsuppgifter. Fält eller två matchande modeller
  garanterar inte stöd; osäkra identiteter och konflikter förblir uttryckliga.

## Verifiering

`tools/Validate.ps1` kör låst restore, Release-build, tester, self-contained publish, filmanifest och lokal
WPF-start/stängning. Windows-CI hoppar över GUI-provet. Nya syntetiska tester omfattar trådpaket,
kompression/bounds/fuzz, TTL/goodbye/flush, adaptergränser, IP-scope, deduplicering, grupper, export och
avbrytning. De är automatiska kodbevis. Det separata [LAN-underlaget](../testing/P02-INVENTORY.md)
är discoverybevis. Inget av dessa är ljud- eller användarlyssningsbevis.
