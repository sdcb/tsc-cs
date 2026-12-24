# Six-hour continuation — 2026-12-23

This log records the six-hour continuation requested at approximately 07:38
Asia/Shanghai. Wall-clock work after the provider gateway recovery is recorded as
observed; periods previously blocked by `429 Too Many Requests` are not counted as
work.

## Resumption and source-map wave

- The pre-existing expanded checkpoint at `29bc9dd` was clean and pushed. The
  source-map agent completed after the gateway recovery; its work was reviewed,
  tested, committed as `d56e4aa`, and pushed.
- `d56e4aa` added granular JavaScript/declaration source-map hooks and 11
  byte-for-byte conformance tests. Full suite: **265/265 passing**.
- The public agent channel had returned `429 Too Many Requests` for the module and
  JSX agents before they wrote changes. After the user reported repairing the
  gateway, fresh disjoint module/options, JSX, and semantic-target-library agents
  were started.

## Logical-assignment and empty-body wave

- Commit `aa7cb77` implements ES2021 logical-assignment lowering for targets below
  ES2021, ES2020 nullish lowering for `??=` below ES2020, hoisted capture temporaries
  matching pinned transform order, and compact empty function/constructor bodies.
- Full suite: **270/270 passing**.
- Clean AOT candidate from `aa7cb77` was run across the full 159-case / 209-config
  expanded manifest: **89 passed, 117 failed, 3 skipped (206 executed, 43.2 %)**;
  zero regressions and zero new skips against the previous checkpoint. All four
  `variation/logical-assignment-target` configurations pass byte-for-byte;
  `class-fields-target-initializer-scoping(target=esnext,usedefineforclassfields=true)`
  also passes.
- Reports: `artifacts/conformance/wave6-aa7/`.

## Block-comment and object-literal-method wave

- Commit `66c9c72` preserves line/block comments inside empty `try`/`finally`
  blocks (with exact source mappings) and emits computed methods/accessors in
  object literals with oracle-compatible formatting and mappings.
- Full suite: **272/272 passing**.
- Focused conformance probes:
  - `emit/sourcemap-no-catch-block`: PASS, byte-identical JavaScript and map.
  - `emit/sourcemap-skipped-node`: PASS, byte-identical JavaScript and map.
  - `emit/sourcemap-computed-properties-2`: candidate now matches the pinned oracle
    byte-for-byte; the remaining runner failure is the retained historical
    baseline discrepancy (`QAAQ` vs pinned oracle `SAAS`).

## Active disjoint workstreams

- **Module/options:** Node16/18/20/Next resolution, package exports/imports,
  module defaults/interop, side-effect imports, `.mts`/`.cts`, option validation,
  and omitted-option defaults (`strict`, module, decorator/source-map options).
- **JSX/TSX:** preserve/classic/automatic runtime shapes, entities/spacing,
  pragmas/comments, factory variants, type-argument erasure, JSX diagnostics.
- **Semantics/target libraries:** delete/TS2790, target-aware `Error`/typed-array/
  `Array` declarations, TS2550/TS2554 wording and arity, exact optional properties,
  declaration merging and global augmentation, TS2301 class-field scoping.

All accepted changes are pushed to private `sdcb/tsc-cs`; the working tree is kept
clean between integration waves.

## Hour-two and expanded-integration checkpoint — through 09:55

- Optional-chain and instantiation-expression support landed in `e0f84e2` together
  with ES2020 optional-chain lowering, legacy decorator metadata, sourceRoot/mapRoot,
  and oracle-compatible declaration parameter/module behavior.
- JSX pragma/runtime/entity/spread/dev work landed in `4cb9af9`; common JavaScript
  precision fixes (configured JSX option imports, prologue ordering, comment
  preservation, field lowering, ESM/CJS unused-import elision, call shape, temp names)
  landed in `d7d38ff`, `975d155` through `d975148`.
- Module/options and semantic target-library work landed in `76bbdf3`: 337 tests
  passing; a clean AOT candidate was measured on the full 209-configuration manifest
  at **140 passed / 66 failed / 3 skipped (206 executed, 68.0%)**.
- Declaration inference/map work landed in `037bba9`, and project wiring/namespace
  CommonJS improvements in `cd5c5ad`. Clean commit `cd5c5ad` was published as Native
  AOT and measured at **152 passed / 54 failed / 3 skipped (206 executed, 73.8%)**.
- Working fixes after that checkpoint: cyclic type traversal guard (eliminated a
  `StackOverflowException` in `check/lib-umd-augmentation-import` and made it pass),
  reference-path/reference-lib program loading, `noLib` handling and global TS2318
  diagnostics, module augmentation/interface/class merging, namespace `var`/`let`
  merge and CJS export-assignment shape, JSON module output copying, and multiple
  declaration map/CommonJS module fixes.
- Current active agents:
  - **Halley:** JSX/TSX semantic diagnostics (intrinsic tags/attributes, component
    types, factory/fragment scope, dynamic import callee guard, related strict checks).
  - **Poincare:** ambient/relative/reexport module augmentation and UMD global
    namespace merging.
  - **Mencius:** declaration generic-call instantiation and cross-file `typeof
    import(...)` type naming for `multifile-typeof-import-type-only`.

All commits are pushed; verification is repeated from clean worktrees and AOT
artifacts for any reported conformance/performance claim.

## Hour-three checkpoint — through 10:55

- Resumed from clean `e734936` (the `JsxSemanticWaveTests` EOF cleanup) with
  **381/381** tests passing. A fresh isolated Native AOT build was measured on
  the complete 159-source / 209-configuration manifest at **171 passed / 35 failed /
  3 skipped (206 executed, 83.0%)** (`artifacts/conformance/e734936-aot/`).
  Twenty-seven failures were audited as retained oracle-vs-historical-baseline
  discrepancies where the candidate matched the pinned oracle; 8 real candidate
  diagnostics/emit cases and 3 standard-decorator source-map cases remained.
- Commit `978bcd0` closed all four `emit/node-modules-exports-blocks`
  configurations: declaration inference now resolves dynamic-import namespace
  members, reports exact TS2883 for non-portable `node_modules` type references,
  skips blocked `.d.ts` emission while retaining `.js`, and maps the resulting
  skipped-output exit status to `1`. Added a project-level regression test;
  **382/382** passing at that point.
- Commit `7420910` fixed the diagnostic catalog generator to escape literal
  braces while preserving `.Message` text and `{n}` placeholders. This removed
  crashes on valid messages such as TS1381/1382 and JSON-brace advice; added
  brace-format tests; **383/383** passing.
- Commit `171dfba` made the TSX scanner produce `</` tokens in ordinary scanning,
  enabled adjacent-JSX TS2657 recovery across line breaks, and aligned comma
  expression formatting/parenthesization with the oracle. Extra JSX probes moved
  `tsxErrorRecovery1/2/3` and `jsxParsingError3` to full candidate-oracle parity;
  two focused recovery/formatting tests were added.
- Commit `6ecc4f7` integrated the completed Text/StringUtil optimization wave and
  its report `docs/history/experiments/0011-text-stringutil-hotpaths.md`: short-line
  UTF-16 position scans, validated UTF-8 fast paths, owned WTF-8 pair handling,
  and single-allocation JS string quoting. The clean output gate passed on all
  four harness workloads. In-process probes reduced Unicode literal decode from
  229.3 to 115.0 ns/op, `Quote` from 276.2 to 106.7 ns/op, and literal-column
  `GetLinePosition` from 120.7 to 63.1 ns/op. AOT `huge-file` was 320.20 ms vs Go
  426.84 ms (ratio 0.750) with an unchanged fingerprint; `declarations` was
  90.15 ms vs 66.18 ms (ratio 1.362). Noise controls were poor, so wall deltas are
  directional and the codec/position probes plus output gates are the stronger
  evidence.
- Commits `65ddb5c` and `f106e65` added the shared enum constant evaluator:
  numeric/string folding (radix, unary, arithmetic, bitwise/shift, templates,
  prior-member references), string enum non-reverse mapping, computed member
  qualification and reverse mapping, default numeric increments, `const enum`
  suppression, materialized/omitted declaration initializers, no trailing enum
  commas, and corrected IIFE parentheses. The probe removed the prior
  `NullReferenceException`, and `enumBasics`, `enumClassification`, and
  `enumConstantMemberWithStringEmitDeclaration` now pass byte-for-byte;
  `enumConstantMembers` emission also matches the oracle (its TS2477/2478
  diagnostics remain a semantic follow-up).
- Extra non-curated probes were established under ignored `artifacts/conformance/`:
  JSX (16 configs), class-static-block/enum (33 configs), and declaration
  portability (9 configs). They are intentionally separate from the pinned manifest
  and baseline so they can seed later waves without weakening the curated gate.
- Active disjoint agents at this checkpoint:
  - **Leibniz:** Checker scopes for TS2454 augmentation assignment checks,
    constructor-body TS2339, `class-fields-es2015` contextual typing, and queued
    extra JSX contextual typing/TS2604 cases.
  - **Newton:** standard ES decorators lowering and source maps for
    `emit/sourcemap-declaration-map-targets`.

All accepted commits are pushed to `origin/main`; unrelated agent work is kept
out of these commits until reviewed and verified together.

## Hour-four checkpoint — through 11:55

- The standard-decorator and semantic-gap waves were integrated and pushed
  (`15494a6`, `9118c09`, `6f4eed2`, `d5ed6b0`, `86fb69f`, `2428508`, `09eb1bd`).
  `15494a6` clean AOT run reached **178 passed / 28 failed / 3 skipped** and caught
  one declaration-extension regression (`emit/multifile-typeof-import-type-only`).
  Commit `8299667` preserved CommonJS local import extensions while retaining
  extensionless unsafe `node_modules` fallback specifiers; the corrected run is
  **179 passed / 27 failed / 3 skipped (206 executed, 86.9%)**, with **zero
  candidate-vs-pinned-oracle failures**, **zero candidate regressions**, and a
  passing wave-6 regression gate. All 27 failures are retained oracle-vs-historical-
  baseline discrepancies.
- Additional semantic and emitter waves landed:
  - `37cd26e` and `2485333`: external function return / tuple inference, shortest
    portable module specifiers, and `import type` alias expansion for declaration
    portability diagnostics. `declarationEmitUnsafeImportSymbolName`,
    `declarationEmitCommonJsModuleReferencedType`, and
    `declarationEmitUsingTypeAlias1` now match the oracle fully.
  - `c470ac5` and `04f2f3c`: block-scoped enums use `let`, and exported namespace
    enums use the namespace container assignment shape. Combined with `6f4eed2`,
    dotted namespace prefixes emit as merged blocks; `probe/enumMerging` now passes
    byte-for-byte.
  - `9118c09` and `d5ed6b0`: enum constant evaluation diagnostics TS2477/TS2478/
    TS18033/TS2432, merged enum symbols without spurious TS2300, enum await/yield
    diagnostics, arithmetic operand TS2362/TS2363, and destructuring binding checks.
    `probe-enums-more` is **6/6 passed**.
  - `86fb69f`: parser `[Await]`/`[Yield]` context tracking, TS1359 deferral, and
    static-block/JSX recovery. `probe-classes-enums` and `probe-jsx` now have zero
    candidate-diagnostic mismatches; `classStaticBlock22/26` and
    `jsxAndTypeAssertion` exact oracle stdout matches.
  - `7538652`: scanner hot-path optimization with experiment `0012-scanner-hotpaths.md`:
    paired median token-scan gains of 9-20% on ASCII/Unicode/TSX/TS workloads and
    61.7% on JSX text, with identical allocations, 1,428-case differential corpus
    parity, four-workload Native AOT output gate, and curated regression gate PASS.
  - `09eb1bd`: `noEmitHelpers` plumbed through tsconfig/CLI/emit options and redundant
    assertion parentheses around high-precedence expressions dropped. Standard
    decorator probe moved to **20 passed / 5 failed**, with all emissions matching
    the oracle; remaining failures are three semantic-diagnostic source cases.
  - `52a9799`: closed the final standard-decorator semantic diagnostics (TS1238 arity
    chains, static-private TS18013, contextual TS2304/TS7006), bringing the extra
    decorator probe to **25/25 passed**.
- Clean Native AOT `7e6631c` (detached worktree) re-ran the complete 209-configuration
  curated manifest and gate: **179 passed / 27 failed / 3 skipped**, candidate-vs-oracle
  failures **0**, regression gate **PASS** with zero regressions and 111 fixed cases.
  Shared tests at that checkpoint: **445/445 passed**.
- Extra probe status at this checkpoint: JSX **10 pass / 5 retained baseline-only /
  1 skip** (candidate-clean), classes/enums **18 pass / 14 fail / 1 skip** (all
  remaining candidate failures are emit/printer edge cases), enum-extra **6/6 pass**,
  declaration portability **4 pass / 1 fail / 4 skip** after `f497790` and `65ff713`
  (the remaining failure is the legacy CommonJS async/await + dynamic-import
  lowering case). Integrated tests reached **438/438** at `7538652`, **441/441**
  after `09eb1bd`, and **442/442** after `65ff713` in the shared tree.
- Active agents at this checkpoint:
  - **Newton:** class-static-block lowering/printer emit mismatches (13 probe configs).
  - **Peirce:** Parser hot-path profiling and safe measurable optimizations with
    experiment `0013` and exact AST/diagnostic gates.

All accepted commits are pushed; the shared worktree is kept clean between waves and
any remaining uncommitted files belong to an active agent.

## Hour-five checkpoint — through 12:55

- Integrated Newton's class-static-block and legacy async lowering wave as `2c59c2e`.
  The change adds ES2015 `__awaiter` lowering, static-block await/yield handling,
  deferred class-scope temporaries, static field/block ordering, class-expression comma
  forms, `extends` capture, private/static cross-class access, and comment/formatting
  alignment. Shared tests passed **454/454**. The classes/enums probe reached **28 pass /
  4 retained oracle-baseline differences / 1 skip**, with **zero candidate-vs-oracle
  failures**; the curated 209-configuration gate stayed at **179 pass / 27 retained
  discrepancies / 3 skips** with **zero regressions**.
- Re-ran the declaration probe at `2c59c2e`: `probe-declarations-more` is **4 passed /
  8 failed** (`8576bf4` fixed anonymous default-export function spacing and `7f4e75c`
  fixed object binding-pattern spacing). Remaining gaps include declaration literal
  widening, destructuring array types, binding-pattern inference, computed class-member
  declarations, and two unexpected TS2304 cases.
- Real-project configuration wave (`e1a6e21`, `a145c4f`, `cfa5caf`, `63ea411`, `9d6eab9`,
  `61c7273`):
  - implemented `tsconfig` `extends` (single value, arrays, recursive configs, cycle errors,
    relative `.json`/directory targets, and `node_modules` package exports/main targets);
  - each config layer resolves relative compiler paths against its own directory, tracks
    `pathsBasePath` separately for inherited mappings, supports `${configDir}`, and rebases
    inherited `files`/`include`/`exclude` relative to the originating config;
  - source discovery now handles extensionless directory includes, subtree excludes,
    implicit `node_modules`/`bower_components`/`jspm_packages` and hidden-directory pruning,
    default `outDir`/`declarationDir` exclusion, exact-file includes, and `files` + `include`
    unions; verified against pinned `tsgo --showConfig` on a real inherited fixture;
  - added common CLI flags (`--moduleResolution`, `--resolveJsonModule`, `--skipLibCheck`,
    decorators, class fields, strictness, `--declarationDir`, and related options);
  - implemented `declarationDir` routing for declaration and declaration-map output, source
    map relative paths, default discovery exclusion, and TS5069 validation. A direct
    two-project differential fixture produced byte-identical `js/nested/index.js`,
    `types/nested/index.d.ts`, and `types/nested/index.d.ts.map` hashes against oracle.
  - shared tests reached **463/463** plus one package-extends regression test (focused
    project-loader suite **8/8**); the post-change curated regression gate passed with
    **179 pass / 27 retained discrepancies / 3 skips, 0 regressions**.
- Real-world stress probe: copied the pinned TypeScript compiler's 77-file,
  9,400,100-byte `src/compiler` tree into ignored artifacts and ran both compilers with
  `--noEmit`. Oracle completed in 597 ms with 190 diagnostics (exit 2). The candidate hit
  a fatal CLR parser crash (`0x80131506`, exit `-1073741819`) with a repeated
  `ParseClassMemberModifiers -> ParseTypeMembersAfterOpenBrace -> ParseObjectOrMappedType`
  stack. This is a real high-priority parser/recovery bug, delegated to a dedicated
  subagent for minimal repro, regression test, and fix; no speed comparison is claimed.
- Module-resolution exploratory probe: 12 sources / 15 configurations produced **1 pass /
  0 failed / 14 skipped**. Thirteen skips are deliberate conformance-runner safety limits
  for rooted `@filename` units and `.js`/embedded-tsconfig fixtures, not compiler failures.
- Active disjoint subagents at this checkpoint:
  - **Bacon:** isolate and fix the real-project fatal parser recursion.
  - **Hume:** declaration-probe inference/emission gaps (`DeclarationEmitter*`/Semantic).
  - **Poincare:** legacy CommonJS async/dynamic-import lowering (`JavaScriptEmitter*`).

All accepted mainline commits are pushed to `origin/main`; in-progress agent changes stay
uncommitted until full review and differential verification.

## Final clean verification — code head `8f88079`, final repository head `015fb78`

- **Declaration and legacy emitter waves** (`d5d8277`, `45e9ab0`):
  - `d5d8277` fixed heritage-value `any`/error handling (TS2304 cascade), nested arrow
    generic environments, `const` literal declaration normalization and readonly field
    initializers, empty-destructuring omission, binding-pattern declarations, and
    tuple/array destructuring inference.
  - `45e9ab0` added CommonJS dynamic-import lowering, ES2015/ES2016 async arrows/functions/
    methods, `arguments` capture, helper ordering, and `noEmitHelpers` suppression.
    `probe-declaration-portability` reached **5 pass / 0 fail / 4 deliberate skips (100%
    executed)**; the legacy case is byte-identical to oracle. Seven focused tests added.
- **Parser real-project runaway fix** (`a317303`): the raw `<...>` balance heuristic was
  replaced by speculative validation using the actual type grammar. The pinned 77-file,
  9,400,100-byte TypeScript compiler source tree that previously grew past 9 GB and crashed
  now parses (parse-only validation) in **621 ms** on CoreCLR; `checker.ts` alone parses in
  **150 ms with zero diagnostics**. A focused comparison/generic-call regression test was
  added. Full semantic checking of that real project remains outside this test.
- **GitHub Actions Node 24 migration** (`1f33e27`): upgraded `actions/checkout` and
  `actions/setup-dotnet` from `v4` to `v6.1.0`, whose action metadata runs on `node24`,
  clearing the Node 20 deprecation annotations. The workflow change is pushed; no local
  runner equivalent is available to execute GitHub-hosted jobs locally.
- **Declaration probe formatting and ambient/computed wave** (`fd505dd`, `c506b21`):
  - `fd505dd` aligned arrow-body leading comments and object parentheses, empty
    multiline function bodies, lowered readonly-field trailing comments, array binding
    hole spacing, and semicolon class-element emission. `probe-declarations-more` moved
    from 5 to 8 passing.
  - `c506b21` collected shorthand `declare module "x";` ambient modules, preserved imports
    referenced only by computed class-member names, classified `any`-keyed computed methods
    as property arrow signatures, and emitted semicolon class elements. `declAnyComputed`
    now passes completely and `probe-declarations-more` moved to 9 passing.
- **External mapped intersection and default export wave** (`d93ee08`, `2c0e8e3`):
  expanded external object/mapped/intersection type declarations, resolved mapped key
  unions, selected the shortest valid local specifier without regressing `.js`-suffixed
  source imports, and wired inferred structured types for `export default` property
  accesses (`fp.l10ns`) into `_default` declarations while keeping raw entity-name exports
  intact. `probe-declarations-more` is now **10 passed / 2 failed** (`11/12` candidate-vs-
  oracle clean; one failure is a retained official-baseline difference on
  `declDestructuringArray1`; only `declComputedMember` remains a real candidate gap).
- **Default-export reference and naming follow-up** (`8f88079`): retained expression
  references for expanded default exports (so `export default new A()` keeps `class A`)
  and allocated `_default_1` when `_default` already exists. Exploratory
  `probe-declarations-more2` improved from 4/15/2 to **6 passed / 13 failed / 2 skipped**;
  full tests reached **481/481** and curated gate remained **179/27/3, 0 regressions**.
- **Rejected duplicate-binding experiment**: `c16d98b` added paired TS2300 diagnostics for
  nested parameter bindings, fixing `declDestructuring2` diagnostics, but over-reported
  TS2300 for `declDestructuring5`. It was reverted in `38c2fcd`; the net code tree is
  identical to the clean verified `8f88079` state and the next-wave scope distinction is
  documented in `docs/research/extra-probes.md`.
- **Authoritative clean Native AOT verification**: a detached worktree at final head `015fb78`
  (code tree identical to `8f88079`)
  (`C:\Users\sdfly\scratch\tsc-cs-eval-20261223-final3`) was published with
  `PublishAot=true` and run against the pinned oracle over all 159 sources / 209 curated
  configurations:
  - **179 passed / 27 failed / 3 skipped**, executed pass rate **86.9%**;
  - **0 candidate-vs-pinned-oracle failures** (all 27 failures are retained
    oracle-vs-historical-baseline discrepancies where candidate matches oracle);
  - wave-6 regression gate **PASS**, **0 candidate regressions**, 0 new skips, 0 missing
    tests; reports in `artifacts/conformance/final-015fb78-aot/`.
- **Clean AOT extra probes** (`final-015fb78-*` artifacts): JSX **10 pass / 5 retained
  baseline-only / 1 skip**, classes/enums **28 pass / 4 retained baseline-only / 1 skip**,
  standard decorators **25/25**, declaration portability **5 pass / 0 fail / 4 skipped**,
  declarations-more **10 pass / 2 fail**, declarations-more2 **6 pass / 13 fail / 2 skip**.
- **Fresh output-gated benchmark** at `c506b21` (`eng/benchmark.ps1 -Warmups 2 -Samples 5`, report
  `artifacts/benchmarks/latest/summary.json`): Go-vs-Go noise control p95 2.3% (`version`)
  and 7.9% (`medium`). Native AOT medians: `version` 18.49 vs 19.64 ms (ratio 0.942),
  `medium` 135.97 vs 76.53 ms (1.777), `declarations` 91.90 vs 61.21 ms (1.502),
  `huge-file` 313.52 vs 425.55 ms (0.737); executable 10.29 MiB vs Go 28.10 MiB. All four
  workloads passed byte-level output comparison. These are synthetic, output-gated
  measurements, not a full-compiler comparison.
- **Final tests and repository state**: `dotnet test TypeScriptCS.slnx -c Release
  --no-restore --blame-hang-timeout 30s` passed **481/481** with 0 failures and 0 skips.
  One isolated test-host `RegexRunner` CLR error was observed once during an earlier
  concurrent test run; immediate and subsequent full runs passed cleanly and it did not
  reproduce. All accepted code/test/doc changes are pushed; `origin/main` matches the
  clean verified code head `8f88079` (this log/status update commits documentation only).
  The exploratory manifest (`probe-declarations-more2`, 19 sources / 21 configurations)
  remains outside the curated gate as next-wave seed data.
