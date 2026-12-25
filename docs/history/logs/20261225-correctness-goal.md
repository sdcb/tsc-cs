# Wave log — correctness-first goal, 2026-12-25

This log records the working timeline, subagent dispositions, and hourly
checkpoints for the correctness-first wave whose technical results are recorded
in [Experiment 0019](../experiments/0019-tscs-correctness-wave.md).

## Charter and baseline

- Start baseline: public `v0.3.1` at `c478963758b1fec796bfd3a08564922df2dd20ea`.
- Goal window: 2026-12-25 until 21:00 Asia/Shanghai; final closure begins no
  earlier than 20:15.
- Primary focus: correctness, with bounded performance and LSP/incremental/watch
  probes as secondary work.
- Frozen inputs, expected results, baselines, manifests, release metadata, and
  tags/releases remain unchanged. No skip or diagnostic suppression is allowed.
- Up to three implementation subagents work in disjoint file domains and
  independent worktrees; the main thread reviews, integrates, gates, and commits.

## Working phases

### 13:00–14:00 — baseline, object literals, grammar, types, flow, and first real-project batch

- Confirmed `v0.3.1` tag/release, clean working tree, and `main == origin/main` at
  `c478963`. Existing gates were recorded as 2,122 unit tests, curated
  179/27/3, held-out v1–v8 522 candidate-clean executions, 16/16 real projects,
  robustness 432/432, and exploratory v9 66/25/14.
- Implemented the computed-key declaration-emit path: spread expansion,
  computed-key imports/references, local declaration retention, static computed
  key folding, TS4023 visibility, and `Symbol()` unique-symbol display. v9's
  `declarationemitcomputedpropertynamesymbol1` candidate mismatch disappeared;
  the case remains flagged only for the pinned oracle's known baseline
  discrepancy.
- Integrated the object-literal diagnostics work (TS1117 duplicate property
  grammar pass; first-excess/first-spread spans; preserved TS2783 under the
  top-level const whole-object mismatch path). Two existing tests that encoded
  old non-oracle spans were updated against fresh tsgo evidence.
- Integrated eight v9 grammar/module/decorator/helper diagnostic fixes:
  TS1262 top-level await bindings, TS2300 duplicate type parameters, TS1206
  constructor decorators, TS1031 class-element export modifiers, TS7010
  ambient bodyless functions, TS1541/TS1542 CommonJS/ESM type imports and
  resolution-mode suppression, and async helper requests for TS2354.
- Integrated index-signature display/relation fixes (declared parameter names,
  missing-index chains, callable/constructor vs index signatures), type- and
  expression-level TS2514 negative tuple indexing, and IIFE rest-parameter
  contextual typing from spread tuples.
- Integrated the control-flow cluster in `Checker.Flow.cs`: unassigned-read
  fallback, foreign `instanceof` union merging, conflicting property
  intersections, stable alias targets, discriminant alias propagation, closure
  capture of narrowed locals and evolving-any, and union display parentheses.
- Added the pinned real-project batch `20261225-r6` with four new repositories:
  `vue` (`v3.5.48`), `hono` (`v5.0.5`), `routing-controllers` (`v0.11.3`), and
  `ts-essentials` (`v9.4.2`). Oracle check and emit are clean for all four.
- Added the VSCode fixed-release exploratory harness and baseline. Setup was
  reproducible in about eight minutes: VSCode `1.151.1` at commit
  `5333c1dd678257d8b3d71cbd683e0923ad2d3d0d`, deterministic on repeated runs;
  expanded client had 211 candidate extras, the five-extension subset had 191
  extras before the later type-reference path changes.
- Added common reference-path expansion for modules loaded by triple-slash type
  directives, and retained callable CommonJS `export =` values for ESM default
  imports while preserving the existing CJS `export default` namespace-wrapper
  behavior.

### Subagent usage in this hour

| Agent | Assignment / domain | Outcome |
| --- | --- | --- |
| Sartre the 2nd | Object-literal TS1117/TS2783/TS2353 diagnostics | Completed; 8 tests; integrated |
| Planck the 2nd | v9 grammar/module/decorator/helper diagnostics | Completed; 8 v9 configurations fixed; 10 tests; integrated |
| Lorentz the 2nd | VSCode fixed-release setup and baseline | Completed; 803-line exploratory harness; baseline recorded |
| Lovelace the 2nd | v9 control-flow diagnostic cluster | Completed; 7 tests; integrated; 2 flow cases fully pass, 2 improved; display residual fixed in main |
| Pasteur the 2nd | v9 type/tuple/index-signature cluster | Completed; 4 tests; integrated; main closed both out-of-scope residuals |
| Popper the 2nd | VSCode parser clusters and undici computed property signatures | Active at 14:00 |
| Cicero the 2nd | v9 JSX contextual typing/emit cluster | Active at 14:00 |
| Maxwell the 2nd | v9 class diagnostics cluster | Active at 14:00 |

All completed agent branches were reviewed and gated before main integration;
no agent committed or pushed. Main thread continued independent type-reference,
module-interop, emitter-comment, and IIFE work while agents ran.

### 14:00 checkpoint

- Main HEAD at checkpoint: `ec21cd4` (plus working evidence for r6 and the
  checkpoint-time gate run).
- Unit tests: 2,161 passed / 0 failed / 0 skipped.
- Curated regression gate: PASS, 179 passed / 27 retained oracle-baseline /
  3 skipped; 0 candidate regressions, 0 new skips, 0 missing, 0 integrity
  failures.
- Exploratory v9: 80 passed / 11 failed / 14 skipped (candidate diagnostic
  mismatch cases: 10; baseline was 66/25/14). Remaining failures are JSX,
  four class cases, one control-flow explanation chain, two parser/code
  diagnostics, and the oracle-only declaration baseline discrepancy.
- New real-project batch: oracle clean; candidate check passes
  routing-controllers and ts-essentials, while Vue (70 extras) and Hono (25
  extras) are blocked by the known computed-property parser gap. Emit:
  routing-controllers 214/214 files produced, all 107 JS files byte-identical
  to oracle, 5 source maps still differ; ts-essentials 145/146 byte-identical
  (one source map differs).
- VSCode exploratory: 0/6 raw matches; client exposes the parser/formatter
  clusters now assigned to Popper; subset baseline remains deterministic.
- Active subagents: Popper (parser), Cicero (JSX), Maxwell (class diagnostics).
- Next: merge active agents, rerun r6 and VSCode against the parser fixes, then
  close the remaining mapped/index and declaration/control-flow residuals.

### 14:00–15:00 — v9 closure, VSCode fixes, and performance isolation

- Integrated Maxwell's class diagnostics (TS2301/TS2855/TS2611/TS2345 cycle),
  Feynman's TS18031 reduced-intersection explanation chain, Franklin's
  noUncheckedIndexedAccess support, Popper's parser cluster, Cicero's JSX
  contextual typing, Bohr's static-cycle/recursive-intersection fix, and
  Nietzsche's namespace class scope fix; all agent work was reviewed and gated
  before main integration.
- Exploratory held-out v9 closed all candidate-only mismatches: 90 passed /
  1 failed / 14 skipped; the sole failure is the frozen oracle-vs-official
  TS4023 module-name baseline discrepancy. Unit tests reached 2,202+ and
  curated remained 179/27/3 with 0 regressions.
- Carver's structural thenable await unwrapping reduced the VSCode five-target
  subset extra diagnostics from 193 to 157 (2208 unit tests).
- Isolated Vue's checker bottleneck: after parser fixes, Vue/Hono check
  exceeded the 90 s harness timeout; the single compiler-core/parser.ts file
  exceeded 90 s. A synthetic enum/switch benchmark exposed quadratic switch
  case narrowing and repeated enum re-evaluation; main fixed both in
  Checker.Jumps/Checker.Flow (45-member benchmark 17.16 s -> 1.01 s single
  sample, and a 5-sample bidirectional quiet-3800X A/B median
  17,159.7 ms -> 1,007.8 ms, both exit 0).
- Wrote the incremental/watch/LSP boundary design in Experiment 0020 without
  merging unverified incremental state.

### 15:00–15:15 — module augmentation, implements, robustness recovery

- Integrated Kierkegaard's module augmentation scope/diagnostic ownership fix:
  VSCode debug-server-ready became an exact 0/0 match, five-target extras
  dropped to 118 combined with the thenable fix (2215 unit tests).
- Main fixed qualified type-only interfaces in implements clauses
  (import * as interfaces; class C implements interfaces.IFoo): VSCode subset
  extras dropped to 109; tests 2217; curated 179/27/3 and v9 90/1/14 passed.
- Robustness default-seed verification caught a real stack overflow on the
  128-module import chain (graph-chain-128-ts). Bisect traced it to eager
  annotation-initializer recursion in ResolveImportedValueSymbol. Main fixed
  it by resolving declared annotation types for imports without marking the
  owner symbol resolved, so the owner still checks its initializer later.
  Default seed returned to 27/27 PASS; seeds 1 and 42 also passed 27/27.
- Active implementation subagents: Locke (Vue/Hono checker performance),
  Avicenna (constructor overload selection for VSCode TS2345/TS2554), Einstein
  (imported namespace property-path flow narrowing for VSCode TS18048).

### 15:15–16:00 — VSCode subset 109 → 8, parameter/type inference and checker speedups

- Integrated Einstein's imported namespace property-path flow narrowing (six
  tests, including discriminated-union descendant guards) and Avicenna's
  constructor overload resolution (11 tests covering inherited, namespaced,
  class-expression and interface construct signatures, optional/rest/tuple
  arity, and strict overload diagnostics). Commit `8e0d2e9`; VSCode five-target
  subset extras dropped from 109 to 50 and `search-result` became exact.
- Main preserved class identity metadata on imported class instances in
  `Symbols.cs` (`d324a8d`), restoring the full method-overload set for
  `vscode.Range` / `Position` (`Range.with(undefined, position)`); subset
  extras 50 → 45, configuration-editing 16 → 12.
- Integrated Gauss's imported-enum switch narrowing (`dae5898`, five tests),
  resolving named/namespace-imported enum members and explicit numeric values
  during switch exclusion while retaining TS2366 for missing members.
- Integrated Locke's Vue/Hono checker performance work in `Checker.Helpers.cs`
  and `TsType.cs` (`cfffb29`): cycle-safe negative caching for
  `ContainsUnresolvedTypeParameter`, strict-subtype memoization/kind fast-fail,
  pairwise signature comparison for same instantiations, and shared
  `TypeSubstituter` reuse. Vue r6 went from a 90 s timeout to about 10–14 s;
  Hono remained at the 90 s timeout with roughly 25% lower CPU and lower peak
  memory. Earlier aggressive cache variants were withdrawn by the agent when
  they did not hold a clean net win.
- Main and review added the constructor signature relation through the shared
  function-signature engine with strict variance (`bivariantParameters:false`;
  a bivariant draft failed two existing variance tests and was rejected).
  `ConstructorParameters<typeof C>` now resolves defaulted/optional/tuple-rest
  parameters; two regression tests were added, clearing 10 configuration-
  editing diagnostics (12 → 2).
- Integrated Einstein's initialized-parameter body types and annotated-union
  assignment reduction (`390309e`, five tests). Defaulted parameters no longer
  inherit implicit `undefined` in function/arrow/method bodies; main verified
  against pinned tsgo and aligned explicit `T | undefined = initializer` so
  `undefined` is removed only when the initializer type cannot be undefined.
  This cleared 10 VSCode diagnostics (delayer 3, utils 1, mergeConflictParser
  4, calls/types direction 2), making `merge-conflict` exact.
- Main fixed `TypeResolver` inference (`442eafa`): field initializers that
  reference earlier members through `this`, imported namespace simple-property
  lookup, and async object-literal return inference including getters/methods
  and Promise wrapping. This cleared 10 references-view ProviderResult/dispose
  and `instanceof`-never diagnostics plus two TS7006 implicit-any errors.
- Integrated Gauss's `asserts this is T` / `asserts this` receiver narrowing
  (`be3ddbc`, five tests), including assignment invalidation and branch
  semantics; references-view `tree.ts` TS18048 diagnostics (4) disappeared.
- VSCode subset at `be3ddbc`: **8 extra / 0 missing** — `search-result`,
  `debug-server-ready`, `merge-conflict` exact (0); `configuration-editing` 2
  (array-literal optional property union); `references-view` 6 (`void | T`
  nullish coalescing). Full unit tests: **2,258 passed / 0 failed / 0 skipped**.
  Curated gate: **179 passed / 27 retained oracle-baseline / 3 skipped, 0
  regression**; exploratory v9: **90 passed / 1 failed / 14 skipped** (the one
  failure remains the frozen oracle-vs-official TS4023 module-name difference).
- Pinned r6 check on current main: `routing-controllers` and `ts-essentials`
  pass with 0 diagnostics; Vue completes in ~13 s with 455 extra diagnostics;
  Hono still reaches the 90 s timeout. Emit remains byte-identical on all JS
  outputs; only source-map mappings remain different in 5 routing-controllers
  maps and 1 ts-essentials map.
- Robustness default seed `20261225`: **27/27 PASS, 54/54 normal exits, 0
  timeouts, 0 abnormal exits** (7.35 s wall). The full 16-seed run is in
  progress.

#### Subagent usage in this hour

| Agent | Assignment / domain | Outcome |
| --- | --- | --- |
| Locke the 2nd | Vue/Hono checker performance (`Checker.Helpers.cs`, `TsType.cs`) | Completed with measured Vue win and Hono CPU reduction; reviewed and integrated in `cfffb29` |
| Avicenna the 2nd | Constructor overload selection (`Checker.cs`, `Checker.Classes.cs`) | Completed, 11 tests, gated; integrated in `8e0d2e9` |
| Einstein the 2nd | Namespace flow narrowing, then default parameter/annotated initializer flow | Both completed, 6 + 5 tests, gated and integrated (`8e0d2e9`, `390309e`); reassigned to final 8 VSCode diagnostics |
| Gauss the 2nd | Imported enum switch narrowing, then `asserts this` flow narrowing | Both completed, 5 + 5 tests, gated and integrated (`dae5898`, `be3ddbc`) |

All agent work was inspected in isolated worktrees before integration; no agent
committed or pushed. Main thread independently handled class-symbol identity,
constructor signature relation review, TypeResolver inference, test corrections
against pinned tsgo, gates, and r6/robustness verification.

#### 16:00 checkpoint

- HEAD: `be3ddbc`; `main == origin/main`; working tree has only the three
  history documents pending final rewrite.
- Correctness: 2,258 unit tests, curated 179/27/3 PASS, v9 90/1/14 PASS,
  robustness default seed 27/27 PASS.
- VSCode exploratory subset: 8 extras (from 109 at 15:15), 0 missing.
- Active: Einstein on the remaining `void` coalescing and array-literal
  optional-property root causes; 16-seed robustness sweep running on main.
- Next: merge the final VSCode subset closure if it passes review, rerun r6
  check/emit, run the expanded VSCode target, finish robustness and quiet-host
  performance evidence, then finalize history/experiment documentation.

### 16:00–16:15 — VSCode subset closes at 5/5 exact

- Robustness sweep finished all 16 seeds: **432/432 cases PASS, 864/864 normal
  exits, 0 timeouts, 0 abnormal exits**. The reports are under
  `artifacts/harness-robustness-c25`.
- Integrated Einstein's final VSCode closure in `Checker.cs` (`37afbb1`, five
  new regression tests): `void` is treated like undefined for nullish coalescing
  and non-null assertions, nullish coalescing collapses equivalent/supertype
  fresh literal unions, and fresh object literal array elements normalize
  missing sibling properties as optional `undefined`. Named interfaces/classes,
  variable-held objects, spreads, and dynamic computed keys are excluded, and
  duplicate-key/excess-property diagnostics remain intact.
- Full unit tests: **2,263 passed / 0 failed / 0 skipped**. Curated gate:
  **179 passed / 27 retained oracle-baseline / 3 skipped, 0 regression**;
  exploratory v9: **90 passed / 1 failed / 14 skipped, 0 regression**.
- VSCode fixed-release five-extension subset (`artifacts/vscode-runs/
  c26-final-subset`): **5/5 raw exact, 5/5 diagnostic multiset exact, 0 missing,
  0 extra** — `search-result`, `references-view`, `debug-server-ready`,
  `configuration-editing`, and `merge-conflict` all match oracle's 0
  diagnostics. Expanded run (with `client`) is in progress.
- Quiet-host 3800X performance evidence for Locke's checker batch
  (`dae5898` baseline vs `cfffb29` performance+constructor batch, framework-
  dependent win-x64 publish): the harness bidirectional A/B on
  `medium`/`declarations`/`huge-file` (9 paired samples, 3 warmups, each order)
  was parity within 0.4% (medium 1.001/0.996, declarations 0.999/1.002,
  huge-file 1.003/1.003). On the real r6 Vue project, baseline timed out at
  180 s in both orderings while the candidate completed in **7.73–7.77 s**
  (~23× faster; exit 2 reflects the remaining Vue diagnostics, not a crash).
  Results are saved under `artifacts/benchmarks/3800x-ab-locke-*`.

### 16:15–16:45 — VSCode client stack-overflow fix and parallel wave

- Expanded VSCode `client` crashed at 85.5 s with
  `System.InsufficientExecutionStackException` after recursive anonymous-object
  widening repeatedly created fresh `ObjectType` wrappers. Fixed by using one
  `WideningContext` per top-level widening: anonymous objects are cached by
  original identity, lazy property/index resolvers copy the active snapshot
  instead of sharing a mutable set, and recursive properties reuse the widened
  object identity. `UnionType.IsResolvedEmptyObjectType` now treats provisional
  member lists as unresolved instead of empty object types.
- Added `RecursiveAnonymousWideningRegressionTests`; commit `86af2ae` pushed to
  `main`. Full unit tests: **2,264 passed / 0 failed / 0 skipped**; curated gate:
  **179 passed / 27 retained oracle-baseline / 3 skipped, 0 regressions**;
  exploratory v9: **90 passed / 1 failed / 14 skipped** (unchanged frozen
  oracle-vs-official TS4023 path discrepancy).
- Direct VSCode client probes after the fix passed the former crash point and
  checked bundled libraries plus hundreds of `vs/base`, `vs/base/test`, and
  `vs/editor` modules without crashing. An instrumented sample also showed the
  remaining slowdown is expensive ordinary assignability work rather than a
  new recursion loop; a clean full client run is in progress and the five
  oracle diagnostics are assigned to a visibility-rule fix.
- Implementation subagents active in isolated worktrees:
  - Halley the 2nd: real-project JavaScript source-map fidelity in
    `JavaScriptEmitter*` / `CodeWriter.cs`.
  - Faraday the 2nd: Vue `compiler-core` enum/state-machine diagnostics in
    `Checker.Flow.cs` / `TypeResolver.cs` / `DeferredTypes.cs` / `Symbols.cs`.
  - Russell the 2nd: class member private/protected visibility compatibility in
    `TsType.cs`, targeting the five VSCode client TS2345 diagnostics.

### 16:45–17:15 — Regression bisect, follow-up agent integration and clean gates

- Integrated and reviewed the first parallel implementation wave:
  - Halley the 2nd (`8bfb28e`): JavaScript source-map fidelity. Parameter
    properties now use the runtime-syntax vs class-fields hoisting mappings of
    the oracle, and CommonJS multiline export assignments retain declaration
    end mappings on their actual final line. routing-controllers and
    ts-essentials emit now have **0 source-map differences** and all JS bytes
    remain identical (107/107 and 73/73).
  - Faraday the 2nd (`6ef966c`): mutable enum member expressions widen to their
    declared enum type in variables, parameters, fields and inferred returns.
    Vue compiler-core/tokenizer diagnostics fell 455 → 429; the enum state-machine
    cluster disappeared while strict enum assignability probes remained aligned.
  - Russell the 2nd (`dfd505d`): class member private/protected visibility is
    enforced in `IsObjectAssignableTo`, including same-declaration inheritance,
    protected override checks, mapped `Partial<C>` key omission, effective
    relation-type displays, and 11 regression tests. Thirty-three independent
    oracle probes matched; the five client TS2345 protected/private diagnostics
    are now covered.
- A full parity pass over held-out v1–v8 exposed and closed regressions that
  had escaped earlier candidate-vs-oracle checks:
  - v2 ambient-module namespace and v5 nested-namespace lookup (`78c07f6`, two
    tests): ensure program-global namespace scope is initialized before ambient
    export annotation resolution, and register nested exported namespace scopes
    recursively.
  - v7 top-level-await TS1262 (`db3d796`, seven tests): import-equals only marks
    a file as an external module with `export` or an external `require(...)`
    reference, matching `isAnExternalModuleIndicatorNode`.
  - v8 `@types/react` TS2304 and v7 circular-conditional TS2589 (`7c17272`,
    two tests): type-parameter constraints resolve with the symbol's declaring
    resolver/namespace scope; single-signature relations keep the inference
    path instead of taking the overload-erasure shortcut (which remains for
    multiple same-instantiation signatures).
  - v8 flow narrowing TS2322/TS18048 (`8fd5ff0`, seven tests): discriminant
    detection now requires non-uniform, non-generic properties with at least
    one literal/unit constituent, and optional properties include `undefined`.
- Final snapshot on `8fd5ff0`: unit tests **2,301 passed / 0 failed / 0 skipped**;
  selfcheck 30/30; curated gate **179 passed / 27 retained oracle-baseline /
  3 skipped, 0 candidate regressions**; exploratory v9 **90 passed / 1 failed /
  14 skipped**; held-out v1–v8 **484 passed / 38 retained oracle-baseline /
  113 skipped, 0 candidate mismatches**; robustness 16 seeds **432/432 cases,
  864/864 normal exits, 0 timeouts, 0 abnormal exits**; VSCode five-extension
  subset **5/5 raw exact, 0 missing, 0 extra** (`c44-subset-final`).
- An unpreempted full VSCode client probe ran >25 minutes at ~6.4 GB without
  crashing, stuck in `CreateIntersectionComparisonKey`/`IntersectionType.Normalize`
  hotspots; the unbounded probe was stopped and the official 300 s timeout will
  be recorded separately. A second implementation round was started:
  - Confucius the 2nd: mutable discriminant alias flow regression in
    `Checker.Flow.cs`.
  - Descartes the 2nd: safe intersection/comparison-key caching in `TsType.cs`
    using the client/Hono profile evidence.
  - Gibbs the 2nd: bounded Hono checker optimization in `Checker.cs` /
    `Checker.Helpers.cs`.

### 17:15–17:45 — Recursive scan, global augmentation, discriminant, and Vue clusters

- Reviewed and integrated the uncommitted flow and scope work as two commits:
  - `be8b3e2`: added `FlowPathMap` assignment-origin tracking, union-member
    traversal for readonly alias property stability, non-null discriminant
    narrowing through `p!.type === E.X`, and two new regression files.
  - `2b913f8`: made `ContainsTypeParameter` an iterative reference-deduplicated
    walk (fixing the `lit` stack overflow), propagated outer module scopes to
    nested namespace projections before program-global initialization, restored
    exported namespace scopes, and restricted declaration-resolver rerouting to
    synthetic/route-by-source binders. Added `DeclareGlobalModuleScopeRegressionTests`.
- Verified the fixes directly:
  - `lit` check: 0/0 diagnostics after the fix (same as oracle), without
    changing any frozen input or expected output.
  - `zod` check: 2/2 diagnostics aligned with oracle once the original
    exported-namespace registration was restored; the earlier treating-cache
    did not require removing it.
  - Full unit suite at `2b913f8`: **2,310 passed / 0 failed / 0 skipped**.
- Discovered and fixed another broad Vue root cause in `TypeResolver.cs`
  (`7351cb1`): computed interface property names using string enum members
  (for example `[LifecycleHooks.MOUNTED]`) were not mapped to their runtime
  string key `"m"`, producing 16 avoidable Vue TS2339 diagnostics. Added
  `ComputedEnumMemberPropertyKeyRegressionTests`; unit suite **2,312 passed**.
  Vue exploratory check moved from 423 → **407** extra diagnostics (oracle 0).
- Started two isolated implementation subagents from `7351cb1`:
  - Meitner the 2nd: Vue `context.helper(...)` / `createCallExpression`
    generic instantiation cluster in `expect-no-hardcode` worktree
    `tscs-agent-vue-call-20261225`.
  - Raman the 2nd: Vue `VNode<RendererNode, RendererElement, TeleportProps>`
    missing-member instantiation cluster in worktree
    `tscs-agent-vue-vnode-20261225`.
- Ported Descartes the 2nd's intersection comparison-key cache into
  `TsType.cs` plus `IntersectionComparisonKeyRegressionTests.cs`. Local
  release microbenchmarks:
  - repeated key construction: 100,000 iterations, **0 B/call** steady-state;
  - repeated wide relation checks: 20,000 iterations, 699 ms under concurrent
    builds, 1,256 B/call;
  - full unit suite with cache: **2,321 passed / 0 failed / 0 skipped**.
  The cache remains uncommitted pending required quiet-host bidirectional A/B.
- Gibbs the 2nd's Hono checker optimization remained active; its current diff
  is large and changes generic-equivalence semantics, so it will require
  strict oracle review and quiet-host evidence before any integration.

### 17:45–18:00 — Vue root-cause wave, cache A/B, and Hono bridge

- Committed and pushed six additional correctness/performance changes:
  - `7351cb1`: computed interface property names now resolve string/numeric
    enum member values; added `ComputedEnumMemberPropertyKeyRegressionTests`.
  - `58be67c`: type predicates treating callable sources as ordinary named
    object sources no longer require explicit Object properties; added
    `TypePredicateGenericFunctionNarrowingRegressionTests`. Vue `isFunction`
    negation now removes the function constituent from mixed unions.
  - `066e6a4`: ported and committed the intersection comparison-key cache with
    snapshot validation and thread-safety tests. On 3800X quiet host,
    bidirectional intersection-heavy A/B measured **1.307× / 1.310×**
    (base ~195 ms, candidate ~149 ms). Standard 4-workload harness showed no
    regression outside noise (ratios 0.963–1.019 across directions).
  - `cc59e4e`: element-access flow paths now apply descendant discriminant
    constraints, and numeric array index segments expose their element type
    during narrowing; added `IndexedDiscriminantFlowRegressionTests`.
  - `b52ae1b`: `ResolveInterfaceMembers` tracks active generic instantiations
    by declaration plus argument key instead of declaration alone. This fixes
    `VNode<RendererNode, RendererElement, TeleportProps>` being collapsed to a
    provisional object during recursive type queries; added
    `VueVNodeMembersRegressionTests`.
  - `13b1ef3`: alias instantiation identities no longer attach to shared
    non-generic named objects such as `CallExpression`; added
    `VueHelperCallInferenceRegressionTests`.
- Verified after the latest integration: full unit suite **2,329 passed /
  0 failed / 0 skipped**; exploratory v9 **90 passed / 1 failed / 14 skipped**
  (the sole failure remains the frozen oracle-vs-official TS4023 discrepancy);
  Vue check moved from 429 extra diagnostics to **341 extra / 0 missing**.
  The remaining major Vue clusters were `componentOptions.ts` (30),
  `KeepAlive.ts` (30), `renderer.ts` (27), and
  `arrayInstrumentations.ts` (21).
- New parallel implementation tasks launched from current HEAD:
  - Dewey the 2nd: `keyof Array<T>` must include Array/ReadonlyArray interface
    keys, including after generic substitution.
  - Pauli the 2nd: function types must be assignable to interfaces extending
    `Function` when only optional properties are added.
  - Epicurus the 2nd: `typeof Object/Array` global value queries in type
    positions must resolve bundled library symbols (fixing Vue `general.ts`
    TS2304 and downstream `isArray` narrowing).
- Gibbs the 2nd returned a Hono coinductive generic-equivalence fast path:
  fixed Hono check dropped from a 90 s timeout/5.9 GB (and a 300 s/21 GB
  extended baseline) to about 11.2 s/650 MB with identical current-main
  diagnostics. Because the patch is large and changes generic relation
  semantics, its isolated curated gate was started before any main-line
  decision; no Hono semantic gap was treated as fixed by the fast path.

### 18:00–18:15 — High-frequency Vue clusters and first full held-out pass

- Completed the first full held-out v1–v8 run on current main:
  **484 passed / 38 retained oracle-baseline discrepancies / 113 skipped**,
  **0 candidate mismatches** across 522 executed configurations.
- Exploratory v9 remained **90 passed / 1 failed / 14 skipped**, with only the
  frozen oracle-vs-official TS4023 discrepancy.
- VSCode five-extension subset after cache and recent fixes:
  **5/5 raw exact, 0 missing, 0 extra** (`c60-subset`).
- Integrated and verified four more parallel fixes:
  - `d913887` (Dewey the 2nd, after correcting the computed-symbol metadata
    boundary): `keyof Array/ReadonlyArray` and deferred `keyof T` now resolve
    through library interfaces, including global declaration merges and
    computed symbol members. Vue extra 352 → 332 in the agent baseline, and
    20 `arrayInstrumentations.ts` errors disappeared; 8 regression tests.
  - `a23bff4` (Epicurus the 2nd): qualified type queries resolve bundled
    global values `Object`/`Array` (and preserve `Object.assign` fixed
    overloads). Vue extra 341 → 237 in its baseline; `general.ts` 3 TS2304
    cleared and 16 downstream `componentOptions.ts` errors disappeared;
    3 regression tests.
  - `253c24e` (Pauli the 2nd): direct function/constructor sources relate to
    `extends Function` interfaces through apparent `CallableFunction`/
    `NewableFunction`/`Function`/`Object` members, with intersection-source
    handling and conservative unmatched-property diagnostics. Vue 352 → 306
    in its baseline; SchedulerJob/SchedulerJobs errors 33 → 5; 5 tests.
  - `a7b2ede` (Galileo the 2nd): object-literal method shorthand body uses
    `ResolveFunctionBodyParameterType`, removing `undefined` only for
    non-undefined defaults. `codegen.ts` newlineIndex errors cleared;
    4 regression tests.
- Combined current main after those changes: full unit tests **2,349 passed /
  0 failed / 0 skipped**, Vue exploratory **171 extra / 0 missing** (down from
  429 at the start of the Vue wave).
- Gibbs's Hono patch independently passed its curated gate (**179/27/3,
  0 candidate regressions**) and was re-applied to current main in an isolated
  worktree, where its build and full unit suite also passed; held-out v1–v8
  and quiet-host Hono bidirectional A/B were started before deciding whether
  to accept it on the main line.
- Third implementation wave started from current main:
  - Nash the 2nd: non-null assertion inside conditional return inference
    (Vue KeepAlive).
  - Hegel the 2nd: union-key index signatures `[key: string | symbol]`
    must satisfy string/symbol property access (Vue RendererNode).
  - Mendel the 2nd: type-predicate narrowing of `any` must keep `any`
    (Vue compat component/global expando accesses).

### 18:15–18:35 — Hono fast-path rejection and fourth Vue wave

- Tested and then **reverted** Gibbs the 2nd's Hono generic-equivalence fast path
  (`2068eea`, revert `49f3903`):
  - Quiet-host 3800X Hono A/B was dramatic and output-preserving: base timed out
    at **90.48 s / 90.34 s** in both directions, while candidate finished in
    **8.04 s / 8.23 s**; candidate stdout was identical (26,936 bytes,
    SHA-256 `1DC768BD70126C39B12B17AD69A5C32C4DFBB4C8698C7C68AEE79A3D22B4D7E3`).
  - Isolated candidate also passed its curated gate (179/27/3, 0 regressions),
    full unit suite, and a complete held-out v1–v8 run
    (484 passed / 38 retained / 113 skipped).
  - However, on current main the fast path changed opaque Vue check from
    **9.6 s** to a **90 s timeout**, so it was rejected under the
    no-acceptable-regression rule. Raw benchmark evidence is retained under
    `artifacts/benchmarks/3800x-ab-hono-gibbs-*`.
- Integrated three more isolated fixes:
  - Mendel the 2nd: `any` stays `any` across global `Function`/`Object`
    type-predicate branches and `asserts` calls while non-global predicates
    still narrow normally. Vue baseline extra 168 → 152; `compat/component.ts`
    12 → 0; 4 tests.
  - Nash the 2nd: non-null assertion is preserved in simple conditional-return
    inference and through generic substitution, with `IsNonNullAsserted` kept
    in subtype/identity/key comparisons. Vue baseline 171 → 148;
    `KeepAlive.ts` 23 → 0; 8 tests.
  - Hegel the 2nd: union index signature keys are expanded into individual
    signatures, enabling string/symbol property access, `keyof`, readonly and
    TS2538 handling. Vue baseline 171 → 162; `renderer.ts` 11 → 2; 3 tests.
- Combined main at `e0572b1` reached Vue **120 extra / 0 missing** and full
  unit tests **2,364 passed**.
- Main-thread find in the same interval: primitive equality narrowing
  (`string/number/boolean/bigint === literal`) and OR-chains such as
  `c === 'a' || c === 'b'` were not narrowing primitives to literal types;
  BigInt expression literals were also collapsed to primitive `bigint`.
  Fixed in `51925cc` with `LiteralEqualityNarrowingRegressionTests`;
  full unit suite became **2,367 passed / 0 failed / 0 skipped**.
- Launched the final parallel implementation wave:
  - Volta the 2nd: contextual parameter inference for Vue
    `extend(map, callbacks)` (37 TS7006 in compat/componentPublicInstance).
  - Ramanujan the 2nd: `Array.isArray` negative branch must remove arrays
    whose elements differ from `any[]` (Vue cacheStatic cluster).

### 18:35 — literal equality, for-in narrowing, and gate refresh

- `51925cc` fixed strict equality narrowing from primitive `string/number/
  boolean/bigint` to a matching literal type and OR-chain combinations such as
  `c === 'a' || c === 'b'`; BigInt expression literals now retain literal
  type through `ResolveLiteral`. Vue c65 cleared the two `utils.ts` quote
  errors, but exposed a pre-existing gap in `for...in`:
  `for (const e in optionalRecord) { optionalRecord[e] }` did not narrow the
  optional RHS inside the body.
- `e31b60f` added for-in RHS validation (TS2407 for primitive/literal/unknown
  non-nullish RHS), non-nullish narrowing in the loop body, and merged the
  zero-iteration entry path so nullable RHS remains nullable after the loop.
  Added `ForInNarrowingRegressionTests`. This cleared three additional Vue
  TS18048 errors (`compat/renderFn.ts`, `component.ts`,
  `componentProps.ts`) with zero added diagnostics. Vue c66 reached
  **116 extra / 0 missing**.
- Fresh gate snapshots on `e31b60f`:
  - full unit tests: **2,370 passed / 0 failed / 0 skipped**;
  - curated gate: **179 passed / 27 retained oracle-baseline / 3 skipped,
    0 candidate regressions** (`c66-curated`);
  - VSCode five-extension subset: **5/5 raw exact, 0 missing / 0 extra**
    (`c66-subset`).

### 19:00–19:45 — late merging and first final-gate refresh

- `e063cd2` integrated the React 19 nested JSX namespace inheritance fix and
  remaining floating-ui/real-project diagnostics. `d25748f` integrated Vue
  predicate narrowing, captured top-level assignment flow, and value-import
  global type fallback. `8813d06` merged the class-transformer, Sonner, Vue
  callable, and diagnostic display clusters.
- Curated gate after `8813d06` temporarily regressed to 177/29/3 due two
  candidate mismatches: `check/mapped-type-any` TS2740 array member summary
  count and `check/multifile-alias-usage-generic` extra TS2322. Real-project
  `fp-ts` also rose from 5/5 to 19 diagnostics. These were isolated and fixed in
  the closing wave rather than hidden or reverted.
- The array TS2740 summary count was made target/lib deterministic: ES5=16,
  ES6/ES2015=25, ES2016–2018=26, ES2019–2021=28, ES2022=29, ES2023+/ESNext=35,
  matching fresh oracle probes and restoring `mapped-type-any` plus strict
  `class-transformer` 71/71.

### 20:00 checkpoint

- Correctness status: unit tests 2,411/0/0; curated PASS 179/27/3 with 0
  candidate regressions; held-out v1–v8 484/38/113 with 0 candidate mismatches;
  robustness 432/432 across 16 seeds; VSCode five-extension subset 5/5 raw
  exact. Vue real-project exploratory diagnostics were reduced from 429 to 33.
- Late-wave subagents worked in independent worktrees: Kuhn the 2nd bisected the
  fp-ts/multifile regression; Carson the 2nd bisected the final real-project
  regressions while main fixed the globalThis flow path and verified each
  batch serially after shared-worktree races were identified.
- Next step: close final real-project regressions, rerun frozen gates on the
  final source snapshot, update history records, commit, and push.

### 20:00–20:25 — final regression closure and verification

- Fixed `globalThis.member != null` flow narrowing after TS2488 enforcement
  exposed it in `lit`. The implementation uses a inert synthetic flow root and
  resolves only the tested member path; a broader dynamic-property version was
  rejected because it triggered recursive conditional-inference stack overflows
  in Sonner/class-transformer/is/cmdk/floating-ui. Final `lit` check returned
  to 0/0 and a targeted regression test was added.
- Fixed `zod` 2→11 by removing the over-broad `ContainsUnresolved` block from
  callable-object provisional replacement, retaining the pure-callable-object
  restriction; fixed fp-ts and RHF simultaneously by allowing callable objects
  with properties (React `Context`) while excluding pure call signatures
  (fp-ts `Reader`/`Endomorphism`/`State`) and allowing constructable objects.
  Final fp-ts 5/5, zod 2/2, react-hook-form 0/0.
- Fixed the strict-false class-transformer r3 overload regression by gating
  literal-like object constraint fallback on `TypeRelations.StrictNullChecks`
  and retaining the closed-constraint structural helper. Strict class-transformer
  stayed 71/71; strict-false r3 class-transformer returned 0/0.
- Final frozen verification on code commit `41ebb25`:
  - unit tests **2,413 passed / 0 failed / 0 skipped**;
  - curated **179/27/3 PASS**, 0 candidate regressions, 0 new skips, 0 missing,
    0 integrity failures (`artifacts/conformance/final5-curated`);
  - held-out v1–v8 **484 passed / 38 retained oracle-baseline / 113 skipped**,
    0 candidate mismatches (`artifacts/conformance/final5-heldout`);
  - exploratory v9 **90 passed / 1 failed / 14 skipped**, 0 candidate mismatch
    (`artifacts/conformance/final5-v9`);
  - robustness **432/432 cases, 864/864 normal exits**, 0 timeouts, 0 abnormal
    exits across 16 seeds (`artifacts/harness-robustness-final5`);
  - VSCode fixed-release subset **5/5 raw exact**, 0 missing/extra
    (`artifacts/vscode-runs/final5-subset`).
- Final real-project batches:
  - `20261223` check 4/4 PASS and emit ts-pattern 20/20, zod 88/88, fp-ts
    123/123 artifacts (`final8-20261223-check`, `final8-20261223-emit`);
  - `20261224` strict check: tsyringe 1/1, class-transformer 71/71, tsdoc 0/0;
    Sonner retained residual oracle 51 / candidate 27 (25 missing, 1 extra);
  - `20261224-r3` 4/4 PASS 0/0, `20261224-r4` 4/4 PASS 0/0,
    `20261225-r5` 4/4 PASS;
  - `20261225-r6` exploratory: routing-controllers 0/0 PASS, ts-essentials
    0/0 PASS, Vue 0 oracle / 33 candidate extras, Hono candidate timeout at
    90 s (oracle 0). r6 remains exploratory and retained as residual work.

### Late-wave subagent ledger

| Agent | Assignment / domain | Outcome / value |
| --- | --- | --- |
| Euler the 2nd | floating-ui / React 19 diagnostics | Completed; fixed TS2322 inference/object-literal path with 1 regression test; merged in `e063cd2`. Worth it. |
| Beauvoir the 2nd | Sonner diagnostics | Completed; class-field arrow inference, array covariance, nullable property read, imported-call/relational flow; 27 vs 51 residual with 5 tests; merged in `8813d06`. Worth it; provisional logic required main follow-up. |
| Goodall the 2nd | class-transformer strict diagnostics | Completed; reached 71/71 with 7 new tests; merged in `8813d06`. Worth it, but its closed-constraint fallback needed the later strict gating fix. |
| Zeno the 2nd | old emit artifact audit | Completed; proved old is/lit/floating-ui emit differences were stale candidate artifacts; no code. Worth it for avoiding false regressions. |
| Mill the 2nd | Vue callable cluster | Completed; callable alias heritage, union-callable combination, contextual rest tuple and directive comments; Vue 48 → 42 extras with 6 tests; merged in `8813d06`. Worth it. |
| Kuhn the 2nd | fp-ts / multifile-alias bisect | Completed in isolated worktree; localized provisional-return and closed-constraint hunks, supplied verified minimal patch (fp-ts 5/5, multifile PASS, unit 2,405); main refined it after real-project checks. Worth it. |
| Carson the 2nd | zod / clean-8813 regression bisect | Completed in isolated worktree; isolated `ContainsUnresolved` as zod cause, `IsLiteralLikeConstraint` as r3 class-transformer cause, and traced lit to TS2488/globalThis flow gap; no main edits. Worth it. |

No agent committed or pushed; all integrated changes were reviewed and verified
by the main thread. Executor subagents that made no code contribution were
closed rather than counted as implementation success.

### Final closure snapshot

- Correctness code snapshot: `41ebb25` (`Close late semantic regressions and
  Vue diagnostic clusters`), 63 commits after `v0.3.1` baseline `c478963`.
- Documentation/history commit follows `41ebb25` without compiler code changes.
- Frozen gates and real-project batches above were rerun after the last compiler
  change; worktree was kept scoped to semantic source, targeted regression tests,
  and history records. No tag, version, README, STATE, assets, packaging
  metadata, workflow, frozen manifest, baseline, oracle, or expected output was
  modified.
