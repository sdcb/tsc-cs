# Extra conformance probes beyond the pinned wave-6 manifest

The pinned `benchmarks/conformance/manifest.json` and `wave6-baseline.json` are kept
unchanged. To find work beyond that 159-source / 209-configuration slice, exploratory
manifests were run from ignored `artifacts/conformance/` and checked directly against the
same pinned `tsgo` oracle with `--no-baseline` semantics (`-Baseline ''`):

```powershell
./eng/conformance.ps1 `
  -Manifest artifacts/conformance/probe-jsx-manifest.json `
  -Upstream C:\Users\sdfly\scratch\tsc-cs-upstream\typescript-go `
  -Oracle C:\Users\sdfly\scratch\tsc-cs-tools-scripttest\tsgo.exe `
  -Candidate <candidate.exe> -OutputDirectory artifacts/conformance/probe-jsx `
  -Baseline '' -NoBuild
```

Every probe is diagnostic/emission/threshold evidence for follow-up work, not a replacement
for the curated regression gate. No expected baseline or oracle checkout is modified.

## Probe families

| Probe | Sources / configurations | What it covers |
| --- | ---: | --- |
| JSX extra | 16 / 16 | preserve/react adjacent expressions, error recovery, attributes, dynamic tags, fragments, parsing errors, TS assertions |
| Classes and enums | 25 / 33 | additional class-static-block families and enum constant/merging/error cases |
| Enums extra | 6 / 6 | string/template enum constant members, const-enum diagnostics, enum await/yield |
| Declaration portability | 6 / 9 | TS2883 portability warnings and declaration blocking for nested `node_modules`, re-exported type aliases, CommonJS modules, default-export object `Object.assign` |
| Standard ES decorators | 12 / 25 | target-lowered and native decorators, fields/accessors/methods/private members, class expressions, `extends`, contextual types |
| Declarations more | 12 / 12 | declaration widening, binding/array destructuring, computed class members, indirect aliases, arrow generics, heritage `any` |
| Declarations more 2 | 19 / 21 | default export follow-ups, destructuring variants, computed enum/name declarations, class private/conflict cases |
| Module resolution | 12 / 15 | `extends`/node import mode, JSON modules, path/package resolution; many official units are deliberately skipped by harness safety limits |

## Findings and follow-up status

- The JSX probe originally exposed a generated-diagnostic crash for literal braces
  (TS1381/TS1382); this was fixed in `7420910`, and TSX scanner/closing-tag recovery was
  aligned in `171dfba`. After parser await/recovery alignment (`86fb69f`), **10 passed /
  5 failed / 1 skipped**, with **zero candidate-oracle mismatches**; all five remaining
  failures are retained oracle-vs-historical-baseline differences.
- The classes/enums probe started at 4/33 passing and drove enum constant folding,
  string/template emission, merged-enum shared state, `let` block-scoped enums,
  TS2477/TS2478/TS18033/TS2432/TS1107/TS2729/TS18013/TS18037/TS18038/TS18041 diagnostics,
  dotted-namespace emission, parser await-context recovery, and class-static-block/legacy
  async lowering (`2c59c2e`). It is now **28 passed / 4 failed / 1 skipped**, with **zero
  candidate-vs-oracle failures**; all four remaining failures are retained oracle-vs-
  historical-baseline discrepancies (missing TS18037/TS18033 in the historical baseline).
  Enum-extra probe is **6/6 passed**.
- The declaration portability probe is **5 passed / 0 failed / 4 skipped (100% executed
  pass rate)**. `declarationEmitUnsafeImportSymbolName`,
  `declarationEmitCommonJsModuleReferencedType`, `declarationEmitUsingTypeAlias1`,
  `declarationEmitObjectAssignedDefaultExport`, and
  `legacyNodeModulesExportsSpecifierGenerationConditions` match the oracle including
  diagnostics, source locations, declarations, CommonJS helper order, async lowering, and
  dynamic import output. The four skipped cases are a deliberate duplicate-emit-section
  baseline safety skip.
- Standard-decorator follow-up now passes **25/25 configurations** (`2428508`, `09eb1bd`,
  `52a9799`): target-lowered and native decorators, private/static/auto-accessor members,
  class expressions, `extends`, contextual types, `noEmitHelpers`, and semantic
  diagnostics all match the pinned oracle. The curated
  `emit/sourcemap-declaration-map-targets` cases also match byte-for-byte for ES2015,
  ES2022, and ESNext.
- `probe-declarations-more` began at 2/12 and is now **10 passed / 2 failed / 0 skipped**
  (`11/12` candidate-vs-oracle clean). `declClassInheritsAny`, `declArrowNoRename`,
  `declBindingPatterns`, `declConstNoWidening`, `declAnyComputed`, and
  `declDestructuringArray1`, plus `declAliasIndirect` (external mapped/intersection type
  expansion for default property exports) now match oracle diagnostics, exit codes,
  `.d.ts`, and `.js` bytes (the destructuring case retains only an official-baseline
  difference). Only `declComputedMember` remains a candidate declaration-emit mismatch.
- A real-project stress check using the pinned TypeScript compiler source (`77` files,
  `9.4 MB`) exposed a parser runaway: a raw token-balance heuristic misclassified chained
  comparisons as generic call arguments, growing memory past 9 GB. `a317303` replaced it
  with speculative type-grammar validation; parsing all 77 files in parse-only mode now
  completes in about **621 ms** on CoreCLR, and `checker.ts` parses cleanly in **150 ms**
  with zero diagnostics. Full semantic checking of that project remains future work.
- A second exploratory declaration manifest (`probe-declarations-more2`) was expanded to
  **6 passed / 13 failed / 2 skipped** after `8f88079` retained referenced classes in
  expanded default exports and avoided `_default` temp-name collisions. It seeds the next
  wave with three diagnostic gaps (TS2300 destructuring, TS2304/TS2464 computed-enum cases)
  and ten declaration-emit mismatches across alias inlining, destructuring, computed-name,
  and private/conflicting class-member cases; `declAliasInlining` also carries one retained
  oracle-vs-official-baseline discrepancy.
- Next-wave triage for the remaining declaration probes: `Checker.BindParameterPattern`
  overwrites duplicate nested binding names in one scope and therefore misses paired
  TS2300 diagnostics (`declDestructuring2`); computed property names lack unresolved-name
  and property-key-type checks (TS2304/TS2464 in `declComputedEnum2/3`); and declaration
  type inference still needs to serialize unique-symbol/literal-keyed class members and
  related static/member types (`declComputedMember`, computed-name family).
  An initial paired-TS2300 implementation was tried in `c16d98b` and reverted in
  `38c2fcd` because it over-reported `declDestructuring5`; the next implementation needs
  the declaration-merging/overload scope distinctions rather than a simple scope lookup.

## Method notes

- Compare diagnostics, exit code, exact file sets, and SHA-256/text of every oracle/candidate
  artifact. A case is not successful merely because candidate JS resembles oracle JS.
- A probe failure marked `oracle-baseline-discrepancy` can still be candidate-clean; inspect
  the per-check booleans before treating a triage row as a candidate defect.
- Keep probe manifests separate from the pinned curated manifest and retain the curated
  regression gate as the release gate.
