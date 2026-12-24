# Experiment 0013: overnight alignment experiments and rejections

Date: 2026-12-24

## Rejected: global polymorphic-`this` relaxation in `ContainsUnresolved`

The mapped-type guard in `TypeOperations.ResolveMappedCore` originally treated
every `TypeParameterType` as unresolved.  Treating polymorphic `this` as resolved
globally allowed mapped members such as `Set<RegExp>` and `RegExp` to materialize,
and fixed the small destructuring probe.  It was rejected because checking the
frozen zod project then ran for more than 30 seconds and grew beyond 3.3 GB RSS,
with no completion; the compiler's dynamic mapped-type recursion exploded.  The
accepted fix (`a356ffa`) resolves one named mapped property on demand without
changing the global `ContainsUnresolved` contract.

## Rejected: inferring every unannotated block arrow return

Collecting return expressions for all unannotated block arrows exposed correct
body types, but also exposed an unrelated relation/overload gap in fp-ts
`function.ts:782` (`dual` assigned an overloaded generic function type).  The
probe changed from accepted to rejected while another Task diagnostic was
removed, yielding no net project improvement.  The accepted change (`85aaddb`)
limits inference to contextually typed arrows and preserves the existing
contextual-any path used by generic Promise chaining.

These rejections are kept here so later waves do not repeat them without a
targeted relation fix and a complete real-project gate.

## Rejected: bundled-library duplicate type conflict diagnostics

Adding script-level duplicate diagnostics for a local type alias that conflicts
with a bundled library symbol fixed `type Parameters<...>` against the pinned
oracle, but immediately broke two existing tests that intentionally declare
local `Node` and `Omit` aliases (`GenericInferenceWave3Tests` and
`RecursiveGenericAliasSubstitutionWaveTests`).  The change was reverted because
the overnight contract requires the full existing unit suite to stay green and
does not permit rewriting existing expected results.  A future change should
first align the library-selection/global-symbol model and update tests in a
separate reviewed change.
