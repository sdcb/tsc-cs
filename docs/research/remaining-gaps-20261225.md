# Remaining correctness and performance gaps (2026-12-25)

Snapshot: compiler `e19b8cf` (`e19b8cfbf8c7d8ebedf2d6465ba39523273c17bf`).
The `v0.3.0` release packages this compiler behavior and moves release archives,
executables and the .NET tool command to `tscs` (package IDs are unchanged).
This note is the current-gap handoff after the 11-hour wave; it does not relax or
replace any frozen gate. Full evidence and measurements are in
[Experiment 0017](../history/experiments/0017-tscs-overnight-correctness-verification-and-performance.md).

## Frozen verification baseline

- xUnit: **2,096 passed / 0 failed / 0 skipped**; fresh detached worktree also
  restored, built, and passed all 2,096 tests.
- Curated gate: **179 passed / 27 retained oracle-baseline discrepancies / 3 skipped**;
  0 candidate regressions, 0 new skips, 0 missing, 0 integrity failures.
- Pre-registered held-out v1-v8: **635 configurations, 522 executed, 484 passed,
  38 retained oracle-baseline discrepancies, 113 visible skips, 0 candidate
  mismatches**.
- Real projects: **16/16 check PASS**; **1,242 emitted files byte-identical** across
  15 applicable projects (type-fest emit is declaration-only/N/A).
- Robustness full corpus: **432/432 cases across 16 seeds**, 864/864 normal exits,
  0 timeouts, 0 abnormal exits.

## Exploratory held-out re-sample (unfrozen)

After the frozen gates were clean, one exploratory manifest was generated with
`tools/Conformance/heldout-v8.ps1` using seed `tscs-exploratory-20261225-0743` and
written only to ignored `artifacts/conformance/exploratory-heldout-v9.json`. It has
78 source cases / 105 configurations (one source overlaps frozen v8) and was not
frozen or counted as a gate.

Result on `e19b8cf`: **66 passed / 25 failed / 14 skipped** (91 executed, 72.5%);
all 25 failed configurations have candidate diagnostic mismatches, and 13 also
have candidate exit-code mismatches. The `ad74a89` baseline produced identical
per-case statuses, so these are pre-existing gaps rather than regressions from the
wave. Raw report: `artifacts/conformance/exploratory-v9-run/`.

| Triage cluster | Direction / primary code | Configurations | Example case |
| --- | --- | ---: | --- |
| missing oracle diagnostics | missing TS1262 | 2 | `esm-modules/toplevelawaiterrors8-0399f6b2(module=es2022)` |
| extra candidate diagnostics | unexpected TS2304 | 2 | `conditional/inlineconditionalhassimilarassignability-06f8b3ce` |
| mixed diagnostics | missing TS2322 | 2 | `jsx/jsxchildrengenericcontextualtypes-01ee256e` |
| mixed diagnostics | missing TS1031 | 1 | `parser/parsermemberfunctiondeclaration4-017331f0` |
| missing oracle diagnostics | missing TS1206 | 1 | `decorators/decoratoronclassconstructor1-04128bb2(target=es2015)` |
| mixed diagnostics | missing TS1541 | 1 | `nodenext/typeonlyesmimportfromcjs-030a473a(module=node18)` |
| missing oracle diagnostics | missing TS18048 | 1 | `mapped/specialintersectionsinmappedtypes-05def7f7` |
| missing oracle diagnostics | missing TS2300 | 1 | `generics/typeswithduplicatetypeparameters-0059a867` |
| missing oracle diagnostics | missing TS2301 | 1 | `classes/constructorparametershadowsouterscopes-004f7d2b` |
| missing oracle diagnostics | missing TS2322 | 1 | `control-flow/typeguardofformtypeofisorderindependent-03bdf428` |
| missing oracle diagnostics | missing TS2339 | 1 | `control-flow/typeguardswithinstanceof-038d9421` |
| mixed diagnostics | missing TS2339 | 1 | `control-flow/controlflowaliasing-049854d3` |
| missing oracle diagnostics | missing TS2345 | 1 | `classes/mixinwithbasedependingonselfnocrash1-025047e3` |
| missing oracle diagnostics | missing TS2354 | 1 | `esm-modules/ctsfileinesnexthelpers-01d39d55` |
| missing oracle diagnostics | missing TS2514 | 1 | `types/indexerwithtuple-020f7006` |
| missing oracle diagnostics | missing TS2611 | 1 | `classes/accessorsoverrideproperty6-02b64b68` |
| missing oracle diagnostics | missing TS2855 | 1 | `classes/protectedclasspropertyaccessiblewithinsubclass3-00a2a14c(target=es2015)` |
| missing oracle diagnostics | missing TS4023 | 1 | `declarations/declarationemitcomputedpropertynamesymbol1-07a20dc6` |
| extra candidate diagnostics | unexpected TS7005 | 1 | `control-flow/narrowingpastlastassignment-011dfd0f` |
| mixed diagnostics | missing TS7005 | 1 | `jsx/tsxreactemit5-06e8a71e` |
| extra candidate diagnostics | unexpected TS7006 | 1 | `types/partiallynamedtuples3-02cfa7c0` |
| missing oracle diagnostics | missing TS7010 | 1 | `parser/parserfunctiondeclaration1d-01650985` |

Suggested first step for the next correctness wave: pre-register a new frozen
manifest before re-running these selections, then fix by cluster rather than by
case. High-value clusters include top-level-await grammar/recovery (TS1262),
class constructor parameter shadowing/mixin/accessor diagnostics, parser member
recovery, conditional/control-flow missing or extra diagnostics, and declaration
portability (TS4023).

## Object-literal differential probe gaps

An independent probe outside the frozen gates found three pre-existing issues,
all reproduced on `ad74a89` as well as `e19b8cf`:

1. **Duplicate property names (`TS1117`) are not implemented.**
   - Repro: `const v: { a?: number } = { a: 1, a: 2 };`
   - Oracle: exit 2 with TS1117; candidate: exit 0.
   - If the duplicate is also excess, candidate emits TS2353 at the later duplicate
     span and omits TS1117, while oracle emits TS2353 at the first span plus TS1117.
2. **Spread overwrite `TS2783` is suppressed on one top-level const path.**
   - Repro: `declare const input: { a: number; b: number }; const v: { a?: number; b?: number } = { a: 1, ...input };`
   - Oracle: exit 2 with TS2783; candidate: exit 0.
   - Cause: the top-level const object path calls `CheckObjectLiteralWithContext(...,
     reportMemberErrors: false)`; when whole-object assignability succeeds, the
     suppressed overwrite diagnostic is lost. Refine this flag rather than removing
     whole-object mismatch reporting.
3. **Computed-key declaration emit differs from oracle.**
   - For ambient computed string/number/symbol keys, candidate elides non-exported
     ambient key declarations and collapses a numeric computed key that the oracle
     prints twice; JavaScript emit is byte-identical.

Local repros: `artifacts/object-literal-probes-e19b8cf-2/` and
`artifacts/object-literal-mini2/`.

## Performance position and next experiments

Final `e19b8cf` Native AOT versus pinned Go oracle (7 warmups + 9 samples):

| Workload | C# / Go wall | C# / Go median wall | RSS C# / Go |
| --- | ---: | --- | --- |
| `version` | **0.952x** | 19.24 / 20.20 ms | **7.9 / 10.8 MiB** |
| `medium` | **1.203x** | 94.36 / 78.41 ms | **34.8 / 56.6 MiB** |
| `declarations` | **1.156x** | 72.08 / 62.37 ms | **33.7 / 50.6 MiB** |
| `huge-file` | **0.634x** | 263.83 / 416.06 ms | **91.9 / 176.6 MiB** |

The retained `e19b8cf` change removed eager object-literal context collections and
added property indexing, producing a repeatable 3.8-5.9% `huge-file` improvement
against the preceding `da5afa7` binary. The final AOT binary is 14,664,704 bytes
(13.99 MiB, SHA-256 `E4E19CDA...8F8A9A6`) versus Go 29,468,672 bytes (28.10 MiB).

Four-tool interleaved benchmark (3 warmups + 7 samples, quiet-gated, 252 measured
samples):

- tscs beats Go on `version` and `huge-file`, is about 1.15-1.20x slower on `medium`
  and `declarations`, and uses less RSS than Go on all four workloads.
- tscs is faster than `tsgo --singleThreaded` on `medium` and `declarations`, close
  to `tsrs --singleThreaded` on `medium`, but Rust `default`/`fast` modes remain
  about 1.6-1.7x faster on the check-heavy workloads.
- `--fast` and `--singleThreaded` are unsupported by tscs and are explicitly
  recorded as N/A in the benchmark bundle.

Profile evidence and experiment outcomes:

- CoreCLR profile at `da5afa7` attributed ~42% of `medium` and ~53% of
  `declarations` main-thread time to `Checker.Check`, with relation checks and
  active-pair/type-key churn dominating.
- A pooled open-addressed `ActivePairSet` (including a revised separated-reference
  array version) passed tests/gates but only moved AOT `huge-file` by ~1.6%, so it
  was rejected. A duplicate-relation removal in `Checker.cs` was also inside paired
  noise and rejected.
- Next safe targets, in order: (1) immutable passed-relation reuse and remaining
  `InstantiationComparisonKey` allocation/key churn, validated on Native AOT A/B;
  (2) shared read-only type-store work and a bounded parallel-checker prototype;
  (3) after evidence, a 1.5-2 hour isolated arena/index-handle spike; (4) establish
  AOT-native sampling (ETW/platform profiler) because CoreCLR attribution can
  overstate AOT impact.

## Product boundaries

- The full 12,444-case official corpus is not exhausted; frozen and exploratory
  samples still have visible skips for removed options, embedded/custom fixtures,
  unsupported directives, and unsafe paths.
- Watch mode, incremental/build mode, LSP/language-service APIs, and full
  compiler-API compatibility remain outside this wave.
- No `--fast` or `--singleThreaded` CLI modes exist yet.
