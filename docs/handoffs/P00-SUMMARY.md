# P00 – godkänd kravbas och överlämning till P01

Historisk sammanfattning av den dåvarande P00/P01-övergången. Arbetsordning och roller nedan ersätts
för fortsatt arbete av [ADR 0004](../decisions/0004-local-review-before-publication.md): lokal källgranskning,
kodbyggarens efterföljande slutliga handoff och sedan konduktörens publicering/CI/merge. Äldre historik
ger inget push- eller PR-mandat åt kodbyggaren.

P00:s dokumentkontrakt godkändes av den oberoende granskarrollen på full head
`00a3bfa1359a4fff9bbfa82cc16513dac44d5d93`. Konduktören squash-mergade
[PR #1](https://github.com/mrklintan/RoomFlow/pull/1) den 25 oktober 2026 till main
`1668c76eef21bc45f4a01cf3224057805dbbf44d`. P01 utgår från denna bas.

Beslut enligt ADR 0001/0002: Windows 11 x64, C#/.NET 10 med medföljande runtime,
Windows systemljud, befintligt HomePod-stereopar som en logisk mottagare, multiroom,
individuell/mastervolym, tyst laptop och säker routingåterställning. Minimera ska gå
till systemfältet; krysset/Avsluta ska avsluta. Ingen autostart, autoanslutning eller
automatisk återanslutning. Per mottagare krävs extra delay 0–1000 ms i 5 ms steg,
vertikalt reglage och synligt ms-värde. Ökning/minskning ska ske live utan paus,
FLUSH, omstart, avsiktlig tyst lucka eller ny session. P05D har egen PR och ljudgate.

Godkännandet gäller dokument och arbetsflöde. Inga mottagare, verkliga ljudfunktioner,
stereokanaler, multiroom, routing eller live-delay godkändes genom P00. Motor-, routing-
och distributionslicensbeslut återstår till respektive etapp. Musikreferensen ska
användas genom vanlig Windowsuppspelning och får inte kopieras till repo/paket.

Beständigt granskningsunderlag finns lokalt i samordningsarkivet: granskningen
`reviews/P00-20261025T172015Z-00a3bfa-review.md` och konduktörens handoff
`handoffs/P00-20261025T172055Z-00a3bfa-conductor.md`. Handoffens dåvarande
OPEN/awaiting-status är historisk; verifierad merge ovan är nästa övergång.
P00-N01 hanterades med en ny fullständig handoff; originalet bevarades. P00-N02
kompletteras i P01 genom att lägga DELAY-04 i P07:s korta kontraktslista.

Kodbyggaren levererar P01 med tester, publishmanifest och ny handoff per full SHA.
Granskaren verifierar aktuell PR-head i egen checkout och skriver rapport utanför
kodbranchen. Konduktören äger merge och samordningsstatus. Roller/checkouts och
spårbar rapport ger oberoendet; GitHub-godkännande från samma personliga konto är
inte ett oberoende kontogodkännande.
