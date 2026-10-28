# RoomFlow local dashboard

English UI. Local-only: no hosting registration, publication, CDN, third-party assets,
AI calls, worker launches or product test calls. The project conductor and workers
continue independently of the browser.

## Start with automatic status export

From a normal PowerShell terminal:

```powershell
py "C:\Git\RoomFlow-Workflow\docs\ai\dashboard\serve.py"
```

Open http://127.0.0.1:8765/dashboard/ . Stop this server with Ctrl+C.
The server binds only 127.0.0.1. Port 8765 must be free; do not kill unrelated listeners.
The server only serves the dashboard assets and status.json; other workflow files,
raw evidence and archives are not served. It writes status.json atomically when the
browser requests it, under a lock. Malformed source data returns HTTP503 and does not
replace the last valid snapshot. No AI polling, models, or credentials are involved.

## Static-server alternative

Export once, then serve with the standard Python module:

```powershell
py "C:\Git\RoomFlow-Workflow\docs\ai\dashboard\serve.py" --export-only
py -m http.server 8765 --bind 127.0.0.1 --directory "C:\Git\RoomFlow-Workflow\docs\ai"
```

The standard server does NOT regenerate status. Run export-only after source changes.
It also serves all files beneath docs/ai to local clients; use the default restricted
server above when only the dashboard should be accessible. Neither mode uses file://.

## Data contract (status.json schemaVersion 1)

- `generatedAt`: UTC snapshot time. Browser separately displays last successful fetch.
- `refreshSeconds`: 300; UI polling and the conductor watchdog use five minutes.
- `packages`: id, title, status, boundary, criteriaDone/Total, round/maxRounds, estimatedCost.
- `jobs`: unique receipt-relative id, packageId, role, requested/actual model and effort,
  startedAt/finishedAt, durationSeconds, status, exitCode, processAlive, outcome,
  tokens (input_tokens, cached_input_tokens, output_tokens), estimatedCost, costBasis.
- `currentJob`: latest unfinished running/starting receipt, or null; includes criteria and rounds.
- `alerts`: level (info/warning/danger) and plain text. All data fields use textContent.
- `budget`: amount, currency, estimatedCost, knownSubtotal, pricedJobs/jobs, priceDate,
  creditsRemaining. Missing measurements are null, never invented zeroes.
- `scope`: coverage limitations, always displayed. P00/P01/P02 are separate historical milestones.

Sources: PLAN.md package table; assigned WP checkbox/round metadata; ignored
artifacts/ai/**/dispatch.json, adjacent events.jsonl and the exact receipt-bound phase handoff.
No coder reasoning or transcript text is sent to the browser. Only typed, whitelisted
job facts and a recognized verdict are exported. The handoff must match the receipt
work/role/phase path, contain exactly one canonical `Status: VALUE` or `Verdict: VALUE`
line within 40 lines, and have been modified between the successful receipt start and finish.
An optional ` - explanation` suffix stays local. Duplicate fields (including equal values
or mixed labels) and malformed label forms are rejected. The receipt exitCode must be
a JSON integer exactly zero; booleans and floating-point zero are invalid. Missing, stale, malformed or
unverified reports remain unknown; completion-line messages never supply a verdict. Job status/CLI exit is not acceptance.
Round metadata is extracted from assigned WP text and may be unknown; five rounds is the current limit.
Checkbox progress counts only explicitly recorded checkmarks; no tests are rerun to measure it.
Historical jobs without receipts and conductor consumption are not included in totals.
The served snapshot may lag source changes until the next five-minute fetch or Refresh now.

## Pricing and budget

Edit dashboard/config.json with an explicit currency, positive budgetAmount, priceDate
and model rates. No rates are supplied by default. Optional pricing entries use
inputPerMillion, cachedInputPerMillion and outputPerMillion in the same currency.
Use verified rates appropriate to your accounting; this is an estimate, not Codex credit billing.
The cached count is a SUBSET of input: ordinary input = input - cached. Output includes
reasoning; reasoning is never added again. Estimates fall back to requested model only
when runtime model is unknown and are labelled as such. Unpriced jobs make the total
unknown; the known subtotal is labelled incomplete. No-job cost is unknown.
Rates, budget and computed costs must be finite and nonnegative; invalid values stay
unknown. Strict JSON serialization finishes before the last valid snapshot is replaced.
80% and 100% thresholds require a complete estimated total and a configured budget.
Actual Codex credits remain unknown without a fresh authoritative measurement.

## Resilience

Fetch uses cache:no-store, a 12s timeout, one in-flight request and five-minute retry.
The browser retains last valid data for the tab via sessionStorage, warns about failures,
rejects unsupported/incomplete JSON, and marks data older than 15 minutes stale.
No data is interpolated as HTML. Theme preference is saved locally; mobile tables scroll.
