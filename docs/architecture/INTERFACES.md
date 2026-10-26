# Modulkontrakt

Designkontrakt för P01. Exakta C#-signaturer etableras i P01; förändringar av betydelse kräver ADR och omprövning av berörda tester.

## Datamodell

- `ReceiverId`: stabil och protokollhärledd identitet. DisplayName får ändras och är inte en primärnyckel.
- `ReceiverDescriptor`: ID, displaynamn, adresser, annonserade portar, typ, råa/parsade kapabiliteter och senast sedd. Okända fält bevaras eller ignoreras säkert.
- `LogicalReceiver`: en styrbar mottagare, eventuellt ett befintligt stereopar; medlems-ID:n och gruppkälla redovisas när de är kända. Osäker gruppering ska inte presenteras som säker.
- `AudioFormat`: samplerate, kanaler, sampletyp och kanalordning. Ingen implicit konvertering mellan float/PCM eller endianordning.
- `AudioFrame`: sekvens, gemensam sampleposition/tidsstämpel och ägd/leased buffer med entydig livstid.
- `SessionSnapshot`: fas, valda/aktiva mottagare, fel, routingägarskap och statistik. Begärt tillstånd skiljs från bekräftat.
- `VolumeState`: individual 0–100, master 0–100, beräknad effective, begärd/bekräftad nivå.
- `ReceiverDelay`: validerad 0–1000 ms i 5ms-kvantum; användarkompensation utöver protokolltiming, gemensam för ett logiskt stereopars kanaler.
- `DelayState`: requested, applied, transition-state och eventuell felorsak per stabil mottagaridentitet. Inga påståenden om tillämpat värde enbart från en lyckad UI-setter.

## Tjänster

P02 preciserar upptäcktsmodellen genom [ADR 0003](../decisions/0003-discovery-and-engine-gate.md):
`ServiceAdvertisement` bevarar adapter, SRV-port, adresser, TXT och TTL lokalt. `ReceiverIdentityEvidence`
skiljer annonserat deviceid/RAOP-prefix från tillfällig observation utan stabilt ID. Sådan observation får inte
användas som beständig mottagarnyckel. `ReceiverCapabilities` bevarar hela gruppfält och annonserade bits;
de bevisar inte fungerande transport. `ReceiverGrouping` skiljer single/advertised/incomplete/conflicting.
`StereoConfirmed` förblir false tills separat motor/hårdvarubevis finns. Råa DTO:er får aldrig användas direkt
som supportexport; `DiscoveryReport.Sanitize` producerar en separat positivt filtrerad modell.

| Gränssnitt | In-/utdata | Kontrakt |
|---|---|---|
| IReceiverDiscovery | Avbrytbar ström av tillagda/ändrade/borttagna annonser | Ingen parkoppling eller ljudstart; begränsa parserstorlek; hantera IPv4/IPv6/adaptrar |
| IAirPlayEngine | Capabilities, Pair, PrepareGroup, SendAudio, SetVolume, SetReceiverDelay, Stop | Redovisa delad tidslinje/stereo och live delay. SetReceiverDelay sker under pågående session utan paus/FLUSH/omstart; rapportera requested/applied. Ingen automatisk återanslutning |
| ISystemAudioCapture | Start(format/endpoint), AudioFrame, Stop | Bounded köer, monotona positioner, rapportera format-/enhetsbyte |
| IAudioRouting | Prepare, Commit, Restore, Recover | Atomisk journal, ägarskap och idempotent återställning; ingen AirPlay-anslutning |
| ISessionCoordinator | Start(selection), Stop, Close, snapshots | Serialisering, cancellation, rollback, ingen aktivitet före användarens Start |
| ICredentialStore | Load/Save/Delete per mottagaridentitet | DPAPI CurrentUser, inga hemligheter i DTO/loggar |
| IDiagnostics | Bounded logg, sanerad manuell export | Inget ljudinnehåll, hemligheter eller dold uppladdning |
| IReceiverDelayController | ReceiverId, requested offset, observed applied offset | Senaste målvärde gäller, begränsade köer/buffertar, kontinuerlig övergång vid ökning och minskning; ändrar inte andra mottagares offset |

## Upptäcktens separata livscykel

DISC-03/04: `ReceiverDiscoveryController` i Application äger en separat discovery-CTS, TimeProvider/deadline
och serialiserade Resume/Pause/Toggle/Dispose. Ett startat varv får högst 60 s. Paus/timeout avbryter iteratorn
och väntar på socketstädning; det genererar inte syntetiska Removed/offline-händelser. Observerad lista behålls
med historisk status. En ny omgång börjar från en färsk observation. Controller/VM får inte skriva över aktiva
ljudmottagares sessionstillstånd när discovery är pausad eller återstartas. Ljudsession, RTP/PTP/RTSP och
keepalive har eget ägarskap och cancellation; discovery-stop är inte ISessionCoordinator.Stop.

P02:s VM använder controllern och en gemensam scan-knapp. P06 kopplar verkliga minimera/öppna-händelser
till Pause/Resume och verifierar paketfrånvaro under minimering. Timeout minimerar aldrig fönstret och
startar inte om scan. Engelska tooltip/automation-namn följer knappen; snabb manuell/visibility-växling
får inte öppna samtidiga lyssnare. Se ADR 0005. Transportens adapterkontroll är separat från frågeplanering;
MdnsQueryPlanner använder backoff, TTL-förnyelse och Known-Answer Suppression enligt RFC 6762.

## Processgräns om native motor används

Versionssatt JSON/pipe-protokoll för kommandon/händelser, separerat från binär ljudtransport. Handshake ska ange protokollversion, motorversion, capabilities och PID. Förberedelse, streaming och avslut ska ha separata bekräftelser. Hela JSON-raden får inte växa obundet. Använd användarbunden named pipe med begränsad ACL; ingen oskyddad TCP-kontrollport mot nätet. Hemligheter får inte passera på kommandoraden.

Ägda hjälpprocesser knyts till sessionen och ska avslutas med appen, med definierad relation till eventuell återställningsövervakare. En återställningsprocess får bara återställa egna routingändringar och får aldrig återskapa ljudsessioner. Version mismatch eller saknad motor ger ett begripligt tillgänglighetsfel, inte simulerad framgång.

## Felkontrakt

Använd strukturerade felkoder för DiscoveryUnavailable, PairingRequired/Rejected, UnsupportedReceiver, StereoUnsupported, ClockSyncFailed, CaptureFailed, RoutingFailed, EngineExited och RestoreFailed. Användaren får begriplig engelsk text. Teknisk diagnostik innehåller sanerade detaljer. Avbrytning är ett normalt utfall och ska inte rapporteras som okänd krasch.

## P03 nonactivating helper and pair foundation

See [ADR0010](../decisions/0010-owned-helper-preuse-design.md) for the proposed owned-helper/pre-use design
and [P03 foundation](../development/P03-FOUNDATION.md) for implementation boundaries. The managed packet codec,
reservation/preflight seam and stereo acknowledgement barrier are not wired to the app. No launcher, native
permit, device transport or credential backend is implemented; existing core service signatures and runtime
capability flags are unchanged. Native use requires independent design acceptance and a separate assignment.
