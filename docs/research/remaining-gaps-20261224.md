# Remaining coverage and performance gaps after wave 0016

Snapshot: compiler `2829e0c` (2026-12-24). This note preserves reproducible
remaining gaps after the final acceptance run; it does not change or relax any
frozen gate.

## Floating-UI: 65 extra check diagnostics

The frozen r4 project tree passes emit parity (97/97 byte-identical artifacts)
but the pinned oracle exits 0 while the candidate reports 65 extra check
diagnostics. Breakdown by TS code:

| Code | Count | Main cluster |
| --- | ---: | --- |
| TS7006 | 20 | callback/parameter contextual types lost through recursive `Prettify`, tuple/union inference, and React hook return types |
| TS2345 | 9 | union iterable/array inference, `CSSStylesProperty | undefined`, callback signature relation |
| TS2322 | 8 | conditional/placement narrowing, React forward-ref and return annotations |
| TS2339 | 8 | narrowing to `never` or missing `platform` on a partially resolved `Prettify<Pick<...>>` |
| TS18048/TS18047 | 4 | optional/possibly-undefined control-flow edges in `autoPlacement` and `FloatingPortal` |
| TS2741/TS2740 | 5 | React component/middleware object contextual relations |
| TS2352 | 2 | computed-key object cast to `Coords` |
| TS2353 | 2 | missing `x` property after `FloatingContext` interface-heritage failure |
| TS2454 | 2 | loop definite-assignment in `safePolygon` |
| TS2554 | 2 | `Array.from` overload selection and one zero-argument generic callback |
| TS2873 | 2 | expression truthiness under unresolved generic/optional state |
| TS2430 | 1 | `HandleCloseContext extends FloatingContext` heritage resolution |

### Highest-value isolated findings

1. **`new Set([...])` / `new Map([[...]])` widening fixed in `2829e0c`.**
   The temporary `unknown` constructor parameter context must widen mutable
   literal elements. This removed `offset.ts(55,41)` and
   `shift.ts(183,44)` and reduced extra diagnostics from 67 to 65.
2. **`Array.from` over a union of iterable types.**
   `getClientRects.ts` passes `DOMRectList | ClientRectObject[]`.
   `DOMRect` is narrower than its structural supertype `ClientRectObject`
   (which also lacks `toJSON`). Union-to-union inference currently pairs
   `Iterable<T> | ArrayLike<T>` with source members one-to-one and binds
   `T = DOMRect`, losing the wider candidate. A branch-candidate experiment
   reduced floating-ui extras to 62 by also fixing two `inline.ts` errors and
   one `platform.ts` error, but introduced five React diagnostics, so it was
   fully reverted. A faithful port of pinned `inferToMultipleTypes` plus
   candidate merging is required rather than a local overload patch.
3. **Recursive `Prettify` / conditional mapped contextual types.**
   `type Prettify<T> = { [K in keyof T]: T[K] } & {}` is used recursively
   around `FloatingContext`, `MiddlewareState`, and React hook return types.
   Candidate loses contextual callback parameter information (20 TS7006) and
   collapses some intersections into `never` or partial `Pick` objects.
   Fixing mapped/intersection contextual propagation and deferral identities
   should remove the largest single group at once.
4. **Interface heritage over `Omit<...> & {...}`.**
   `HandleCloseContext extends FloatingContext` fails TS2430 and cascades into
   two TS2353 errors because heritage member resolution does not fully
   materialize the `Omit<Prettify<...>> & {...}` intersection before checking
   extension compatibility.

## Held-out/official coverage boundaries

- Held-out v1-v6 currently have **336/336 executed configurations
  candidate-clean** against the pinned oracle, with 311 overall passes,
  25 retained oracle-vs-official baseline failures, and 89 explicit skips.
- Curated has 179 passes, 27 retained oracle-vs-official baseline failures,
  and 3 explicit skips across 209 configurations, with zero candidate
  regressions.
- The 12,444-case pinned inventory has not been exhaustively executed. Next
  coverage steps should freeze a new stratified v7 manifest before running it,
  then continue with cluster-focused sweeps around mapped/conditional
  inference, parser recovery, decorators, and React/JSX contextual typing.

## Performance next steps

- Native AOT current ratio is about **1.13x medium / 1.10x declarations**
  against Go, with lower RSS and a 13.21 MiB binary versus Go 28.10 MiB.
  CoreCLR remains 3.6x-4.8x slower on the compile workloads; AOT is the
  performance distribution path.
- CoreCLR profiles point to relation-set copying/allocation
  (`TypeRelations.IsAssignableTo`, `HashSet<ComparisonPair>.Add`),
  parser collections and `ParseTypeMembersAfterOpenBrace`, and emit string/span
  writing. The low-risk micro-probes tested in wave 0016 did not survive paired
  A/B noise and were intentionally not merged.
- Stock `dotnet-trace collect --profile dotnet-sampled-thread-time -- <AOT exe>`
  timed out waiting for the Native AOT process to connect to the diagnostics
  port; direct AOT sampling therefore needs a platform profiler or explicit
  Native AOT diagnostics support rather than the existing CoreCLR workflow.
- High-leverage next experiments require isolated measurement: reduce
  `ComparisonPair` relation-set key size/copy cost, reuse parser list buffers
  without over-allocation, and profile Native AOT symbols directly so changes
  target AOT rather than CoreCLR-only frames.
