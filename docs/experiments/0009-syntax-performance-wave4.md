# Experiment 0009: compact scanner/parser wave

Date: 2026-12-23

## Hypothesis

After conformance coverage became meaningful, the scanner/parser hot path still paid for
keyword hash setup, repeated lookahead, large list allocations, and per-node decorative
collections. Optimizing those ownership paths should reduce allocations and real-process
time without changing a single emitted byte.

## Changes

- direct byte-array scanning, ASCII classification table, tighter trivia/identifier/number/
  string/template loops, and a compact verified keyword table;
- one-token parser lookahead reuse, reduced duplicate peeks, early common-token dispatch,
  and small inline syntax-list storage;
- rare decorator collections moved out of every node and boolean flags packed into one byte.

All four synthetic workloads retained byte-identical outputs on both Native AOT and CoreCLR.

## Results

Fresh-process harness, three warmup and five measured pairs; Go-vs-Go noise was 4.5–15.5%
p95 depending on run, so small deltas are directional.

| Runtime/workload | Before median | After median | Change |
| --- | ---: | ---: | ---: |
| AOT `version` | 17.86 ms | 17.94 ms | +0.4% |
| AOT `medium` | 93.03 ms | 90.73 ms | -2.5% |
| AOT `declarations` | 75.40 ms | 69.28 ms | -8.1% |
| AOT `huge-file` | 249.16 ms | 227.41 ms | -8.7% |
| CoreCLR `medium` | 251.33 ms | 242.58 ms | -3.5% |
| CoreCLR `declarations` | 226.50 ms | 217.94 ms | -3.8% |
| CoreCLR `huge-file` | 654.80 ms | 603.02 ms | -7.9% |

Go controls remained broadly stable (`huge-file` 415.10 → 412.38 ms AOT, 405.49 → 406.30 ms
CoreCLR). A deterministic in-process syntax probe measured parse allocation 25,167,952 →
21,366,904 bytes per run (-15.1%), scanner-only median 7.387 → 3.687 ms (-50.1%), and full
parse median 56.094 → 37.949 ms with substantial GC/scheduler variance.

The sampled profile shifted from scanner keyword hashing and byte access toward type
relations/emitter checks. Two experiments were measured and reverted: an 85-case keyword
switch regressed scanner-only time, and hoisting punctuation to `NextToken` also regressed.

## Limits

These are still synthetic workloads and the candidate coverage is not yet equal to the
complete Go compiler. Numbers are regression evidence for this implementation revision, not
a general C# vs Go claim. Raw reports remain under
`artifacts/benchmarks/wave4-syntax-final-*` and traces under `artifacts/profiles/wave4-syntax-*`.
