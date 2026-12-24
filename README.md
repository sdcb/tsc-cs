<div align="center">
  <img src="https://raw.githubusercontent.com/sdcb/tsc-cs/main/assets/icon-512.png" width="144" alt="TypeScriptCS icon">
  <h1>TypeScriptCS <code>tsc-cs</code></h1>
  <p>An independent TypeScript compiler written in C# on .NET, published as Native AOT executables.</p>
  <p>
    <a href="https://github.com/sdcb/tsc-cs/actions/workflows/ci.yml"><img src="https://github.com/sdcb/tsc-cs/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue.svg" alt="License: Apache-2.0"></a>
    <a href="global.json"><img src="https://img.shields.io/badge/.NET-11-512BD4.svg" alt=".NET 11"></a>
    <img src="https://img.shields.io/badge/status-v0.1.0%20preview-orange.svg" alt="Status: v0.1.0 preview">
  </p>
</div>

## Overview

TypeScriptCS (`tsc-cs`) is a from-scratch C# implementation of the TypeScript compiler targeting
.NET 11. It aims to behave like the pinned `microsoft/typescript-go` compiler while exploring how
close a .NET Native AOT implementation can get to the practical compiler performance frontier.

The project is **early-stage (v0.1.0 preview)**. It is useful today for experimenting with a
native .NET TypeScript compiler, running its parser/checker/emitter, and reproducing its
differential verification workflow. It is not yet a drop-in replacement for `tsc`.

## What works

- **Parsing** — TypeScript and TSX syntax, templates, regex rescanning, decorators, classes,
  enums, namespaces, ambient modules, binding patterns, import/export forms, and modern syntax;
  parser recursion guards for deeply nested input.
- **Modules and projects** — multi-file module graph and binder, relative `.js`-to-`.ts` mapping,
  `node_modules` resolution (`types`, `typings`, `exports`, `imports` conditions), `tsconfig`
  `baseUrl`/`paths`, recursive `extends`, `${configDir}`, `include`/`exclude`, `outDir`,
  `declarationDir`, `rootDir`, and JSONC parsing.
- **Type checking** — structural typing for interfaces, classes, aliases and generic constraints;
  unions/intersections, control-flow narrowing, overloads, mapped/conditional/template-literal
  types, utility types, and `tsgo 7.1`-style exit-code conventions.
- **Emit** — JavaScript (including CommonJS/ESM interop and downlevel transforms), declaration
  files, declaration maps, and V3 source maps.
- **Compiler inputs** — 108 embedded standard-library declaration files and a generated catalog
  of 2,130 diagnostic templates from the pinned upstream.
- **Distribution** — one `tsc-cs` command-line compiler; Native AOT executables for Windows,
  Linux and macOS; `Sdcb.TypeScriptCS.Core` / `Sdcb.TypeScriptCS.Cli` packages attached to
  GitHub Releases.

## Verification snapshot

Correctness is measured against a **pinned oracle**, not against evolving upstream releases:

- `microsoft/typescript-go` commit `89d5d5b2849a0db0957065889ca58536fa6d2e4a`
- TypeScript submodule commit `5848bc5157b22ff7f4e3369f4645a514a433b15f`
- Frozen manifests, baselines and expected outputs are never relaxed to make a change pass.

Snapshot from the clean acceptance run at commit [`9caa13a`](https://github.com/sdcb/tsc-cs/commit/9caa13a)
(2026-12-24), with the unit-test count refreshed for the `v0.1.0` release prep. The test suite and
coverage have continued to grow since the frozen acceptance snapshot; run the commands below for
the current state.

| Gate | Result |
| --- | --- |
| Unit tests (`dotnet test TypeScriptCS.slnx -c Release`) | 1,297 passed / 0 failed / 0 skipped at `v0.1.0` release prep (973 at the `9caa13a` snapshot) |
| Curated conformance gate (209 configurations) | 179 passed / 27 retained oracle-baseline failures / 3 skipped; **0 candidate-vs-oracle failures**, 0 new skips, 0 regressions |
| Frozen held-out sample (64 configurations) | 50 passed / 2 oracle-baseline-only failures / 12 skipped; **0 candidate-vs-oracle failures** |
| Real project checks | ts-pattern 0/0, type-fest 3/3, zod 2/2, fp-ts 5/5 expected diagnostic matches |
| Real project emit parity | Byte-identical output for ts-pattern (20/20), zod (88/88), fp-ts (123/123) |
| Native AOT binary | 12.3 MB (11.70 MiB) vs Go oracle 29.5 MB (28.10 MiB) |

Both the framework-dependent CLI and the Native AOT binary were exercised by the same verification
gates. The 27 curated failures and 2 held-out failures are retained historical baseline differences
in the oracle's fixture data, not candidate regressions; they remain visible instead of being
silenced.

## Performance snapshot

Measured at commit [`9caa13a`](https://github.com/sdcb/tsc-cs/commit/9caa13a) on Windows x64
(Ryzen 7 5800X), comparing the Native AOT `win-x64` build with the pinned Go `tsgo` executable.
Two independent runs, 3 warmups + 5 samples each; every sample is gated on byte-identical output.

| Workload | Go `tsgo` | TypeScriptCS (Native AOT) | Ratio (C# / Go) |
| --- | ---: | ---: | ---: |
| `version` | 21.0 ms | 20.0 ms | 0.95× (faster) |
| `medium` | 80.4 ms | 146.8 ms | 1.81–1.84× slower |
| `declarations` | 62.5 ms | 110.6 ms | 1.77× slower |
| `huge-file` | 414.3 ms | 361.7 ms | 0.87× (faster) |

Peak RSS was lower than the Go oracle on all four workloads (for example `huge-file`: 82.9 MiB vs
157.7 MiB) and the binary is 12.3 MB vs 29.5 MB. These are synthetic, output-gated workloads — not
a general claim about compiler performance. Narrowing the remaining gaps on `medium` and
`declarations` is active work on `main`; numbers in this table are a dated snapshot, not a
guarantee about later commits.

## Install and use

### Standalone Native AOT executables

Download the archive for your platform from [Releases](https://github.com/sdcb/tsc-cs/releases):

| Platform | Asset |
| --- | --- |
| Windows x64 / x86 / Arm64 | `tsc-cs-0.1.0-win-x64.zip`, `tsc-cs-0.1.0-win-x86.zip`, `tsc-cs-0.1.0-win-arm64.zip` |
| Linux x64 / Arm64 | `tsc-cs-0.1.0-linux-x64.zip`, `tsc-cs-0.1.0-linux-arm64.zip` |
| macOS x64 / Apple silicon | `tsc-cs-0.1.0-osx-x64.zip`, `tsc-cs-0.1.0-osx-arm64.zip` |

Each archive extracts to a versioned folder containing the executable (`tsc-cs.exe` on Windows,
`tsc-cs` elsewhere), `LICENSE`, `THIRD_PARTY_NOTICES.md`, and a short `README.txt`. Verify downloads
with the attached `SHA256SUMS.txt`. The executables are self-contained and do not require the
.NET runtime. They are unsigned; Windows SmartScreen or macOS Gatekeeper may warn on first launch.

```bash
tsc-cs --version
tsc-cs -p tsconfig.json
tsc-cs src/index.ts --outDir dist
tsc-cs -p tsconfig.json --noEmit
```

### .NET tool and class library packages

`Sdcb.TypeScriptCS.Core` and `Sdcb.TypeScriptCS.Cli` are currently distributed as release assets on
GitHub Releases, **not on nuget.org**. Download the `.nupkg` files from the release into a local
folder and use it as a package source:

```bash
# CLI as a local .NET tool
dotnet tool install --tool-path ./tools --add-source ./packages Sdcb.TypeScriptCS.Cli --version 0.1.0
./tools/tsc-cs --version

# Compiler core library (parser/AST, checker, emitters)
dotnet add package Sdcb.TypeScriptCS.Core --source ./packages --version 0.1.0
```

The `.NET tool` package and `Sdcb.TypeScriptCS.Core` target `net11.0` and require the .NET 11
runtime. The NuGet API surface is a preview and may change between releases.

## Build from source

Requirements: [.NET SDK 11.0.101](https://dotnet.microsoft.com/) (pinned in `global.json`). Building
Native AOT executables additionally requires the platform C toolchain (MSVC on Windows, clang on
Linux, Xcode command line tools on macOS).

```bash
dotnet build TypeScriptCS.slnx -c Release
dotnet test TypeScriptCS.slnx -c Release --blame-hang-timeout 30s

# Native AOT publish for a specific runtime identifier
dotnet publish src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj -c Release -r linux-x64 \
  -p:PublishAot=true --self-contained true -o artifacts/publish/linux-x64

# Packages
dotnet pack src/TypeScriptCS.Core/TypeScriptCS.Core.csproj -c Release -o artifacts/packages
dotnet pack src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj -c Release -o artifacts/packages
```

On Windows, `pwsh ./eng/verify.ps1 -PublishAot` runs tests, conformance self-checks, a Native AOT
publish and a smoke check. Differential benchmarking and conformance runs additionally need
Go 1.26.3 to build the pinned oracle (`pwsh ./eng/bootstrap-oracle.ps1`, `pwsh ./eng/benchmark.ps1`,
`pwsh ./eng/conformance.ps1`); the oracle scripts currently target Windows x64. Build and test
work on Windows, Linux and macOS.

## Repository layout

```text
src/TypeScriptCS.Core/       Compiler core: Text, Syntax, Semantic, Emit, Project, Compilation
src/TypeScriptCS.Cli/        `tsc-cs` command-line compiler
tests/TypeScriptCS.Tests/    xUnit test suite
tools/                       Conformance runner, differential harness, diagnostic generator
benchmarks/                  Frozen manifests, configs and smoke benchmark inputs
eng/                         Verification, conformance, benchmark and oracle scripts
docs/                        Architecture notes and experiment records
assets/                      Project icon (SVG source and PNG exports)
.github/workflows/           CI and tag-driven release workflows
upstream.lock.json           Pinned upstream and oracle versions
```

## Verification model

- **Pinned oracle** — changes are compared against a fixed `microsoft/typescript-go` commit and
  TypeScript submodule recorded in `upstream.lock.json`.
- **Byte-level output gates** — emitted JavaScript, declarations and source maps must match the
  oracle byte for byte before a benchmark sample or conformance result is accepted.
- **Frozen inputs** — manifests, baselines and expected outputs are immutable; differences caused
  by historical baseline files are retained and reported separately from candidate failures.
- **No copied compiler code** — the implementation is authored in this repository; existing C#
  ports may be studied for ideas but their compiler code is not copied.

## Known limitations

- This is an early preview, not a complete replacement for `tsc`: watch mode, incremental/build
  mode, language-service/LSP features and full compiler-API compatibility are not implemented.
- Conformance coverage is still expanding. Curated and held-out subsets are candidate-clean
  against the pinned oracle, but they are not the full official 12,444-case corpus; complex
  type-level edge cases remain.
- Emit is tested on frozen real projects, but broad ecosystem compatibility is not yet proven.
- On the synthetic benchmark snapshot, `medium` and `declarations` are still slower than the Go
  oracle; only `version` and `huge-file` are faster.
- The compiler tracks its pinned upstream snapshot, not the latest TypeScript nightly features.
- NuGet packages are preview releases distributed as GitHub Release assets; their public API is
  not yet stable.

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) for build/test requirements, verification rules and pull
request expectations, and [SECURITY.md](SECURITY.md) for private vulnerability reporting. Please do
not open public issues containing security-sensitive details.

## License

Apache License 2.0 — see [LICENSE](LICENSE). Third-party notices, including the pinned standard
library declarations and icon font attribution, are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
TypeScriptCS is an independent project and is not affiliated with, sponsored by, or endorsed by
Microsoft. TypeScript and Microsoft are trademarks of Microsoft Corporation.
