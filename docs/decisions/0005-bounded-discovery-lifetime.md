# ADR 0005 – separat, tidsbegränsad nätverksupptäckt

Datum: 2026-10-25. Status: bindande direkta användarkrav DISC-03/04, förmedlade via konduktören.

När appen är minimerad till systemfältet ska ingen discovery ske: stoppa frågor, sökloopar och lyssnare.
Öppning får starta en ny skanningsomgång. Varje omgång slutar senast efter 60 sekunder; detta gäller
skanningen, inte fönstret. Ingen automatisk minimering eller återkommande sökning vid timeout.

En enda diskret knapp visar spinner under scan, där klick stoppar. Samma knapp visar omstartsikon när
scan avslutats/pausats; klick startar ny 60s-omgång. Engelska tooltips och tillgängligt namn följer aktuellt
kommando. Inga separata stora stop/restartknappar eller framträdande overlay för discovery.

Application äger en testbar ReceiverDiscoveryController med TimeProvider-baserad deadline, separat
cancellation och serialisering. Pause/timeout måste avsluta den asynkrona discoveryiteratorn och dess
lyssnare. Snabba klick/visibility-växlingar får inte ge parallella sökningar. Idempotent Resume under pågående
omgång förlänger inte dess deadline. Efter timeout krävs manuell omstart eller faktisk återöppning.

UI-leverans får inte hålla iteratorn eller kommandolåset kvar vid paus, deadline eller avslut. Även
listans nollställning inför en ny omgång ingår i samma avbrytbara livscykel. Varje omgång ger sin
egen DiscoveryDelivery: köade Dispatcher-anrop använder dess cancellation-token och gör alla
liständringar genom TryApply på UI-tråden. Vid cancellation eller återkallad leverans avvisas
uppdateringen, också om den gamla callbacken släpps först efter en ny omgång. TryApply omfattar
enbart korta synkrona listmutationer, aldrig väntan, I/O eller controllerkommandon. Controllern kan
sluta invänta en leverans, städa transporten och observera ett eventuellt sent callbackfel separat.
En ny omgång startar först när föregående iterator städats. Deterministiska R02-regressioner med
verklig controller/discovery och syntetisk transport prövar blockerad leverans, sen mutation,
paus/deadline/avslut och en oberoende aktiv testljudsession; inga sockets eller ljud används där.

Paus och timeout behåller tidigare observerad lista och visar att den är historisk. De skickar inga falska
Removed/offline-signaler. En ny scan bygger en färsk observationslista, separat från aktiva ljudmottagare.
Upptäckten äger aldrig ljudsessionen: aktiv RTP, RTSP, PTP och nödvändig keepalive fortsätter. Scan-stop,
scan-start och timeout får varken stoppa eller starta ljud. Mocktester belägger endast denna separation i
applikationslogiken; verkligt bibehållet ljud och paketfrånvaro måste verifieras när ljudkedjan finns.

P02 levererar controller, deterministiska deadline-/livscykeltester och en minimal gemensam knapp i WPF.
P06 kopplar riktiga trayhändelser och prövar spinner/tooltip/tangentbord samt avsaknad av discoverypaket
under minimering. P07 gör regression vid upprepade byten, nätverkstapp och aktivt ljud. P02 påstår ingen
färdig trayfunktion. CLI-diagnostiken begränsas till 3–60 s och har ingen automatisk återstart.

Separat rättning av P02-R01: nätverksadaptrar kontrolleras varje sekund utan att skicka frågor. Planner
gör initial fråga och fördubblar obesvarad/browse-retry (1, 2, 4 … högst 3600 s); faktisk appscan avslutas
ändå vid 60 s. Kända RR förnyas vid 80/85/90/95 procent av TTL med 0–2 procent jitter; färska svar
undertrycker onödiga SRV/TXT/adressfrågor. Known answers använder återstående TTL, utan cache-flush-bit.
Långa listor delas i begränsade TC-markerade fortsättningspaket enligt RFC 6762 §7.2. Ändrad adapter/
adresssignatur ger ny nätverksrevision, rensad gammal cache och ny fråga. Gamla köade paket tillhör sin
revision och får inte återfylla den nya cachen. Detta ändrar inga ljud- eller synkkrav.
