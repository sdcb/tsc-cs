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
- recursive `tsconfig` `extends` (single, arrays, relative/package targets, `${configDir}`),
  per-layer relative path resolution, TypeScript-compatible include/exclude file discovery,
  and `declarationDir` routing with declaration-map source paths
- the complete 108-file standard-library declaration set embedded from the pinned oracle
- generated catalog of all 2,130 pinned upstream diagnostic templates
- manifest-driven official conformance runner, plus Windows/Linux tests and Native AOT CI
- current curated milestone: **206/206 executed configurations are clean against the
  pinned oracle** on the 159-source / 209-configuration set; runner pass count is 179
  because 27 oracle-vs-historical-baseline discrepancies are intentionally retained and
  remain visible. The wave-6 regression gate passes with zero regressions
- differential benchmark harness comparing exit code, stdout/stderr, and emitted bytes
  against a pinned Go executable before accepting every timing sample
- parser speculative type-argument validation that distinguishes chained comparisons from
  generic calls; the 77-file / 9.4 MB pinned TypeScript compiler source `src/compiler` tree
  now parses without memory runaway in about 621 ms on CoreCLR instead of crashing

On the four committed smoke/benchmark workloads, the candidate and pinned Go `main` build
produce byte-identical JavaScript, declarations, diagnostics, and exit codes. In the clean
output-gated experiment `0011`, Native AOT `huge-file` measured 320.20 ms vs Go 426.84 ms
(ratio 0.750), while `declarations` measured 90.15 ms vs 66.18 ms (ratio 1.362); the
noise controls were poor, so those wall deltas are directional. **These synthetic results
are not evidence of full TypeScript compiler parity or a general C# versus Go result.** See
[`docs/experiments/0011-text-stringutil-hotpaths.md`](docs/experiments/0011-text-stringutil-hotpaths.md)
and [`docs/experiments/0012-scanner-hotpaths.md`](docs/experiments/0012-scanner-hotpaths.md)
for raw measurements and limitations.

A fresh output-gated Native AOT snapshot at `c506b21` (2 warmups / 5 samples; Go control
p95 2.3% `version`, 7.9% `medium`) measured `version` 18.49 vs 19.64 ms (ratio 0.942),
`medium` 135.97 vs 76.53 ms (1.777), `declarations` 91.90 vs 61.21 ms (1.502), and
`huge-file` 313.52 vs 425.55 ms (0.737); the C# executable is 10.29 MiB vs Go 28.10 MiB.
All four workloads passed byte-level output comparison. These remain synthetic,
output-gated measurements rather than full-project compiler claims.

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
