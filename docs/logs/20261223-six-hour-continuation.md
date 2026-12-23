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
