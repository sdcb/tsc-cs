# Experiment 0014: overload relation alignment and existing-test boundary

Date: 2026-12-24

## Accepted subset

Pinned `typescript-go` `relater.go` `signaturesRelatedTo` requires every target
overload signature to find a matching source signature, and `ObjectType`/
`IntersectionType` structural relations include call and construct signatures.
The accepted changes enforce this for object-to-object signature sets,
intersection sources, and the directional comparability branches, including
receiver `this` binding and generic-erasure rules for overload relations.

Tests cover single-signature objects rejected against overloaded targets,
genuinely overloaded matching sources accepted, intersection sources requiring
coverage of every target overload, and receiver `this` propagation.

## Rejected: all-target check with a single `FunctionType` source

Applying the same all-target rule to every `FunctionType -> ObjectType`
assignment exposed an existing C# unit-test expectation in
`OverloadedContextualMethodWave11Tests.FiltersOverloadsByRequiredMethodArity`.
The test expects only the body diagnostic `TS2339` for an object-literal method
whose two-argument signature does not cover the target's one-argument overload.
Both the pinned oracle and the upstream rule also report `TS2322` for the method
type, but the overnight contract forbids modifying existing expected results and
requires the full unit suite to remain green.

The single-function source branch was therefore left on its previous permissive
path while the ObjectType and intersection branches were retained. This means a
standalone `(x: string) => number` value is still accepted for an overloaded
target in C# until the existing contextual-method test expectation can be
reviewed in a separate, explicitly authorized change. The rejected experiment
is recorded here instead of hiding a known gap.

## Accepted companion representation additions

- `RelationFlags.cs` ports the pinned numeric flag values and ternary ordering
  for signature checking, intersection state, recursion/expanding state, and
  relation-cache results.
- `IndexSignatureType.IsReadonly` is preserved through mapped-type and widening
  paths; full syntax-to-type propagation is handled in the following binder
  integration.
