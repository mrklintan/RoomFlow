# Arbetsnotis eller slutlig publiceringshandoff – <etapp> – <UTC-tid>

- Typ: WORK_NOTE | FINAL_PUBLICATION_HANDOFF
- Status: IN_PROGRESS | READY_FOR_LOCAL_REVIEW | CHANGES_REQUIRED | SOURCE_APPROVED_HANDOFF
- Tidpunkt och underlag: arbetsnotis under loopen; slutlig handoff först efter faktisk oberoende källapproval.

- Roll och chatt-ID:
- Repo/checkout:
- Branch:
- Bas-SHA (full):
- Aktuell head-SHA (full):
- PR-URL och status (normalt inte skapad före slutlig handoff; endast konduktören publicerar):
- Tilldelat kontrakt och krav-ID:
- Vad som faktiskt ändrats:
- Själv körda kommandon, miljö, exitkoder och resultat:
- Bevisfiler/CI-länkar (ange fil och hash där relevant):
- Verklig hårdvara använd och resultat, annars uttryckligen ej verifierat:
- Senaste granskningsfynd och hantering:
- Vid FINAL_PUBLICATION_HANDOFF: godkänd reviewfil, dess datum/hash, verdict APPROVED_FOR_PUBLICATION och full godkänd SHA:
- Kontroll: aktuell käll-SHA = godkänd review-SHA; inga källändringar sedan godkännandet:
- Konduktörens återgivning av det faktiska godkännandet:
- Kvarvarande fel/okända fakta/blockerare:
- Ändrade beroenden/licenser/ADR:
- Routing/lokalt systemläge som nästa person behöver känna till:
- Nästa exakta steg, med kommando eller fil:
- Vad nästa roll inte ska anta:

Arbetsnotis skrivs på disk före slutmeddelandet under loopen och medför inget publiceringsklartecken.
Slutlig publiceringshandoff skrivs av kodbyggaren först efter faktisk källapproval och lagras utanför
kodbranchen så att godkänd SHA inte ändras. Den lämnas till konduktören, som först därefter kan pusha
och skapa/uppdatera PR. Kodbyggaren utför inga GitHub-skrivningar. Publik release och merge är separata
gater; markera CI/hårdvara som väntande där så är fallet. Ny källändring kräver ny granskning och sedan
ny slutlig handoff. Alla användarfrågor går via konduktören. Inga hemligheter, ljuddata eller råa LAN-ID:n
får följa med till GitHub. Se ADR 0004.
