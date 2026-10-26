# Kravregister

Language decision, 2026-10-25: the user requires English for all product UI, status/errors, tooltips/accessibility names, diagnostics, code identifiers/comments and tests. This supersedes earlier Swedish UI requirements. Preserve receiver names supplied by the user or network exactly. Historical review/handoff quotations remain unchanged; user coordination may remain Swedish. See [ADR 0006](../decisions/0006-english-product-language.md).

Alla krav är beslutade för v1 om inget annat anges. Implementerat, automatiskt verifierat och verifierat med riktig utrustning är skilda statusar. Täckningen rapporteras per etapp; kommande krav behöver inte vara uppfyllda för P01, men får inte beskrivas som färdiga.

Current delivery scope, direct user decision 2026-10-26: personal/private use by the user
alone. LIC-01's P02 motor-choice assessment is scoped explicitly in
[ADR 0008](../decisions/0008-private-openair-mf-engine.md), retaining pins/notices and the
private incorporation/use analysis. No rights to deliver a combined package to others are
claimed verified; reassess before any future outside recipient or license change. P08's
actual package audit remains. Possible future MIT for own code does not relicense GPL parts
or the whole combined delivery. This clarifies scope, not an unrecorded LIC-01 waiver,
runtime/hardware pass or readiness for playback.

| ID | Bindande krav | Primär verifiering | Gate |
|---|---|---|---|
| PLAT-01 | Windows 11 x64; app i C# och .NET 10; native motor tillåten | Projektfiler, build, runtimeprov | P01/P08 |
| DIST-01 | Medföljande .NET 10-runtime; ingen separat SDK/runtime hos användaren | Publish-inspektion och ren maskin | P01/P08 |
| SRC-01 | Allt vanligt Windows uppspelningsljud från vald systemendpoint fångas | WASAPI integration, verklig musikuppspelning | P03/P04 |
| SRC-02 | Ingen egen filspelare eller val av källapp krävs i v1 | Scope och UI | P06 |
| DISC-01 | Upptäckt via verklig DNS-SD/mDNS; port och förmågor läses | LAN-probe och fixtures | P02 |
| DISC-02 | Stabil identitet; AirPlay/RAOP-annonser dedupliceras; inget namn antas vara unikt | Fixtures och verklig inventering | P02 |
| DISC-03 | Ingen discovery när appen är minimerad till systemfältet: frågor, sökloopar och lyssnare stoppas; öppning får starta en ny begränsad omgång. Aktiv ljudsession/RTSP/RTP/PTP/keepalive fortsätter; paus ger inget falskt offline och snabba växlingar inga dubbla loopar | Separat avbrytbar discoverylivscykel och deterministiska tester; verkligt tray-/nätverksprov och regression | P02 grund/P06/P07 |
| DISC-04 | Varje skanningsomgång slutar efter högst 60 s utan automatisk minimering eller återkommande sökning. Tidigare lista bevaras och märks som observation. En diskret gemensam knapp: spinner under sökning, klick stoppar; omstartsikon när klar/stoppad, klick startar ny 60s-omgång. Engelska tooltips/tillgängligt kommandonamn; ingen ljudsession påverkas | TimeProvider/deadline-tester, manuell stopp/omstart, snabba klick och GUI-/nätverksregression | P02 grund/P06/P07 |
| PAIR-01 | Parkoppling vid behov, avbrytbar, krypterad session och skyddade nycklar | Protokollprov och nyckellagringsprov | P03 |
| STEREO-01 | Vardagsrum/Högtalare Par spelar verklig vänster/högerstereo som befintligt HomePod-par | Vänster/högertest och användarbekräftelse | P03 |
| GROUP-01 | Befintligt stereopar visas och styrs som en logisk mottagare utan dubbla val av samma par | Verklig inventering och UI/protokollprov | P02/P05/P06 |
| MULTI-01 | Kryssval av flera logiska mottagare | UI och applikationstest | P05/P06 |
| MULTI-02 | Samma ljud över delad tidslinje till minst två logiska mottagare | Verkligt flerumstest, mätning/lyssning | P05 |
| VOL-01 | Individuell nivå 0–100 per logisk mottagare | Matematiskt kontrakt och faktisk mottagare | P05 |
| VOL-02 | Gemensam gruppfaktor; effective=round(individual*master/100); individuella nivåer bevaras | Kontraktstest och faktiskt flerumstest | P05 |
| VOL-03 | Ingen osäker volymhöjning vid start; bekräftad och begärd nivå skiljs åt | Motorintegration och hårdvara | P05 |
| DELAY-01 | Extra delay per logisk mottagare/stereopar 0–1000 ms i 5 ms steg; vertikalt reglage, numeriskt värde och tangentbord | Värdevalidering, UI och faktisk mottagare | P01/P05D/P06 |
| DELAY-02 | Ökning och minskning tillämpas live under musik utan paus, FLUSH, omstart, avsiktlig tyst lucka eller ny session | Kontinuerlig signal, motorlogg och verkligt lyssningsprov | P05D |
| DELAY-03 | Individuell extra delay bevarar gemensam protokolltidslinje, kanaler och oförändrade mottagare; begärt/tillämpat värde särskiljs | Signal-/timingprov och verklig multiroom | P05D |
| DELAY-04 | Begränsade buffertar och senaste-värde-hantering vid snabba reglageändringar; lokalt sparat per stabilt ID utan autoanslutning | Stress-/persistenstest och hårdvara | P05D/P07 |
| ROUTE-01 | Laptopens högtalare är tysta medan fjärrljud hörs | Verklig musik på laptop och mottagare | P04 |
| ROUTE-02 | Routing återställs efter Stop, Close, anslutningsfel och sista förlorade mottagare | Verkliga felprov och felfixtures | P04/P07 |
| ROUTE-03 | Processkrasch har testad återställningsväg; senare användarändringar skrivs inte över | Kill-prov, journalprov, ägarskapstest | P04/P07 |
| LIFE-01 | Minimera gömmer till systemfältet; Open visar samma fönster | Verkligt GUI-prov | P06 |
| LIFE-02 | Krysset och Exit stänger app, ikon och ägda hjälpprocesser efter städning | Verkligt process-/GUI-prov | P06 |
| LIFE-03 | Ingen autostart, autoanslutning eller automatisk återanslutning | Startup-/nätverksfelprov | P01/P06/P07 |
| LIFE-04 | Start/Stop/Close är serialiserade och avbrytbara; ingen dubbel session | Konkurrens- och felinjektionstest | P01/P07 |
| UX-01 | Engelskt UI enligt användarbeslut 2026-10-25, tangentbord, tillgängliga namn, 100–200% DPI | GUI-/tillgänglighetsprov | P06 |
| FAIL-01 | Tydliga fel; tappad mottagare återansluts inte; andra får fortsätta säkert | Motor-/applikationstest och hårdvara | P05/P07 |
| OBS-01 | Sanerade, avgränsade loggar, tydlig status och manuell diagnostikexport | Logg-/exportprov | P07 |
| SEC-01 | Inga ljudinspelningar/telemetri; nycklar DPAPI; inga hemligheter i loggar | Kodinspektion och negativa tester | P03/P07 |
| LIC-01 | Låsta beroenden, bevarade notices och verifierad distributionsrätt | SBOM/notice-granskning | P02/P08 |
| QUAL-01 | Två timmar verklig stabil uppspelning och verifierad multiroomsynk | Logg och användarprov | P07/P08 |
| GOV-01 | Lokal kodning/test → konduktör → lokal oberoende granskning/rättningsloop → källgodkännande → kodbyggarens slutliga handoff för samma SHA → konduktörens push/PR → CI/etappgater → konduktörens merge. Kodbyggaren publicerar inte; varje källändring kräver ny loop | Lokala commits, review med fas/full SHA, efterföljande slutlig handoff, identisk PR-head och relevanta gröna CI-/etappkontroller; ADR 0004 | Alla |
| MEM-01 | Arbets-/återstartsnotis med full SHA, evidens och nästa steg vid varje övergång; separat slutlig publiceringshandoff först efter oberoende källgodkännande, utanför kodbranchen utan ändrad SHA | Filernas typ, datum, full SHA och referens till faktisk godkänd review | Alla |
| MEM-02 | Nystartad session kan återuppta från krav, STATE, ADR och handoff | Praktiskt återupptagningsprov | P00/P07 |

Hårdvarubevis får inte ärvas från tredjeparts README. Där ett krav berör flera etapper ska varje etapp redovisa sin avgränsade del och slutgaten stänga återstoden.

`APPROVED_FOR_PUBLICATION` avser lokal källgranskning för överföring till privat GitHub-repo. Slutlig etappstatus `APPROVED` kräver även tillämplig CI och hårdvaruacceptans. Väntande gater redovisas som väntande; denna arbetsordning ändrar inte kraven på verklig stereo, multiroom, kontinuerlig live-delay eller routing. Alla användarfrågor går via konduktören.
