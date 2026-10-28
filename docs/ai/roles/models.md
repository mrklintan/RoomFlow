# Model policy
Michael: NEVER exceed high; high is for the largest/most complex assignments.
Selection is authorized per new assignment. Do not change the conductor session implicitly.
Normal implementation: gpt-6.1-sol / medium.
Mechanical changes/docs/simple tests: gpt-6-luna / low.
Largest architecture/native ownership/complex security or difficult review: gpt-6-astra / high.
Routine independent review: gpt-6.1-sol / medium in a fresh context. A different model is optional when task suitability is established.
Largest independent review: gpt-6-astra / high. A different model is a preference, not a reason to lower rigor.
Tier equality does not follow from effort labels alone: record workload/risk justification in WP.
Escalate only for a concrete failed round/uncertainty, within high cap. If already at high, split or ask Michael.
No automatic xhigh/max/ultra, no hidden ultra delegation, no pre-test or blind default-model inheritance.

Verified 2026-10-28 using local models_cache.json and desktop tool metadata:
gpt-6.1-sol, gpt-6-astra, gpt-6.1-terra, gpt-6-sol support low/medium/high/xhigh/max/ultra.
gpt-6-luna supports low/medium/high/xhigh/max. Older gpt-5.6-sol/terra/luna are also listed.
Those availability lists are metadata, not evidence that a worker actually used the selected model.
Record requested and runtime-reported model/effort separately; unknown means unknown.
Codex UI Light maps to low here; dispatch uses exact identifiers low/medium/high.
No precise token-to-credit or per-WP debit claim without actual attribution data.
Source guidance: https://developers.openai.com/api/docs/guides/model-selection
Reasoning: https://developers.openai.com/api/docs/guides/reasoning
Desktop/CLI supported levels can differ from API documentation; use the actual local allowed set, capped at high.
