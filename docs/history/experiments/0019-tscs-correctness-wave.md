# Experiment 0019: tscs correctness-first wave

Date: 2026-12-25 (goal window through 21:00 Asia/Shanghai)

Code snapshot: `41ebb25` (`Close late semantic regressions and Vue diagnostic
clusters`), 63 commits after the `v0.3.1` baseline
`c478963758b1fec796bfd3a08564922df2dd20ea` (`Prepare v0.3.1`). Intermediate
evidence, hourly checkpoints, and agent dispositions are in
[the wave log](../logs/20261225-correctness-goal.md).

## Question

Starting from the public `v0.3.1` snapshot, how far can correctness and
representative real-project coverage advance in one focused day while keeping
all frozen inputs, gates, tags, releases, public release documents, packaging
metadata, and workflows unchanged? Secondary questions were whether bounded
performance work or incremental/LSP/watch exploration could leave a verified
next step.

The wave treated every existing frozen gate as a hard boundary: no new skips,
no swallowed diagnostics, no relaxed assignability, and no edits to existing
oracles, expected outputs, baselines, or manifests. New coverage was added only
as separately pinned batches and exploratory harnesses.

## Accepted work

The 63 commits cover the following correctness clusters:

| Area | Main changes |
| --- | --- |
| Declaration emit and object literals | Expanded object spread of resolved aliases/interfaces, preserved computed-key syntax and dependencies, followed computed-key symbols for TS4023, retained non-literal key declarations, folded static string/numeric computed keys, displayed `Symbol()` consts as unique symbols; added TS1117 duplicate-property grammar checks and preserved TS2783/first-excess spans. |
| Grammar, modules, decorators, helpers | Fixed TS1262, TS2300 duplicate type parameters, TS1206 constructor decorators, TS1031 class-element export, TS7010 ambient bodyless functions, TS1541/TS1542 type-only ESM/CJS imports and resolution-mode overrides, async helper requests for TS2354, and CommonJS `export =` callable interop. |
| Types, signatures, and inference | Added index-signature display/relation chains, callable/constructor vs index handling, TS2514 negative tuple indexing, IIFE tuple-spread rest typing, alias-identity separation, recursive object widening, union-key index signatures, array `keyof` resolution, global value fallback in type queries, and corrected generic constraint/provisional inference. Removed the over-eager function-return provisional overwrite and restricted pure-callable-object provisional replacement; kept constructable-object and callable-object-with-properties cases working. |
| Control flow and narrowing | Added unassigned-read fallback, foreign `instanceof` union merging, conflicting intersection reduction, stable alias targets, discriminant/alias propagation, evolving-any branch capture, primitive literal equality/OR narrowing, for-in RHS validation/narrowing, `Array.isArray` negative narrowing, non-null inference preservation, and `globalThis.member` flow paths. |
| Vue/React/real-project clusters | Fixed nested React 19 JSX namespace inheritance, Vue predicate narrowing, contextual `extend` parameter inference, Vue callable type-alias heritage and union-callable signatures, object-literal polymorphic `this` binding, optional/weak object assignability, `keyof object`, type-predicate argument index selection, conditional-true-branch grammar narrowing, and array TS2740 member-summary counts by effective target/lib. |
| Harness and coverage | Added pinned real-project batch `20261225-r6` (`vue`, `hono`, `routing-controllers`, `ts-essentials`) and the fixed-release VSCode exploratory harness; added pinned commit/config/digest verification and report structure without changing frozen gates. |

The final integration also fixed two late regressions before closure:

- `fp-ts` and curated `check/multifile-alias-usage-generic` were restored by
  limiting simple-closed constraint classification to structural members,
  gating object constraint fallback on strict-null-check mode, and refining
  callable-object provisional replacement. This kept strict
  `class-transformer` at 71/71 while restoring the strict-false r3 target to
  0/0.
- `zod` restore (2/2) and `lit` restore (0/0) came from narrowing the inference
  guard to pure callable objects/constructable cases and adding a dedicated
  `globalThis.member` flow path for TS2488 enforcement. A safe flow-path key
  avoids resolving the full `typeof globalThis` object during unrelated
  conditional inference.

## Final verification snapshot

All commands were run against `41ebb25` with the existing frozen inputs:

- Build: `dotnet build TypeScriptCS.slnx -c Release --no-restore --nologo -warnaserror` — 0 warnings, 0 errors.
- Unit tests: **2,413 passed / 0 failed / 0 skipped**.
- Curated gate: **179 passed / 27 retained oracle-baseline / 3 skipped**, PASS with **0 candidate regressions**, 0 new skips, 0 missing cases, 0 integrity failures.
- Held-out v1–v8: **484 passed / 38 retained oracle-baseline discrepancies / 113 skipped**, **0 candidate mismatches** across all eight manifests.
- Exploratory v9: **90 passed / 1 failed / 14 skipped**, with the sole failure the known frozen oracle-vs-official TS4023 discrepancy and 0 candidate-only mismatches.
- Robustness: **432/432 cases** across 16 seeds, **864/864 normal exits**, 0 timeouts, 0 abnormal exits.
- VSCode fixed release `1.151.1` five-extension subset: **5/5 raw exact**, 5/5 diagnostic-multiset exact, 0 missing, 0 extra.

### Real-project check/emit

| Batch | Result |
| --- | --- |
| `20261223` check | 4/4 PASS: ts-pattern 0/0, type-fest 3/3, zod 2/2, fp-ts 5/5 |
| `20261223` emit | ts-pattern 20/20, zod 88/88, fp-ts 123/123 artifacts; diagnostics 0/0, 2/2, 5/5 |
| `20261224` strict check | tsyringe 1/1, class-transformer 71/71, tsdoc 0/0; Sonner oracle 51 / candidate 27 (25 missing, 1 extra), retained residual |
| `20261224-r3` check | 4/4 PASS exact 0/0: sonner, tsyringe, class-transformer, tsdoc |
| `20261224-r4` check | 4/4 PASS exact 0/0: valtio, is, cmdk, floating-ui |
| `20261225-r5` check | 4/4 PASS: ky 0/0, lit 0/0, react-hook-form 0/0, class-validator 1/1 |
| `20261225-r6` exploratory check | routing-controllers 0/0 PASS; ts-essentials 0/0 PASS; Vue oracle 0 / candidate 33 extras; Hono oracle 0 / candidate timed out at 90 s |

The r6 Vue/Hono results are retained as exploratory residuals for the next
correctness/performance wave; they are not promoted to frozen gates.

## Performance and incremental/LSP

- No new performance optimization was accepted into main in this wave. The
  earlier Gibbs Hono generic-equivalence fast path (`2068eea`) was explicitly
  rejected and reverted (`49f3903`): although it reduced quiet-host Hono time
  from a 90 s base timeout to about 8 s with identical output, it changed Vue
  opaque checking from about 9.6 s to a 90 s timeout. Raw evidence remains under
  `artifacts/benchmarks/3800x-ab-hono-gibbs-*`.
- [Experiment 0020](0020-tscs-incremental-watch-lsp.md) records the safe
  incremental/watch/LSP boundary analysis: syntax-tree reuse by content hash is
  the first defensible cache boundary; semantic reuse requires fingerprinting
  and differential tests before it can leave an experiment branch.

## Rejected or remaining work

- Rejected: the Hono recursive generic fast path described above; broader
  object-constraint fallback that regressed curated alias and r3
  class-transformer; global broad `globalThis` type injection that caused
  recursive conditional-inference stack overflows; and unverified agent/probe
  patches that did not pass the review and frozen gates.
- Remaining: Sonner strict-target missing diagnostics; r6 Vue 33 extras and
  Hono 90 s timeout; VSCode expanded client target diagnostics; and the nine
  non-strict r6/real-project follow-ups listed in the logs. No frozen gate
  input or expected output was modified to hide any of these.
- No public release/tag/version, README, STATE, assets, packaging metadata, or
  workflow file was modified in this wave.

## Next steps

1. Reduce the remaining r6 Vue clusters and the Sonner strict diagnostics
   without touching frozen expected outputs.
2. Treat Hono’s opaque check timeout as a dedicated profiler task on the quiet
   3800X host, with bidirectional A/B and all gates required before acceptance.
3. If incremental/watch work proceeds, implement Phase 0 syntax-tree reuse in
   an isolated branch and compare complete diagnostics/emitted bytes against a
   fresh full compilation on every edit script.
