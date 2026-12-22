# Project state

Updated: 2026-12-22

## Phase

Private first-phase compiler research: find the practical .NET performance frontier while
remaining faithful to one pinned Go oracle. No numeric parity/surpass target and no
upstream-tracking commitment.

## Frozen inputs

- `typescript-go`: `89d5d5b2849a0db0957065889ca58536fa6d2e4a`
- TypeScript submodule: `5848bc5157b22ff7f4e3369f4645a514a433b15f`
- Go oracle toolchain: 1.26.3 (1.26.2 triggers an upstream compiler ICE on this source)
- .NET SDK/runtime: 11.0.101 / 11.0.1
- Primary target: Windows x64, Ryzen 7 5800X

## Working end to end

- UTF-8 source text and byte spans
- scanner, first parser/typed syntax tree, diagnostics
- initial binder/symbols, structural type resolver/checker
- JavaScript and declaration emit
- JSONC project loading, source globbing, output mapping, `tsc-cs` CLI
- Native AOT publish
- paired differential benchmark harness with byte-level output gate, elapsed/CPU/RSS report
- 12 passing xUnit tests, six smoke output files byte-identical to the pinned oracle, and
  all four synthetic benchmark workloads passing the output gate
- all 108 pinned standard-library declaration files embedded as resources and verified by
  SHA-256; the generated upstream diagnostic catalog contains all 2,130 templates

## Known limitations

The implementation is a bootstrap slice, not a complete TypeScript compiler. It embeds the
pinned lib files but does not yet load and bind them, resolve modules, implement complete
grammar/recovery, full generic and
control-flow checking, transforms, JSX, source maps, declarations for all JS/class forms,
watch/build/incremental, LSP, or API. Confirmed benchmark speedups are therefore not
full-compiler claims.

## Next work queue

1. Generate exact syntax tables from the pinned upstream inputs and wire the generated
   diagnostic catalog into scanner/parser/checker reporting.
2. Add module/package resolution and begin parsing/binding the bundled standard libraries.
3. Build a conformance manifest runner over pinned upstream cases.
4. Complete parser coverage and checker domains as coherent upstream-owned subsystems.
5. Profile only equal-coverage paths; remove object-per-node and LINQ costs in hot loops.
6. Retest AOT vs CoreCLR/Server GC, layout/arena options, PGO, and bounded parallelism.

## Recovery commands

```powershell
dotnet test TypeScriptCS.slnx -c Release
./eng/verify.ps1 -PublishAot
./eng/bootstrap-oracle.ps1
./eng/benchmark.ps1
```

Never accept a speed summary when output differs. Never cite the 2026-12-22 synthetic
ratios as a full TypeScript compiler comparison.
