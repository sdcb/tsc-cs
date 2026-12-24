# Experiment 0011: Text and StringUtil hot-path fast paths

Date: 2026-12-23 (Asia/Shanghai)

## Question

On a representative large-file workload, which costs in `TypeScriptCS.Core.Text` and
`TypeScriptCS.Core.StringUtil` can be reduced without changing a single emitted byte, and how
much do those changes move a Native AOT fresh-process run against the pinned Go oracle?

## Inputs and environment

- Shared checkout source commit: `978bcd003b2d2f57d53ed4dfdef5fe17d7762f81` (`978bcd0`).
- Clean verification tree: `C:\Users\sdfly\scratch\tsc-cs-0011-head`, extracted with
  `git archive 978bcd0` and used only as a build/test fixture. Because other agents were editing
  unrelated `Emit`, `Semantic`, and `Syntax` files in the shared checkout, the comparison ran
  against the clean archive with only the scoped `Text`/`StringUtil` and new test files applied.
- Candidate before: clean HEAD Native AOT, `10,299,904` bytes, SHA-256
  `F4EDF23C28D1B85B689852AB863CCA3F2DD1F195EA61B460C6A27B59F325DCEE`.
- Candidate after: Native AOT, `10,309,632` bytes, SHA-256
  `12CE934C3A3B5CDA28ED13E042EC9DD142A441C6F7986B3D75B9811DE2DD153D`.
- Oracle: pinned `tsgo` `89d5d5b2849a0db0957065889ca58536fa6d2e4a` (`7.1.0-dev`), 29,468,672
  bytes, SHA-256 `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5`.
- Toolchain/machine: .NET SDK 11.0.101, .NET runtime 11.0.1, `win-x64`, AMD Ryzen 7 5800X
  (8 cores/16 logical processors), Windows 11 10.0.26200 x64, 128 GiB RAM.
- Harness protocol: `eng/benchmark.ps1` equivalent, 3 warmup pairs and 5 measured pairs,
  alternating process order, fresh process per observation, exact stdout/stderr/exit-code and
  emitted-file SHA-256 gate on every pair before timings are accepted. Default workstation GC.
  The harness always runs Go-vs-Go `version` and `medium` noise controls first.
- Serialization: we launched no benchmark or probe concurrently and checked
  `Win32_Process` for `tsgo`, `tsc-cs`, `tscs-harness`, and `dotnet-trace` immediately before each run.
  Other agents launched short `tsgo`/`tsc-cs` work between our checks during this session; the
  37–48% `medium` p95 noise controls below show that their contention still reached the timings.

Raw local artifacts (ignored, outside the shared checkout):

- `C:\Users\sdfly\scratch\tsc-cs-0011-head\artifacts\benchmarks\0011-before-aot\summary.json`
- `C:\Users\sdfly\scratch\tsc-cs-0011-head\artifacts\benchmarks\0011-after-aot\summary.json`
- `C:\Users\sdfly\scratch\tsc-cs-0011-head\artifacts\benchmarks\0011-after-gate-version-medium\summary.json`
- `C:\Users\sdfly\scratch\tsc-cs-0011-head\artifacts\profiles\0011-before-huge-file.nettrace`
  (and `.speedscope.json`)
- `C:\Users\sdfly\scratch\tsc-cs-0011-head\artifacts\profiles\0011-after-huge-file.nettrace`
  (and `.speedscope.json`)
- `C:\Users\sdfly\scratch\tsc-cs-0011-head\artifacts\probes\0011-before.txt` and `0011-after.txt`

## Profile evidence

`dotnet-trace 11.0.35805.0` collected `dotnet-sampled-thread-time` at the default ~1 ms
sampling interval from a CoreCLR workstation build on the same generated 16,384-line
`huge-file` fixture (`1,616,180` byte `src/index.ts`, one `'日本語😀'` literal per line).
The one-shot trace includes startup/tiering, so sub-millisecond codec costs are easy to miss;
the in-process probe below resolves them.

The before trace lasted 1,050.4 ms of sampled intervals. Whole-process exclusive leaders were
`RuntimeHelpers.<GetHashCode>g__GetHashCodeWorker` (21.37%), `CastHelpers.IsInstanceOfClass`
(12.03%), and `Scanner.ScanToken` (6.71% inclusive / 3.84% exclusive). Within the allowed
scope, the significant frames were:

| Sampled frame | Before inclusive | Before exclusive | After inclusive | After exclusive |
| --- | ---: | ---: | ---: | ---: |
| `SourceText.GetLinePosition` | 16.77 ms (1.60%) | 0.00 ms | 4.47 ms (0.45%) | 0.00 ms |
| `SourceText.Utf8OffsetToUtf16Offset` | 12.74 ms (1.21%) | 4.94 ms (0.47%) | absent | absent |
| `SourceText.get_PositionMap` | 4.65 ms (0.44%) | 0.00 ms | absent | absent |
| `PositionMap.Compute` | 4.65 ms (0.44%) | 2.62 ms (0.25%) | absent | absent |
| `PositionMap.Utf8ToUtf16` | 3.15 ms (0.30%) | 3.15 ms (0.30%) | absent | absent |
| `SourceText.CountUtf16CodeUnits` | new | new | 2.46 ms (0.25%) | 0.00 ms |
| `JsStringCodec.Quote` | 2.02 ms (0.19%) | 0.00 ms | 2.51 ms (0.26%) | 2.51 ms |
| `JsStringLiteralDecoder.DecodeCore` | 2.00 ms (0.19%) | 2.00 ms (0.19%) | 2.00 ms (0.20%) | 2.00 ms (0.20%) |

The after trace lasted 982.0 ms and had no `Text` or `StringUtil` frame in the top 45
exclusive functions. The one-sample `Quote`/`DecodeCore` values are at the 1 ms quantisation
limit and are not used to estimate those codecs; the probe below is. The trace does establish
that short-line position lookup stopped materializing and binary-searching the 65K-entry
position map, reducing `GetLinePosition` by 12.30 sampled milliseconds in this trace.

## Changes made

- `src/TypeScriptCS.Core/StringUtil/JsStringLiteralDecoder.cs`
  - Validate and copy unescaped valid UTF-8 literal contents directly instead of decoding and
    re-encoding every character through `List<byte>` and repeated `stackalloc`/`EncodeRune`.
  - Reuse owned byte arrays in `CombineSurrogatePairsOwned`, eliminating a second full copy.
  - Fast-path ASCII in `AppendRune` on the escaped path. Escapes, CR/LF handling, malformed
    UTF-8 replacement, WTF-8 surrogate sentinels, and adjacent-pair combination retain the
    existing slow-path behavior.
- `src/TypeScriptCS.Core/StringUtil/JsStringCodec.cs`
  - ASCII fast path in `DecodeRune`.
  - `CombineSurrogatePairsOwned` internal ownership path; public `CombineSurrogatePairs`
    semantics are unchanged.
  - `ToUtf16String` uses `System.Text.Unicode.Utf8.IsValid` plus `Encoding.UTF8.GetString` for
    valid UTF-8 and keeps the WTF-8/invalid fallback.
  - `Quote` computes the exact escaped length, uses `string.Concat` for the no-escape case,
    fills a `stackalloc char[<=256]` directly for short escaped strings (one exact string
    allocation, lowercase `\uXXXX`), and uses `string.Create` for longer escaped strings.
- `src/TypeScriptCS.Core/Text/SourceText.cs`
  - `GetLinePosition` counts UTF-16 code units directly when the queried prefix is at most
    256 bytes, skipping ASCII runs with `IndexOfAnyInRange(0x80, 0xFF)` and matching
    `PositionMap`'s invalid-byte, truncated-rune, and WTF-8 sentinel rules. Longer prefixes
    retain the existing two-binary-search `PositionMap` fallback.
- `tests/TypeScriptCS.Tests/TextPerformanceWaveTests.cs` (new, 5 focused tests)
  - Valid/malformed unescaped literal parity, WTF-8 surrogate and pair parity, exact legacy
    `Quote` escaping, valid/invalid `ToUtf16String`, and per-byte-offset `GetLinePosition`
    parity against `PositionMap` on both short and long synthesized spans.

## In-process codec probe

The probe ran 16,384 operations per batch, 15 measured batches after 5 warmups (11 batches of
10 whole-file map computations for `PositionMap`; 11 batches of 16,384 line lookups for
`GetLinePosition`). Numbers are median nanoseconds per operation across batches; allocation is
mean bytes per operation from `GC.GetAllocatedBytesForCurrentThread`. Final raw pair:

| Operation | Before ns/op | After ns/op | Change | Before B/op | After B/op | Change |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `DecodeQuoted + Value`, `'日本語😀'` | 229.3 | 115.0 | -49.8% | 288.0 | 72.0 | -75.0% |
| `DecodeQuoted + Value`, `'plain-ascii-value'` | 627.6 | 72.9 | -88.4% | 344.0 | 104.0 | -69.8% |
| `DecodeQuoted + Value`, escaped Unicode literal | 420.2 | 293.5 | -30.2% | 296.0 | 160.0 | -45.9% |
| `ToUtf16String`, `日本語😀` bytes | 59.9 | 35.6 | -40.6% | 136.0 | 32.0 | -76.5% |
| `Quote`, `日本語😀` | 276.2 | 106.7 | -61.4% | 400.0 | 56.0 | -86.0% |
| `Quote`, `plain-ascii-value` | 379.0 | 35.1 | -90.7% | 176.0 | 64.0 | -63.6% |
| `Quote`, control/quote/backslash payload | 396.3 | 257.5 | -35.0% | 296.0 | 72.0 | -75.7% |
| `PositionMap.Compute`, 1.6 MB fixture | 983,010 | 994,300 | +1.1% (noise) | 1,573,386 | 1,573,280 | unchanged |
| `GetLinePosition`, line start | 130.8 | 47.6 | -63.6% | 0 | 0 | unchanged |
| `GetLinePosition`, literal column (~75-byte prefix) | 120.7 | 63.1 | -47.7% | 0 | 0 | unchanged |

For one 16,384-literal file, the Unicode decode/string conversion and `Quote` changes alone
remove about 9.2 MB of managed allocations (`216 + 344` bytes per literal), and the trace
branch avoids materializing the remaining ~1.57 MB position map when all queried prefixes are
short. Peak working set did not move materially because the compiler's other live allocations
and GC high-water mark dominate.

## Fresh-process Native AOT harness

Candidate vs pinned Go oracle, 3 warmup pairs / 5 measured pairs (lower is better):

| Workload | Before Go median | Before C# median | Before C#/Go | After Go median | After C# median | After C#/Go | Output gate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| `declarations` | 69.21 ms | 90.96 ms | 1.314 | 66.18 ms | 90.15 ms | 1.362 | PASS, fingerprint `83442F…11B6` unchanged |
| `huge-file` | 449.88 ms | 326.66 ms | 0.726 | 426.84 ms | 320.20 ms | 0.750 | PASS, fingerprint `0459B3…4E1B` unchanged |

Raw median details:

- `huge-file` C# wall: 326.6615 ms (range 315.5519–344.4891) -> 320.1981 ms (range
  309.3928–324.8929), -6.46 ms / -1.98%. C# CPU: 328.125 -> 296.875 ms (-9.52%). Go CPU:
  609.375 -> 484.375 ms (-20.51%).
- `huge-file` C# peak working set: 79.2 -> 79.3 MiB; Go: 180.5 -> 163.5 MiB.
- `declarations` C# wall: 90.9583 -> 90.1480 ms (-0.89%); C# peak working set: 32.1 -> 32.0 MiB.
- Go-vs-Go noise controls: before `version` p95 6.5% / `medium` p95 37.4% (median 11.7%, max
  34.14 ms); after `version` p95 4.8% / `medium` p95 47.8% (median 10.4%, max 402.88 ms).

The single-sample post-change gate run for `version` and `medium` (0 warmups, 1 pair) also
passed byte-identical output checks for all emitted files and matched the oracle's normalized
stdout/stderr. Its timings (including a 128.90 ms C# `medium` observation) are not used as a
performance result: one pair on a contended machine has no statistical authority. The paired
`declarations`/`huge-file` run above is the timing evidence.

## Verification

- Clean-tree `dotnet test TypeScriptCS.slnx -c Release --nologo` on the `978bcd0` archive plus
  the scoped changes passed **387/387**, 0 failed, 0 skipped (382 existing + 5 new tests).
- Harness byte-identical output gate passed on all four workloads: `version`, `medium`,
  `declarations`, and `huge-file`. No baseline or oracle checkout was edited.
- `git diff --check` is clean for the three modified source files; the new test file parses and
  passed under `dotnet test`.
- The shared checkout's unrelated concurrent edits were left untouched. No commit or push was
  made.

## Interpretation and limitations

- On this synthetic large-file case, the candidate remains faster than the pinned Go oracle
  (`0.750` ratio, 320.20 vs 426.84 ms) while passing an exact output gate. `declarations` is
  still slower (`1.362`), and `medium` is slower in its single gate observation; these numbers
  do not prove C# is faster than Go across the compiler surface or the four-workload suite.
- The after run was not conducted in a quiet window: both Go and C# moved between runs and the
  `medium` noise control was poor. The -1.98% wall delta is directional and within run-to-run
  noise. The stronger evidence is the controlled in-process probe (30–91% lower codec time and
  46–86% fewer codec allocations), the 12.3 ms sampled reduction in `GetLinePosition`, and the
  unchanged output fingerprint.
- The CoreCLR trace cannot replace an AOT profile; it uses 1 ms sampling and includes fresh-process
  startup/JIT. The `Quote`/`DecodeCore` trace sample counts are too coarse to estimate <1 ms
  changes. The synthetic fixture is not a large real project and candidate coverage remains
  below the full oracle.
- The probe is a microbenchmark of public codec and line-mapping APIs, not a full compiler
  timing. GC/CPU scheduling still varies between batches, so only the large effects above are
  treated as established.

## Follow-up proposal

The post-change trace leaves `SourceText.LineStarts` as the largest remaining allowed-scope
cost (~2 ms sampled in both runs). A small next patch should replace its byte-by-byte newline
scan with a vectorized search for `\r`, `\n`, and `0xE2`, while preserving CRLF single-line
consumption and U+2028/U+2029 handling; add tests for stray/interrupted `0xE2` and all ECMAScript
line terminators. After that, rerun the harness on an idle machine with more measured pairs and
record a broader profile, since the external costs now dominate: `GetHashCodeWorker`,
`CastHelpers.IsInstanceOfClass`, `SourceMapRanges.GetEnd`, scanner dispatch, and emitter/binder
paths outside this write scope.
