# Real-project coverage batch 20261225-r5

This batch freezes four new medium real-world TypeScript projects that were not present in
the canonical batch or batches r2-r4. Only metadata is stored in this directory:
`manifest.json`, per-file hashes in `sources/*.json`, and check/emit tsconfigs. The clean
checkouts and their selected `node_modules` live under
`C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5`; no third-party source is copied into
the repository.

## Pinned inputs

| Project | Repository | Version tag | Exact commit | Frozen files | Frozen bytes | Risk surface |
| --- | --- | --- | --- | ---: | ---: | --- |
| `ky` | `https://github.com/sindresorhus/ky.git` | `v2.3.0` | `253f2974a1c8e61f885a62206471e4e3972518b5` | 35 | 199,717 | NodeNext ESM fetch client, conditional schema/response types, Fetch/ReadableStream libs, `erasableSyntaxOnly` |
| `lit` | `https://github.com/lit/lit.git` | `lit@3.3.3` | `20afabd3c5bfd49fdcdf1b8518e05c7f99a46db6` | 473 | 8,680,445 | TC39 standard decorators/metadata, private accessor/setter transforms, DOM globals, template/part inference |
| `react-hook-form` | `https://github.com/react-hook-form/react-hook-form.git` | `v7.94.0` | `236477d0660dc03c99f8f194a0c3399dce7fe229` | 169 | 2,143,577 | React 19 classic TSX, deep path/mapped/conditional generics, declaration elision |
| `class-validator` | `https://github.com/typestack/class-validator.git` | `v0.15.1` | `2e1a5c27dbd65b80e27fe96b49bd6e6641fa3603` | 1,481 | 11,525,647 | Legacy property/custom decorators, `emitDecoratorMetadata`, CommonJS interop, validator/libphonenumber declarations |

Each project entry in `manifest.json` records the repository URL, tag, commit, source-manifest
hash, config hashes, file count, total bytes, and tree digest. Each `sources/<id>.json` records
the complete selected set with per-file bytes and SHA-256.

## Source selection and config provenance

- `ky`: `package.json`, all `source/**/*.ts`, and `@type-challenges/utils@0.1.1`. The config
  uses NodeNext resolution and retains the upstream strict indexed-access, verbatim-module,
  no-property-access-from-index-signature, no-unchecked-side-effect-import, and erasable-syntax
  options.
- `lit`: root and four core package `package.json` files; production `src` for
  `reactive-element`, `lit-html`, `lit-element`, and `lit`; plus the complete
  `packages/reactive-element/src/test/decorators-modern/**/*.ts` set and its `test-helpers.ts`.
  The latter are real upstream sources that actually apply TC39 class, field/accessor, setter,
  and method decorators. `experimentalDecorators` is intentionally absent. The config includes
  Lit's upstream `@webcomponents/webcomponentsjs/webcomponents-bundle.d.ts` reference and
  freezes `chai@5.3.1`, `@types/chai@4.3.20`, `@types/mocha@9.1.1`,
  `@types/trusted-types@2.0.7`, `@webcomponents/webcomponentsjs@2.8.0`, and Chai's transitive
  packages.
- `react-hook-form`: `package.json`, non-test production `src/**/*.ts(x)` (excluding
  `__tests__`, `__typetest__`, and `*.test.ts(x)`), `react@19.2.7`, `@types/react@19.2.17`, and
  `csstype@3.2.3`. It uses the upstream classic `jsx: "react"` mode and `react-hook-form`
  self-alias.
- `class-validator`: `package.json`, production `src/**/*.ts` excluding `*.spec.ts`, and the
  complete upstream `sample/**/*.ts` set (25 files) so applied property/custom-constraint
  decorators are compiled and emitted. `strict: false` follows `tsconfig.prod.json` (also used
  by the r3 class-transformer configuration). `moduleResolution: "bundler"` follows the r3
  compatibility adaptation because the pinned TypeScript 7 oracle removed `node10`.

## Reproduction

The checked-in `eng/real-projects.ps1` now registers `20261225-r5` and uses the frozen
manifest/configs in this directory. The initial acceptance run used an out-of-worktree copy
with equivalent batch registration while the shared script was frozen; the recorded results
below come from that run.

Tools used:

- Oracle: `C:\Users\sdfly\source\repos\tsc-cs\artifacts\tools\tsgo.exe`, version
  `7.1.0-dev`, 29,468,672 bytes, SHA-256
  `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5`.
- Candidate: `C:\Users\sdfly\source\repos\tsc-cs\artifacts\publish\win-x64-aot\tsc-cs.exe`,
  version `0.1.0`, 13,849,088 bytes, SHA-256
  `DF15697F21AD654E24DE359F7C5B597DBF63F0663438D9C3CA2E6B10D265307E`.

Commands run from the worktree:

```powershell
pwsh -NoProfile -File eng\real-projects.ps1 -Mode freeze -Batch 20261225-r5 -ProjectRoot 'C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5' -Upstream 'C:\Users\sdfly\scratch\tsc-cs-upstream\typescript-go' -Force

pwsh -NoProfile -File eng\real-projects.ps1 -Mode run -Batch 20261225-r5 -ProjectRoot 'C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5' -Oracle 'C:\Users\sdfly\source\repos\tsc-cs\artifacts\tools\tsgo.exe' -Candidate 'C:\Users\sdfly\source\repos\tsc-cs\artifacts\publish\win-x64-aot\tsc-cs.exe' -Variant check -OutputDirectory 'artifacts\session-20261225\r5-check-v3' -TimeoutSeconds 180

pwsh -NoProfile -File eng\real-projects.ps1 -Mode run -Batch 20261225-r5 -ProjectRoot 'C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5' -Oracle 'C:\Users\sdfly\source\repos\tsc-cs\artifacts\tools\tsgo.exe' -Candidate 'C:\Users\sdfly\source\repos\tsc-cs\artifacts\publish\win-x64-aot\tsc-cs.exe' -Variant emit -OutputDirectory 'artifacts\session-20261225\r5-emit-v1' -TimeoutSeconds 240
```

The generated run artifacts remain under ignored `artifacts/session-20261225/`. Machine-readable
totals and distributions are in `summary.json`.

## Results

### Check

| Project | Oracle exit / diagnostics | Candidate exit / diagnostics | Candidate missing | Candidate extra | Status |
| --- | --- | --- | ---: | ---: | --- |
| `ky` | 0 / 0 | 2 / 50 | 0 | 50 | FAIL |
| `lit` | 0 / 0 | 2 / 73 | 0 | 73 | FAIL |
| `react-hook-form` | 0 / 0 | 2 / 85 | 0 | 85 | FAIL |
| `class-validator` | 2 / 1 | 2 / 9 | 1 | 9 | FAIL |
| **Total** | **1 diagnostic** | **217 diagnostics** | **1** | **217** | **0 / 4 pass** |

Candidate extra-diagnostic distribution:

- `ky` (50): TS2322 x12, TS2345 x10, TS2741 x9, TS2339 x6, TS2456 x4, TS18048 x3,
  TS7006 x3, TS2313/TS2430/TS2554 x1 each.
- `lit` (73): TS2339 x21, TS2306 x10, TS7005 x9, TS2322/TS2345/TS18048 x6 each,
  TS2540/TS7034 x3 each, TS2451 x2, plus TS1243/TS2304/TS2367/TS2554/TS2739/TS2740/TS7006 x1 each.
- `react-hook-form` (85): TS2322 x29, TS2339 x20, TS2345 x9, TS7006 x5, TS2349/TS2769 x4 each,
  TS2323/TS2393 x3 each, TS2304/TS2352/TS2589 x2 each, TS1042/TS18048 x1 each.
- `class-validator` extras (9): TS2322 x7, TS2352 x1, TS2769 x1. Its one missing diagnostic is
  oracle TS2322 at `sample/sample1-simple-validation/app.ts(167,1)` (`99` not assignable to `PostType`).

### Emit

| Project | Oracle / candidate files | Byte-identical | Changed JS | Changed maps | Missing / extra artifacts | Status |
| --- | --- | ---: | ---: | ---: | --- | --- |
| `ky` | 62 / 62 | 33 | 7 | 22 | 0 / 0 | FAIL |
| `lit` | 218 / 218 | 100 | 17 | 101 | 0 / 0 | FAIL |
| `react-hook-form` | 120 / 120 | 54 | 66 | 0 | 0 / 0 | FAIL |
| `class-validator` | 322 / 322 | 284 | 17 | 21 | 0 / 0 | FAIL |
| **Total** | **722 / 722** | **471** | **107** | **144** | **0 / 0** | **0 / 4 pass** |

All emitted filenames match. Of 421 JavaScript files, 314 are byte-identical; of 301 source
maps, 157 are byte-identical. The remaining emit failures also carry the check diagnostic
misses shown above.

## Minimal residual samples and coverage gaps

These are genuine candidate/coverage gaps rather than harness failures: oracle exits 0 for
`ky`, `lit`, and `react-hook-form`; the single oracle diagnostic for `class-validator` is a
deliberately erroneous enum assignment in an upstream sample.

- `ky`:
  - `source/core/Ky.ts(549,18): TS2339 Property 'duplex' does not exist on type 'InternalOptions'.`
    The immediately preceding `@ts-expect-error` does not suppress it.
  - `source/types/hooks.ts(30,13): TS2456 Type alias 'InitHook' circularly references itself.`
    The batch also reports four TS2456 and one TS2313 circular-constraint errors around the hook types.
  - `source/utils/delay.ts(26,4): TS2554 Expected 1 arguments, but got 0.` at `resolve()` in `new Promise<void>`.
  - Emit: Oracle emits type-only side-effect imports such as
    `import {} from '../types/options.js';` in `utils/delay.js`; candidate drops them under
    NodeNext/verbatim-module settings. Seven of 31 JS files differ.
  - Gap: modern NodeNext ESM, Fetch/ReadableStream overload selection, hook-recursion and
    conditional type normalization, directive suppression, and type-only side-effect emit.
- `lit`:
  - `packages/reactive-element/src/reactive-element.ts(57,7): TS2451 Cannot redeclare block-scoped variable 'global'.`
    This cascades into 11 TS2339 errors on `typeof global` and the global env declarations.
  - `.../test/decorators-modern/customElement_test.ts(9,22): TS2306 File '.../@types/chai/index.d.ts' is not a module.`
    The same false module diagnostic appears in all 10 decorator-modern test files.
  - `.../property_test.ts(311,15): TS1243 'accessor' modifier cannot be used with 'declare' modifier.`
  - Emit: in `decorators-modern/decorators-standard/state_test.js`, candidate emits invalid
    `return this.;` / `this. = v;` for private `#prop` getter/setter transforms and omits the
    private getter helper. This is a direct TC39 private-accessor decorator emit failure.
  - Gap: standard decorators/metadata and private accessor transforms were not covered by the
    earlier legacy-decorator batches; global declaration merging, DOM iterable/parent typing,
    @types module classification, and template/part inference also remain uncovered.
- `react-hook-form`:
  - `src/logic/validateField.ts(35,16): TS1042 'async' modifier cannot be used here.` on
    `export default async <T extends FieldValues>(...) => ...`.
  - `src/types/form.ts(120,5): TS2589 Type instantiation is excessively deep and possibly infinite.`
  - `src/errorMessage.tsx(64,1): TS2304 Cannot find name 'ExoticComponent' / 'FragmentProps'`
    while resolving React 19 JSX component types.
  - `src/form.tsx(76,37): TS2345` for a narrowed `encType` union still including `undefined`,
    and `src/logic/createFormControl.ts(366,28): TS2339` for a missing `dirtyFields` property.
  - Emit: oracle emits `export {};` for the type-only re-export module
    `types/path/index.js`; candidate emits runtime re-exports. Sixty-six of 120 JS files differ.
  - Gap: React 19/classic TSX type resolution and deep conditionals/mapped paths remain weak,
    alongside a parser/checker failure for generic default-export async arrows and type-only
    re-export elision.
- `class-validator`:
  - Seven extra TS2322 errors have the same shape, e.g.
    `src/decorator/common/Allow.ts(11,3): TS2322` says
    `(object: object, propertyName: string) => void` is not assignable to `PropertyDecorator`
    because `propertyKey` is `string | symbol`; the same false diagnostic appears in
    `IsOptional`, `Validate`, `ValidateBy`, `ValidateIf`, `ValidateNested`, and `ValidatePromise`.
  - `src/decorator/common/Validate.ts(19,62): TS2352` rejects an `any[]`-to-`string` cast;
    `src/validation/ValidationExecutor.ts(340,59): TS2769` rejects a boolean predicate over
    `boolean | Promise<boolean>`.
  - Missing: oracle flags `sample/sample1-simple-validation/app.ts(167,1): TS2322` for assigning
    `99` to enum `PostType`; candidate accepts it.
  - Emit: `sample/sample1-simple-validation/Post.js` emits `__metadata("design:type", PostType)`
    instead of oracle `Number` for an enum-typed property. `sample/sample6-custom-decorator/IsLongerThan.js`
    leaks ESM `export { ... }` into CommonJS, drops the decorator import/require, and adds an
    unexpected class `design:paramtypes` metadata helper.
  - Gap: applied legacy decorators and metadata are present in r3 projects, but enum
    `design:type`, decorated-class CommonJS import retention/export interop, and parameter
    metadata were not sufficiently covered.

## Remaining risks

- This batch is intentionally hard: 0/4 projects pass check and 0/4 pass emit. It shows that
  passing the earlier small React/decorator batches did not generalize to current mainstream
  TS 7-era libraries.
- Source-map serialization accounts for 101 of 118 changed Lit artifacts and 22 of 29 changed
  Ky artifacts; semantic JavaScript changes are separately called out above.
- `class-validator` uses `moduleResolution: "bundler"` as a TS 7 compatibility adaptation and
  `strict: false` from upstream production config. A future strict-mode campaign could
  re-evaluate it, but enabling strict against this upstream snapshot produces errors in the
  project's own production code.
- The batch uses upstream test/sample sources only where they contain the risk being covered
  (Lit modern decorator tests and class-validator samples). Any downstream gate must retain
  those selections unchanged to preserve the frozen tree digests.
- The recorded first run used the scratch-side patched copy of `eng/real-projects.ps1`; the
  shared script now includes the equivalent r5 registration for future reproduction.
