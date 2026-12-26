# Full-repository correctness audit goal — 2026-12-25/26

This log records the first-wave full-repository audit goal run against frozen `main`
`74cf97b` and pinned typescript-go `89d5d5b`. All times are Asia/Shanghai.

## Coverage and process

- The complete 136-file registry and 40-row functional matrix live in
  `docs/research/feature-audit-status.md`.
- Read-only auditors and independent verifiers produced reports under
  `artifacts/review-audit/findings/`; reproducible probes live under
  `artifacts/review-audit/repros/`.
- Findings were centralized in `artifacts/review-audit/ledger.jsonl` and triaged by root cause.
- The candidate was built repeatedly from authored C# only; frozen oracle inputs, manifests,
  baselines, release metadata, tags and releases were not modified.

## Late continuation fixes

- Deferred self-referential constraint indexed access to avoid premature `TS2536`.
- Resolved namespace import aliases before projecting members (`export import M = Z.M`).
- Matched unique-symbol computed destructuring keys to bracketed member names.
- Repaired generic rest tuple inference when the declared array constraint contains `any`.
- Retained prior wave fixes for grammar diagnostics, const assertions, switch/flow state,
  JSX attribute widening, deferred string mapping, enum/alias narrowing, JSON layout,
  declaration emit, decorators, parser recovery and module resolution.
- Added focused regression coverage in `AuditWave6RegressionTests.cs`.

## Final verification

Final candidate snapshot: `%TEMP%\tscs-candidate-final-20261226`.

- `tscs.exe` SHA-256: `16CD4F1837C6539C62772F152ED0096B1D4F1BC3C2F12B9059BFB5772099A53B`
- `TypeScriptCS.Core.dll` SHA-256: `211EC96C0AF1E8B7208B89620FE15E59905765DDD2B752725FE853E097F8242F`

Serialized final gates:

- Full xUnit suite: **2,636 passed, 0 failed, 0 skipped**.
- Conformance self-check: **30/30 passed**.
- Curated gate: **179 passed / 27 retained oracle-baseline discrepancies / 3 skipped**;
  regression gate **PASS**, 0 candidate regressions, 0 new skips, 0 missing cases.
- Held-out v1–v9: **740 configurations — 572 passed / 41 failed / 127 skipped**.
  Two failures were candidate mismatches: nested contextual callback inference in v1 and
  class-expression generic inference in v4. The other 39 failures were retained
  oracle-vs-official-baseline discrepancies.
- Robustness (16 seeds, full profile): **432/432 cases passed**, **864/864 normal backend
  exits**, 0 timeouts, 0 abnormal exits.
- VSCode subset: **3/5 raw exact**, 5 extra candidate diagnostics (`references-view` 4,
  `configuration-editing` 1).
- Available real-project checkouts (`20261223` check): **0/4 pass**. `ts-pattern` had 3 extra
  diagnostics, `type-fest` 10 extra, `fp-ts` 1 extra, and `zod` timed out at 90 s. Other
  frozen batches could not run because their checkouts are absent locally.

The delivery report separates verified results from stale or unavailable snapshots. Coverage
remains partial: this run is a first wave, not a claim that the full 156,000+ line repository
was reviewed line by line.

