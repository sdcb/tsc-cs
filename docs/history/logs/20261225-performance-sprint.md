# Wave log — structural performance sprint, 2026-12-25

This log records the working timeline and subagent disposition for the sprint
whose technical details and measurements are in
[Experiment 0018](../experiments/0018-tscs-structural-performance-sprint.md).

## Charter

Starting from the public `v0.3.0` snapshot (`0de1a67`), improve C#/.NET Native
AOT performance using profile evidence, quiet-host A/B measurements, and the
pinned Go/Rust black boxes, without changing frozen gates or public releases.
The final performance environment was migrated to the quiet `3800X` host after
the workstation was too noisy for small-sample comparisons.

## Working phases

1. **Baseline and first structural wins** — confirmed the `v0.3.0` baseline and
   its profiles, then retained the contextual object-literal proof reuse
   (`4178f2c`), eligible isolated-module parallel checking (`ec61ab4`), and the
   certified literal object declaration fast path (`e3a6ad4`). Paired 5800X A/B
   showed about 14-32% improvements from `e3a6ad4` over `ec61ab4`, with lower
   modeled allocations and RSS.
2. **Round-two implementations and rejection discipline** — tested JS emit
   options, binder indexing, and a declaration-emitter rewrite in isolated
   worktrees. No clean end-to-end gain survived bidirectional 15-sample A/B, so
   all three were reverted before moving on.
3. **Parallel implementation round** — three implementation subagents worked in
   disjoint file domains and independent worktrees:

   | Agent | Assignment | Disposition |
   | --- | --- | --- |
   | Boyle | JavaScriptEmitOptions resolution cache/lock removal | Implemented and validated; wall gain inside noise; rejected |
   | Jason the 2nd | Binder top-level statement index | Implemented and validated; wall gain inside noise; rejected |
   | Bernoulli the 2nd | DeclarationEmitter and TypePrinter optimization | Implemented ~677 lines and passed 2,106 tests/curated gate; no bidirectional wall gain; rejected |
   | Anscombe the 2nd | Scanner/parser hot paths | Implemented six regressions and 2,110 tests; accepted into `73bd21e` |
   | Archimedes the 2nd | Module binder feature summary/strict-mode boundary | Cut bind phase ~23 -> 10 ms but pushed check phase ~72 -> 101 ms; net slower; rejected as a whole |
   | Godel the 2nd | JavaScript emit/CodeWriter/emit orchestration | Accepted into `73bd21e`; its async-write and dedicated-writer experiments were rejected internally |

4. **Checker/type-resolution integration** — the main thread added a bounded
   pure-inline-object type shape cache, ASCII property-name matching, removal of
   array LINQ closures, a no-stack trivial-expression grammar path, and
   conservative source-byte scan guards. The core-owned changes were folded into
   `73bd21e` together with the accepted parser and JS emit patches; 2,122 unit
   tests and all frozen gates passed.
5. **Quiet-host verification** — moved the final black-box measurements to
   `3800X` (actually Ryzen 9 5950X, 16C/32T, Windows Server 2025). Confirmed the
   host idle (~2% CPU), transferred pinned oracle/competitor directories with
   SHA-256 verification, and ran swapped A/B plus the four-tool runner. The
   final-output follow-up discovered that concurrent per-worker file writes
   caused NTFS directory contention on medium/declarations; bounded parallel
   generation plus sequential source-order writes (`73f5ca6`) cut the emit phase
   by 15-30% and was kept after fresh gates and quiet A/B.

## Final snapshot

- Code snapshot: `73f5ca676c405b3a330ab0f61b2e7854bcbb1b27`.
- Final documentation: Experiment 0018 and this log on top of code commit
  `73f5ca6`.
- `v0.3.0` -> final on 3800X: medium `0.669x` / declarations `0.610x` /
  huge-file `0.577x` (forward; swapped direction agrees within 1-2 points).
- Final vs Go on 3800X (21 samples): `version 0.936x`, `medium 0.749x`,
  `declarations 0.643x`, `huge-file 0.344x`.
- Four-tool bundle at final code snapshot: gate PASS, 252 measured samples,
  12 capability probes, 3 explicit N/A modes, no failures.
- Correctness: 2,122 tests; curated gate PASS; held-out v1-v8 522/522 candidate-
  clean; 16/16 real projects check PASS with 1,242 byte-identical emit files;
  robustness 432/432 across 16 seeds; exploratory v9 remains 66/25/14 with 25
  candidate mismatches (not more than baseline).

## Rejected or narrowed work

The detailed reasons are in Experiment 0018. In short: JS emit options cache,
binder top-level index, declaration emitter rewrite, module binder feature/strict-
mode rewrite, parallelism cap 16, type-grammar fast path, and `File.WriteAllBytes`
encoding swap were all rejected because they did not clear noise or regressed
the end-to-end result. No frozen oracle/manifest/expected/release/tag was
modified during the wave.

## Evidence index

- [Experiment 0018](../experiments/0018-tscs-structural-performance-sprint.md)
- [History index](../index.md)
- Ignored measurement bundles: `artifacts/benchmarks/3800x-*`, `3800x-final-r5-vs-go/`,
  `artifacts/competitors/results/competitors-final-73f5ca6-3800x/`
