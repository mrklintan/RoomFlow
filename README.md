# RoomFlow

Windows 11 x64-app som skickar Windows uppspelningsljud till valda AirPlay 2-mottagare, inklusive ett HomePod-stereopar och flera rum.

**Status: utveckling pågår. Inget stöd för verklig uppspelning är ännu verifierat.**

- C# och .NET 10, med medföljande runtime.
- Kryssval av mottagare, individuell och gemensam volym.
- Individuell extra delay 0–1 000 ms i 5 ms steg, justerbar live utan paus eller omstart.
- Tysta lokala högtalare under överföring och återställd ljudroutning efteråt.
- Minimera till systemfältet; stängningskrysset avslutar appen.
- Ingen autostart, automatisk anslutning eller automatisk återanslutning i v1.

Börja med [produktionsdokumentet](docs/PRODUCTION.md), [etappkontrakten](docs/contracts/STAGES.md) och [AGENTS.md](AGENTS.md). Arbetsstatus finns i `C:\Git\RoomFlow-Coordination\STATE.json` på utvecklingsdatorn; chattminnet är inte projektets sanningskälla.

## GitHub

Repo: https://github.com/mrklintan/RoomFlow. Varje etapp levereras som en egen PR och mergas av konduktören först efter oberoende granskning av aktuell commit och godkända relevanta kontroller.

## Licens och protokoll

RoomFlows egen kod är tills vidare inte licensierad för extern distribution. Tredjepartskod får endast tas in efter dokumenterad licens- och kompatibilitetskontroll. Appen är inte certifierad av Apple. AirPlay är ett varumärke som tillhör Apple.
