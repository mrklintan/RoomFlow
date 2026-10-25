# RoomFlow

Windows 11 x64-app som skickar Windows uppspelningsljud till valda AirPlay 2-mottagare, inklusive ett HomePod-stereopar och flera rum.

**Status: utveckling pågår. Inget stöd för verklig uppspelning är ännu verifierat.**

- C# och .NET 10, med medföljande runtime.
- Kryssval av mottagare, individuell och gemensam volym.
- Individuell extra delay 0–1 000 ms i 5 ms steg, justerbar live utan paus eller omstart.
- Tysta lokala högtalare under överföring och återställd ljudroutning efteråt.
- Minimera till systemfältet; stängningskrysset avslutar appen.
- Ingen autostart, automatisk anslutning eller automatisk återanslutning i v1.
- Nätverkssökning i högst 60 sekunder per omgång och ingen skanning när minimerad. En gemensam diskret knapp stoppar/startar om sökningen; ljudsessionen påverkas inte. Fönstret minimeras inte automatiskt.

Börja med [produktionsdokumentet](docs/PRODUCTION.md), [etappkontrakten](docs/contracts/STAGES.md) och [AGENTS.md](AGENTS.md). Arbetsstatus finns i `C:\Git\RoomFlow-Coordination\STATE.json` på utvecklingsdatorn; chattminnet är inte projektets sanningskälla.

## GitHub

Repo: https://github.com/mrklintan/RoomFlow. Kodbyggaren implementerar och testar lokalt och lämnar till konduktören, som skickar till den oberoende granskaren. Rättningar loopas lokalt via konduktören tills exakt källcommit är godkänd. Därefter skriver kodbyggaren en slutlig handoff för samma fulla SHA; först då publicerar konduktören etappens kod/PR till GitHub.

Kodbyggaren får inte pusha eller hantera PR. Alla användarfrågor går via konduktören. Källgodkännande för publicering är separat från etappacceptans: merge kräver även gröna relevanta CI-kontroller och uppfyllda etappgater. Vid kodändring efter granskning, även en CI-fix, upprepas lokal granskning och slutlig handoff före ny publicering. Se [ADR 0004](docs/decisions/0004-local-review-before-publication.md). Publik release kräver fortfarande separat beslut och samtliga slutgater.

## Licens och protokoll

RoomFlows egen kod är tills vidare inte licensierad för extern distribution. Tredjepartskod får endast tas in efter dokumenterad licens- och kompatibilitetskontroll. Appen är inte certifierad av Apple. AirPlay är ett varumärke som tillhör Apple.
