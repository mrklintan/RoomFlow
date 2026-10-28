# Diagnostic consumer F1 correction disposition
Status: Michael2026-10-28 declined F1 correction because this is his own private/single-user use. F1 remains factual, ACCEPTED RISK for this exact local diagnostic consumer only.
Independent report handoff/WP-001-review-diagnostic-consumer.md; reviewer own-results.json and extracted production fragment reproduce F1.
Finding F1: Consumer.ps1 lines62/77 checks Control absent, but Directory.CreateDirectory silently accepts a collided existing directory.
Then stdout redirection at88 could overwrite an existing stdout.log in that unowned directory; finally/result writing also assumes ownership.
Own synchronized inert control creates the collided directory+stdout between initial check and actual creation, and shows controlCreated becomes true.
Proposed ONE bounded consumer correction+fresh independent re-review; no production source/package changes or new implementation round reset.
Require exclusive establishment of the actual Control directory; any target collision must STOP before it is treated as owned or written into.
Do not delete/rename/overwrite collided target or its files; no write from finally into an unowned directory. Preserve durable no-retry reservation/consumption.
Use a genuinely exclusive filesystem operation, e.g. safe owned sibling staging plus non-overwriting same-filesystem move, not another Test-Path/CreateDirectory pair.
Review same-source output creation and stdout/result non-overwrite semantics without weakening fixed argv, strict oracle, budgets, binding or held scopes.
Coder implements AND tests own synchronized collision/preservation control against actual production filesystem gate; verify originals untouched and no stub observer entry on collision.
Reviewer independently reruns the collision plus remaining full positive/synchronized semantic/token/path/index controls omitted after F1 discovery.
New exact consumer/core/index hashes and independent approval mandatory before final conductor authority. Old candidate/failed review preserved.
No native consumer/token/EXE/observer/helper/Job/audio/LAN launch, existing scope renewal, production source fix, package rebuild, push/merge or security changes.
If another substantive finding remains, stop and consolidate; no inferred extra loop. Model Sol medium, hard cap high.

Latest direct user disposition takes precedence over the proposed correction above: DO NOT implement F1 fix or claim it resolved. Resume SAME pending review of unchanged artifacts and finish other controls. Keep initial absent checks, serial single-executor use, reservation/consumption, full pins/oracles/budgets and original evidence preservation. No broad waiver of app/data/security/cleanup gates or unrelated findings; no native execution during review.
