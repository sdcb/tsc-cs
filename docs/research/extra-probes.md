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

## Findings and follow-up status

- The JSX probe originally exposed a generated-diagnostic crash for literal braces
  (TS1381/TS1382); this was fixed in `7420910`, and TSX scanner/closing-tag recovery was
  aligned in `171dfba`. After parser await/recovery alignment (`86fb69f`), **10 passed /
  5 failed / 1 skipped**, with **zero candidate-oracle mismatches**; all five remaining
  failures are retained oracle-vs-historical-baseline differences.
- The classes/enums probe started at 4/33 passing and drove enum constant folding,
  string/template emission, merged-enum shared state, `let` block-scoped enums,
  TS2477/TS2478/TS18033/TS2432/TS1107/TS2729/TS18013/TS18037/TS18038/TS18041 diagnostics,
  dotted-namespace emission, and parser await-context recovery. It is now **18 passed /
  14 failed / 1 skipped**, with **zero candidate-diagnostic mismatches**; the remaining
  failures are emission lowering/printer edge cases plus retained oracle-baseline
  discrepancies. Enum-extra probe is **6/6 passed**.
- The declaration portability probe is 3 passed / 2 failed / 4 skipped at the latest run.
  `declarationEmitUnsafeImportSymbolName`, `declarationEmitCommonJsModuleReferencedType`,
  and `declarationEmitUsingTypeAlias1` match the oracle including TS2883, source locations,
  and blocked `.d.ts` output. The legacy CommonJS case now matches diagnostics and differs
  only in missing ES2015 async/await + dynamic-import lowering; the default-export
  `Object.assign` case needs mapped-type/`export =` namespace inference.
- Standard-decorator follow-up work continues from the 15494a6 baseline; the curated
  `emit/sourcemap-declaration-map-targets` cases already match the oracle byte-for-byte for
  ES2015, ES2022, and ESNext after that wave.

## Method notes

- Compare diagnostics, exit code, exact file sets, and SHA-256/text of every oracle/candidate
  artifact. A case is not successful merely because candidate JS resembles oracle JS.
- A probe failure marked `oracle-baseline-discrepancy` can still be candidate-clean; inspect
  the per-check booleans before treating a triage row as a candidate defect.
- Keep probe manifests separate from the pinned curated manifest and retain the curated
  regression gate as the release gate.
