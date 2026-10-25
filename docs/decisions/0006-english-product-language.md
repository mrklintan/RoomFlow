# ADR 0006 — English product language

Date: 2026-10-25. Status: binding direct user decision, relayed by the conductor during P02.

The user requested: “Jag ser att språket är på svenska i kod och app. Ändra till engelska”.

English is required for all application and diagnostic text, buttons, statuses, errors, tooltips,
accessibility names, code comments, identifiers and tests. Existing Swedish UI requirements in
PRODUCTION, UX-01, DISC-04, stage contracts and development/testing guides are superseded.
The WPF view uses `en-US`. Discovery commands are **Stop network scan** and **Restart network scan
(60 seconds)**; playback commands remain **Start**, **Stop** and **Exit**. This changes language,
not capabilities: playback controls remain unavailable until the engine is implemented.

Receiver names from the user or network are data and must remain unchanged, including Swedish
room/speaker names. Do not translate identifiers, service fields or persisted receiver keys.
Historical external review/handoff records and quotations remain unchanged. Coordination with
the user continues in Swedish; requirement narratives may remain Swedish while requiring English UI.

P02 translates the current view, receiver statuses, unavailable-adapter/session errors and CLI
diagnostics. Existing tests already use English names/comments and assert behavior/error codes.
Search all maintained source/test/tool text for Swedish words as well as accented letters; ASCII
Swedish such as Starta/Stoppa must not escape the check. Keep real receiver names out of this scan's
product-text assumptions. Run normal build/tests/publish and WPF smoke after translation.

No discovery lifetime, routing, stereo, delay or authorization contract changes. The current P02
revision still requires independent source review and a later final handoff before PR publication.
