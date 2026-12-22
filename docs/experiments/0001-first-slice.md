# Experiment 0001: first executable slice

Date: 2026-12-22 (Asia/Shanghai)

## Question

Can the repository establish a real, independent compiler path and a trustworthy
differential measurement loop before doing broad implementation or performance work?

## Implementation under test

- Candidate: `TypeScriptCS 0.1.0-dev`, .NET SDK/runtime 11.0.101/11.0.1, Release Native AOT,
  `win-x64`.
- Oracle: `microsoft/typescript-go` commit
  `89d5d5b2849a0db0957065889ca58536fa6d2e4a`, Go 1.26.3, `win-x64`, built with
  `-trimpath -ldflags="-s -w"`; reported version `7.1.0-dev`.
- Machine: AMD Ryzen 7 5800X, 8 cores/16 logical processors, Windows 10.0.26200 x64.
- Protocol: 3 warmup pairs, 5 measured pairs, alternating order, fresh process per run,
  workstation GC environment, byte-identical output gate before timing acceptance.

The Go 1.26.2 compiler produced an internal compiler error while building the pinned upstream
and Go 1.26.3 built it successfully. The successful toolchain and binary hash are recorded in
`upstream.lock.json`.

## Results

All four workloads passed the output gate. Median wall time, lower is better:

| Workload | Go median | C# median | C# / Go | Go peak WS | C# peak WS |
| --- | ---: | ---: | ---: | ---: | ---: |
| `version` | 21.13 ms | 20.13 ms | 0.953 | 10.8 MiB | 7.9 MiB |
| `medium` | 86.30 ms | 84.21 ms | 0.976 | 56.7 MiB | 20.8 MiB |
| `declarations` | 65.79 ms | 64.22 ms | 0.976 | 50.7 MiB | 19.9 MiB |
| `huge-file` | 448.91 ms | 161.86 ms | 0.361 | 175.2 MiB | 72.6 MiB |

The Native AOT candidate is 7.16 MiB (SHA-256
`F2BF494C8D1C33C2AD2FCFEDB68E6605FBD623ABC4619A96A67AE508CCFFD7DF`); the stripped Go
oracle is 28.10 MiB (SHA-256
`28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5`). The JSON report also
records every metric's mean/min/max and per-workload output fingerprints. Individual run
bounds show the noise clearly: `medium` Go ranged from 82.57 to 105.60 ms and C# from 79.62
to 135.68 ms. The sub-100 ms runs are visibly sensitive to machine activity, so a larger
sample/control run is required before treating small `medium` and `declarations` gaps as
stable.

The raw machine-readable report is reproduced locally under
`artifacts/benchmarks/20261222-kickoff-final/summary.json` (ignored generated data). The
output fingerprints and metric spreads are retained in that report.

## What this establishes

- A source scan, parse, bind/type-check, emit, config, and CLI path exists and runs as a
  Native AOT executable.
- The harness detects output drift before accepting timings and records wall time,
  process CPU time, and peak working set.
- The initial architecture is fast enough to iterate on without an obvious startup or
  allocation catastrophe on the synthetic corpus.

## What this does not establish

This is not a fair full-compiler speed comparison and must not be quoted as “C# beats Go.”
The C# slice does not yet embed or load the TypeScript standard libraries, implement the
complete grammar or module resolver, or run the full binder/checker. The Go oracle does. The
smaller C# times mainly reflect the smaller amount of work performed. The numbers become
meaningful only as the candidate passes the same conformance and project coverage.

The workload is synthetic, the sample count is small, and no independent reviewer has yet
replayed this report. Subsequent rounds must preserve this result and compare against it
only at equal coverage. After this run, the repository also added the complete 108-file
bundled standard-library resource set and a generated 2,130-entry upstream diagnostic
catalog; they are infrastructure for closing coverage, are not yet consumed by the checker,
and the measured candidate binary in this table already contains the embedded library
resources.

## Next experiment

Replace the bootstrap compiler nodes with the first upstream-derived syntax/diagnostic
tables, add the pinned standard-library declarations, and measure the cost of closing the
coverage gap before beginning micro-optimization.
