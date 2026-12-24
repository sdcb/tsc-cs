# Overnight implementation log — 2026-12-22

Goal: run an eight-hour, continuously verified implementation and optimization session,
using multiple subagents and reporting at hourly checkpoints. The goal is to move a real
independent TypeScript compiler toward complete coverage and measurable .NET performance,
never to claim a win from incomplete phase coverage.

## Controls

- Repository: `sdcb/tsc-cs` (private), branch `main`.
- Start: 2026-12-22 22:36 Asia/Shanghai.
- Oracle: pinned typescript-go commit
  `89d5d5b2849a0db0957065889ca58536fa6d2e4a`; Go 1.26.3.
- Candidate: .NET SDK 11.0.101 / runtime 11.0.1, `win-x64` Native AOT.
- Every performance sample requires exact exit-code/stdout/stderr/file-set/SHA-256
  agreement with the oracle.
- Same-executable Go-vs-Go controls estimate machine noise before candidate results.

## Initial checkpoint — 22:36

- Baseline commit and private remote established.
- 12 tests, six byte-identical smoke files, four synthetic benchmark workloads passing the
  output gate, 108 bundled libs, 2,130 generated diagnostics.
- First concurrent agents launched: Kant (syntax), Socrates (semantics/modules/library),
  Singer (conformance harness).
- Reference noise control added and pushed as commit `8e3f7b1`: version p95 8.5%, medium
  p95 16.4% in the initial one-sample probe.

## Hour 1 checkpoint — 23:36 (recorded from 23:36–23:49 evidence)

- Syntax wave 1 committed at `a2859a0`: 351 upstream-ordered kinds, templates, regex,
  classes, enums, namespaces, ambient modules, binding patterns, and recovery. All 108
  bundled libraries parse with zero syntax diagnostics.
- Module/semantic wave committed at `6deb574`: module graph, relative and `.js`→`.ts`
  resolution, imports/re-exports/cycles, on-demand libraries, class/enum linking, exact
  `tsgo 7.1` exit codes, Unicode span fixes. The former 15 s timeout now runs in ~26 ms.
- Emit wave: source-map v3 end-to-end, class/commonjs/namespace emit, declaration output,
  compact function expressions and trailing comments committed through `8dd056b`.
- Text model decision and implementation: line-by-line Go UTF-8 byte spans with VFS BOM/
  UTF-16 decoding and explicit UTF-8↔UTF-16 `PositionMap` at JS-facing boundaries.
- Conformance: initial curated 5/32; verified full run after syntax/semantic wave reached
  7/32 with exit-code mismatches 25→6 and zero candidate timeouts. Targeted reruns made
  ambient-module and class-field emit pass (at least 9 passing configurations).
- Wave 2 added `switch`/`try`/`using`/decorators/JSX parsing (`fceceba`), expanded the
  curated manifest to 83 cases with multi-file materialization and baseline comparison
  (`31a33d9`), and expanded the relation engine to 128 passing tests (`f8f69a7`).
- CI: Windows tests, Linux tests, and Windows Native AOT publish repeatedly green; Git
  CRLF conversion of bundled libs was caught and fixed with `.gitattributes`.
- Quality controls: all commits pushed to private `sdcb/tsc-cs`; every commit reports
  compile/test status; output-gated benchmarks remain the only accepted speed evidence.

## Hour 2 focus — through 00:36

- Run the expanded 83-case conformance manifest on the latest AOT candidate and cluster
  failures by parser/checker/emit root cause.
- Integrate the next semantic checker domains (generic constraints, control-flow,
  conditional/mapped types, excess properties, enum equality) with tests.
- Keep parser/jsx/decorator syntax compile-clean; complete emit for new AST nodes.

## Hour 2 checkpoint — 00:36

- Expanded conformance runner/manifest committed: 83 source cases / 87 configurations.
  Clean `ee3228c` AOT baseline: 83 executed, 13 passed, 70 failed, 4 skipped, zero
  timeouts, identical independent rerun. Matched wave-1 cohort: 5/32 → 9/35 with zero
  regressions; nine oracle-vs-historical-baseline differences retained.
- Commit `b0ba52b` added ~9k lines of emit coverage and 36 tests: CommonJS transforms and
  helpers, declaration dependency closure/type inference, class/static/private/using
  transforms, legacy decorators, JSX preserve/classic/automatic modes, and modern statements.
  In the combined in-progress worktree emit-filtered conformance reached 14/24 executed and
  the full manifest reached a preliminary 44/83; clean-commit confirmation is the next gate.
- Module resolution expanded from relative-only to `node_modules` types/typings/exports,
  package imports subpaths, and `tsconfig` baseUrl/paths aliases, with 135 committed tests.
- Ported the lossless JavaScript WTF-8 string codec (lone surrogate sentinels and pair
  combination) with independent clean-worktree verification.
- `docs/research/checker-gap-map.md` maps all 70 failures to exact behavior and proposed
  three-wave gates. Socrates is integrating the generic/flow/checker wave and Raman is
  integrating parser recovery; those edits remain uncommitted until compile/test review.
- All pushed commits pass Windows/Linux tests and Windows Native AOT CI.

## Hour 3 focus — through 01:36

- Review, test and commit current semantic-checker and parser-recovery waves.
- Build from a clean commit and rerun the 83-case manifest to confirm the emitter/checker
  pass-rate jump with an exact artifact hash.
- Use the gap map to launch the next three disjoint workstreams; keep one agent on measurement.

## Hour 3 checkpoint — 01:36

- Clean commit `d0b59ca` reached **candidate-oracle parity on all 83/83 executed curated
  configurations**: 74 runner passes, 9 retained oracle-vs-historical-baseline diagnostics,
  4 explicit skips. `dotnet test` passed 237/237 and the conformance regression gate passed
  with zero regressions.
- Clean commit `2a47ae0` independently verified 231 tests and byte-identical JS, JS map,
  declaration and declaration-map outputs for both `class-static-block-maps-declarations`
  targets; map builder coalescing, inlineSources rules and option flow were added.
- TSX discovery and JSX option flow landed in `289e60b`, with 10 pipeline tests; eight real
  pinned `.tsx` sources were exercised against the oracle. JSX emitter precision and CLI
  flags remain active work.
- The conformance regression gate landed with 22 self-checks, schema-2 baselines, filtered
  scope handling, candidate-regression/new-skip/missing-case detection, and oracle
  discrepancies retained separately. Wave-4 baseline became the default and CI/nightly
  verification entrypoints include self-checks.
- Coverage expansion (`41bd411`) grew the curated manifest from 83 to **159 source
  cases / 209 configurations** across TSX, maps, module edges, library augmentation and
  options. Clean `d0b59ca` scores 81/206 executed runner passes and 91/206 candidate-oracle
  parity on this harder expanded slice; the regression gate passes with 122 added cases and
  zero regressions.
- Root work added package `exports`/`imports`/`paths`, WTF-8 string codecs, cooked literals
  and templates, contextual Unicode handling and reproducible CoreCLR profiling.
- Active Herschel performance wave is profiling Syntax scanner/parser and testing complete
  hot-path changes; output-gated timing remains pending clean integration.

## Hour 4 focus — through 02:36

- Commit and clean-verify the Syntax performance wave only if output hashes and tests pass.
- Drive the expanded 159-case manifest upward with coherent parser/checker/emit fixes.
- Add real-project correctness and performance workloads, then revisit AOT/CoreCLR tuning.

## Morning close-out — 07:50

The parallel execution channel hit provider `429 Too Many Requests` after the hour-three
checkpoint; three queued workstreams failed before writing code. This caused a wall-clock gap
until the user resumed the session at 07:33. No synthetic hourly results are attributed to
that blocked period. The repository was clean and pushed at `9754bd6` throughout the gap.

After resumption, the overnight evidence was revalidated and consolidated:

- `dotnet test TypeScriptCS.slnx -c Release`: **253/253 passing**.
- Clean AOT artifact `9754bd6` (9,391,104 bytes, SHA-256
  `79B4B788867BAD65BF26C3AB432D63E381631D02A3C27974EE6BABE202B7C131`) rerun on the expanded
  209-configuration manifest: **85 passed, 121 failed, 3 skipped (206 executed, 41.3%)**;
  candidate-oracle parity 95/206 with 27 oracle-baseline discrepancies retained separately.
- Regression gate against the original 87-configuration cohort: **PASS**, zero regressions,
  zero new skips, zero missing expected cases, 122 newly added cases. The original curated
  cohort's 83/83 candidate-oracle result remains protected by the gate.
- Performance wave: Native AOT `huge-file` 249.16 → 227.41 ms (-8.7%), `declarations`
  75.40 → 69.28 ms (-8.1%), parse allocation -15.1%, scanner-only -50.1%, with all output
  fingerprints unchanged. CoreCLR showed corresponding gains.
- Expanded TSX/source-map/module/library/options runs are now the primary queue; new gaps
  are documented in `docs/history/experiments/0008` and the final aggregate in `0010`.

All work is committed and pushed to private `sdcb/tsc-cs`; Git working tree is clean.
