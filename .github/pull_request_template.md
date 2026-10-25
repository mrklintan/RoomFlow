## Beteende och etapp

Etapp-ID:
Kontrakt/krav-ID:
Vad ändras för användaren eller nästa etapp:

## Verifiering

Lokalt godkänd full käll-SHA:
Oberoende källreview (APPROVED_FOR_PUBLICATION), fil/datum och full SHA:
Kodbyggarens därefter skrivna FINAL_PUBLICATION_HANDOFF, fil/datum och samma fulla SHA:
Konduktörens kontroll att publicerad PR-head motsvarar godkänd källa och handoff:
Lokala kommandon och resultat:
CI-länkar/resultat för aktuell head (väntande tills körda efter publicering):
Verklig hårdvara och resultat, eller uttryckligen ej verifierat:

## Gränser och överlämning

Kvarstående krav/blockerare:
Beroenden/licenser/ADR:
Slutlig etappreview (APPROVED) och uppfyllda etappgater före merge:

Denna PR skapas/uppdateras endast av konduktören, efter lokal oberoende källapproval och kodbyggarens
efterföljande slutliga handoff för exakt samma commit. Källapproval är inte slutlig etapp-/releaseacceptans.
Konduktören mergar först med slutlig APPROVED för aktuell head, relevanta gröna CI-kontroller och
uppfyllda etappgater. Vid källändring, även CI-fix/lockfile/dokumentation, krävs lokal rättningsloop,
ny oberoende källapproval och därefter ny slutlig handoff innan konduktören publicerar uppdateringen.
Alla användarfrågor går via konduktören; se ADR 0004.
