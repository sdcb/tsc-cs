# TypeScript-Go alignment gap inventory (2026-12-24)

This is the first-hour architecture audit for the overnight wave ending at
09:00 Asia/Shanghai on 2026-12-24.  It records the current C# modules mapped
to the pinned `typescript-go` oracle, the semantic invariants that are still
missing, and the three core domains selected for staged alignment.

## Pinned baseline

- C# baseline commit: `65f609acc3545714a813604234bd24b57ab1db2e`
- `typescript-go`: `89d5d5b2849a0db0957065889ca58536fa6d2e4a`
- TypeScript submodule: `5848bc5157b22ff7f4e3369f4645a514a433b15f`
- Oracle: `C:\Users\sdfly\scratch\tsc-cs-tools-scripttest\tsgo.exe`, Version 7.1.0-dev
- .NET SDK/runtime: 11.0.101 / 11.0.1; primary target Windows x64 / Native AOT
- Baseline gates: 757 xUnit tests; `ts-pattern` PASS, `type-fest` PASS, `zod`
  2 vs 11 diagnostics (missing 0, extra 9), `fp-ts` 5 vs 39 diagnostics
  (missing 0, extra 34); emit 20/20, 88/88, 123/123 byte-identical; frozen
  held-out 49 passed / 3 failed / 12 skipped; curated gate 179 passed / 27
  retained oracle-baseline failures / 3 skipped with zero candidate regressions.

All mappings below are structural.  A file name overlap is not evidence of
algorithmic fidelity; the **gap** column records where the current model still
deviates from the pinned Go implementation.

## Module matrix

| C# module(s) | Pinned `typescript-go` module(s) | Current responsibility | Gap / alignment status |
| --- | --- | --- | --- |
| `Syntax\Scanner.cs`, `Scanner*` | `internal/scanner/*.go` (4,425 lines) | UTF-8 byte scanner, tokens, escapes, regex/template re-scan | Partial token model, but no upstream `NodeFlags`/parser context flags or subtree facts. Preserve behavior; not selected for this wave. |
| `Syntax\Parser.cs`, `SyntaxNodes.cs`, `SyntaxKind.cs` | `internal/parser/*.go` (9,432), `internal/ast/ast.go`, `ast_generated.go`, `utilities.go` | Hand-authored typed AST and recovery parser | Partial coverage; AST node fields are bespoke rather than generated from upstream. Real-project diagnostics are mostly checker-driven; not selected in this wave. |
| `Syntax\Token.cs`, `Text\*` | `internal/ast/token.go`, `positionmap.go`, `internal/core`, `stringutil` | Byte spans, raw/cooked values, lazy UTF-8/UTF-16 map | Already aligned on UTF-8 byte spans and boundary conversion. Maintain as invariant. |
| `Semantic\ModuleBinder.cs`, `ModuleSymbols.cs`, `Symbols.cs` | `internal/binder/binder.go` (2,784), `nameresolver.go` (498), `referenceresolver.go` (262), `internal/ast/symbol.go`, `symbolflags.go`, `nodeflags.go`, `subtreefacts.go` | Per-file binding, module/namespace/import/export tables, declaration dictionaries | **Misaligned:** no unified `SymbolFlags`/`NodeFlags`, no upstream exclusion/merge masks, no reference tracking, mutable checker fields live on `ValueSymbol` (`Type`, `IsTypeResolved`, `DeferredTypeResolver`). Selected as Domain C. |
| `Semantic\Checker.cs`, `Checker.Helpers.cs`, `Checker.Classes.cs`, `Checker.Enums.cs`, `Checker.Decorators.cs`, `Checker.Jumps.cs` | `internal/checker/checker.go` (32,296), `grammarchecks.go` (2,185), `symbolaccessibility.go` (876), `jsx.go` (1,488) | Declaration/grammar checks, symbol resolution, calls, members, classes, JSX, diagnostics | Partial and monolithic. Call/inference logic is interleaved with 9k-line `Checker.cs`; no node-check flag cache or upstream `resolveName` meaning masks. Selected through Domains A/B. |
| `Semantic\TsType.cs`, `DeferredTypes.cs`, `TypeResolver.cs` | `internal/checker/types.go` (1,474), `mapper.go` (326), `relater.go` (5,044), conditional/mapped portions of `checker.go` | Type classes, deferred aliases/indexed/conditional/mapped types, materialization, substitution, relation checks | **Misaligned:** no `TypeFlags` bit model, no `TypeMapper` kinds/composition/backreference mapper, no relation-kind result or relation cache, no structured `CheckFlags`; dynamic `Materialize` and recursive substitute do work that upstream expresses through flags and mappers. Selected as Domain A. |
| Inference methods in `Checker.cs` (`CheckArgumentsWithContext`, `InferTypeArgumentsCore`, `BindGenericParameters`, `TryMatchSignature`, overload scoring) | `internal/checker/inference.go` (1,684) plus call/overload sections of `checker.go`, `mapper.go` | Argument contextual checking, generic inference, overload candidate matching | **Misaligned:** inference is embedded in `Checker.cs`, with provisional mapping heuristics and syntax-based overload scores instead of upstream `InferenceContext`, priority bits, candidate phases and backreference mapping. Selected as Domain B. |
| `Semantic\Checker.Flow.cs`, `Checker.Jumps.cs` | `internal/checker/flow.go` (2,764), `internal/ast/flow.go` | Narrowing state, assignments, condition aliases, switches, loops, jumps | **Misaligned:** dictionary-based `FlowState` (`Assigned`, `Narrowed`, `Paths`, `Conditions`) approximates a graph; no `FlowFlags`/`FlowNode` antecedents or shared/referenced labels. Existing behavior is valuable; CFG migration is deferred until Domains A-C land. |
| `Emit\DeclarationEmitter*.cs`, `DeclarationType.cs` | `internal/transformers/declarations/*.go` (4,217), `internal/checker/emitresolver.go` (1,330), `internal/checker/nodebuilder*.go` | Declaration emit and return-type inference | Parallel custom implementation (6,000+ C# lines) with no shared AST transformer pipeline or checker emission resolver. Kept behind existing gates; not in the first three domains. |
| `Emit\JavaScriptEmitter*.cs`, `TypePrinter.cs` | `internal/printer/*.go` (15,127), `internal/transformers/*.go` (24,779), `internal/nodebuilder` | Direct JS/CommonJS/ESNext lowering and printing | Parallel custom emitter, not a transformer pipeline. Emit byte gates are strong on covered projects; keep fixed while semantic domains align. |
| `Emit\SourceMap\*` | `internal/sourcemap`, `internal/spanmap` | V3 sourcemap and range mapping | Partial; retain existing differential output tests. |
| `Compilation\Compilation.cs`, `ModuleGraph.cs`, `Project\ProjectLoader*.cs`, `ModuleResolver.cs`, `PackageJsonInfo.cs` | `internal/compiler/*.go` (7,542), `internal/module/*.go` (3,217), `internal/project`, `packagejson`, `tsoptions` | Project load, module graph, config/extends, package resolution, CLI compilation | Partial single-shot compiler. Missing upstream `Program`/checker pool lifecycle, project references, content mapper, incremental reuse, include processor; module resolver is smaller than upstream. Deferred. |
| `Diagnostics\*` | `internal/diagnostics/*.go`, `internal/diagnosticwriter` | Generated diagnostic catalog and formatting | Catalog is generated from upstream; preserve exact codes/spans and never relax expectations. |
| — | `internal/evaluator`, `internal/api`, `internal/ls`, `internal/lsp`, `internal/fourslash`, `internal/project`, `internal/module` specifier services | Watch/build/API/LSP/fourslash/project graph | Not present. Out of scope for this overnight wave; recorded so a clean CLI pass is not mistaken for a language service. |

## Highest-leverage domains selected for this wave

### Domain A (first): Type representation, mapper, instantiation and relation

Why first: the remaining `zod` and `fp-ts` failures are dominated by
conditional/mapped/indexed types, generic `this` substitution, and HKT
instantiation.  Upstream expresses these with `TypeFlags`, typed `TypeMapper`
kinds, mapper composition and backreference maps; the C# checker instead
re-derives structure with recursive `Materialize`/`Substitute` calls.  Aligning
this layer improves correctness and gives Domain B the same mapping semantics
as `inference.go`.

Target C# files: `Semantic/TsType.cs`, `DeferredTypes.cs`, `TypeResolver.cs`,
plus new `Semantic/TypeFlags.cs`, `TypeMapper.cs`, and focused tests.

Stages:

1. Add `TypeFlags` (subset/order matching `internal/checker/types.go` and
   relevant TS compiler `TypeFlags`) and a derived-flags helper with
   classification invariants for every `TsType` subclass.
2. Port `TypeMapperKind` and simple/array/merged/composite/deferred/backreference
   mapper composition from `internal/checker/mapper.go`; route a bounded set of
   existing substitution call sites through it and prove behavior unchanged.
3. Move conditional/mapped/indexed evaluation dispatch onto flags + mapper;
   fix real-project root causes (starting with `zod` `$ZodError` conditional
   generic and `fp-ts` HKT mapper/URI preservation) with minimal regressions.

### Domain B (second): Generic inference and overload resolution

Why second: `inferFromGenericFunctionReturnTypes2` remains the one real
held-out candidate failure, and the residual `fp-ts` Record/IOEither/TaskEither
clusters depend on call inference and overload candidate selection.  Domain A's
mapper is a prerequisite for the upstream backreference and priority rules.

Target C# files: `Semantic/Checker.cs` inference/call sections, new
`Semantic/Checker.Inference.cs` (and, if needed, `Checker.Overloads.cs`),
focused tests.

Stages:

1. Extract the inference state/priority/candidate model into a dedicated
   partial file with provenance to `inference.go`; preserve the 757-test gate.
2. Introduce explicit `InferencePriority`/candidate phases and mapper-backed
   backreferences; replace provisional-return heuristics only where equivalent
   upstream rules are ported.
3. Align overload applicability/tie-breaking with upstream call resolution;
   verify with held-out inference cases and four real projects.

### Domain C (third): Binder/symbol flags and declaration merging

Why third: this is the structural prerequisite for multi-file correctness,
incremental reuse and later LSP work.  Current `TypeSymbol`/`ValueSymbol`
dichotomy and ad hoc declaration dictionaries can hide merge/meaning bugs.
Changes must be staged so the well-tested checker remains usable.

Target C# files: `Semantic/Symbols.cs`, `ModuleSymbols.cs`, `ModuleBinder.cs`,
new `Semantic/SymbolFlags.cs` (and node-fact metadata where needed), focused
tests.

Stages:

1. Add upstream-shaped symbol/meaning flags and explicit merge-exclusion masks;
   attach metadata to existing symbols without changing lookup behavior.
2. Port declaration-merge tables and late-binding container rules from
   `binder.go`; cover interface/class/function/enum/namespace/module merges.
3. Separate persistent binder metadata from checker-owned memoized types so
   linked symbols can be invalidated or reused per program.

## Execution contract

- Every accepted core-domain change runs: full xUnit tests, four frozen
  real-project check, byte-exact emit for the three emit-capable projects,
  frozen held-out manifest, and curated regression gate with zero candidate
  regressions/new skips.
- No oracle, baseline, expected file, manifest or skip list is modified; no
  assignability relaxation or diagnostic suppression is accepted as a fix.
- Performance changes are considered only after semantic and output gates pass;
  any retained optimization is reported with full-chain AOT elapsed/CPU/RSS.
- Provenance comments cite the pinned Go file and function/algorithm translated.
  Files remain in the C# compiler namespace; migration is incremental, not a
  second parallel checker.

## Overnight alignment log (as of 00:50 Asia/Shanghai)

- `a356ffa` — Mapped members are resolved lazily by literal key during
  destructuring, and intersection destructuring prefers explicit constituent
  properties before index signatures (`createUnionOrIntersectionProperty`).
  This removed the zod `to-json-schema.ts:462` implicit-any mismatch; zod extra
  diagnostics moved from 4 to 3 with no real-project or unit-test regression.
- `ad916ff` — Domain C class/function declaration merging: the binder retains
  class and function declarations on one `ValueSymbol` (including nested
  namespaces and reversed declaration order), `SymbolFlagsAdapter` reports
  `Class | Function`, merged value types expose both construct and call
  signatures, and non-ambient merges report TS2813/TS2814 while ambient merges
  remain callable. Added four focused tests.
- `261da17` — `TypeResolver.RegisterNamespaceMember` now gates type-space
  merges with `SymbolFlagsAdapter.CanMerge`, merging interface/class in both
  orders, interface/interface, and enum/enum while preserving relative
  declaration namespaces. Added three focused tests.
- `85aaddb` — Unannotated contextually typed arrow bodies infer their return
  from return expressions instead of validating every branch against the
  contextual return; contextual mismatch reporting is deferred in the
  expression checker while nested callbacks retain contextual parameter types.
  Both zod `parse.ts` TS2322 extras disappeared; zod extra diagnostics moved to
  1 (the remaining v3 polymorphic-`this` relation). Added three focused tests.
- `df6b452` — Conditional expression branches defer contextual object/array
  mismatch diagnostics to the whole expression, matching the pinned checker's
  contextual-mode behavior. Added one focused test.
- `7162c72` — Annotated conditional returns validate each branch against the
  declared return type without also emitting a duplicate whole-return error.
  Added one focused test.
- `d2156a0` — Non-exported members of non-ambient nested namespaces are no
  longer exposed through the ambient-module fallback. Added one focused test.

At `7162c72` (before the final namespace-lookup test), the clean unit suite was
822 passed, fp-ts check was 5 oracle / 37 candidate (32 extra, down from 34),
and the frozen held-out run remained 49 passed / 3 failed / 12 skipped with only
`inferFromGenericFunctionReturnTypes2` as a real candidate failure. After
`d2156a0` the unit suite is 824 passed. The worktree is still in progress; the
remaining semantic gaps in the matrix above are not closed.

### Continued alignment log and current verified state (01:15)

- `7ebf0dc` / `2347d3d` — Namespace qualified lookup now consults exported
  member metadata while lexical lookup keeps namespace locals, and synthetic
  namespace module types print `typeof N` instead of a synthetic `::` import
  path. `120db4c` tracks implicit exports per ambient/non-ambient block rather
  than per aggregated namespace.
- `bba8671` — Added the upstream-shaped `InferencePriority` flags and a pure
  `InferenceCandidateSet` model (priority replacement, contravariance/bivariance,
  combination masks). This model is staged infrastructure; the checker hot path
  still uses the bootstrap inference state and is not yet switched wholesale.
- `82cfd29` — Structural relation now binds polymorphic `this` on object
  members, handles same-declaration generic method constraints, and projects
  mapped indexed-access members. The frozen zod project now passes with
  oracle 2 / candidate 2 diagnostics, zero extras/missing.
- `7d15c13` — Object-literal shorthand methods assigned to overloaded callable
  properties now receive the intersected contextual signature; focused tests
  cover arity filtering and type-parameter alignment.
- `9d62120` — Generic inference/default fixes: declared library defaults are
  recovered at call boundaries (`Promise.then` `TResult2 = never`), contextual
  return types propagate through nested generic calls and non-async function
  expressions, provisional function candidates are refined by argument
  evidence, and intersection/naked-type-variable/literal-constraint handling
  follows `inference.go`. The held-out candidate failure
  `inferFromGenericFunctionReturnTypes2` now matches the oracle; the full
  frozen held-out manifest is 50 passed / 2 oracle-baseline-only failed / 12
  skipped (96.2% of executed configurations).
- `2b66c02` — `ContainsUnresolvedTypeParameter` traverses callable generic
  arguments/call/construct signatures, and anonymous-object inference no
  longer widens non-fresh literal unions in properties. fp-ts check moved from
  39 candidate diagnostics (34 extra) to 15 candidate diagnostics (10 extra).

Current verified state at `2b66c02`: 860 xUnit tests pass; `ts-pattern`,
`type-fest`, and `zod` checks match the oracle (0 extras/missing); `fp-ts`
check has 5 oracle / 15 candidate diagnostics (10 extra, missing 0); emit
artifacts are byte-identical 20/20 (`ts-pattern`), 88/88 (`zod`), and 123/123
(`fp-ts`); frozen held-out is 50 passed / 2 oracle-baseline failed / 12 skipped;
curated gate is 179 passed / 27 retained oracle-baseline failed / 3 skipped with
0 candidate regressions, 0 new skips, and 0 runner integrity failures.

The remaining ten fp-ts extras are in `Apply.ts` (2), `EitherT.ts` (1),
`NonEmptyArray.ts` (4), `pipeable.ts` (2), and `Tree.ts` (1). They are being
worked as a separate inference/overload/HKT cluster in `Checker.cs`; the matrix
gaps above (unified mapper wiring, flow CFG, declaration emit pipeline, and
language services) remain real gaps.

### Continued alignment log and current verified state (01:35)

- `fbfffc2` — Contextual arrow expressions with explicit generic parameters
  select the matching generic overload of an overloaded callable contextual
  type. This removed the two fp-ts `pipeable.ts` extras; fp-ts check moved to
  5 oracle / 13 candidate diagnostics (8 extra, missing 0).
- `c01620a` — Added the exact pinned `ast.CheckFlags` bit model and composite
  masks (`Synthetic`, `NonUniformAndLiteral`, `Partial`), exposed derived
  `Flags` and `CheckFlags` on C# symbols, and attached `DeferredType` when a
  `ValueSymbol` receives a deferred type resolver. Added four focused tests.
- `0f71015` — Added the exact pinned `TypeFlags` companion `ObjectFlags` model,
  including reused-bit scope annotations and composites. This is staged
  representation work; the classifier/cache wiring is still incomplete. Added
  two focused tests.
- `ebc4483` — TypeMapper is now wired through real instantiation paths
  (mapped name/value templates, distributive conditionals, infer branch
  mappings/backreference defaults, recursive alias arguments, mapped-property
  and conditional-candidate substitution, heritage constructors). Added an
  allocation-light one-source identity lookup and seven mapper tests. No
  diagnostic-count change on fp-ts, but the hot paths now use the upstream
  mapper contract rather than ad-hoc dictionaries.
- `4809036` — Separated checker-owned `ValueSymbol` state (`Type`,
  `IsTypeResolved`, `DeferredTypeResolver`, evolving-any state, write/mapper/
  name/containing-type links) into an upstream-shaped `ValueSymbolLinks`
  object with an explicit `ClearTypeCache` boundary; added mapped and deferred
  symbol-link models and three tests. All existing public accessors forward
  through the links object, so checker behavior is unchanged.

Current verified state at `4809036`: 877 xUnit tests pass; `ts-pattern`,
`type-fest`, and `zod` checks match the oracle (0 extras/missing); `fp-ts`
check has 5 oracle / 13 candidate diagnostics (8 extra, missing 0); emit
artifacts remain byte-identical 20/20 (`ts-pattern`), 88/88 (`zod`), and
123/123 (`fp-ts`); frozen held-out is 50 passed / 2 oracle-baseline failed /
12 skipped (96.2% of executed configurations, 0 candidate failures); curated
gate is 179 passed / 27 retained oracle-baseline failed / 3 skipped with 0
candidate regressions, 0 new skips, 0 missing expected cases, and 0 runner
integrity failures. Native AOT and final full-chain performance measurements
have not yet been rerun on this state.

The remaining eight fp-ts extras are in `Apply.ts` (2: union of curried
constructor callbacks), `EitherT.ts` (1: nested callback `E1`/`E` inference),
`NonEmptyArray.ts` (4: overloaded `dual` assignment / local generic callback),
and `Tree.ts` (1: overload selection between `unfoldForestM`'s `Monad1<M>` and
`Monad<M>` signatures).

### Continued alignment log and current verified state (01:45)

- `9b9a71e` — Inference/overload alignment eliminated all eight remaining
  fp-ts extras: union-source inference now evaluates each constituent in a
  branch mapping and combines candidates by common-supertype/literal-union/
  `any` rules; overload matching validates inferred type arguments against
  literal-like declared constraints so inapplicable `Monad1<M>` overloads are
  rejected; contextual return checks use callee-own identity sets instead of
  the conservative deferred-member walk; nested `NonNullable` return metadata
  is attached/copied recursively. All four frozen real projects now pass
  check: ts-pattern 0/0, type-fest 3/3, zod 2/2, fp-ts 5/5 (0 missing,
  0 extra). Added seven focused tests.
- `df52f63` — Added the upstream-shaped `UnionOrIntersectionPropertyResolver`
  porting `createUnionOrIntersectionProperty` and `CheckFlags` invariants
  (synthetic method/property, readonly/optional aggregation, ReadPartial/
  WritePartial, index fallback, literal/never/non-uniform flags, deferred
  normalization >2 constituents). `TsProperty` now carries `CheckFlags` and
  `IndexSignatureType` carries readonly metadata. Added 16 resolver tests.
- `6bcf868` — Wired the synthetic property resolver into Checker union and
  intersection property lookup with existing behavior as fallback. Intersection
  property reads now combine constituent property types (for example
  `{x:{a:number}} & {x:{b:string}}` accesses `{a:number} & {b:string}`), and
  union reads preserve optional/readonly/index metadata. Added three checker
  integration tests.

Current verified state at `6bcf868`: 906 xUnit tests pass; all four frozen
real-project checks pass with zero missing/extra diagnostics; emit artifacts
are byte-identical 20/20 (`ts-pattern`), 88/88 (`zod`), 123/123 (`fp-ts`);
frozen held-out is 50 passed / 2 oracle-baseline-only failed / 12 skipped
(0 candidate failures); curated gate is 179 passed / 27 retained
oracle-baseline failed / 3 skipped with 0 candidate regressions, 0 new skips,
0 missing expected cases, and 0 runner integrity failures.

### Continued alignment log and current verified state (02:10)

- `0591c27` — Empty-object intersection normalization now follows pinned
  `getIntersectionTypeEx`: unions distribute across intersections, nullish
  constituents are removed by `T & {}`, null/undefined-only intersections
  collapse to `never`, branded non-empty object intersections remain distinct,
  and `NonNullable<T>` works in variables, properties, aliases, and built-in
  library positions. Added six focused tests (928 tests at that point).
- `b5dff9d` — Added the exact pinned `FlowFlags`, `FlowNode`, `FlowList`,
  switch-clause, and reduce-label data model as staged CFG infrastructure.
  `Checker.Flow.cs` still uses its bootstrap `FlowState`; migration remains
  incomplete.
- `7e8aa4f` — Moved `TypeAliasSymbol` declared type, instantiation cache,
  recursive-instantiation slots, and resolution state into an upstream-shaped
  `TypeAliasLinks` object with an explicit `ClearTypeCache` boundary.
- `d758514` — Nested namespace type-space conflicts now report TS2300/TS2567/
  TS2395 on original and incoming declaration spans, preserve first-in-wins
  lookup/export identity, and retain valid class/interface and enum/interface
  merging. Added 12 oracle-backed tests.
- `c18575d` — `IndexSignatureType.IsReadonly` is populated from interface/class/
  type-literal syntax and preserved through mapped, widening, and substituted
  paths.
- `cd8a33b` — Overload relation now enforces every target signature for object
  and intersection sources, checks object-to-object call/construct signatures,
  binds receiver `this`, and erases overload generics in upstream style. The
  single-`FunctionType` branch remains deferred because an existing unit test
  expects only a body diagnostic where the oracle also reports TS2322; the
  rejected experiment is recorded in `docs/history/experiments/0014-...md`. Added
  exact `RelationFlags`/`Ternary` models and tests.
- `6de0c2e` — Wired `InferenceCandidateSet` into union-source inference and
  propagated `InferencePriority.ReturnType` through contextual return,
  constructor, call, and class inference; added class/accessor/parameter
  `CheckFlags` accessibility metadata and hid private/protected union members
  declared on distinct constituents. Added six inference integration tests and
  one private-union test.
- `536f9b0` / `349617d` — Added executable `RelationCache`/`RelationKind` and
  exact `NodeFlags` models with numeric/composite tests. Both are staged
  alignment layers; full relation caching and AST node-flag storage are not yet
  wired into hot paths.

Current verified state at `6de0c2e` / pre-staged layers: 952 xUnit tests pass;
all four frozen real-project checks pass (fp-ts 5/5); emit remaining byte-exact
20/20, 88/88, 123/123; held-out 50/2/12 with zero candidate failures; curated
gate 179/27/3 with zero regressions. `536f9b0` and `349617d` are additive models
whose full test suite reaches 958 passed; final AOT/performance acceptance is
still reserved for a single clean end-of-window commit.

### Pre-freeze alignment additions (07:47)

- `8768aab` — Dotted namespace declarations (`namespace A.B`, `A.B.C`) are now
  normalized from the parser's nested ModuleDeclaration chain into direct
  ModuleBlock layers for both ModuleBinder and single-file Checker paths.
  Handles exported/local visibility, ambient implicit exports, merging with
  separate outer/inner declarations, conflicts/ordering, cross-module
  import/export, recursive namespace scope object types, and two-level runtime
  property emission. Semantic lookup/properties/diagnostics work at three
  levels; `JavaScriptEmitter.Namespace.cs` still needs recursion for three-level
  JS output. Added eight oracle-backed tests.
- `aa7d1e1` — Added upstream-shaped `TemplateLiteralType` (texts = types + 1)
  and Stage 1 `TemplateLiteralTypes` normalization/matching: cooked span text,
  union/never/boolean/literal expansion with 100,000-branch cap, string
  literal folding, preserved number/bigint/string pattern placeholders,
  `${string}`-only collapse to `string`, nested flattening, TS2590 overflow,
  `TypeFlags.TemplateLiteral` classification, structural/identity hooks,
  placeholder substitution, and literal/template relation matching
  (including signed/radix/exponent number strings and bigint strings). Added
  seven focused tests. Remaining Stage 2 gaps: `inferToTemplateLiteralType`,
  `StringMapping`/intrinsic case mappings, global union reduction, template
  comparable-overlap relation, and spelling suggestions (TS2820).

Pre-acceptance verified state at `aa7d1e1`: **973 xUnit tests pass**; four frozen
real-project checks all PASS (fp-ts 5/5, 0 missing/extra); emit is byte-exact
20/20 (`ts-pattern`), 88/88 (`zod`), 123/123 (`fp-ts`); frozen held-out is
50 passed / 2 oracle-baseline-only failed / 12 skipped (0 candidate failures);
curated gate is 179 passed / 27 retained oracle-baseline failed / 3 skipped
with 0 regressions, 0 new skips, 0 missing expected cases, and 0 runner
integrity failures. Final Native AOT, binary/resource measurements, repeated
full-chain performance sampling, and final report remain in the 08:00–09:00
acceptance window.

### New-goal alignment and performance notes (08:55)

- `425f0fd` — Added full-chain phase timing (`--phaseTimings` on the CLI and
  `CompilationPhaseTimings` in Core), removed LINQ allocation/ordering hot
  paths in `UnionType`, declaration variable emission, contextual expression
  registration, and reference-directive scans. Also closed root causes found
  by four newly frozen projects: default type-alias exports, `export =`
  namespace type faces, numeric enum member comparability, object spread
  TS2783 spans, skipLibCheck suppression, `declare global` namespaces,
  static-method `this` typing, cross-module global namespace merging, and
  explicit `types`/`typeRoots` resolution.
- `0719667` — Froze `sonner` (TSX/React), `tsyringe` (NodeNext/CJS plus
  decorators), `class-transformer` (CJS decorators and source maps), and
  `microsoft/tsdoc` (monorepo publication package), with verified source and
  config hashes. Oracle diagnostics are 0 for all four; candidate diagnostics
  at this checkpoint are approximately 3 / 14 / 24 / 21 after the first
  alignment pass (all are real source or inference gaps, not relaxed checks).
- `3dfcf33` — Declaration files matched by explicit-extension include globs
  are now root files (restoring ambient `reflect-metadata` globals), and
  callable/constructable object types gain Function/Object members and
  constructor-to-object assignability. Full xUnit suite: 1,027 passed.
- AOT phase timings (warm process, native binary): medium 114 ms total
  (graph 8.4, bind 8.1, check 29.0, emit 68.3); declarations 83 ms total
  (graph 8.7, bind 8.6, check 28.4, emit 37.2); huge-file 313 ms total
  (graph 29.8, bind 6.5, check 169.7, emit 106.9). Two full benchmark runs
  after `425f0fd` measured huge-file ~311–313 ms (vs ~360–363 ms before),
  medium ~142–144 ms, declarations ~106–109 ms, version ~19 ms, and native
  binary 11.76 MiB versus Go's 28.10 MiB.
- Remaining architecture gaps in this window: Checker.Flow is still the
  `FlowState` approximation rather than a FlowNode CFG; RelationCache is not
  wired into hot relations; project references/incremental reuse/checker pool
  are absent; declaration emit is not the upstream transform pipeline; and
  the four new projects still expose flow narrowing, type-predicate, generic
  inference, decorator/type-relation, and intrinsic-member gaps.
