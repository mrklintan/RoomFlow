# P02 – motorjämförelse vid låsta källversioner

Historical comparison: 2026-10-25 pinned candidates. Current private-use conditional choice
is OpenAir/MF under [ADR 0008](../decisions/0008-private-openair-mf-engine.md), dated2026-10-26
and pending review of that decision revision. Its actual MF compile evidence and accepted
planning conditions supersede older open-choice/build-pending statements below. No candidate
is thereby proven as a working runtime satisfying all requirements; original pin comparisons
remain historical evidence.

## Resultat

Ingen av de fyra granskade källversionerna är belagd som en färdig motor för RoomFlows
samtliga krav. OpenAir har ett konkret runtime-offsetkommando, men övergång, återrapportering,
kommandokö och automatisk återanslutning behöver ändras eller verifieras. AirplayFox bygger
på denna Windowsdator men återansluter vid latensändring. OwnTone ändrar inte aktiv offsetsession.
airplay2-rs har användbara gruppfält men en konkret Windowsportningspunkt i ljudkoden.

## Låsta källor och byggstatus

| Källa och full commit | Licens uppgiven i låst källa | Egen byggkontroll och behov |
|---|---|---|
| OpenAir `f874469faf8228f4620abc3cfd3fecc19907bb0a` | GPL-3.0-only enligt Cargo.toml | Windows CI bootstrap build PASS, buildExitCode=0, metadata=0, Rust 1.99.1 / x86_64-pc-windows-msvc, package openair-cli. Committed-lock rerun 40229298843 PASS on RoomFlow 460309f: lockOrigin=RoomFlow pinned, unchanged=true; provenance hash verified. Bootstrap run retained as origin evidence. Binary never run. |
| airplay2-rs `f824007798f71605307384829800273a4dbbcee2` | GPL-3.0-or-later enligt Cargo.toml | Windows CI FAIL, buildExitCode=101, metadata=0, package airplay-client. Ten Unix socket API/type errors in airplay-audio/src/rtp.rs; upstream lock unchanged. Binary never run. |
| AirplayFox `3aad6503e677a93f8558de77f4b53775fe9bfd5f` | MIT enligt LICENSE | **Release-build PASS**, .NET SDK 10.0.402, mål net8.0-windows, 0 fel/varningar. Appen startades inte. NuGet: BouncyCastle, Makaretu.Dns.Multicast, NAudio, plist-cil. |
| OwnTone `3aee59740c715d40df8de87e06b7b91badfbe20b` | GPL-2.0-or-later i airplay.c; COPYING GPLv2 | Inte byggd. Unix/C-projekt för Linux/BSD/macOS, lämpligt som protokollreferens; ingen verifierad Windowsmotor. |

Licenserna ovan är identifierade, **inte ett beslut om inbyggnad/distribution**. Transitiv
licens-/noticegranskning, särskilt AAC/FDK-AAC och eventuella native binärer, återstår.
Ingen källkod har lagts in i RoomFlow. Att köra en motor som hjälpprocess avgör inte ensamt
vilka distributionsvillkor som gäller; ADR/licensbeslut behövs före införande.

Actual results: [run 40226348957](https://github.com/mrklintan/RoomFlow/actions/runs/40226348957),
RoomFlow ff52899f4a796b734d9e5d60f6fe2e4f538eaf1d, 2026-10-25. OpenAir recorded its successful release result
at 19:33:59Z; airplay2-rs recorded failure at 19:35:17Z. Successful metadata is not a successful build.
See [exact lock provenance](../../tools/engine-evaluation/OpenAir.lock-provenance.json),
[bounded dependency/license review](P02-ENGINE-LICENSE-REVIEW.md) and
[concrete adapter work and blockers](P02-ENGINE-ADAPTER-PLAN.md).
The subsequent [committed-lock run 40229298843](https://github.com/mrklintan/RoomFlow/actions/runs/40229298843)
used RoomFlow `460309fed875b3370efa53111cf7ab3874a193de`. OpenAir again recorded metadata/build=0/0,
now with `lockOrigin=RoomFlow pinned`, `lockUnchangedAfterBuild=true`, and the committed provenance
hash `6C2B6D691B99F9DC9C2460D078D3B6C4F07D3F6D96343E0CD85D29F68759FA23`.
airplay2-rs again recorded 0/101 with its unchanged upstream lock and the same ten socket errors.
Both results say `binaryExecuted=false`. The [audit receipt](P02-ENGINE-LOCKED-RUN.json) records
original artifact hashes and lock/metadata checks; the original bootstrap provenance stays unchanged.
Windows CI [40229304408](https://github.com/mrklintan/RoomFlow/actions/runs/40229304408) and
[40229298783](https://github.com/mrklintan/RoomFlow/actions/runs/40229298783) also succeeded for
that exact RoomFlow SHA. These are historical checks, not approval/CI for subsequent documentation commits.

FDK is a mandatory build dependency, not an optional runtime codec package. Existing ALAC selection
does not remove it; the PCM SETUP variant has no client sender call. No feature-only FDK-free helper
exists in this pin. See the [source-backed codec findings and bounded remedies](P02-ENGINE-LICENSE-REVIEW.md#mandatory-fdk-and-existing-codec-paths).
The alternative airplay2-rs build also compiles fdk-aac-sys 0.5.0, so porting its socket code alone
does not remove this native-license issue.

OpenAir is a research candidate, not a production selection. FDK's embedded native notice remains
a separate distribution/compatibility gate despite MIT binding metadata. No third-party motor source
or binary has entered the product. Native buildability does not prove stereo, pairing, capture or delay.

Verifierad verktygsinventering även utanför sandbox: cargo/rustc finns inte på PATH eller
den kontrollerade standardplatsen `C:\Users\Admin\.cargo\bin`. Visual Studio Community
2026 finns, men vswhere med kravet `Microsoft.VisualStudio.Component.VC.Tools.x86.x64`
gav inga instanser. Ingen Rust-/C++-installation har gjorts. Detta är ett konkret behov
före ett lokalt Rust/MSVC-byggprov, inte bevis för att Rustprojekten i sig inte bygger.

Primärkällor: [OpenAir Cargo](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/Cargo.toml),
[airplay2-rs Cargo](https://github.com/lmcgartland/airplay2-rs/blob/f824007798f71605307384829800273a4dbbcee2/Cargo.toml),
[AirplayFox projekt](https://github.com/priteshkedar789/airplay-fox/blob/3aad6503e677a93f8558de77f4b53775fe9bfd5f/src/AirplayFox/AirplayFox.csproj),
[OwnTone målplattform](https://github.com/owntone/owntone-server/blob/3aee59740c715d40df8de87e06b7b91badfbe20b/README.md).

## Autentisering, kryptering och timing – kodförekomst, ej hårdvarubevis

| Kandidat | Autentiserings-/ljudväg i den låsta källan | Gemensam timing och stereogap |
|---|---|---|
| OpenAir | `crates/pairing/src/normal.rs` innehåller normal pair-setup/pair-verify; `transient.rs` transient flöde. RTSP kan krypteras med ChaCha, streammodellen väljer audio encryption efter förmåga. | PTP och gemensam ankartid finns i klient/RTSP, men tsid/grupplogik och användarens par är inte belagda. |
| airplay2-rs | `airplay-client/src/connection.rs` har persistenta pair-verify-uppgifter och control/audio cipher. Separat `raop_connection.rs` är äldre RAOP och får inte räknas som AirPlay2-bevis. | `client.rs` gruppväg delar primär PTP-state. `builder.rs:43` har äldre/avvikande kommentar om HomePod buffered/PTP; faktisk kompatibilitet måste prövas. tsid/gid-parsning finns, men partransport ej verifierad. |
| AirplayFox | `Protocol/Rtsp/HapTransientPairing.cs`, HAP control cipher och ChaCha UDP-audio i `RaopAudioSender.cs`. | En sessionsväg; ingen här verifierad gemensam flerumstidslinje eller stereopartransport. Att en ensam HomePod uppges fungera räcker inte. |
| OwnTone | `src/outputs/airplay.c` innehåller pair-setup/verify, audio encryption och PTP-state. | Relevant multiroomreferens men ingen här byggd Windowsmotor eller eget stereo-/delayprov. |

Tabellen beskriver läst källkod vid SHA:n ovan. Nyckelskydd med Windows DPAPI, PIN-flöden, kompatibilitet,
timeouts, återställning och städning är inte verifierade genom att klasser/funktioner finns. Inga kandidater
har kontaktat användarens mottagare i P02.

## OpenAir: exakt runtime-delayväg

`StreamCommand::SetOffset { addr, ms }` finns. Den ändrar mottagarens `offset_ns`,
räknar aktuell gemensam speltid och anropar `anchor_receiver` för just mottagaren.
Den skickar `SETRATEANCHORTIME` med rate=1. Den lästa normala kodvägen anropar inte
FLUSH, stop eller en ny session. Både större och mindre ms går genom samma tilldelning.
Ingen ramp/korsfading eller stegvis läspositionsanpassning finns i denna väg. Fel vid
ankring markerar mottagaren död. Livekällor slår dessutom på automatisk återanslutning
genom `reconnect = live`, vilket strider mot RoomFlows livscykelkrav. Dessa delar behöver
hanteras i motoradaptern/forken före användning.
[client/lib.rs:1079–1098,1321–1339,1648–1651](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/client/src/lib.rs#L1079).

En lyckad RTSP-status är det enda svaret från ankarkommandot; den mäter inte när den
nya akustiska offseten verkligen nås. Statistikmodellen har ett enda `offset_ms`,
ingen separat requested/applied/transition. Kommandobrevlådan är `Mutex<Vec<StreamCommand>>`;
`send` gör push och `drain_commands` tar allt. Den saknar fast kapacitet och ersätter
inte äldre offsetmål per mottagare.
[RTSP stream:194–224](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/rtsp/src/stream.rs#L194),
[stats:56–101,151–200](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/client/src/stats.rs#L56).

TUI:ns offsetsteg är 10 ms och intervallet −500 till +500 ms, vilket också behöver
anpassas till 0–1000/5 ms. Uppdateringen i UI är optimistisk.
[dashboard:49–54,312–322](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/tui/src/dashboard.rs#L49).

**Slutsats/inferens:** runtimekommandot är en bra undersökningspunkt men inte belägg för
DELAY-02/03/04. Mottagaren kan hantera ett nytt ankare på ett okänt sätt. Särskilt sänkt
delay kan inte kallas kontinuerlig utan signalprov. RTSP anropas synkront från ljudloopen,
med läs-/skrivtimeouter 10/5 sekunder; undersök också om långsamma reglagekommandon stoppar
gemensam sändning.
[connection:14–15](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/rtsp/src/connection.rs#L14).

Projektets STATUS anger HomePod otestad och listar faktisk offsetmätning som återstående
prov. Det får inte uppgraderas till RoomFlow-stöd.
[STATUS:51,221](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/STATUS.md#L51).

## Övriga motorers avgörande gränser

AirplayFox: `TrayApp.SetLatency` sparar inställningen och anropar `_supervisor.Start(device)`
för återanslutning. Det uppfyller inte livekravet. Supervisor har dessutom automatisk
retry. Den aktuella användarvägen arbetar med en mottagare; inget fungerande stereopar
eller gemensam multiroomklocka har verifierats här.
[TrayApp:158–164](https://github.com/priteshkedar789/airplay-fox/blob/3aad6503e677a93f8558de77f4b53775fe9bfd5f/src/AirplayFox/TrayApp.cs#L158),
[Supervisor](https://github.com/priteshkedar789/airplay-fox/blob/3aad6503e677a93f8558de77f4b53775fe9bfd5f/src/AirplayFox/Supervisor.cs).

OwnTone: `speaker_offset_ms_set` ändrar enhetsvärdet, men stoppar sessionen endast om
spelaren redan är pausad, så att offset används vid nästa start. Under pågående spel
ändras inte den aktiva sessionens offset. Release/UI-omnämnanden av playback offset
är därmed inte bevis för livekompensation.
[player.c:2925–2949](https://github.com/owntone/owntone-server/blob/3aee59740c715d40df8de87e06b7b91badfbe20b/src/player.c#L2925),
[airplay.c:1598](https://github.com/owntone/owntone-server/blob/3aee59740c715d40df8de87e06b7b91badfbe20b/src/outputs/airplay.c#L1598).

airplay2-rs: `airplay-audio/src/rtp.rs` använder `std::os::unix::io::AsRawFd` utan
Windowsguard i `set_socket_qos`. Windows CI reproduced this porting failure: E0433, E0425,
E0599 and E0308, ten compiler errors in rtp.rs lines 18–46, buildExitCode=101.
I de granskade klient-/TUI-gränssnitten hittades klockoffsetuppdatering,
men inget motsvarande verifierat per-mottagarekompensationskommando med mjuk övergång.
Klocksynk är inte användardelay.
[rtp.rs:17–47](https://github.com/lmcgartland/airplay2-rs/blob/f824007798f71605307384829800273a4dbbcee2/crates/airplay-audio/src/rtp.rs#L17),
[connection.rs](https://github.com/lmcgartland/airplay2-rs/blob/f824007798f71605307384829800273a4dbbcee2/crates/airplay-client/src/connection.rs).

## HomePod-par: logik och transport

En UI-mottagare får ha flera transportmedlemmar. Paret ska väljas, volymstyras och
delayjusteras en gång; båda kanalerna måste bevaras. Identitet, medlemskap och transportval
ska styras av annonser/protokollbevis, aldrig av två liknande namn.

airplay2-rs bevarar `tsid`, `gid`, `pgid`, `igl`, `gcgl`, `gpn` och andra gruppfält.
Dess källkommentarer varnar för sammansatta gid/pgid där enbart första UUID:t inte är
unik gruppidentitet. Parsern hanterar tsid separat. Detta är en användbar parsingskälla,
inte bevis att alla firmwareversioner eller användarens par annonserar likadant.
[device.rs:66–89](https://github.com/lmcgartland/airplay2-rs/blob/f824007798f71605307384829800273a4dbbcee2/crates/airplay-core/src/device.rs#L66),
[parser.rs:98–140,362](https://github.com/lmcgartland/airplay2-rs/blob/f824007798f71605307384829800273a4dbbcee2/crates/airplay-discovery/src/parser.rs#L98).

OpenAirs enklare TXT-modell har gid/igl men saknar exempelvis tsid/pgid/gcgl i den
granskade modellen; DeviceSet deduplicerar fysiska enheter, den bygger inte ett verifierat
logiskt stereopar. Utöka råfältshanteringen innan gruppering bedöms.
[txt.rs:6–33](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/discovery/src/txt.rs#L6),
[set.rs](https://github.com/Antoinenz/OpenAir/blob/f874469faf8228f4620abc3cfd3fecc19907bb0a/crates/discovery/src/set.rs).

OwnTone-issue #1413 innehåller 2026-rapporter om stereo när båda medlemmarna väljs och
en länk till en fork som samlar dem. Det är ett testspår, inte verifierad RoomFlowfunktion
eller grund för motorval. Forken har inte kodgranskats i denna preflight.
[primär issue-kommentar](https://github.com/owntone/owntone-server/issues/1413#issuecomment-4483841555).
