# P01 – byggbar grund

P01 innehåller kontrakt, livscykel, ett svenskt WPF-fönster och Windows-CI. Upptäckt,
parkoppling, ljudöverföring, live-delay, Windowsljud och routing är **inte implementerade**.
Normal app visar en tom mottagarmodell och tydlig tillgänglighetsstatus. Inga nätverks-
eller routingoperationer körs vid start. Starta/Stoppa är inaktiva. Krysset och Avsluta
avslutar via koordinatorn. Minimera-knappen är tillfälligt avstängd; systemfält,
responsiv layout och full DPI/tangentbords-/skärmläsaracceptans hör till P06.

## Bygga och verifiera

Windows 11 x64, .NET SDK 10.0.402 och PowerShell 7 används lokalt. CI kör Windows Server
2025 för byggkontroller; det ersätter inte Windows 11- eller ren-maskin-acceptansen.
Kör från repots rot:

```powershell
pwsh -NoProfile -File tools/Validate.ps1
```

Skriptet kör låst restore, Release-build, xUnit-kontraktstester, explicit self-contained
win-x64-publish, runtime-/PE-inspektion samt lokalt WPF-start/stängningsprov. Varje
körning får en ny katalog under `artifacts/validation-<UTC>/`; inga tidigare prov raderas.
`artifacts/latest-validation.json` pekar på senaste lyckade körning. Evidensen innehåller
kommandon, exitkoder, SDK-info, TRX, fullständigt SHA-256-filmanifest, runtimeversioner,
beroendeförteckning och Git-SHA inklusive markering om arbetskatalogen var smutsig.
CI hoppar uttryckligen över GUI-provet. Publicerad mapp är ett osignerat utvecklingsbygge,
inte slutdistribution. P08 kräver separat prov på Windows 11 utan installerad .NET.

SDK väljs med `global.json`: 10.0.402, `latestPatch`, inga förhandsversioner. Enbart
nyare patchar inom 10.0.4xx tillåts; ingen automatisk övergång till nytt feature-band.
CI installerar angiven SDK genom `global-json-file`, och skriptet kontrollerar vald
version. Runtimeversion följer SDK:ns runtime pack och redovisas i manifestet. En ny
SDK-patch kräver nytt bygge och verifiering. NuGet har exakta direkta testpaketversioner,
incheckade `packages.lock.json` och `--locked-mode`. Appens moduler saknar externa
paketreferenser. GitHub Actions är låsta till fullständiga commit-ID:n. SDK-policy och
explicit self-contained följer [Microsofts SDK-dokumentation](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json)
och [publishdokumentation](https://learn.microsoft.com/en-us/dotnet/core/deploying/).

## Kodgränser och testbevis

- Core: immutabla mottagar-ID:n/urval, ljudformat/ägd frame-kopia, volym och delay,
  strukturerade fel och tjänstekontrakt. Inga UI-, nätverks- eller COM-referenser.
- Application: en pipeline per uttryckligt Start. Dubbla startkommandon delar pågående
  start. Stop/Close avbryter förberedelse och väntar innan Stop/Restore. Cancel av en
  Stop/Close-väntare lämnar städningen igång. Misslyckad städning spärrar ny Start tills
  användaren uttryckligen upprepat Stop. Close stänger permanent för nya starter.
- AirPlay/WindowsAudio: explicit otillgängliga adapterskelett; inga simulerade framgångar.
- App: svensk statisk MVVM-vy och fönsterlivscykel. Inga sparade val eller autostart.
- Tests: tydligt märkta testdubblar för konkurrens/avbrytning/rollback och matematik.
  Dessa är aldrig bevis för högtalare, synk, verklig routing eller ljudkontinuitet.

`ISessionPipeline` är en intern applikationsgräns för en kommande sammansatt motor-
och routingadapter. Den gör livscykeln testbar innan protokollval. Varje operation måste
respektera cancellation och cleanup måste vara idempotent efter partiell initiering.
P01 har ingen watchdog eller timeout för en motor som bryter detta kontrakt. Dessa
felprov och en hård återställningsgräns hör till P04/P07.

Volym använder `round(individual * master / 100)` med halva steg bort från noll.
Begärd och bekräftad nivå skiljs åt; masterändringar bevarar individuell nivå.

## Delaytillägg från konduktören

Användarkrav mottaget 2026-10-25: extra delay per logisk mottagare/stereopar, 0–1000 ms
i exakt 5 ms steg, vertikalt upp/ned-reglage med synligt ms-värde. Kompensationen ligger
utöver gemensam protokolltiming. `ReceiverDelay` avvisar ogiltiga värden utan avrundning.
`DelayState` skiljer begärd och tillämpad offset, övergångsstatus och felorsak per
stabilt mottagar-ID. `IReceiverDelayController` finns
på applikations- och motorgränsen med cancellation. Ändringen ska ske live utan paus,
flush, omstart, frånkoppling eller ny session, även vid minskning. `ContinuousLiveDelay`
är en explicit motorförmåga och är false i P01. Funktionen nekas med
`LiveDelayUnsupported`; den emuleras aldrig med en sessionsomstart. Tillämpad nivå får
bara bekräftas när motorn verkligen genomfört övergången. Live-ljud hör till P05D och
reglage till P06 enligt ADR 0002. Snabba ändringar ska använda senaste mål med
begränsade köer/buffertar; de ändrar inte andra mottagares offset.

## Kravspårning för denna etapp

| Krav | P01-bevis | Kvarvarande gate |
|---|---|---|
| PLAT-01 | .NET 10/WPF, win-x64-apphost, lokal Release-build | P08 ren Windows 11 |
| DIST-01 | self-contained publish, runtimefiler och hashmanifest | P08 ren maskin/ZIP |
| LIFE-03 | ingen startupaktivitet, tester och explicit saknad motor | P06/P07 nätverksfel och UI |
| LIFE-04 | avbrytning/serialisering/rollback med testdubblar | P04/P07 verkliga resurser/fel |
| VOL-02 | matematisk faktor och bevarade individuella nivåer | P05 faktisk volym |
| DELAY-01 | intervall, kvantum, requested/applied, gränssnitt | P05D liveövergång; P06 UI |
| MEM-01 | ny lokal handoff per full head | varje övergång |
| GOV-01 | egen branch/PR, CI, oberoende granskning | konduktörens merge |

Inget av ovanstående stänger någon hårdvarugate. DPAPI/diagnostik har enbart gränssnitt;
ingen nyckellagring eller loggexport utges för implementerad.
