# ADR 0001 – RoomFlow v1 och arbetsmodell

Datum: 2026-10-25. Status: beslutad genom användarens svar; motorval och distributionslicens kvarstår.

Arbetsordningen preciseras och äldre motstridiga rollregler ersätts av [ADR 0004](0004-local-review-before-publication.md): lokal granskning före kodbyggarens slutliga handoff, därefter enbart konduktörens GitHub-publicering och merge med tillämpliga gater.

## Beslut

- Eget projekt RoomFlow under C:\Git och personliga GitHub-kontot mrklintan, separat från QuickPlay.
- Privat repo initialt. Ingen publik release innan publiceringsbeslut/licens är fastställt.
- C#/.NET 10 och Windows 11 x64; medföljande runtime. WPF är initialt GUI-val. Native/Rust/C++-motor tillåten efter verifiering.
- Windows systemljud som enda v1-källa; HomePod-stereoparet Högtalare Par i Vardagsrum är primärt mål.
- Kryssval av flera mottagare samt individuell och gemensam volym. Master som bevarande faktor är ett uttryckligt dokumenterat designval, inte ett ordagrant användarcitat.
- Minimera till systemfältet, krysset avslutar. Ingen autostart/återanslutning i v1.
- Tysta lokala högtalare; drivrutin får användas om behövligt, med verifierad distribution och återställning.
- Konduktör + separat kodbyggarchatt + separat oberoende granskningschatt. Filbaserade kontrakt och handoff per steg.
- En PR per etapp, konduktörsmerge efter oberoende godkännande av aktuell head och relevanta kontroller. Korrigeringsloop tills godkänt eller konkret blockerare.

## Konsekvenser

Ingen kandidat får påstås stödja stereoparet utan egen verifiering. Tidig hårdvarugate prioriteras. Om nätverk eller hårdvara väntar får oberoende delar fortgå på egna kontrakt, medan blockerade krav står öppna. Musikreferensen används genom Windowsuppspelning och distribueras inte med projektet.

## Öppna ADR-frågor

AirPlay-motor/licens, routinglösning/drivrutin, stereoparsidentifiering, detaljval för IPC och slutlig distributionslicens.
