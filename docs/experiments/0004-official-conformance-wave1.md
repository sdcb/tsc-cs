# Experiment 0004: curated official conformance — wave 1

Date: 2026-12-22

## Question

Does the bootstrap compiler improve on real pinned TypeScript compiler/conformance cases,
not only the four synthetic performance workloads?

## Corpus and method

- Official inventory: 12,444 `.ts`/`.tsx` containers in the pinned TypeScript submodule
  (compiler 6,537; conformance 5,907).
- Curated manifest: 36 source cases expanding to 37 configurations.
- Initial runner limits: 32 executed, 5 explicitly skipped; every skip has a reason.
- Each configuration runs both the pinned Go oracle and candidate as fresh processes.
  Diagnostics, exit status, output artifacts, and official baseline sections are checked.
  Expected baselines are never edited.
- Reports and raw work directories stay under ignored `artifacts/conformance/`.

## Results

| Checkpoint | Candidate | Passed / executed | Failures | Skipped | Notes |
| --- | --- | ---: | ---: | ---: | --- |
| Initial runner | pre-wave-1 AOT | 5 / 32 (15.6%) | 27 | 5 | 25 exit-code mismatches; one 15 s timeout |
| Syntax + module/checker + emit integration | `6deb574` AOT | 7 / 32 (21.9%) | 25 | 5 | exit mismatches 25 → 6; timeout eliminated (~26–80 ms cases) |
| Targeted emit rerun | `e0b3b70` AOT | +2 cases | — | — | `emit/ambient-module-declaration` and `emit/class-fields-es2015` now pass; full expanded rerun pending |

At the `6deb574` checkpoint the seven passing configurations were
`parser/numeric-separators-binary`, `parser/additive-expression`,
`parser/keyword-property-names`, `parser/optional-type-members`,
`check/any-assignable-to-void`, `check/any-assignable-to-object`, and
`emit/array-literal-script`. The targeted emit rerun adds ambient-module and class-field
emission, both byte-identical to their official baselines.

After the initial run, the modules/checker wave reduced `candidate-exit-code-matches-oracle`
from 25 failures to 6, eliminated the timeout on `check/optional-function-argument`, and
kept all 108 bundled libraries parseable. The conformance runner itself reports the exact
denominator, skip reasons, option directives, source/baseline hashes, stdout/stderr, and
artifact SHA-256 values in machine-readable JSON.

## Remaining failure clusters at the last full run

- generic constraints/substitution and conditional/mapped/indexed types;
- strict-null/control-flow diagnostics (`if`, `&&`, `||`, `??`);
- excess-property/satisfies and nonprimitive type checks;
- readonly-array assignability and enum equality;
- CommonJS declaration module-marker and value transforms;
- namespaces, full class/function emit, comments, and type/interface dependency closure;
- two pinned-oracle-vs-historical-baseline discrepancies that are retained explicitly.

## Interpretation

The change from 5 to at least 9 curated configurations is useful directional evidence that
the architecture can close upstream cases incrementally. It is not a general conformance
percentage: the executed denominator is 32 selected configurations, and the wave-2 runner
is expanding multi-file and option-variation coverage. Performance claims remain separate:
the benchmark workload must keep its byte-output gate.
