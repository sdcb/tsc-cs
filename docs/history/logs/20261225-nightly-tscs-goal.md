# tscs 11-hour overnight wave - 2026-12-24/25

Window: 2026-12-24 evening to 2026-12-25 09:00 Asia/Shanghai. Final code and
measurement snapshot: `da5afa7` (`da5afa75b599f3488ed0d505ff9e4dd266160196`),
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
`ed25502`, `3fd8791`, `a2c230e`, `75ebfb9`, and `da5afa7`.

## Subagent record for the closing hours

- **06:00-07:00:** 9 implementation tasks were dispatched; 7 delivered useful work
  (Bohr, Ptolemy, Hume, Hypatia, Wegener, Huygens, Laplace) and 2 remained active
  across the hour boundary (Harvey, Hooke). Laplace's relation-key allocation probe
  reduced component allocations by 63.6-73.7% but showed no end-to-end gain in A/B
  and was rejected. The other delivered fixes were merged after review and testing;
  using parallel implementation here was worthwhile.
- **07:00-08:00:** 4 subagents completed and all were useful. Harvey fixed Lit
  conditional-library/globalThis inference and the floating-ui hang path, touching
  checker/resolver/type files and adding
  `LitConditionalLibraryRegressionTests.cs`. Hooke delivered DOM contextual typing,
  explicit `this` parameters, and non-null propagation in `75ebfb9`. Main thread
  resolved the duplicate helper, added the final lazy-cache return fix and
  `MethodLazyCacheReturnTypeRegressionTests.cs`, ran the full 2,093-test suite, and
  merged/pushed `da5afa7`. Both tasks were worthwhile and stayed inside disjoint file
  boundaries. Faraday then implemented a pooled open-addressed `ActivePairSet` in
  `TsType.cs` (2,096 tests and curated gate passed), and Jason removed a duplicate
  relation in `Checker.cs` (2,093 tests and curated gate passed). Both performance
  patches were reviewed and A/B-tested against `da5afa7`; their movement was inside
  paired noise, so neither was merged. The implementation tasks were still
  worthwhile because they converted the profile hypotheses into measured rejections.
- **08:00-09:00:** no new subagent implementation tasks were opened during final
  freeze; main thread completed full gates, quiet benchmarks, artifact audit, and
  history delivery so the verified snapshot stayed fixed.

No subagent committed, pushed, changed frozen inputs, or touched release/public
documentation/metadata; all integration and verification were done by the main
thread.

## Final verification at `da5afa7`

- xUnit: **2,093 passed / 0 failed / 0 skipped** (15 s).
- Conformance runner self-checks: **30/30 PASS**.
- Curated gate: **PASS**, 179 passed / 27 retained oracle-baseline discrepancies /
  3 skipped; 0 candidate regressions, 0 new skips, 0 missing, 0 integrity failures.
- Held-out v1-v8: **635 configurations, 522 executed, 484 passed, 38 retained
  oracle-baseline discrepancies, 113 visible skips, 0 candidate mismatches**.
- Real projects: **16/16 check PASS** across batches `20261223`, `20261224-r3`,
  `20261224-r4`, and `20261225-r5`; **1,242 emitted files byte-identical** across
  15 applicable projects (type-fest emit is declaration-only/N/A).
- Robustness full: default seed `20261225` **27/27 PASS**; additional seeds `1`,
  `42`, and `0xDEADBEEF` all **27/27 PASS** (108/108 total, 216/216 normal exits,
  0 timeouts, 0 abnormal exits).
- Final AOT vs Go (7 warmups + 9 samples): `version 0.914x`, `medium 1.201x`,
  `declarations 1.208x`, `huge-file 0.654x`; RSS below Go on all four workloads;
  binary 13.98 MiB versus 28.10 MiB.
- Direct `ad74a89 -> da5afa7` A/B: 0.993x / 0.997x / 0.997x / 0.990x, showing no
  measurable regression from the closing correctness work.
- Four-tool bundle: **PASS**, 252 measured samples, 12 capability probes, 3 N/A
  modes, 0 output-gate failures.
- CoreCLR profile artifacts for final `medium` and `declarations` were captured and
  analyzed: relation active-pair `HashSet<ComparisonPair>` growth/copy (`Add` plus
  `BulkMoveWithWriteBarrier`) dominates the check-heavy workloads, giving the next
  wave a concrete active-set and shared-type-store target before any arena spike.

Detailed tables, competitor mode results, failed experiments, and remaining gaps
are in [Experiment 0017](../experiments/0017-tscs-overnight-correctness-verification-and-performance.md).

## Final position and next steps

The wave closed every currently known candidate mismatch in the curated set,
held-out v1-v8, and all 16 frozen real projects. C# Native AOT is competitive with
Go: faster on `version` and `huge-file`, about 1.2x slower on `medium` and
`declarations`, and much lower memory than Go. Rust default/fast modes still lead
the check-heavy workloads, so the next performance wave should profile the shared
checker/type-store path and evaluate a bounded parallel-checker or arena/index-handle
spike before changing production code.
