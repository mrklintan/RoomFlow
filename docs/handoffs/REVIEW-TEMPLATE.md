# Oberoende granskning – <etapp> – <UTC-tid>

- Roll/chatt-ID och separat checkout:
- PR:
- Full head-SHA som faktiskt granskats:
- Full base-SHA:
- Kontrakt/krav-ID:
- Verdict: APPROVED | CHANGES_REQUIRED | BLOCKED

| Krav-ID | PASS/FAIL/NOT_APPLICABLE/PENDING_HARDWARE | Själv verifierad evidens och skäl |
|---|---|---|
| | | |

## Själv körda kontroller

Miljö, SDK, kommandon, exitkoder, resultat och relevanta CI-jobb. Kodbyggarens påstående är underlag, inte egen verifiering.

## Fynd

ID, allvarlighetsgrad, fil/rad, konkret fel, hur det reproduceras och krav som bryts. Ställ krav på beteendet, inte en viss implementation utan skäl.

## Hårdvarugräns och kvarstående osäkerhet

Vad prövades med riktiga mottagare, vad prövades med fixtures/mocks och vilka gater återstår? PENDING_HARDWARE som tillhör aktuell gates acceptans kan inte kombineras med APPROVED.

## Nästa steg

Vad behöver kodbyggaren/konduktören göra? Vid APPROVED: ange att godkännandet endast gäller ovanstående head och tilldelad etapp. Spara rapporten utanför PR-branchen så att rapporten inte förändrar head.
