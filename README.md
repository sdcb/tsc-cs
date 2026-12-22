# TypeScriptCS

TypeScriptCS (`tsc-cs`) is an independent C# implementation of the TypeScript compiler. The
first phase asks a deliberately open question: how close to the practical .NET performance
frontier can this implementation get while remaining faithful to a pinned compiler oracle?
There is no precommitted requirement to match or beat Go.

## Current milestone: overnight compiler waves

The repository now contains a real compiler path on .NET 11 Native AOT:

- UTF-8 source storage and byte spans with VFS-compatible BOM/UTF-16 decoding, ECMAScript
  line mapping, and UTF-8-to-UTF-16 position projection at JS-facing boundaries
- scanner and typed parser covering templates, regex rescanning, classes, enums,
  namespaces, ambient modules, binding patterns, and most declarations; all 108 bundled
  libraries parse with zero syntax diagnostics
- multi-file module graph and binder with relative `.js`-to-`.ts` mapping, imports,
  re-exports, cycles, `node_modules` package `types`/`typings`/`exports`/`imports`,
  `tsconfig` `paths` aliases, and on-demand bundled-library loading
- evolving structural checker for interfaces, classes, aliases, generic constraints,
  control-flow diagnostics, and `tsgo 7.1` exit-code conventions
- JavaScript, CommonJS prologue, declaration, and V3 source-map emission
- JSONC `tsconfig.json` loading, source discovery, output-path mapping, and `tsc-cs` CLI
- the complete 108-file standard-library declaration set embedded from the pinned oracle
- generated catalog of all 2,130 pinned upstream diagnostic templates
- manifest-driven official conformance runner, plus Windows/Linux tests and Native AOT CI
- current curated milestone: **83/83 executed configurations match the pinned oracle**;
  runner passes are 74 because nine historical baseline diagnostics intentionally differ
  from the pinned oracle and remain visible
- expanded 159-source-case / 209-configuration stress set adds TSX, source maps, module
  edges, libraries and option variations; the `9754bd6` checkpoint passes **85/206 executed**
  while the regression gate confirms zero regressions in the original curated cohort
- differential benchmark harness comparing exit code, stdout/stderr, and emitted bytes
  against a pinned Go executable before accepting every timing sample

On the four committed smoke/benchmark workloads, the candidate and the pinned Go `main`
build currently produce byte-identical JavaScript, declarations, and diagnostics. In a
quiet local 3-warmup/5-sample run on 2026-12-22 the candidate was ahead on all four
synthetic workloads. **That is a baseline for the covered slice, not evidence of full
TypeScript compiler parity or a general C# versus Go result.** The Go oracle still performs
library loading and full compiler checking that this slice does not yet implement. See
[`docs/experiments/0001-first-slice.md`](docs/experiments/0001-first-slice.md) for the exact
numbers and limitations.

## Build and test

Requirements: .NET SDK 11.0.101 (pinned in `global.json`); Go 1.26.3 is only needed to build
the oracle from source.

```powershell
dotnet build TypeScriptCS.slnx -c Release
dotnet test TypeScriptCS.slnx -c Release
./eng/verify.ps1 -PublishAot
```

Build the pinned oracle and run the differential performance harness:

```powershell
./eng/bootstrap-oracle.ps1
./eng/benchmark.ps1
./eng/conformance.ps1
```

The benchmark scripts refuse to record speed until both compilers agree on all compared
outputs. Results and generated fixtures stay under ignored `artifacts/`.

## Pinned oracle

`upstream.lock.json` pins `microsoft/typescript-go` at
`89d5d5b2849a0db0957065889ca58536fa6d2e4a` and its TypeScript submodule at
`5848bc5157b22ff7f4e3369f4645a514a433b15f`. The first phase does not follow later upstream
changes.

## Scope and strategy

The implementation is independent: existing C# ports may be studied for ideas, but their
compiler code is not copied. The pinned Go compiler is the behavioral oracle.

See:

- [`docs/architecture/phase-one.md`](docs/architecture/phase-one.md)
- [`docs/research/benchmark-design.md`](docs/research/benchmark-design.md)
- [`docs/research/conformance-runner.md`](docs/research/conformance-runner.md)
- [`docs/experiments/0005-official-conformance-wave2.md`](docs/experiments/0005-official-conformance-wave2.md)
- [`docs/experiments/0006-official-conformance-wave3.md`](docs/experiments/0006-official-conformance-wave3.md)
- [`docs/experiments/0007-official-conformance-wave4.md`](docs/experiments/0007-official-conformance-wave4.md)
- [`docs/architecture/text-model-decision.md`](docs/architecture/text-model-decision.md)
- [`STATE.md`](STATE.md)

The first phase covers the compiler core and real `tsc` compile path. Language services,
the editor protocol, watch-mode optimization, and API compatibility are separate later
battles.
