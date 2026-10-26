# Oberoende granskning – <etapp> – <UTC-tid>

- Roll/chatt-ID och separat checkout:
- Fas: LOCAL_SOURCE_REVIEW | FINAL_STAGE_GATE_REVIEW
- PR (inte skapad vid första lokala källgranskningen):
- Full head-SHA som faktiskt granskats:
- Full base-SHA:
- Kontrakt/krav-ID:
- Verdict, LOCAL_SOURCE_REVIEW: APPROVED_FOR_PUBLICATION | CHANGES_REQUIRED | BLOCKED
- Verdict, FINAL_STAGE_GATE_REVIEW: APPROVED | CHANGES_REQUIRED | BLOCKED
- Full SHA för arbetsnotis/underlag; vid slutlig gate även publicerad PR-head och kodbyggarens slutliga handoff:

| Krav-ID | PASS/FAIL/NOT_APPLICABLE/PENDING_CI/PENDING_HARDWARE | Själv verifierad evidens och skäl |
|---|---|---|
| | | |

## Själv körda kontroller

Miljö, SDK, kommandon, exitkoder och resultat. Lokal källgranskning föregår konduktörens GitHub-publicering;
CI är då väntande. Vid slutlig gate tillkommer relevanta CI-jobb för aktuell head. Kodbyggarens påstående
är underlag, inte egen verifiering. Granskaren använder separat checkout och ändrar inte implementationen.

## Fynd

ID, allvarlighetsgrad, fil/rad, konkret fel, hur det reproduceras och krav som bryts. Ställ krav på beteendet, inte en viss implementation utan skäl.

## Hårdvarugräns och kvarstående osäkerhet

Vad prövades med riktiga mottagare, vad prövades med fixtures/mocks och vilka gater återstår?
APPROVED_FOR_PUBLICATION är endast källgodkännande och får inte markera väntande CI eller hårdvara
som PASS. PENDING_CI/PENDING_HARDWARE som krävs för aktuell slutgate kan inte kombineras med slutlig
APPROVED. Stereo-, multiroom-, live-delay- och routingkraven får inte sänkas genom val av granskningsfas.

## Nästa steg

Resultatet lämnas till konduktören. Vid CHANGES_REQUIRED: konduktören förmedlar lokala rättningar till
kodbyggaren och därefter ny head för omgranskning. Vid APPROVED_FOR_PUBLICATION: kodbyggaren ska nu
skriva slutlig handoff för samma SHA utan kodändring; därefter får konduktören publicera och köra CI.
Vid slutlig APPROVED: ange tillämpliga uppfyllda gater och att godkännandet endast gäller ovanstående
head/etapp; konduktören fattar mergebeslut. Alla rapporter sparas utanför kodbranchen. Alla användarfrågor
går via konduktören. Ny källa kräver ny lokal källgranskning och därefter ny slutlig handoff.
