# tscs 11-hour overnight wave - 2026-12-24/25

Window: 2026-12-24 evening to 2026-12-25 09:00 Asia/Shanghai. Final code and
measurement snapshot: `e19b8cf` (`e19b8cfbf8c7d8ebedf2d6465ba39523273c17bf`),
pushed to `origin/main` on `sdcb/tscs`.

## Opening wave: verification infrastructure and frozen expansion

The wave started from the v0.2.0 / `52f81d5` state (1,583 passing tests, 11 real
projects, floating-ui at 65 extra diagnostics, held-out v1-v6). Work was split into
disjoint implementation streams with up to three concurrent subagents; main-thread
work handled integration, frozen manifests, full gates, commits, and pushes.

- `42329be`, `4eb5e5a`, `24ab3e1`, `005d862`: consolidated repetitive test setup into
  shared helpers and table-driven theories, removing about 2,094 net lines of test
  scaffolding without dropping unique regression coverage; added parser/checker fuzz
  tests.
- `92027dd`: added compilation work metrics (modules, statements, types, values,
  diagnostics, emitted files) to the paired benchmark gate.
- `ea1be37`: added the reproducible four-tool black-box competitor benchmark runner
  with quiet-host gating, interleaving, capability probes, output gates, and bundles.
- `371ad9a`, `8bb26bf`: froze held-out v7 (115 configurations) and v8 (95
  configurations) from the pinned official inventory before execution.
- `7e2f664`: froze real-project batch `20261225-r5` (`ky`, `lit`,
  `react-hook-form`, `class-validator`).
- `3f3a5d4`: added the deterministic 27-case robustness harness covering malformed
  UTF-8, deep nesting, long tokens, diagnostic storms, large files, module graphs,
  and seed-driven token soup.

## Correctness and emit waves

Many small, independently verified fixes landed across parser, binder, checker,
declaration emit, JavaScript emit, source maps, and module resolution. The largest
changes in user-visible coverage were:

- **floating-ui**: 65 extra diagnostics to 0, while keeping 97/97 emitted files
  byte-identical. Work covered generic conditional/mapped inference, contextual
  callbacks, spreads, overload selection, recursive constraints, and JSX/DOM typing.
- **react-hook-form**: 60 diagnostics to 0, while keeping 120/120 emitted files
  byte-identical. Key areas were tuple/union assignability, `FieldErrors`/record
  never relations, overload scoring, watch/handle-submit inference, and readonly
  rest tuples.
- **lit**: 33 check diagnostics to 0, with 218/218 emitted files byte-identical.
  Work included decorator grammar/metadata, DOM contextual types, explicit `this`
  parameters, intersection constructors/heritage, conditional library inference,
  `typeof globalThis`, and lazy WebCrypto/template-cache narrowing.
- **ky / type-fest / is**: closed the remaining candidate diagnostics (ky 3 to 0,
  type-fest 7 extra to 0, is check 0/0) and preserved oracle-consistent diagnostics.
- **held-out v7/v8**: candidate mismatches reduced to zero across all 185 executed
  configurations. Fixes covered decorators, accessors, class heritage, private names,
  NodeNext rooted fixtures, import attributes, JSON modules, mapped/conditional/tuple
  inference, declaration serialization, `@ts-ignore`/`@ts-expect-error`, and robustness
  limits.
- **curated gate**: stayed at 179 passed / 27 retained oracle-baseline discrepancies /
  3 skipped with zero candidate regressions and zero new skips.

Useful merges included `4ea6720`, `8e7c6f0`, `6a5450c`, `eca1307`, `ad74a89`,
`d5bee5b`, `f5b21e4`, `bcbc19a`, `b1a7766`, `069e7b8`, `5822074`, `ee255cb`,
`ed25502`, `3fd8791`, `a2c230e`, `75ebfb9`, `da5afa7`, and `e19b8cf`.

## Subagent record for the closing hours

- **06:00-07:00:** 9 implementation tasks were dispatched; 7 delivered useful work
  (Bohr, Ptolemy, Hume, Hypatia, Wegener, Huygens, Laplace) and 2 remained active
  across the hour boundary (Harvey, Hooke). Laplace's relation-key allocation probe
  reduced component allocations by 63.6-73.7% but showed no end-to-end gain in A/B
  and was rejected. The other delivered fixes were merged after review and testing;
  using parallel implementation here was worthwhile.
- **07:00-08:00:** 5 subagents completed and all were useful. Harvey fixed Lit
  conditional-library/globalThis inference and the floating-ui hang path, touching
  checker/resolver/type files and adding
  `LitConditionalLibraryRegressionTests.cs`. Hooke delivered DOM contextual typing,
  explicit `this` parameters, and non-null propagation in `75ebfb9`. Main thread
  resolved the duplicate helper, added the final lazy-cache return fix and
  `MethodLazyCacheReturnTypeRegressionTests.cs`, ran the full 2,093-test suite, and
  merged/pushed `da5afa7`. Both tasks were worthwhile and stayed inside disjoint file
  boundaries. Faraday implemented a pooled open-addressed `ActivePairSet` in
  `TsType.cs` (2,096 tests and curated gate passed), and Jason removed a duplicate
  relation in `Checker.cs` (2,093 tests and curated gate passed); both were inside
  paired noise and not merged. Carson then lazy-allocated object-literal context
  tracking and added ordinal property indexing in `Checker.Helpers.cs` (2,096 tests
  and curated gate passed). Its two paired runs showed a repeatable 3.8-5.9%
  `huge-file` gain with output/work parity, so it was reviewed and merged as
  `e19b8cf`. All five tasks were worthwhile: Harvey and Hooke delivered merged
  correctness fixes, Carson delivered the merged allocation optimization, and
  Faraday/Jason converted profile hypotheses into measured rejections.
  After the final `huge-file` profile, Faraday also delivered a follow-up revision
  using separated reference/hash arrays; it passed 2,099 combined tests but showed
  only a noise-level ~1.6% `huge-file` trend in A/B and was rejected.
- **08:00-09:00:** no new subagent implementation tasks were opened during final
  freeze; main thread completed full gates, quiet benchmarks, artifact audit, and
  history delivery so the verified snapshot stayed fixed.

No subagent committed, pushed, changed frozen inputs, or touched release/public
documentation/metadata; all integration and verification were done by the main
thread.

## Final verification at `e19b8cf`

- xUnit: **2,096 passed / 0 failed / 0 skipped** (19 s).
- Fresh detached worktree at `e19b8cf`: clean restore/build and **2,096/2,096
  tests passed** in 15 s, confirming no dependency on main-worktree artifacts.
- Conformance runner self-checks: **30/30 PASS**.
- Curated gate: **PASS**, 179 passed / 27 retained oracle-baseline discrepancies /
  3 skipped; 0 candidate regressions, 0 new skips, 0 missing, 0 integrity failures.
- Held-out v1-v8: **635 configurations, 522 executed, 484 passed, 38 retained
  oracle-baseline discrepancies, 113 visible skips, 0 candidate mismatches**.
- Real projects: **16/16 check PASS** across batches `20261223`, `20261224-r3`,
  `20261224-r4`, and `20261225-r5`; **1,242 emitted files byte-identical** across
  15 applicable projects (type-fest emit is declaration-only/N/A).
- Robustness full: default seed `20261225` **27/27 PASS**; additional seeds `1`,
  `42`, and `0xDEADBEEF` all **27/27 PASS**; 12 more exploratory seeds also passed
  **324/324** (16 seeds total: 432/432 cases, 864/864 normal exits, 0 timeouts,
  0 abnormal exits).
- Final AOT vs Go (7 warmups + 9 samples): `version 0.952x`, `medium 1.203x`,
  `declarations 1.156x`, `huge-file 0.634x`; RSS below Go on all four workloads;
  binary 13.99 MiB versus 28.10 MiB.
- Direct `ad74a89 -> e19b8cf` A/B: 1.020x / 1.013x / 1.004x / 0.953x; check
  workloads stayed inside paired noise and `huge-file` improved by 4.7%.
- Direct object-literal A/B (`da5afa7 -> e19b8cf`): 9-sample run measured
  `huge-file 0.962x`; 15-sample confirmation (medium p95 7.7%) measured `0.941x`.
- Four-tool bundle: **PASS**, 252 measured samples, 12 capability probes, 3 N/A
  modes, 0 output-gate failures.
- CoreCLR profile artifacts for `medium` and `declarations` were captured and
  analyzed. They identified eager object-literal collection allocations, which the
  final retained optimization removed, plus relation active-set/key churn, which
  remains the next structural target after the active-set and duplicate-relation
  probes were measured and rejected.
- A final exploratory object-literal probe found three pre-existing residual gaps
  outside the frozen gates (`TS1117`, a top-level const `TS2783` suppression edge,
  and computed-key declaration-emit differences). They are documented with minimal
  repros in Experiment 0017 rather than patched during final freeze.
- An unfrozen exploratory held-out re-sample (`heldout-v8.ps1` with a new seed) ran
  91 configurations: **66 passed / 25 failed / 14 skipped**, with 25 candidate
  diagnostic mismatches (13 also exit-code). The `ad74a89` baseline produced the
  same per-case statuses, so these are pre-existing gaps rather than wave
  regressions. It was not frozen or presented as a gate and is recorded as a major
  remaining coverage risk.

Detailed tables, competitor mode results, failed experiments, and remaining gaps
are in [Experiment 0017](../experiments/0017-tscs-overnight-correctness-verification-and-performance.md).

## Final position and next steps

The wave closed every candidate mismatch in the frozen curated set, pre-registered
held-out v1-v8, and all 16 frozen real projects. C# Native AOT is competitive with
Go: faster on `version` and `huge-file`, about 1.15-1.20x slower on `medium` and
`declarations`, and much lower memory than Go. Rust default/fast modes still lead
the check-heavy workloads by about 1.6-1.7x, so the next performance wave should
target immutable relation reuse/shared type-store work and evaluate a bounded
parallel-checker or arena/index-handle spike before changing production code.
Correctness parity is not general yet: the unfrozen new-seed re-sample still found
25/91 candidate mismatches, so the next correctness wave should turn those clusters
into pre-registered tests before claiming broader TypeScript parity.
