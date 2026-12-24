# Wave-2 checker gap map

Updated: 2026-12-23

This map analyzes the **70 failing curated configurations** in the wave-2 conformance run
against the pinned TypeScript-Go oracle. It is based on:

- `docs/history/experiments/0005-official-conformance-wave2.md`
- `benchmarks/conformance/wave2-summary.json`
- `artifacts/conformance/wave2-ee3228c/results.json`

Candidate: Native AOT `ee3228c` (`Version 0.1.0-dev`). Oracle: `tsgo`
`89d5d5b2849a0db0957065889ca58536fa6d2e4a` (`Version 7.1.0-dev`). This is an
analysis-only document: no source, test, tool, manifest, or git metadata/history is changed, and no
expected baseline is weakened or regenerated.

## Readout

The expanded manifest has 87 configurations. In wave 2, **83 executed and 4 were skipped:
13 passed, 70 failed**. All 83 oracle/candidate process pairs completed, with zero timeouts,
zero start failures, zero null exit codes, and zero rerun diagnostic/status mismatches.

The 70 failures split into **69 candidate-actionable configurations** plus **one
oracle-baseline-only carryover** (`parser/recovery-parameter-list`), where the candidate
already matches the pinned oracle exactly. Define *candidate-clean* as all candidate-vs-oracle
checks passing (normalized diagnostics, exit code, emitted artifacts, and residual output),
excluding `oracle-diagnostics-match-baseline`, which is audited separately below. The run is
currently **14/83 candidate-clean** (the 13 runner passes plus `parser/recovery-parameter-list`).
Across all 83 executed configurations the current match rates are: candidate diagnostics
24/83, exit code 63/83, emitted files 67/83, and non-diagnostic output 83/83. Of the 25
official-mode configurations, 23 emit files and candidate emissions match the oracle on
7/23 emitting configurations (plus both no-emit official configurations).

| First actionable owner | All failing configs | Candidate-actionable | What is counted here |
| --- | ---: | ---: | --- |
| Parser | 15 | 14 | 13 `parser/*` configurations (12 actionable + 1 oracle-only) and 2 cross-cluster parser/scanner defects |
| Module graph | 2 | 2 | Cross-file global script linking and synthetic-default import binding |
| Binder/types | 18 | 18 | Symbol/scope binding, declaration merging, generic/mapped/conditional type construction, member and library type models |
| Checker relation/control-flow | 25 | 25 | Assignability/comparability, calls/overloads, abstract and initialization checks, control-flow dataflow, diagnostic spans and elaboration |
| CommonJS/ESM transform | 5 | 5 | JavaScript emit/transform path: static-block and private-field lowering; module-lowering co-ownership is listed per case |
| Declaration/source-map emitter | 5 | 5 | `.d.ts` emission, declaration maps, JS source-map fidelity, and source-map comment/newline output |
| **Total** | **70** | **69** | |

Each configuration is counted once under the first compiler component that must acquire the
missing behavior. Where a second, independent stage must also change before the configuration
can be candidate-clean, that stage is recorded in **Also requires** in the case row. There
are 23 multi-owner configurations, so the primary counts above are routing counts, not
independent pass increments. The CommonJS/ESM transform bucket is the repository's
JavaScript emit path (`JavaScriptEmitter`); because no separate class/private-field transform
bucket was requested, static-block and private-field lowering are counted there, and module
lowering is called out explicitly below.

### Cross-cutting configuration and oracle rules

- **55 of the 70 failures omit an explicit `strict` directive.** The pinned TypeScript-Go 7.1
  default resolves omitted `strict` to true; the `ee3228c` candidate runs those configurations
  non-strict. The JSON results expose this directly: without a `strict` directive, the oracle
  emits strict-only diagnostics such as `TS2454` in `check/control-flow-conditional` and
  `TS2564` in `check/generic-base-class-property`. The other 15 failing configs have 11
  explicit `strict=true` and 4 explicit `strict=false`. Strict-default/option parity belongs
  to the checker relation/control-flow owner.
- **The candidate must consume the directive keys already present on failing configs**, not
  only `target`, `module`, `lib`, `declaration`, `sourceMap`, and `noEmitOnError`. Failing configs
  carry `useDefineForClassFields` (4), `strictNullChecks` (3), `declarationMap` (2),
  `allowSyntheticDefaultImports` (1), `allowUnreachableCode` (1), and `noImplicitAny` (1).
  Each is assigned to the stage that consumes it below.
- **Pinned oracle parse-error behavior is part of the diagnostic contract.** For files with
  parse errors, the pinned oracle omits semantic diagnostics that historical baselines retain
  (for example `TS2304`, `TS2552`, and `TS2391`). Seven parser configurations therefore have a
  retained oracle-vs-baseline discrepancy. Candidate work must match the pinned oracle; the
  historical expected files stay untouched.

## Parser

**15 primary configurations: 14 actionable + 1 oracle-only.** Representative IDs:
`parser/unterminated-comment`, `parser/object-creation-array-literal`,
`parser/multifile-numeric-separator-errors`, `check/control-flow-in-operator`,
`emit/class-expression-in-function`, and `parser/recovery-variable-list`.

| Case | Exact missing behavior (oracle target vs `ee3228c`) | Also requires |
| --- | --- | --- |
| `parser/unterminated-comment` | `a.public /*` must report only `TS1010` at 2:12. Candidate points `TS1010` at 2:10 and also reports semantic `TS2304` `'a'` at 2:1. Oracle suppresses semantic output on this parse-error file; baseline retains `TS2304` `'a'` (retained discrepancy). | — |
| `parser/object-creation-array-literal` | `new Foo[];` must report `TS1011` at 1:9 (`An element access expression should take an argument.`). Candidate emits `TS1003` at 1:9 plus false `TS2304` for `Foo` and `''`. Baseline also retains `TS2304` `Foo` (retained discrepancy). | — |
| `parser/multifile-numeric-separator-errors` | Scanner must validate separator placement across `1.ts`–`6.ts`: oracle `TS6188` ×6, `TS6189` ×2, `TS1351` ×1 at the expected spans. Candidate emits none of those and only `TS2304` `_B0101` at `3.ts` 1:2. Baseline also retains `TS2304` `B0101` on `3.ts` (retained discrepancy). | — |
| `check/control-flow-in-operator` | Valid template `${id}` at 52:25 must not produce `TS1160`; the two-substitution template at line 41 is accepted. Fix template re-scan state. After that, implicit `undefined` at 34:14 and `id === undefined` narrowing at 38:5 remain. | Binder/types; checker relation/control-flow |
| `emit/class-expression-in-function` | Parser must accept `class C extends (new B2<number>().anon) { name: string; }` at line 18. Candidate emits `TS1005` `')' expected.` 18:34, `TS1003` `Expression expected.` 18:39, and `TS1005` `'{' expected.` 18:39. | Binder/types (class-expression members and `b3Number`), checker (`TS2564`), CommonJS/ESM transform (comments/precedence/braces) |
| `parser/empty-parenthesized-expression` | `().toString()` at 2:5 must emit `TS1109` `Expression expected.` only. Candidate emits `TS1003` with the same text at 2:5 plus false `TS2304` `''`. | — |
| `parser/unterminated-generic` | At EOF on `...): IPromise<` (2:54), oracle emits one `TS1005` `'>' expected.`. Candidate emits that plus a second `TS1005` `'}' expected.` at 2:54. Baseline also retains two `TS2552` `IPromise` suggestions at 2:23 and 2:45 (retained discrepancy). | — |
| `parser/recovery-argument-list` | `bar(` followed by `return x;` must emit one `TS1135` `Argument expression expected.` at 3:4 and resynchronize at `return`. Candidate emits 13 diagnostics, including `TS1003`/`TS1005` at 3:4, 3:12, 4:1, 4:2 and false `TS2304` for `bar`, `''`, and `x`. Baseline retains `TS2304` for `bar` and `x` (retained discrepancy). | — |
| `parser/recovery-block` | `1 +` before `return;` must emit `TS1109` at 3:5 only. Candidate emits `TS1003` at 3:5 plus false `TS2304` `''`. | — |
| `parser/recovery-class-element` | Nested `class D {` at 5:1 must emit `TS1068` `Unexpected token. A constructor, method, accessor, or property was expected.` at 5:1 and recover `class D` as a top-level element. Candidate emits `TS1005` at 5:7, `TS1003` `property name expected.` at 5:9, and `TS1005` at 5:9. | — |
| `parser/recovery-extends-or-implements` | `class C extends {` must emit `TS1097` `'extends' list cannot be empty.` at 1:16, then parse `{}` as the class body. Candidate instead emits `TS1005` `'{' expected.` at 2:2. | — |
| `parser/recovery-if-statement` | Unclosed `if (` closed by `}` must emit `TS1109` at 4:3 once. Candidate emits `TS1003` and an extra `TS1005` `')' expected.` at 4:3. | — |
| `parser/recovery-parameter-list` | **No compiler action.** Candidate already matches oracle exactly: `TS1005` `',' expected.` at 1:14 and `TS1005` `')' expected.` at 2:2. Status fails only because the historical baseline adds `TS2391` at 1:10. | — (oracle-only discrepancy) |
| `parser/recovery-switch-statement` | Two incomplete `1 +` expressions before `case`/`default` must emit `TS1109` at 4:5 and 6:5. Candidate emits `TS1003` at the same spans. Baseline also retains `TS2304` `'e'` at 1:9 (retained discrepancy). | — |
| `parser/recovery-variable-list` | `var a,` followed by top-level `return;` must emit `TS1009` at 1:6 (`Trailing comma not allowed.`) and `TS1108` at 2:1 (`A 'return' statement can only be used within a function body.`). Candidate emits only `TS1003` `variable name expected.` at 2:1. | — |

## Module graph

**2 primary configurations.** Representative IDs: both entries below.

| Case | Exact missing behavior (oracle target vs `ee3228c`) | Also requires |
| --- | --- | --- |
| `emit/clodule-split-across-files` | Program linking must connect the global script units so `class D` in `..._class.ts` merges with `namespace D` in `..._module.ts`, then report `TS2433` at module file 1:11. Candidate checks each file independently and emits `TS2304` `'D'` at module file 4:1. The two emitted JS files already match the oracle. | Binder/types (cross-file declaration merge and validation) |
| `emit/allow-synthetic-default-imports` | With `allowSyntheticDefaultImports:true` and `module:commonjs`, `import Namespace from "./b"` against a `.d.ts` with only `export class Foo` must bind as a synthetic default with zero diagnostics and exit 0. Candidate emits `TS2613` at `a.ts` 1:8 and exits 2. The CommonJS output must still become `__importDefault(require("./b"))` with `exports.x` and `b_1.default.Foo`. | CommonJS/ESM transform |

## Binder/types

**18 primary configurations.** Representative IDs: `check/control-flow-generic-types`,
`check/recursive-mapped-type`, `check/optional-methods-strict-null`,
`check/transferable-array-buffer-noemit`, and `emit/generic-nested-declaration`.

| Case | Exact missing behavior (oracle target vs `ee3228c`) | Also requires |
| --- | --- | --- |
| `check/nonprimitive-type-variables` | Mapped conditional types `A<T,V>` and `B<T,V>` must substitute `T`, `V`, and `T[P]` so the initializers on lines 6–7 are valid; `U` in `function foo<T, U>` must bind. Expected are two `TS2322` diagnostics at 10:9 and 11:9 (`T` not assignable to `object` / `object &#124; U`). Candidate emits six diagnostics, including false mapped-type `TS2322` at 6:29 and 7:29, `TS2304` `U` at 11:12, and a wrong-span `TS2322` at 10:21. | Checker relation/control-flow (declaration diagnostic span) |
| `check/conditional-type-relaxing` | Same-file `type ElChildren` plus `namespace ElChildren` must merge so `ElChildren.Void/Text` resolve; implicit `undefined` must resolve; conditional `DeepPartial<T>` and `f(p1, p2)` must succeed. Oracle has zero diagnostics; candidate emits 10: six `TS2503` for `ElChildren`, one `TS2304` for `undefined`, and three `TS2322` at line 35. | Checker relation/control-flow (generic call relation) |
| `check/mapped-type-any` | Mapped types over `any` and tuples must preserve index-signature/array/tuple shapes: `StrictDataMap<any>[id]` yields `Data` so `notAValue` is `TS2339` at 23:16; `Arrayish<any>` and `IndirectArrayish<any>` assign to `any[]`; `Objectish<any>` fails with two `TS2740` diagnostics at 45:5 and 46:5; `stringifyPair` fails with `TS2322` at 53:5 targeting `[any, any]`. Candidate emits five mismatched `TS2322` diagnostics at 44:5, 45:5, 46:5, 50:18, 53:23 and misses `TS2339`/`TS2740`. | Checker relation/control-flow |
| `check/recursive-mapped-type` | Detect direct/mutual recursive mapped aliases, recursive constraints, and recursive mapped expansion: oracle emits `TS2456` ×3 (3:6, 7:6, 11:6), `TS2313` ×3 (4:11, 8:11, 12:11), `TS2589` at 20:19, `TS2502` at 73:5, and `TS2615` at 73:13. Candidate expands `Circular` and emits only a wrong `TS2322` at 21:3. | — |
| `check/transferable-array-buffer-noemit` | `lib=es2023,es2024.arraybuffer` must merge the `ArrayBuffer` and `ArrayBufferConstructor` augmentations across library files so `transfer()` (2:24) and `detached` (4:8) exist. Candidate emits `TS2339` twice because only the first library declaration is consulted. | — |
| `check/optional-methods-strict-null` | Constructor parameter properties `public d?` and `public e = 10` must be materialized as `Bar` members so `x.d` and `x.e` resolve. Candidate emits `TS2339` at 36:7 and 37:7 (oracle has none). | — |
| `check/control-flow-binding-element` | Destructured `const { param = ... } = data` must introduce `param` into block scope before its use at 8:17. Candidate emits `TS2304` `'param'`. | — |
| `check/control-flow-iteration-errors` | Resolve primitive `string.length` (candidate emits extra `TS2339` at 4:14), merge overload declarations for `foo` rather than emitting `TS2300` at 28:18, retain loop-carried narrowed types across iterations, and report call failures as `TS2345` ×2 (11:17, 22:17) and `TS2769` ×2 (34:17, 45:17). Candidate instead emits seven `TS2322` diagnostics and misses both `TS2345` and both `TS2769`. | Checker relation/control-flow; retained oracle overload-format discrepancy |
| `check/control-flow-generic-types` | Resolve generic constraints and self-references (`T extends string &#124; undefined` member lookup, `T extends Box<T>`, mapped `Partial`), bind implicit `undefined` (also at 208), and apply type-predicate/flow narrowing. Oracle has 8 diagnostics; candidate has 33 (16 `TS2339`, 10 `TS2322`, 6 `TS2304`, 1 misplaced `TS2355`). Missing oracle diagnostics are `TS2345` ×2 (49:15, 55:15), `TS2339` ×2 (81:11, 91:11), `TS2355` at 90:44, and `TS18048` ×3 (156:16, 167:9, 168:9). | Checker relation/control-flow |
| `check/generic-array-assignability-errors` | `new []` must report `TS2351` (`This expression is not constructable.`) at 2:19, and bare `Array` must report `TS2314` (requires one type argument) at 4:22; `new Array()` and `new Array({})` must produce `any[]`. Candidate misses both expected diagnostics and emits six `TS2322` diagnostics at 9:1, 10:1, 14:1, 15:1, 19:1, and 20:1 after inferring `myCars` as `ArrayConstructor` and `myCars2` as `{}`. | — |
| `check/generic-recursive-overload-return` | Merge overloads of `Choice` without `TS2300` at 10:10 and 11:10; preserve `A<T>` through `new A<T>()` (no `TS2322` at 12:5); emit `TS2564` for uninitialized `id` at 2:13 and `GetEnumerator` at 6:5. Candidate does none of these. | Checker relation/control-flow |
| `check/generic-call-signature-assignability` | Resolve same-file `namespace Underscore` in `declare var _: Underscore.Static` (candidate emits `TS2503` at 12:16). Then `_.all([true, 1, null, 'yes'], _.identity)` must report `TS2345` at 16:31 because the generic identity call signature's return is not assignable to iterator result `boolean`. | Checker relation/control-flow |
| `check/generic-destructuring-parameter` | `genericFunction(genericObject, ({ greeting }) => ...)` must infer `T = { greeting: string }` and contextually type the destructured callback parameter so `greeting` resolves as string. Candidate emits `TS2322` at 11:17 and `TS2304` `greeting` at 12:13; oracle instead expects only `TS2564` on `GenericClass.payload` at 2:5. | Checker relation/control-flow |
| `check/generic-interface-assignability` | Preserve generic type arguments in object-literal/contextual types (`A<number>`, not bare `A`) and check method parameter variance. Oracle emits `TS2322` at 12:23, 13:5, 16:5, and 17:5 (including the `K<number>` assertion at 17). Candidate emits at 12:21, 13:21, an invalid extra error at 14:36, and 16:21, while missing 17:5. | Checker relation/control-flow |
| `check/generic-type-parameter-base` | Class heritage `extends T`/`extends U` is not in type-parameter value scope and must emit `TS2304` at 4:20 and 5:24; interface heritage `extends T`/`extends U` must emit `TS2312` at 7:24 and 8:28. Candidate emits no diagnostics. | — |
| `emit/generic-nested-declaration` | Resolve `typeof p` inside the nested generic function type at 2:32 to enclosing parameter `p` (candidate emits `TS2304`). Declaration output must infer return types `<T_1>(x: T_1) => typeof p` and `T extends (infer T_1)[] ? T_1 : T`, renaming the shadowed inner `T` to `T_1`. Candidate emits only return-type-less function declarations. | Declaration/source-map emitter |
| `emit/class-expression-basic` | Chained anonymous class expressions must expose fields `a`, `b`, `c` on the resulting instance type. Candidate resolves the expression to `{}` and emits `TS2339` at 3:3, 4:3, and 5:3. JavaScript emit must also synthesize derived anonymous constructors as `constructor() { super(...arguments); ... }`, not `constructor(...args) { super(...args); ... }`. | CommonJS/ESM transform |
| `emit/class-interface-same-name` | Merge same-name `class C` + `interface C` (and `D` inside namespace `M`) instead of emitting `TS2300` duplicate `C` at 2:11. Uninitialized `foo` and `bar` must produce `TS2564` at 1:11 and 6:9. | Checker relation/control-flow |

## Checker relation/control-flow

**25 primary configurations.** Representative IDs: `check/generic-stricter-constraint`,
`check/control-flow-conditional`, `check/enum-equality`,
`check/readonly-array-assignability`, `emit/class-abstract-generic`, and
`emit/alias-assignments-multifile`.

| Case | Exact missing behavior (oracle target vs `ee3228c`) | Also requires |
| --- | --- | --- |
| `check/generic-null-return` | Oracle emits `TS2322` at 1:26 with the elaboration `'T' could be instantiated with an arbitrary type which could be unrelated to 'null'.`. Candidate drops the elaboration and adds a spurious `TS2322` at 3:1 claiming `<T>(x: T) => T` is not assignable to the same generic signature. Generic signatures must compare modulo alpha-renaming and identical signatures must not fail. | — |
| `check/generic-stricter-constraint` | Primary `TS2322` at 7:1 must print source type `<T, S extends T>(x: T, y: S) => void` (candidate drops `extends T`) and the nested parameter/variance explanation. Candidate also emits two spurious `TS2322` diagnostics at 8:3 and 8:6 on valid `g(1, "")` because generic signature instantiation leaves `T`/`S` uninferred. | — |
| `check/optional-function-argument` | The three `TS2322` codes and spans match, but line 7:1 lacks the nested explanation chain: parameters `onFulFill`/`onFulfill` are incompatible, their `value` parameters are incompatible, and `number` is not assignable to `string`. | — |
| `check/non-null-constraint-string` | Oracle has zero diagnostics: `one!` with `T extends string &#124; undefined` and `three!` from `Boolean() ? one : two` must remove nullishness under the constraints and be assignable to `string`. Candidate emits `TS2322` at 5:9 and 7:9. | — |
| `check/nonprimitive-function` | At call 12:12, oracle emits `TS2345` (argument `boolean` is not assignable to `object`) and `TS2454` (`primitive` used before assigned). Candidate emits `TS2322` instead and omits `TS2454`. At 17:5 candidate prints literal type `'123'` instead of widened `number`; candidate has 3 diagnostics versus oracle 4. | — |
| `check/satisfies-excess-property` | Under `satisfies Record<string, Color>`, the excess property `'d'` inside `black` must be reported as `TS2353` at 6:26. Candidate instead reports `TS2322` at 4:24 against the whole `Palette` object type. | — |
| `check/control-flow-conditional` | `cond` at 4:1 is used before assignment and must produce `TS2454` (strict default). Candidate emits none and exits 0 versus oracle exit 2. | — |
| `check/control-flow-binary-and` | `cond` at 8:1 is used before assignment and must produce `TS2454`. Candidate emits none and exits 0 versus oracle exit 2. | — |
| `check/control-flow-nullish-coalesce` | Expected `TS2454` at 4:1 for unassigned `a`. Candidate instead emits `TS2339` at 4:3 (`number.toString` primitive-member lookup) and `TS2322` at 9:5 because `o ?? true` still includes `undefined`. Need nullish operand/short-circuit flow and result narrowing. | Binder/types (primitive wrapper member lookup) |
| `check/strict-object-spread-accessor` | A setter-only spread property must trigger `TS2783` at 2:34 (`'foo' is specified more than once, so this usage will be overwritten.`). Candidate instead emits `TS2322` at 1:45 and 2:32 after treating the spread result as incompatible `{ foo: 1 }`. | — |
| `check/enum-equality` | Comparability checking must emit `TS2367` at 14:9, 23:9, 29:9, and 38:9 for comparisons of enum types `E1`/`E2` against non-member literals `0` and `3`. Candidate emits none and exits 0. | — |
| `check/readonly-array-assignability` | Oracle emits only two `TS2322` diagnostics at 13:1 and 18:1 with nested `A`/`B` explanations. Candidate rejects the valid `C<A>`/`C<B>` assignments to `ReadonlyArray` with extra `TS2322` at 15:1, 16:1, and 17:1, and omits the explanations. Implement readonly-array covariance and generic structural relation through `C<T> extends Array<T>`. | — |
| `check/control-flow-assignment-expression` | Assignment expressions must propagate assigned expression types through nested expressions and subsequent flow. Oracle has zero diagnostics; candidate emits four false `TS2339` diagnostics: `x.length` at 5:7 and 9:28, `(o = fn()).done` at 16:16, and `o.value` at 17:20. | — |
| `check/control-flow-do-while` | Expected `TS2322` at 23:9 for assigning `undefined` to `string &#124; number`. Candidate emits `TS2304` `undefined` at 23:13 plus extra `TS2339` `length` at 34:20 because do-while assignments/loop-carried types are not propagated. | Binder/types (implicit `undefined` value) |
| `check/control-flow-element-access-strict` | `typeof config['works'] !== 'boolean'` and `typeof config.works !== 'boolean'` must narrow the same property reference regardless of dotted versus element spelling. Candidate emits false `TS2339` for `works` on `{}` at 6:12, 9:19, and 11:12. | — |
| `check/control-flow-delete-strict-null` | Must emit `TS2790` at 10:12 (`delete` operand must be optional), and strict-mode `delete x` at 14:12 must emit both `TS1102` (`delete` cannot be called on an identifier in strict mode) and `TS2703` (operand must be a property reference). Candidate emits none and exits 0. | — |
| `check/generic-cyclic-instantiation` | Mutually recursive `typeof y` / `typeof z` generic return types must leave `y` unassigned in both functions and emit `TS2454` at 6:12 and 15:12. Candidate emits none and exits 0. | — |
| `check/generic-inherited-signature` | `interface Hello extends Foo, Bar` with non-generic `f(x: any): any` and generic `f<T>(x: T): T` must emit `TS2320` at 7:11 (`Interface 'Hello' cannot simultaneously extend types 'Foo' and 'Bar'.`) with the named-property explanation. Candidate emits none and exits 0. | — |
| `check/generic-base-class-property` | Uninitialized function-typed properties `_getValue1` and `_getValue2` must emit `TS2564` at 2:12 and 3:12 under the effective strict defaults. Candidate emits none and exits 0. | — |
| `check/multifile-alias-usage-generic` | Expected `TS2564` at `aliasUsageInGenericFunction_backbone.ts` 2:12 for `someData` and `TS2352` at `aliasUsageInGenericFunction_main.ts` 10:19 for the `null`-to-`IHasVisualizationModel` assertion. Candidate misses both and adds `TS2322` at 9:13 and 10:14 where `foo({ a: ... })` should infer `T` under its constraint. Import resolution itself succeeds. | — |
| `emit/nonprimitive-property-declaration` | Nested object-literal failure must be `TS2322` at 7:28 on `"bar"` (`string` not assignable to `object`). Candidate reports the whole object at 7:27 (`{ foo: "bar" }` not assignable to `WithNonPrimitive`). Declaration and JS artifacts already match. | — |
| `emit/es5-es2015-date-api(target=es2015)` | `Date.UTC(2017)` must report `TS2554` `Expected 2-7 arguments, but got 1.` at callee `UTC` column 6. Candidate reports `TS2555` `Expected at least 2 arguments, but got 1.` at call column 1. JS output already matches. | — |
| `emit/no-emit-on-error-sourcemap` | No-emit-on-error behavior matches (both emit no files, exit 1), but the diagnostic must be `TS2322` at variable name `x` 1:5 with widened type `string`. Candidate points at initializer 1:17 and prints literal type `""`. | — |
| `emit/class-abstract-generic` | Missing abstract-implementation checks: oracle emits `TS2654` at 10:7 for `C<T>` and 12:7 for `D`, plus `TS2515` at 14:7 for `E<T>` and 18:7 for `F<T>`. Candidate emits none and exits 0. | CommonJS/ESM transform (one-line method-body formatting) |
| `emit/alias-assignments-multifile` | Diagnostics: widen `1` to `number` in both `TS2322` diagnostics at 3:1 and 5:1 and add `TS2564` at `aliasAssignments_moduleA.ts` 2:12 (candidate prints `'1'` and omits `TS2564`). Emit: CommonJS lowering is missing: `import moduleA = require(...)` must become `const moduleA = require(...)`, and `export class someClass` must become `exports.someClass = someClass`. The `<project>` module-path display discrepancy is retained separately. | CommonJS/ESM transform; retained oracle path-display discrepancy |

## CommonJS/ESM transform

**5 primary configurations.** Representative IDs:
`emit/class-static-block-es2015-false-fields`,
`emit/class-static-block-use-define-fields(target=es2015)`, and
`emit/class-static-block-strict-es2015`. This bucket is the JavaScript emit/transform
path: it covers module lowering plus the class/private-field downleveling exercised in
wave 2.

| Case | Exact missing behavior (oracle target vs `ee3228c`) | Also requires |
| --- | --- | --- |
| `emit/class-static-block-es2015-false-fields` | For `target=es2015` + `useDefineForClassFields=false`, oracle lowers static `#x` to state brace `_C_x = { value: 1 }`, captures the class alias `_a = C`, emits the `__classPrivateFieldGet` helper, and moves the static block to an IIFE after the class. Candidate emits constructor field `this.#x = 1` plus native `static { C.#x; }`. | — |
| `emit/class-static-block-use-define-fields(target=esnext)` | For `target=esnext` + `useDefineForClassFields=true`, oracle preserves `static #x = 123;`. Candidate moves it into an instance constructor as `this.#x = 123`. | — |
| `emit/class-static-block-use-define-fields(target=es2022)` | Same es2022 defect as esnext: preserve static private field `static #x = 123;`; candidate emits an instance constructor field. | — |
| `emit/class-static-block-use-define-fields(target=es2015)` | For `target=es2015` + `useDefineForClassFields=true`, oracle lowers the static private field/access to `__classPrivateFieldGet`, `_a`, and `_C_x = { value: 123 }` with a post-class IIFE. Candidate leaves an instance private field and native static private access/static block. | — |
| `emit/class-static-block-strict-es2015` | For `target=es2015` + `strict=true`, the static block must lower to trailing `(() => { foo = 1; })();` after class `C`. Candidate leaves `static { foo = 1; }` in ES2015 output. | — |

Module-lowering co-ownership must be closed with this bucket:

- `emit/allow-synthetic-default-imports` (primary module graph): emit the
  `__importDefault` helper, `const b_1 = __importDefault(require("./b"))`, `exports.x`, and
  `new b_1.default.Foo()`.
- `emit/alias-assignments-multifile` (primary checker relation/control-flow): lower
  `import = require` and exported classes to CommonJS.

Additional JavaScript-emit co-ownership is listed on the primary rows for
`emit/variable-declarations` (skip ambient `declare` variables),
`emit/class-expression-basic` (`super(...arguments)`),
`emit/class-expression-in-function` (comments, precedence, and braces),
`emit/class-abstract-generic` (one-line method bodies),
`emit/class-modifier-member-declaration` (empty method-body formatting), and
`emit/class-static-block-maps-declarations(target=esnext)` /
`emit/class-static-block-maps-declarations(target=es2022)` (trailing newline).

## Declaration/source-map emitter

**5 primary configurations.** Representative IDs: `emit/variable-declarations`,
`emit/declaration-module-commonjs`, and
`emit/class-static-block-maps-declarations(target=esnext)`.

| Case | Exact missing behavior (oracle target vs `ee3228c`) | Also requires |
| --- | --- | --- |
| `emit/variable-declarations` | Declaration emit must infer initializer types (`simpleVar: any`, `varWithInitialValue: number`, `withComplicatedValue: { x: number; y: number; desc: string }`, `foo(a2): void`, `declaredVar: any`), expand constructor parameter properties (`b: any; constructor(b: any);`), and keep only the expected exported namespace surface in `m2` without per-member `export declare` prefixes. JavaScript emit must omit all ambient `declare` variables at top level and inside `m2`. Candidate outputs 1571-byte `.d.ts` versus 1469 bytes and 1006-byte `.js` versus 879 bytes, including extra ambient variables and non-exported namespace members. | CommonJS/ESM transform (JS ambient-variable filtering) |
| `emit/declaration-module-commonjs` | The external-module declaration needs a trailing `export {};` marker (73 bytes oracle versus 62 bytes candidate). Counterpart CommonJS JS is already byte-identical. | — |
| `emit/class-static-block-maps-declarations(target=esnext)` | Declaration must retain literal initializers `declare const a = 1;` and `declare const b = 2;`, append `//# sourceMappingURL=classStaticBlock25.d.ts.map`, and emit `classStaticBlock25.d.ts.map`. The JS map must contain granular mappings (oracle 351 bytes versus candidate 189 bytes of coarse line markers), and the JS output differs by a trailing newline (225 versus 224 bytes). | CommonJS/ESM transform (source-map comment trailing newline) |
| `emit/class-static-block-maps-declarations(target=es2022)` | Same declaration/source-map requirements as the esnext configuration: retain const initializers, emit `.d.ts.map` and its comment, produce granular `.js.map` mappings, and match the JS trailing newline. | CommonJS/ESM transform (source-map comment trailing newline) |
| `emit/class-modifier-member-declaration` | Declaration must infer `declare function f(): void;` (28 bytes oracle versus 22-byte `declare function f();`). JavaScript formatting must keep empty methods as `static foo() { }` / `bar() { }` instead of expanding them to multi-line bodies. | CommonJS/ESM transform (empty method-body formatting) |

`emit/generic-nested-declaration` is a binder/types primary row whose declaration-emitter
co-owner must infer nested generic return types and rename the shadowed inner `T` to `T_1`.

## Oracle-vs-baseline discrepancies (retained, not weakened)

Nine configurations fail `oracle-diagnostics-match-baseline` while passing oracle emissions,
oracle exit-code consistency, and candidate non-diagnostic output. They are not candidate
regressions to hide, and their expected files must not be edited to make the oracle pass.
Seven share one parser cause: the pinned oracle omits semantic diagnostics when parse errors
are present, while historical baselines retain them.

| Case | Baseline versus pinned oracle | Candidate state | Handling |
| --- | --- | --- | --- |
| `parser/unterminated-comment` | Baseline requires `TS2304` `'a'` at 2:1 and `TS1010` at 2:12; oracle emits only `TS1010` at 2:12. | Candidate emits `TS1010` at 2:10 and `TS2304` at 2:1. | Parser row; target oracle, keep baseline discrepancy visible. |
| `parser/object-creation-array-literal` | Baseline requires `TS2304` `Foo` at 1:5 in addition to `TS1011` at 1:9; oracle emits only `TS1011` at 1:9. | Candidate emits `TS1003` plus `TS2304` for `Foo` and `''`. | Parser row; target oracle, keep baseline discrepancy visible. |
| `parser/multifile-numeric-separator-errors` | Baseline adds `TS2304` `B0101` at `3.ts` 1:3; oracle omits it while retaining nine scanner diagnostics. | Candidate emits only `TS2304` `_B0101` at `3.ts` 1:2. | Parser row; target oracle, keep baseline discrepancy visible. |
| `parser/unterminated-generic` | Baseline adds two `TS2552` diagnostics for `IPromise` at 2:23 and 2:45; oracle emits only `TS1005` at 2:54. | Candidate matches oracle on the first `TS1005` but adds a second `TS1005` for `}`. | Parser row; target oracle, keep baseline discrepancy visible. |
| `parser/recovery-argument-list` | Baseline adds `TS2304` for `bar` at 2:4 and `x` at 3:11; oracle emits only `TS1135` at 3:4. | Candidate emits 13 diagnostics with extensive parser and semantic cascades. | Parser row; target oracle, keep baseline discrepancy visible. |
| `parser/recovery-parameter-list` | Baseline adds `TS2391` at 1:10; oracle emits only the two `TS1005` diagnostics at 1:14 and 2:2. | **Candidate already matches oracle exactly.** | No candidate work; the configuration remains a runner failure only because the discrepancy is retained. |
| `parser/recovery-switch-statement` | Baseline adds `TS2304` `'e'` at 1:9; oracle emits two `TS1109` diagnostics at 4:5 and 6:5. | Candidate emits two `TS1003` diagnostics at those spans. | Parser row; target oracle, keep baseline discrepancy visible. |
| `check/control-flow-iteration-errors` | Baseline `TS2769` diagnostics enumerate both overloads (`Overload 1 of 2, ...`); oracle says `The last overload gave the following error.` for both calls. | Candidate emits seven `TS2322` diagnostics instead of the two expected `TS2345` and two `TS2769` diagnostics. | Checker/overload row; target oracle wording, keep baseline discrepancy visible. |
| `emit/alias-assignments-multifile` | Baseline prints `typeof import("aliasAssignments_moduleA")`; oracle prints the absolute sandbox path, normalized by the runner to `typeof import("<project>/aliasAssignments_moduleA")`. | Candidate also uses the normalized `<project>` path, but prints literal `'1'` and misses `TS2564`; CommonJS emit is still wrong. | Checker + CommonJS transform row; target normalized oracle, keep baseline discrepancy visible. |

The runner does not rewrite expected files; it normalizes sandbox paths in oracle/candidate
diagnostics so comparisons remain deterministic. Preserve all nine records and their
provenance in future wave reports.

## Next 3 ordered engineering waves

Candidate-clean excludes `oracle-diagnostics-match-baseline`, which caps runner-reported passes
at **74/83** even when every candidate-vs-oracle check is green. The wave gates below therefore
measure both candidate-clean progress and the retained runner-failure count. The projected
counts assume every required owner in the completed wave is implemented and earlier waves stay
green; 23 configurations have multiple required owners.

| Gate | Candidate-clean | Runner passes | Candidate-clean oracle-discrepancy configs |
| --- | ---: | ---: | ---: |
| Current (`ee3228c`) | 14 / 83 | 13 / 83 | 1 / 9 (`parser/recovery-parameter-list`) |
| After Wave 1 | 33 / 83 | 26 / 83 | 7 / 9 |
| After Wave 2 | 67 / 83 | 59 / 83 | 8 / 9 |
| After Wave 3 | 83 / 83 | 74 / 83 | 9 / 9 |

### Wave 1 — front-end and type-model truth (parser, module graph, binder/types)

Primary scope: **14 actionable parser + 2 module graph + 18 binder/types = 34 primary
configurations**. Some also wait on Wave 2 or Wave 3.

- **Parser/scanner:** implement oracle-exact recovery codes, spans, and resynchronization for
  unterminated comments, numeric separators, empty parenthesized expressions/blocks, argument
  and parameter lists, nested class elements, empty heritage lists, incomplete `if`/`switch`
  statements, variable lists, unterminated generics, template re-scanning (the false `TS1160`),
  and `new B2<number>().anon` in class heritage. Match the pinned oracle's parse-error
  semantic-diagnostic behavior so syntax-error files do not acquire parser-created cascades.
- **Module graph:** build a program-level global symbol view for script files so cross-file
  class/namespace merges are diagnosed as oracle `TS2433`; honor
  `allowSyntheticDefaultImports` while binding module imports and retain the resolved module
  shape for later CommonJS emission.
- **Binder/types:** bind implicit `undefined`; merge same-name type alias/namespace,
  class/interface, function-overload, and cross-library interface declarations; make generic
  parameter scopes, substitutions, constraints, mapped/conditional types, circularity checks,
  and tuple/array/primitive-wrapper member resolution correct; materialize constructor
  parameter properties and destructuring bindings; validate `Array` arity/constructability and
  type-parameter/interface heritage; resolve lexical `typeof p` and class-expression instance
  members.

**Measurable acceptance criteria**

- All **20/20** configurations whose required owner set is contained in
  `{parser, module graph, binder/types}` are candidate-clean: 12 parser-only remaining plus
  `emit/clodule-split-across-files`, six binder-only configurations, and the already-clean
  `parser/recovery-parameter-list`. This is **33/83 candidate-clean** and **26/83 runner
  passes**, with zero regressions from the current 13 passes.
- Named stage checkpoints: `check/control-flow-in-operator` emits no `TS1160`;
  `emit/class-expression-in-function` has no parse diagnostics;
  `emit/clodule-split-across-files` reports `TS2433` without `TS2304` `D`;
  `emit/allow-synthetic-default-imports` has no `TS2613`/exit-2 mismatch;
  `emit/generic-nested-declaration` has no `TS2304` `p`;
  `emit/class-interface-same-name` has no `TS2300`; and
  `check/transferable-array-buffer-noemit` resolves `transfer`/`detached` across the two
  libraries.
- The nine discrepancy records remain unchanged; the six actionable parser discrepancies may
  become candidate-clean but still count as runner failures until the separate discrepancy
  policy is intentionally reviewed. No expected baseline edits.

### Wave 2 — checker relations, control flow, and strict option parity

Primary scope: **25 checker relation/control-flow primary configurations**, plus closure of
all checker third-party requirements on Wave-1 configurations. This is the largest semantic
bucket and the gate for all non-emitting check-mode behavior.

- **Option parity:** make omitted `strict` behave like the pinned TypeScript-Go 7.1 oracle
  (true by default); keep explicit `strict=false` false; wire `strictNullChecks`,
  `strictPropertyInitialization`, `noImplicitAny`, and `allowUnreachableCode` from the
  materialized directives instead of dropping them.
- **Relations and diagnostics:** implement generic inference/constraint/variance and
  alpha-equivalent signature comparison; non-null/undefined reduction; overload selection
  with `TS2345`/`TS2769` (including the oracle's last-overload wording); `TS2554` arity ranges
  and callee spans; `satisfies` and nested excess-property checking; setter-only spread
  `TS2783`; enum comparability `TS2367`; readonly-array covariance; `TS2320` interface
  conflicts; abstract-member `TS2654`/`TS2515`; `TS2564` definite class-property
  initialization; `TS2352` assertions; and exact multi-line diagnostic elaboration.
- **Control flow:** implement strict definite assignment (`TS2454`), do-while and loop-carried
  types, conditional/`&&`/`??`/assignment-expression flow, property/element alias narrowing,
  `in`-operator narrowing, delete diagnostics (`TS2790`/`TS1102`/`TS2703`), generic
  predicate/type-parameter narrowing, and missing-return/possibly-undefined diagnostics
  (`TS2355`/`TS18048`) with oracle spans.

**Measurable acceptance criteria**

- All **58/58 executed check-mode configurations** are candidate-clean, and at least
  **67/83 executed configurations overall** are candidate-clean (a gain of 34 from the
  Wave-1 gate). Runner-reported passes reach at least **59/83**.
- All **48 currently failing check-mode configurations** become candidate-clean with zero
  missing, unexpected, or mismatched normalized diagnostics and zero exit-code mismatches
  against the pinned oracle. Across the configurations closed by Wave 2, the miss lists for
  `TS2454`, `TS2564`, `TS2345`, `TS2769`, `TS2554`, `TS2353`, `TS2367`, `TS2783`, `TS2320`,
  `TS2654`, `TS2515`, and `TS18048` are empty.
- Eight of the nine retained oracle discrepancies are candidate-clean without changing
  expected files; only `emit/alias-assignments-multifile` still awaits Wave 3. No current
  runner pass regresses.

### Wave 3 — JavaScript transform and declaration/source-map emit closure

Primary scope: **5 CommonJS/ESM transform + 5 declaration/source-map emitter primary
configurations**, plus the nine emit co-owner blockers from Waves 1 and 2. This closes the
remaining **16/16** configurations that currently fail `candidate-emissions-match-oracle`.

- **CommonJS/ESM and JavaScript transform:** implement actual module lowering for
  `CommonJS` (import declarations, `import = require`, export declarations/classes,
  `__importDefault` helper, `exports.x` initialization), honor
  `useDefineForClassFields`/target combinations for static and instance private fields and
  static blocks, and match class-expression comments, derived constructor
  `super(...arguments)`, precedence/newlines, ambient `declare` filtering, and empty-body
  formatting.
- **Declaration/source-map emitter:** feed semantic types into `.d.ts` emission for inferred
  variable types, implicit `void`, nested generic return types, shadowed generic renames
  (`T_1`), ambient/export visibility inside namespaces, literal const initializers, external
  module `export {};` markers, and `.d.ts.map` generation plus `sourceMappingURL` comments;
  produce exact granular JS source-map mappings/VLQ and trailing newlines.

**Measurable acceptance criteria**

- **83/83 executed configurations are candidate-clean** (candidate diagnostics, exit code,
  emitted artifacts, and output all match the pinned oracle). Runner-reported passes reach
  **74/83**, the maximum while the nine original oracle-baseline discrepancies remain
  retained and unmodified; **do not target 83/83 runner passes by editing baselines**.
- All **16/16 configurations that currently fail `candidate-emissions-match-oracle`** become
  byte-identical (path, size, SHA-256) to oracle artifacts, including
  `vardecl.js/.d.ts`, `DeclarationErrorsNoEmitOnError.d.ts`,
  `classStaticBlock12/13/25/28` outputs and maps, `classExpression3.js`,
  `genericClassExpressionInFunction.js`, `classAbstractGeneric.js`,
  `modifierOnClassDeclarationMemberInFunction.js/.d.ts`, `aliasAssignments_*.js`, and
  `a.js`. Emitting official configurations rise from **7/23 to 23/23**; both no-emit
  official configurations remain artifact-free.
- Independent rerun to a fresh output directory reports **0** status/reason mismatches,
  **0** normalized diagnostic mismatches, **0** timeouts, and **0** start failures. The same
  nine oracle-baseline discrepancy records remain present with their original baseline
  hashes and expected text.

The ordering is deliberate: Wave 1 removes false front-end and type-model diagnostics before
checker rules depend on them; Wave 2 makes every check-mode semantic case match the oracle;
Wave 3 closes emit only after the AST, symbols, types, diagnostics, and module shapes are
stable. The highest-leverage semantic work is Wave 2's strict/control-flow/relation engine
(25 primary cases), but it is most efficient after Wave 1 eliminates the 18 binder/types and
16 parser/module-graph blockers that currently feed it bad diagnostics.


