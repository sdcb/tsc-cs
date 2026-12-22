# Experiment 0003: emission buffer pre-sizing

Date: 2026-12-22

## Evidence that triggered the change

`dotnet-trace` 11.0.756701 sampled the CoreCLR candidate while compiling the 16,384-line
`huge-file` fixture. The first trace (`cpu-sampling` was unavailable on Windows; the
`dotnet-sampled-thread-time,gc-verbose` profiles were used) put
`StringBuilder.ExpandByABlock` at 11.39% exclusive / 14.41% inclusive and repeated array
allocation near the top of the profile. The emitter's 1 KiB default buffer repeatedly grew
and copied a multi-megabyte output.

## Change

`CodeWriter.EnsureCapacity` is now called at the start of JavaScript and declaration
emission with the source byte length as the initial capacity. This is deliberately based
on input length rather than any fixture-specific output size.

## Same-profile before/after

Both traces used only `dotnet-sampled-thread-time` on the same generated fixture:

- before pre-sizing, `AllocateUninitializedArray` was 13.0% exclusive and
  `List<T>.AddWithResize` 5.52%;
- after pre-sizing, neither appeared in the top 25; `StringBuilder.ExpandByABlock` also
  disappeared, and the first emitter frame was declaration name/type printing rather than
  buffer growth.

CoreCLR workstation paired medians against the same Go oracle, 2 warmups / 5 samples:

| Workload | Before | After | Change |
| --- | ---: | ---: | ---: |
| `medium` | 181.40 ms | 169.03 ms | -6.8% |
| `huge-file` | 381.18 ms | 355.17 ms | -6.8% |

The after run's Go-vs-Go noise control was 10.5% p95 on `medium` and 4.6% on `version`;
therefore the timings are directionally consistent with the profile but are not a
high-confidence final effect estimate. The observed peak working set on `huge-file` moved
from 86.4 to 95.9 MiB and must be monitored; the pre-sized output buffer trades a bounded
upfront allocation for avoiding repeated growth/copying.

## Follow-up from the new profile

The next hot spots shifted upstream to identifier/literal UTF-8 decoding, scanner byte
dispatch, checker object-literal allocation/relations, and declaration printing. Avoid
premature micro-tuning until the syntax and module waves settle; then rerun the same
profile and optimize complete data-flow ownership paths.
