# P02 – sanerad inventering 2026-10-25

Passivt LAN-prov kördes 17:56:22–17:56:42 UTC på kodbyggarens Windowsdator. Kodbas är P02:s lokala
arbetsdiff på main-bas `dc44ed8c7171e0e50cdc92e5ae7efa570acc1cee`; detta första prov föregick commit.
Full källa, filhashar och nytt slutprov ska knytas till handoffens fulla SHA före PR-granskning.
Inga mottagare parkopplades, volymer ändrades, ljud spelades eller Windowsrouting ändrades.

| Inventeringsmål från användaren | Faktisk annons under provet | Bedömning |
|---|---|---|
| Befintligt HomePod L/R-par i Vardagsrum | Två stabila fysiska ID:n, modell AudioAccessory6,1, srcvers 980.77.2, samma icke-tomma tsid och gid; olika psi och igl | En logisk annonserad parpost; kanaler och transport obevisade |
| Vardagsrum Apple TV, MQD22HY/A | En AppleTV6,2, srcvers 960.13.1 | Namn/modell förenliga med inventeringen; fysisk koppling inte separat bekräftad |
| Kök Belkin Soundform AirPlay 2 Adapter | SOUNDFORM AirPlay2 Adapter, srcvers 366.0 | En fysisk/logisk post; exakt SKU och firmware okända |
| Martin rum ATV, MLNC2SZ/A | Ingen matchande separat annons | Inte observerad; avstängd/otillgänglig/felsökning ej fastställd |
| Badrum Lilla HomePod, MY5H2DN/A | Ingen separat matchande annons | Inte observerad; inget bevisat offlinetillstånd |
| Sony BRAVIA 5, 75 tum, 2025 → HTS60.CEL/HT-S60 | Ingen matchande TV-annons | TV är avsett AirPlay-mål enligt användaren; exakt modell/firmware/anslutningsväg återstår |

Alla fyra fysiska identiteter annonserade både `_airplay._tcp` och `_raop._tcp`; dessa gav åtta
serviceannonser och tre logiska poster utan dubbla fysiska enheter. Port lästes som 7000 i dessa annonser,
inte hårdkodad i transporten. Featurebits annonserade buffered audio/PTP; det är ingen provad timing.
Två multicastmedlemskap, 141 mottagna paket, noll transport-/kapacitetsbortfall. Den tidiga räknaren
InvalidDatagrams inkluderade även normala inkommande DNS-frågor (53 avvisade paket); koden har därefter
fått separat IgnoredQueries-räknare. Ett andra prov 18:02:22–18:02:42 UTC gav samma fyra identiteter,
åtta annonser och tre logiska poster: 79 paket, 32 ignorerade frågor, noll ogiltiga svar, noll transportfel,
noll paket-/cachebortfall och ingen nådd annonsgräns. Detta prov använde slutlig discoverykod men
föregick fortfarande commit; handoffens källmanifest och verifiering knyter den till kommande full SHA.

`srcvers` är annonserad AirPlay-programversion, inte bekräftad OS-/firmwareversion. Namn användes endast
för jämförelse med användarens lista, aldrig för deduplicering eller parbildning. Ingen L/R-kanal
härleddes ur namnet. De två medlemmarnas gemensamma tsid gav själva logiska grupperingen.

Råa deviceid/MAC, IP-adresser, DNS-namn, grupp-ID:n och övriga TXT finns endast i lokal privat JSON i
samordningsarkivets handoffs. De inkluderas inte här eller i CI. Den sanerade exporten använder alias;
ingen tidigare sannolik serienummerbeteckning används som modell eller publiceras.

H01 är delvis belagt: annonser, deduplicering och gemensam grupp observerade. Användarens fysiska
bekräftelse av mål, övriga tre mottagare, verkligt bortfallsprov och firmwareinventering är öppna.
P03/STEREO-01, P05/MULTI-02 och P05D/DELAY-02/03 är helt oprövade. Det finns ingen godkänd motor
och inget hörbart stödbevis från dessa observationer. P03 ska läsa en färsk lokal inventering,
inte kopiera alias från denna rapport till anslutningskod.

## Current decision/source binding — 2026-10-26

The observations above remain historical and H01 remains partial. No new scan, firmware,
physical target, L/R or current endpoint confirmation is claimed. This documentation-only
revision inherits discovery code/tests unchanged from reviewed source
1da9ccd09acc9eb1eded2b7350b85f4c74097669; its new full SHA and file receipts are recorded in
the coder work note for exact-source review. See [discovery lifecycle](../development/P02-DISCOVERY.md).

[ADR 0008](../decisions/0008-private-openair-mf-engine.md) records the conditional OpenAir/MF
choice for personal/private use and the accepted two-member direct-pair transport contract.
Planning acceptance does not change StereoConfirmed=false or prove physical roles. Preserve
full member/group evidence and conflicts locally, never names/order/aliases as role or identity.
All five pair conditions apply; fresh appropriate local targets and actual L/R/system-audio/
cleanup acceptance remain P03. Under [ADR 0009](../decisions/0009-continue-p03-after-p02.md),
the user approved continuation after completed, actually merged P02 and conductor stage transition;
the former pause/nighttime restriction is superseded. Concrete audible tests still need readiness
for that particular test through the conductor. This revision performs no fresh inventory or audio test.
