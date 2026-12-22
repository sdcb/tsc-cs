# Overnight implementation log — 2026-12-22

Goal: run an eight-hour, continuously verified implementation and optimization session,
using multiple subagents and reporting at hourly checkpoints. The goal is to move a real
independent TypeScript compiler toward complete coverage and measurable .NET performance,
never to claim a win from incomplete phase coverage.

## Controls

- Repository: `sdcb/tsc-cs` (private), branch `main`.
- Start: 2026-12-22 22:36 Asia/Shanghai.
- Oracle: pinned typescript-go commit
  `89d5d5b2849a0db0957065889ca58536fa6d2e4a`; Go 1.26.3.
- Candidate: .NET SDK 11.0.101 / runtime 11.0.1, `win-x64` Native AOT.
- Every performance sample requires exact exit-code/stdout/stderr/file-set/SHA-256
  agreement with the oracle.
- Same-executable Go-vs-Go controls estimate machine noise before candidate results.

## Initial checkpoint — 22:36

- Baseline commit and private remote established.
- 12 tests, six byte-identical smoke files, four synthetic benchmark workloads passing the
  output gate, 108 bundled libs, 2,130 generated diagnostics.
- First concurrent agents launched: Kant (syntax), Socrates (semantics/modules/library),
  Singer (conformance harness).
- Reference noise control added and pushed as commit `8e3f7b1`: version p95 8.5%, medium
  p95 16.4% in the initial one-sample probe.

## Hour 1 checkpoint — 23:36 (recorded from 23:36–23:49 evidence)

- Syntax wave 1 committed at `a2859a0`: 351 upstream-ordered kinds, templates, regex,
  classes, enums, namespaces, ambient modules, binding patterns, and recovery. All 108
  bundled libraries parse with zero syntax diagnostics.
- Module/semantic wave committed at `6deb574`: module graph, relative and `.js`→`.ts`
  resolution, imports/re-exports/cycles, on-demand libraries, class/enum linking, exact
  `tsgo 7.1` exit codes, Unicode span fixes. The former 15 s timeout now runs in ~26 ms.
- Emit wave: source-map v3 end-to-end, class/commonjs/namespace emit, declaration output,
  compact function expressions and trailing comments committed through `8dd056b`.
- Text model decision and implementation: line-by-line Go UTF-8 byte spans with VFS BOM/
  UTF-16 decoding and explicit UTF-8↔UTF-16 `PositionMap` at JS-facing boundaries.
- Conformance: initial curated 5/32; verified full run after syntax/semantic wave reached
  7/32 with exit-code mismatches 25→6 and zero candidate timeouts. Targeted reruns made
  ambient-module and class-field emit pass (at least 9 passing configurations).
- Wave 2 added `switch`/`try`/`using`/decorators/JSX parsing (`fceceba`), expanded the
  curated manifest to 83 cases with multi-file materialization and baseline comparison
  (`31a33d9`), and expanded the relation engine to 128 passing tests (`f8f69a7`).
- CI: Windows tests, Linux tests, and Windows Native AOT publish repeatedly green; Git
  CRLF conversion of bundled libs was caught and fixed with `.gitattributes`.
- Quality controls: all commits pushed to private `sdcb/tsc-cs`; every commit reports
  compile/test status; output-gated benchmarks remain the only accepted speed evidence.

## Hour 2 focus — through 00:36

- Run the expanded 83-case conformance manifest on the latest AOT candidate and cluster
  failures by parser/checker/emit root cause.
- Integrate the next semantic checker domains (generic constraints, control-flow,
  conditional/mapped types, excess properties, enum equality) with tests.
- Keep parser/jsx/decorator syntax compile-clean; complete emit for new AST nodes.
