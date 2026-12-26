# Feature and file audit status — 2026-12-25/26

This matrix is the live coverage record for the full-repository tscs correctness audit wave. It is updated throughout the wave; an `in-progress` entry is not an audit conclusion, and `reviewed-no-finding` applies only to the line range recorded in the row. The frozen oracle, manifests, expected outputs, baselines, release metadata and historical tags are out of the mutable scope and remain unchanged.

## Baseline and reporting rules

- Repository HEAD at wave start: `74cf97bab0ea373632144a3b977448a357a73a4a`; continuation start `4b79324`; final source freeze `a7508c5` (earlier interim anchors `3a149fb` and `bdae2db`).
- Code snapshot: `41ebb2539f4c2ee89b9d0d791023ce3423bee2ad`; release baseline: `c478963758b1fec796bfd3a08564922df2dd20ea` (`v0.3.1`).
- Pinned oracle source: `.reference/typescript-go` (commit checked against `upstream.lock.json` by the harness); executable `artifacts/tools/tsgo.exe`.
- Wave start: 2026-12-25 21:04 Asia/Shanghai; first delivery 2026-12-26 09:00; continuation windows 10:59–14:00 and 14:00–21:00 Asia/Shanghai.
- Allowed statuses: `not-reviewed`, `in-progress`, `reviewed-no-finding`, `reviewed-with-findings`, `verified`, `accepted-gap`. Non-product files use an explicit ownership class in the complete file registry below.
- Findings live in `artifacts/review-audit/ledger.jsonl`; independent evidence lives in `artifacts/review-audit/findings/` and `artifacts/review-audit/repros/`. A source audit is not marked verified until a separate verifier confirms its repro against the oracle.

## 2026-12-26 continuation (14:00–21:00)

- 15:00 checkpoint: `HEAD` is `ca7fa08` (clean and synchronized with `origin/main`; 28 commits after `4b79324`). New since `b8aaf10`: `f00ebd9` residual checker-delta diagnostics, `b305f9c` VSCode candidate provenance label, `5a366c4` flat destructuring-default flow, `ba26fa7` decorator tuple-rest arity, `96cc7ac` serialized relation-cache warmup, `ca7fa08` flow-narrowed non-null property fallback.
- `AUD-0087` residual validation: a 217-directory differential replay (214 valid fixtures + 3 previously documented malformed CD05 probes) moved valid semantic mismatches from **53 to 18**. `CD1229-04` and valid `CD1229-05` are exact; all target `CD1229-01` cases pass; `CD1229-03` still has four object-literal-substitution cases pending the independent candidate-merge prototype; `CD1229-08` retains the documented W3E-14 excess-property case and one tuple flow-display difference. The targeted `CheckerDeltaRegressionTests` class passes 8/8.
- Full Release xUnit at `ca7fa08`: **2,662/2,662 passed**, 0 failed, 0 skipped.
- New independently verified findings: `AUD-0103` / `CDR2-1346-01` (High; circular heritage mixin constraint ignores explicit or inferred `any` arguments) and `AUD-0104` / `DSA-1346-01` (High; non-shorthand destructuring defaults let the source branch overwrite the default flow type). The independent verifiers rebuilt fresh fixture roots and serial oracle/candidate calls; `DSA-1346-01` fix `5a366c4` replays 13/14 fixtures exact with only the documented nested `v12` boundary remaining.
- `AUD-0101` / `GDR-1346-01` High blocker fixed in `ba26fa7`: standard/legacy decorators now use effective tuple-rest parameter count/minimum/rest semantics and position-specific tuple projection. The 32-fixture verifier matrix plus its dedup control shows all GDR-01 cases exact (only the old CFD4-G4 control and four known GDR-02/REL-05 residuals differ); all 94 decorator xUnit tests pass. `GDR-1346-02` remains a REL-05 residual and is not recounted.
- Parallel warmup safety: the direct-cache `b8aaf10` change was independently reproduced as a real data race (cold-process 16-worker runs failed 6/12). `96cc7ac` adopts prototype A and materializes the relation-layer caches under `ParallelPreparationLock` before `Parallel.For`; new deterministic state and parallel/sequential snapshot tests pass 4/4. The full 16-worker/repeat evidence is in `prototype-parallel-warmup-1346.md`.
- `eng/vscode-check.ps1` now derives `toolchain.candidatePublish` from the actual payload instead of hard-coding CoreCLR; a frozen-AOT subset preview produced the corrected label and 5/5 raw exact output. Independent `b8aaf10` gate replay (`verifier-b8aaf10-gates-1346.md`) also confirmed curated 179/27/3 PASS, held-out v1–v9 zero candidate mismatches, VSCode 5/5, real-project `20261223` 4/4, and robustness 432/432 across 16 seeds.
- At 15:00 the ledger has **89 entries**: 5 `confirmed-blocker`, 37 `confirmed-should-fix`, 25 `pending-independent-verification`, 20 `rejected-resolved`, 1 `active`, 1 `accepted-gap`. Six subagents remain active on declarations performance, CD1229-03 prototype, Enums/Robustness and Classes/TypeResolver residual audits, plus independent verification of the new fixes. The frozen `b8aaf10` 3800X A/B still shows a visible declarations regression (~1.22×), and source has advanced since then; a fresh freeze, full gates and detached 3800X A/B remain required before release. `0.4.0` stays held and no release/tag/version change is made.
- 15:45 final candidate (`98d7dfb`, 42 commits after `4b79324`): `64aa316` adopts the independently accepted four-file declarations allocation fix (eligibility loops, zero-directive fast return, interface `this` holder/non-generic active set, filtered path casing enumeration; unverified `GetLongPathName` excluded). `36dfcc5` fixes the PRR-1346-05 main JSON-escaped NUL/noEmit failfast; `31fe666` restricts enum namespace inference to direct entity names, `e55104d` adds `EffectiveNoImplicitAny`, and `fed4697` carries entity-name boundaries into emit. `94e9d1e` fixes TRR-1346-01/02 (`CollectInferTypes` TypeQuery/ImportType and full overload-set preservation with template candidate recheck). Two experiments were rejected by independent verifiers and reverted: CD03 prototype (`66f62ab`) had spread `as const`/constrained-tag fail-open regressions, and simplified static method/getter inference (`610e0a4`) had four flow false positives. A first MBR-01 owner fix (`f3315fb`) was also reverted (`98d7dfb`) after cross-file merge regressions were independently found; MBR-01/02 remain open.
- Final candidate AOT `artifacts/publish/wave1226-candidate-98d7dfb/tscs.exe` (16,412,672 bytes, SHA-256 `738777A7B02D5A32B78758D74E22D266FB23B41CD32A5440830A7990FFA2B25B`, `Version 0.3.1`): full Release xUnit **2,681/2,681 passed**; curated **179/27/3 PASS**, 0 candidate regressions; held-out v1–v9 **574/39/127** (v1–v8 484/38/113, v9 90/1/14), 0 candidate-vs-oracle mismatch; VSCode subset **5/5 raw exact** with corrected `candidatePublish` provenance; real-project `20261223` check **4/4 PASS**; robustness 16 seeds **432/432 cases, 864/864 normal exits**, 0 timeouts/abnormal exits. Independent final-AOT verifiers confirmed conformance/VSCode/projects (`verifier-final-aot-98d7dfb.md`) and xUnit/TRR/emit/perf fixes. The 217-directory checker-delta replay on the final AOT still has 18 valid residual mismatches (the four CD03 object substitution cases reappear after the safety revert; CD1229-04/05 and targets of CD1229-01 remain fixed).
- Latest independent findings added to the ledger: `AUD-0105` ER1346-01..04 (3 High,1 Medium; ER01/04 fixed and verified, ER02/03 reverted/open), `AUD-0106` TRR1346 (both High fixed and verified), `AUD-0107` CR2-1346-01..07 (7 Medium confirmed), `AUD-0108` MBR2-1346-01..03 (1 High,2 Medium confirmed), `AUD-0109` PRS-1346-01..04 (3 Medium,1 Low confirmed), and `AUD-0110` TRR2-1346-01..04 (4 High; independent verifier pending). PRR-05 main fixture is fixed but NUL variants in `extends`/`files`/`include`/`rootDir` and emit still failfast; MBR2/PRS/TRR2/ER02-03 and other confirmed blockers remain open. Ledger currently has **95 entries** (5 confirmed-blocker, 39 confirmed-should-fix, 26 pending-independent-verification, 23 rejected-resolved, 1 active, 1 accepted-gap). Coverage remains partial and no full-repository line-by-line completion is claimed.
- Final-candidate 3800X detached bidirectional A/B: candidate `98d7dfb` AOT `738777A7B02D5A32B78758D74E22D266FB23B41CD32A5440830A7990FFA2B25B` vs baseline `74cf97b` AOT `8B87FEA3C37D6C1CB6E9559F0BDBCEEC8C0FA95A0077E73588677B0229FDDCF4`, harness `AFE0987952A143FF8DC49B8FB8AD938E5AF7E053CC26E20729F4BA0AAD702160`; 7 warmups/15 samples, start CPU 2%, completed 39 s, output fingerprints identical. Forward candidate/baseline ratios: `version 1.010×`, `medium 1.001×`, `declarations 1.194×`, `huge-file 1.049×`; reverse folded to the same direction: `1.037×`, `0.979×`, `1.179×`, `1.079×`. Declarations remains visibly ~18–19% slower and huge-file ~5–8% slower; performance regression remains open and `0.4.0` stays held. No product source changed after this freeze; only a trailing-blank-line cleanup in two test files and documentation were committed afterward.
- 18:00 checkpoint: `HEAD` is `021cb74` (clean and synchronized with `origin/main`; 81 commits after `3a149fb`). Correctness repairs since the 98d7dfb freeze include `0775728` EMR residuals, `c1380aa` constructor tuple-spread expansion (Fermat APPROVE), `9d7174c` PRJ2 R2-01 (Cicero APPROVE), `24aec8f`/`892a2bf` CMP04 option gating, `222f400`/`42d229f`/`791a86f` AFR flow/loop fixes, `9db3a5a` generic typeof null, `bef98ba`/`d9ae302`/`88d1f63` legacy decorator descriptor work (class-expression and lookup fixes retained; namespace control-flow traversal reverted after 12 static-method regressions), `e8ccba2` array `in` narrowing, `0a277c0`/`9184718` MBR2 merged declaration spaces, `eced1d1`/`0b83e21`/`6e6170a`/`3ef4323` PRR project-resolution fixes, `5087590`/`c7060c8`/`9f5765c` NUL config and emit-write handling, `96322e2`/`372edbe` default-type performance/circular guard, and `021cb74` rootDir import chains/import-type spans. Full Release xUnit at `021cb74` is **2,845/2,845 passed**. The ledger has **102 unique entries** (2 confirmed-blocker, 43 confirmed-should-fix, 25 pending-independent-verification, 4 fixed-pending-independent-verification, 26 rejected-resolved, 1 active, 1 accepted-gap). Fixed-pending verifier slots under active review: `AUD-0100` (PRR/NUL), `AUD-0102` (AFR-07 destructuring), `AUD-0108` (MBR2), `AUD-0117` (c1380aa default-type regression); EMR residual prototype, CMP07 partial, CMP04 follow-up and CMP-06/CMP-05 require independent completion before closure. Six subagents are active (Kepler c1380aa root-cause, Galileo EMR residual verification, Gibbs zod/NUL verification, James MBR2 verification, Descartes PRR verification, Rawls CMP07 partial verification). Final AOT freeze, complete gate rerun and detached 3800X bidirectional A/B remain mandatory after source changes; `0.4.0` stays held.
- 18:36 checkpoint: `HEAD` is `62933ff` (clean and synchronized with `origin/main`; 96 commits after `3a149fb`). Additional repairs include `f4b3d92` invalid jump flow (Ramanujan APPROVE: 103 fixtures/618 serial calls, 43 improvements, 0 regressions, full xUnit 2,850/2,850), `4237e78` NUL rootDir emit failfast (Confucius APPROVE for target scope, PRR-05 outDir/map residual remains), `dda39ee`+`ba6a80a` duplicate accessor conflicts (Copernicus APPROVE: 331 regressions closed, 1,020/1,020 exhaustive G/S, 1,104/1,107 exact, 0 new regressions), `2c7c7b2` package exports/tsconfig precedence for PRR-02 (Plato prototype, Kant review pending), `d31b69c` AST import-type collection fixing CMP-05 runtime-dynamic regression (Curie review pending), `207ef3a`/`55d4757` circular heritage any/explicit constructors (original CDR2/CDR1346-01 repros fixed but Anscombe found neighboring residuals with 0 regressions; findings remain open), `ed16ce4` AFR-07 pre-pattern default flow fix (Mill review pending), and parser/Class grammar fixes `dd853db`/`067a808`/`4147816`/`81e32d3`/`62933ff` (Sagan/Chandrasekhar/Ampere reviews pending). Independent rejections retained in the record: James rejected MBR2 `9184718` (178/205 exact, 14 new controls), Galileo rejected EMR residual prototype (25 semantic blocks; unmerged), Sartre rejected CMP-05 until `d31b69c`, and Feynman rejected untagged `791a86f` until `ed16ce4`. Ledger has **102 entries**: 2 confirmed-blocker, 42 confirmed-should-fix, 25 pending-independent-verification, 2 fixed-pending-independent-verification, 29 rejected-resolved, 1 active, 1 accepted-gap. Six verifiers remain active; after they report, update ledger/docs, rerun the full Release xUnit/curated/held-out/robustness/VSCode/real-project gates, freeze Native AOT, and run the mandatory detached 3800X bidirectional A/B. `0.4.0` remains held; coverage is still partial.
- 19:14 interim frozen candidate (superseded by the 20:00 a7508c5 record below): `HEAD == origin/main == bdae2db` (clean; **106 commits** after `3a149fb`). Final Native AOT `artifacts/publish/wave1226-candidate-bdae2db/tscs.exe`, **16,637,440 B**, SHA-256 `E17D52C0DDD57252B04A9CB23381B1175A07709793371073CAFB975E8EF8DBA9`, `Version 0.3.1`. Full Release xUnit **2,898/2,898 passed**; curated **179/27/3 PASS** (gate PASS, 0 candidate regressions, `check/mapped-type-any` PASS); held-out v1–v9 **574 passed / 39 failed / 127 skipped** (v1–v8 484/38/113; v9 90/1/14), **0 candidate-vs-oracle mismatches** (all 39 failures are retained oracle-baseline discrepancies); robustness 16 seeds **432/432 cases and 864/864 normal backend exits** (0 timeouts/abnormal exits); VSCode subset **5/5 raw exact**; real-project `20261223` check **4/4 PASS** with zod **9.38 s / ~590 MiB / 2 exact TS2339**, plus two independent zod repeats at 9.32 s and 10.68 s both exact. The earlier held-out v8 candidate-only TS2339 regression (`privateNameStaticMethodAsync`) was bisected to `d9ae302`, fixed in `bdae2db` by exposing static method signatures on class-expression constructor values, and the complete held-out matrix was rerun at the final freeze. Final detached 3800X A/B vs `74cf97b` (`8B87FEA3…DCF4`, oracle hash unchanged; harness `AFE09879…2160`; 7 warmups/15 samples; start load 0%, completed in 39 s; all output fingerprints matched): forward / reverse-folded ratios `version 0.997× / 1.001×`, `medium 1.019× / 1.014×`, `declarations 1.027× / 1.045×`, `huge-file 1.035× / 1.060×`. Declarations reduced from the former ~1.18–1.19× regression to ~3–5%; huge-file remains consistently ~3.5–6% slower, so the performance hold remains. Independent approvals accepted: `76eac0c` PRR-02 regression correction (Hooke: 135/206 exact vs baseline 65/206, 43 fixes, 0 new regressions), `f1ae184`/`4255cd7`/`db47021` AFR default-flow chain (Celsius: 185/211, 5 improvements vs f1ae184, 0 regressions; `db47021` approved by Celsius), `740d496` parser decorator short-circuit (Heisenberg: 185/194, 0 new regressions), `2201d33` TS1171/.mts narrowing and unsafe-scan revert (Hume scoped APPROVE: 6 CR2 + 7 Ampere regressions closed, no new differences vs `d31b69c`), and `c9adee9` located TS6059 semantic continuation (Hegel: 93/112 exact, 9 improvements, 0 regressions). Rejected experiments remain recorded and unmerged: EMR residual prototype (Galileo, 25 semantic blocks), CFJ residual prototype (Hubble, 17 new regressions), CD03 tagged-template object candidate merge, ER1346 simplified static inference, first MBR-01 owner fix, `9184718` MBR2 (James: 178/205, 14 new controls), and unsafe `81e32d3` generator/keyword scanner (Ampere: 7 regressions; reverted in `2201d33`). Ledger at this freeze has **103 entries**: 2 `confirmed-blocker`, 43 `confirmed-should-fix`, 25 `pending-independent-verification`, 31 `rejected-resolved`, 1 `active`, 1 `accepted-gap`. Open blockers/residuals include MBR2 merged controls, MBR-01 owner, circular heritage/CDR2 neighboring cases, CR2/PRS residual groups, CMP-05/CMP-07 stage residuals, EMR/CFJ, variance V-01–V-09 and r6 exploratory failures. Coverage remains **partial**; no full-repository line-by-line claim is made. **Recommendation: continue hold `0.4.0`; no tag, release, version bump, frozen-input, workflow or public-release-asset change.**

## 2026-12-26 continuation (09:16–14:00)

- Starting point: `4b79324` (clean, synchronized with `origin/main`); `v0.3.1` baseline remains `c478963` and pre-audit snapshot `74cf97b`.
- Correctness recovery commits: `01e9587` (baseline restore and zod termination) and `3a149fb` (variance/recursive-conditional stabilization).
- Final source anchor `3a149fb`: xUnit **2,649/2,649** on the Release build; the original full conformance/robustness artifacts used framework-dependent Release `tscs.exe` SHA-256 `58839103…`, which an independent verifier flagged as distinct from the later frozen Native AOT `43044E7D…` (16,387,072 bytes). After that discrepancy, the complete cleaned gate set was rerun serially on the frozen AOT into `artifacts/conformance/final-aot-3a149fb-*` and `artifacts/robustness/final-aot-3a149fb-seed-*`: curated **179/27/3**, gate **PASS**, 0 candidate regressions; held-out v1–v8 **484/38/113**, v9 **90/1/14**, both **0 candidate mismatches**; robustness 16 seeds **432/432 cases and 864/864 normal backend exits**.
- Frozen-AOT project checks: VSCode subset **5/5 raw exact**, 0 missing/0 extra (independent verifier); `20261223` check **4/4 semantic/diagnostic PASS** (`ts-pattern`, `type-fest`, `zod`, `fp-ts`), though raw byte exact is 1/4 because three non-empty outputs differ only by CRLF. Full `zod` check exits 2 with exactly the two oracle `captureStackTrace` `TS2339` diagnostics in ~11–15 s, eliminating the 90 s timeout. r6 exploratory is **0/4** on the frozen AOT: `routing-controllers` unhandled stack exhaustion (`0xC0000409`), `ts-essentials` +1 `TS2536`, `vue` +119 diagnostics, `hono` 90 s timeout. At that checkpoint r3/r4/r5 formal evidence was missing and not counted as passes; a later 20:54 audit confirmed the 20 strict/r3/r4/r5/r6 batch checkouts exist clean in scratch roots, leaving only current-frozen-AOT rerun evidence outstanding.
- Zod root-cause recovery: `ApplyObject` restores generic symbol identity; type arguments are read in declaration order instead of `ImmutableDictionary.Values`; declaration-level variance inference is cached and structural/signature fallback is retained for construct/call generic declarations; conditional true branches retain deferred indexed-access constraints; recursive infer-conditional aliases use a coinductive slot.
- 3800X quiet-host bidirectional A/B (7 warmups, 15 samples) versus `74cf97b` found a visible regression: `declarations` **1.221×/1.232×**, `huge-file` **1.095×/1.084×**, `medium` **1.030×/1.034×**, `version` 1.012×/0.996×; output digests and work-metric gates matched and declarations sample ranges were disjoint. A clean `4b79324` AOT isolated it to before the continuation commits (`3a149fb` vs `4b79324` declarations 1.006×/0.998×; `4b79324` vs `74cf97b` already 1.223×/1.210×, in the `129e523`/`833ac5e` range). It is recorded as an open regression/hold reason rather than rolling back the correctness repairs.
- Additional audit coverage added in this continuation (static read-only review plus minimal differential reproductions, all reports under `artifacts/review-audit/findings/`):
  - `auditor-residual-core-1205.md`: full/reference-line review of `PackageJsonInfo.cs`, `ModuleFormat.cs`, `ModuleGraph.cs`, `ProjectLoader.cs`, `ProjectLoader.Extends.cs`, `CompilerOptionSchema.cs`, `JsonModuleParser.cs`, `ExternalHelperDiagnostics.cs`, `Diagnostic.cs`, `ModuleBinder.cs` JSON path.
  - `auditor-cli-tools-1205.md`: CLI `Program.cs`, conformance runner/provenance, harness provenance, `eng/real-projects.ps1`, `eng/vscode-check.ps1`.
  - `auditor-residual-emit-1205.md`: `DeclarationEmitter.Inference.cs`, `Closure.cs`, `TypePrinter.cs`, `EnumConstantEvaluator.cs`, `BindingPatterns.cs`, plus caller checks.
  - `auditor-residual-syntax-emit-1205.md`: `DeclarationEmitter.BindingPatterns.cs`, `Serialization.cs`, `JavaScriptEmitter.StaticBlocks.cs`, `PrivateOperations.cs`, `Helpers.cs`.
  - `auditor-residual-semantic2-1205.md`: line-by-line coverage of `Checker.Decorators.cs` (2,618 lines), `Checker.Enums.cs` (861 lines), `Checker.DestructuringAssignments.cs` (1,126 lines).
  - `auditor-residual-semantics-1205.md`: `Checker.Jumps.cs`, `Checker.Grammar.cs`, `Checker.Robustness.cs`, `ModuleGraph.cs` AST/regex interaction.
  - `auditor-residual-classdiag-1205.md`: `Checker.ClassDiagnostics.cs` readonly/index-key paths and `Checker.SuperCalls.cs`.
  - `auditor-residual-core2-1229.md`: full current-file review of `Checker.Helpers.cs` 1–13025, `Symbols.cs` 1–1820, `TemplateLiteralType.cs` 1–1458, `TypeResolver.cs` 16500–16971; 8 new findings (2 High, 6 Medium).
  - `auditor-conformance-1229.md`: full current-file review of `ConformanceRunner.cs` 1–2260, `RegressionGate.cs` 1–845, `SelfChecks.cs` 1–1096, `OfficialTestParser.cs` 1–224, `TestConfiguration.cs` 1–604 (5,029 lines); 6 new findings (2 Medium, 4 Low).
  - `auditor-harness-eng-1229.md`: full line-by-line review of 15 Harness/held-out/`eng` files (7,916 lines), 12 new findings (10 Medium, 2 Low).
  - `auditor-text-string-1229.md`: current `Scanner.cs` 1–2468 full and `Parser.cs` explicit partial ranges; 5 new findings (2 High, 3 Medium); six small Text/StringUtil files had prior full coverage with unchanged SHA-256.
  - `auditor-standard-decorators-1229.md`: current `JavaScriptEmitter.StandardDecorators.cs` 1–5062 and `JavaScriptEmitter.Using.cs` 1–407 full; 6 new findings (5 High, 1 Medium) and 14 existing overlap families excluded.
  - `auditor-classfeatures-1229.md`: current `JavaScriptEmitter.ClassFeatures.cs` 1–4048 full; 4 new High findings and 3 prior overlap families excluded; OptionalChains/Modules 129e523 hunks also reviewed.
  - `auditor-module-resolver-1229.md`: current `ModuleResolver.cs` 1–1920 full, `PackageJsonInfo.cs` 1–173 full, and `ProjectLoader.cs` resolver ranges; 8 new findings (1 High, 6 Medium, 1 Low) plus one prior overlap.
  - `auditor-emitter-modules-optchains-1229.md`: current `JavaScriptEmitter.Modules.cs` 1–2361 and `OptionalChains.cs` 1–2265 full (4,626 lines); 5 new findings (4 High, 1 Low) and 7 overlap families excluded.
  - `auditor-checker-delta-1229.md`: all 501 net `Checker.cs` hunks from `74cf97b..3a149fb` (+4,915/−651) plus 496 current-line anchors reviewed; 8 new findings (5 High, 3 Medium), 6 prior root families excluded; does not claim full 29,760-line file coverage.
  - `auditor-object-rest-1230.md`: current `ObjectRest.cs` 1–620, `ObjectRest.Assignment.cs` 1–1505 and `ObjectRest.Flatten.cs` 1–1636 full (3,761 lines); 7 new findings (6 High, 1 Medium), 7 overlap families excluded.
  - `auditor-jsx-1230.md`: current `JavaScriptEmitter.Jsx.Helpers.cs` 1–751 full, `LogicalAssignments.cs` 1–785 combined full, existing identical-SHA `Jsx.cs` 1–1848 inherited and `Comments.cs` changed range rechecked; 2 new High findings confirmed by `verifier-jsx-1230.md` (AJ1230-02 is an extension linked to JSE4-06), 1 prior overlap excluded.
  - `auditor-heritage-1230.md`: current `Checker.Classes.Heritage.cs` 1–1024 full; 2 new High findings (`.d.ts` root heritage checks skipped; generic namespace-alias base arity TS2314 missing), both confirmed by `verifier-heritage-1230.md`.
  - `auditor-jsemitter-delta-1230.md`: all 70 `JavaScriptEmitter.cs` change hunks from `74cf97b..3a149fb` (+1,196/−156) plus affected local functions reviewed; 4 new findings (3 High, 1 Medium) in enum prepass/inline-table/duplicate-member lowering, all confirmed by `verifier-jsemitter-delta-1230.md`.
  - Main-thread closeout spot audit: full read of `CheckFlags.cs` (88), `ObjectFlags.cs` (97), `RelationFlags.cs` (104), `FlowFlags.cs` (105), `SemanticDiagnosticContext.cs` (44), `NoInferType.cs` (98), `ObjectFlagsClassifier.cs` (174), `TypeFlags.cs` (442) and `SymbolFlags.cs` (506) — 1,658 lines; flag bits, composites, adapter maps and Ternary ordering matched the pinned Go references. `ObjectFlagsClassifier` uses simplified union/intersection heuristics versus the full Go paths, but its affected classification flags have no production consumers outside that classifier, so no user-observable finding was opened; `verifier-flags-1230.md` independently rechecked 14 of these model files plus three frozen-AOT probes and confirmed no production-reachable defect.
  - A second closeout pass read `NodeFlags.cs` (81), `Token.cs` (28), `SyntaxListBuilder.cs` (59), `InferencePriority.cs` (144), `SymbolLinks.cs` (131), `RelationCache.cs` (79) and `ModuleSymbols.cs` (303) — 825 more lines; node/inference bits and composites match the pinned Go tables, and the inline list builder/cache/module-symbol carriers preserve ordering/count, with no new finding (2,483 closeout lines total).
  - All 12:29 audit and verifier slots completed cleanly; no subagent remains active. Remaining work is the prioritized backlog below, not an in-flight audit claim.
  - Independent verification reports: `verifier-baseline-restore-0916.md`, `verifier-heldout-1205.md`, `verifier-projects-vscode-1205.md`, `verifier-zod-rootcause-1205.md`, `verifier-zod-remaining-1205.md`, `verifier-current-1205.md`, `verifier-current-fixes2-1205.md`, `verifier-variance-soundness-1205.md`, `verifier-variance-final-1229.md`, `verifier-final-gates-1229.md`, `verifier-final-projects-1229.md`, `verifier-final-aot-1229.md`, `verifier-legacy-confirmed-1229.md`, `verifier-core2-1229.md`, `verifier-harness-eng-1229.md`, `verifier-conformance-1229.md`, `verifier-text-string-1229.md`, `verifier-standard-decorators-1229.md`, `verifier-classfeatures-1229.md`, `verifier-classdiag-1229.md`, `verifier-module-resolver-1229.md`, `verifier-residual-core-1229.md`, `verifier-compilation-residual-1229.md`, `verifier-emitter-modules-optchains-1229.md`, `verifier-emit-1229.md`, `verifier-private-static-1229.md`, `verifier-checker-delta-1229.md`, `verifier-residual-semantics-1229.md`, `verifier-semantic2-1229.md`, `verifier-object-rest-1230.md`, `verifier-jsx-1230.md`, `verifier-heritage-1230.md`, `verifier-jsemitter-delta-1230.md`, `verifier-flags-1230.md`.
- Ledger state at the 13:33 final audit checkpoint: **77 unique entries** — 18 `fixed-pending-independent-verification`, 25 `pending-independent-verification`, 29 `confirmed-should-fix`, 1 `confirmed-blocker`, 1 `active`, 2 `rejected-resolved`, 1 `accepted-gap`. The legacy verifier closed original blockers AUD-48 and AUD-0007 and restored AUD-0001/0002/0006/0049/0050/0053/0054 to fixed-pending; independent verifiers confirmed AUD-0067/AUD-0068 (RC1205-01..05/09), AUD-0069 (13/13 emit), AUD-0070 (7/7 private/static), AUD-0071 (11/11 semantic2), AUD-0072 (CD1205-01/SUP1205-01 new, CD1205-02 overlaps REL2-05), AUD-0073 (RES-1205-01..05), AUD-0079 (8/8 core2), AUD-0080 (12/12 harness/eng), AUD-0081 (6/6 conformance), AUD-0082 (5/5 text/string), AUD-0083 (6/6 standard decorators), AUD-0084 (CF1229-01/03/04 new High, CF1229-02 overlaps SDE1229-06), AUD-0085 (8/8 ModuleResolver), AUD-0086 (5/5 Modules/OptionalChains), AUD-0088 (7/7 ObjectRest), AUD-0089 (compilation residual RC1205-06/08; RC1205-07 merged into existing COMP-06), AUD-0090 (2 High JSX/arrow findings; AJ1230-02 extension of JSE4-06), AUD-0091 (2 High heritage findings) and AUD-0092 (4/4 JS-emitter enum delta findings). AUD-0087 (Checker delta 8/8 confirmed, with four residual-family overlaps) is the sole confirmed blocker High. AUD-45/46/47/51, split residual AUD-0078, variance residuals AUD-0074, contextual/r6 regressions AUD-0075/0076, performance AUD-0077 and 25 older pending entries remain open. `verifier-variance-final-1229.md` also confirms two contextual false-positive regressions (`heldout_zod_core`, `typepredicate_keep_t`) relative the 11:33 snapshot; the baseline `74cf97b` comparison, `heldout_zod_core`/`typepredicate_keep_t`, and r6 details are reported exactly rather than smoothed over.
- Remaining queue (honest, not a 100% claim): independent closure of the 25 pending entries; repair of 29 confirmed should-fix entries and the confirmed blocker AUD-0087; full line-by-line union over the remaining ~156,000 authored lines; all variance polarity/conditional/mapped/this/constructor residuals; r6 exploratory failures and missing current-frozen-AOT strict/r3/r4/r5 formal evidence (the batch checkouts themselves exist clean in scratch roots); post-`129e523` performance recovery; and final release hold. No full-repository audit completion claim is made.

- 20:00 checkpoint — final post-CR2-06 freeze: `HEAD` source freeze `a7508c5` (109 commits after `3a149fb`; clean and synchronized with `origin/main` at freeze time). CR2-06 closes declaration binding rest/trailing-comma diagnostics and parser AST retention. Frozen Native AOT `artifacts/publish/wave1226-candidate-a7508c5/tscs.exe`, **16,638,976 B**, SHA-256 `9C771191DFE37E6338AB08090D725FD25D936755FC35C8BBF69CEADEC854943B`, `Version 0.3.1`; oracle `28FF1FEF…36E5`, baseline A/B `8B87FEA3…DCF4`, harness `AFE09879…2160`. Complete gates: Release xUnit **2,902/2,902**; curated **179/27/3 PASS** (gate PASS, 0 candidate regressions, `check/mapped-type-any` PASS); held-out v1–v9 **574/39/127** (v1–v8 484/38/113; v9 90/1/14), **0 candidate-vs-oracle mismatches**; robustness 16 seeds **432/432 cases / 864/864 normal exits**; VSCode subset **5/5 raw exact**; real-project `20261223` **4/4 PASS** (raw exact 1/4, otherwise CRLF-only; LF-normalized 4/4 exact); zod **8.60 s / 590.54 MiB**, repeats 8.34 s and 8.96 s, all exact two `TS2339`; isolated mapped-type-any and held-out v8 spot replays PASS. Final detached 3800X A/B (7 warmups/15 samples, start CPU load 1%, 38.86 s; all four output fingerprints identical, WorkMetrics match for medium/declarations/huge-file, version has none by harness design): forward/reverse-folded `version 1.004×/1.011×`, `medium 1.013×/0.990×`, `declarations 1.049×/1.039×`, `huge-file 1.041×/1.049×` — declarations and huge-file remain ~4–5% slower, so performance hold remains. Russell gave technical APPROVE for the `a7508c5` frozen AOT (10 conformance summaries, 949 configs/819 executed/753 pass/66 retained oracle-baseline failures/130 skip, 3,276 candidate checks, 506 output objects, 4,882 backend files, 12,000 robustness input hashes, VSCode 5/5, real projects 4/4); Boyle II gave scoped APPROVE for CR2-06 (independent detached rebuild, 188 fixtures/935 calls, 0 overlap/timeout/hash drift, 16/16 b01–b11, 107 improvements, 0 regressions, emit/recovery residuals open); Planck returned REJECT on the broader binding-rest/parameter/recovery/emit scope (236 fixtures, 554 frozen-tool calls + 82 Node checks, 71 diagnostic and 17 emit differences); McClintock's three-way parent diff found 114 diagnostic and 5 emit improvements with 0 strict regressions and all gaps pre-existing, so a7508c5 is retained while full parity remains unclaimed. Parfit independently confirmed `BDAE-1346-01/02` plus adjacent explicit-`null` exports blocking. Laplace PRS-03 prototype unmerged. Socrates (`Checker.Classes.cs:1000-8500`, 9 candidates) was independently confirmed 9/9 by Arendt (27 fixtures/54 serial calls; final 7 High/2 Medium, MID-1346-09 downgraded to Medium to avoid double-counting MID-1346-01); Mencius (`Checker.Helpers.cs`, 7 candidates) was independently confirmed 7/7 by Halley (54 fixtures/60 inputs/218 calls, 0 overlap/timeout/hash drift; 4 High,3 Medium); Beauvoir completed `ModuleBinder.StrictMode.cs` / `Diagnostics.cs` with 6 candidates (4 Medium/2 Low) confirmed 6/6 by Huygens; Kirk localized AUD-0138 residuals with no new owner; Pasteur confirmed DTM-1346-01..04 High and rejected DTM-1346-05 as BTW3-04 duplicate; Huygens confirmed MBSD-1346-01..06 6/6; Peirce confirmed Flow AFH-1346-01..07 (AFH-04 High, AFH-03 Medium) and merged AFH-1346-08 to H06 duplicate; Carver added UPM-1346-01 High, confirmed by Nietzsche (18 strict serial calls); Hypatia completed `TypeResolver.cs:1–5000` (Nash confirmed TRF-1346-01 High, 7 fixtures/14 calls); Goodall completed `Checker.Flow.cs:5001–10056` (Pauli confirmed AFS-1346-01..04 4/4, 23 fixtures/46 calls, so Flow 1–10056 is fully read); Godel completed `Checker.cs:8085–14000` with ACM-1346-01..03 confirmed 3/3 by Tesla (48 calls); Dirac completed 14001–19000 with CM2-1346-01..02 confirmed 2/2 by Jason (22 calls); Helmholtz completed `TypeResolver.cs:5001–10000` with TR2-1346-01..03 confirmed 3/3 by Aristotle (26 calls); Carson completed `Checker.cs:19001–24000` with ACM3-1346-01..04 confirmed 4/4 by Hooke (16 calls); Aquinas completed 24001–31113 with AUCT-1346-01..03 (3 Medium), confirmed 3/3 by Epicurus. The 20:30–20:40 pending sweep replayed every remaining pending item on frozen a7508c5: 15 older findings are now fixed/closed (AUD-0003/0004/0005, 0009/0015, 0013/0014, 0033/0034/0038/0039/0040/0042/0043/0044), 12 narrowed residuals were confirmed (AUD-0008/0010/0011/0012/0035/0036/0037/0041/0066 and AUD-0180..0182), and AUD-0065 became a third confirmed blocker; pending count is **0**. Ledger: **167 entries** — 3 `confirmed-blocker`, 114 `confirmed-should-fix`, 0 `pending-independent-verification`, 48 `rejected-resolved`, 1 `active`, 1 `accepted-gap`. Coverage remains **partial**; no full-repository line-by-line claim. **Continue hold `0.4.0`; no tag, release, version bump, frozen-input, workflow or public-release-asset change.**

## Coverage summary

This is the combined first-wave and continuation result. The complete registry proves ownership and triage coverage;
it does **not** claim that all ~156,000 authored compiler lines were reviewed line by line.

| Measure | Total | Registered / assigned | Recorded review coverage | Remaining gap |
| --- | ---: | ---: | --- | --- |
| Authored product + correctness source files | 136 | 136 | 37 current whole-file coverages in 1229/1230 (36 direct full reads plus LogicalAssignments combined with unchanged prior ranges) and prior targeted reviews: Checker.Helpers 1–13025, Symbols 1–1820, TemplateLiteralType 1–1458, Checker.Classes.Heritage 1–1024, 15 Harness/held-out/eng files (7,916), 5 Conformance files (5,029), Scanner 2,468, ModuleResolver 1,920, StandardDecorators 5,062, Using 407, ClassFeatures 4,048, Modules 2,361, OptionalChains 2,265, three ObjectRest files 3,761, PackageJsonInfo 173, Jsx.Helpers 751 and LogicalAssignments 785 | Full line-by-line union not completed |
| Authored compiler C# (`src/TypeScriptCS.Core`) | 98 | 98 | Broad whole-file and targeted audits of relations, binder, flow, parser, resolver, emit and diagnostics; new full-file 1229 ranges above | Substantial unread lines/functions remain |
| CLI C# (`src/TypeScriptCS.Cli`) | 1 | 1 | `Program.cs` 1–1043, `LargeStackExecution.cs` 1–34, csproj 1–28 fully read; AUD-0065 confirmed-blocker residual | Full behavioral closure open |
| Correctness tools C# and PowerShell (`tools`, `eng`) | 28 | 28 | 20 files fully read: 15 Harness/held-out/eng files (7,916 lines) plus 5 Conformance core files (5,029 lines); other tool entry points targeted | AUD-0080/0081 confirmed-should-fix; AUD-0066 confirmed-should-fix (all six residuals); other tool residuals remain open |
| Functional units | 40 | 40 | All 40 exposed in the functional matrix; most received targeted audit/finding coverage | No unit claimed exhaustively certified at 100% |
| Reviewed source lines (estimated) | ~156,000 frozen snapshot lines | 100% inventoried | Explicit current or identical-SHA whole-file reads total about 73,000 lines (~47%) before counting targeted ranges; practical recorded coverage is roughly 50–60%, but exact unique union is not machine-instrumented | At least about 40% of lines lack a full line-by-line review, plus unclosed residuals |
| Ledger entries | 167 (20:00 post-CR2-06 checkpoint) | 167 | 114 confirmed-should-fix, 48 rejected-resolved, 1 accepted-gap | 0 pending independent verification, 3 confirmed-blocker, 1 active |

The 20:00 wave additionally recorded continuous reads of `Checker.cs` 8085–31113,
`Checker.Flow.cs` 1–10056, `TypeResolver.cs` 1–10000, `DeferredTypes.cs` 1–4024,
`TypeMapper.cs` 1–770, `ModuleBinder.StrictMode.cs` 1–1585, `ModuleBinder.Diagnostics.cs`
1–415, `UnionOrIntersectionPropertyResolver.cs` and `ModuleSymbols.cs`; many uncovered branches
still remain in older ranges, other files and the listed open findings, so coverage remains
**partial** and no exact repository-wide union percentage is claimed.

The file rows below remain the frozen-snapshot registry and intentionally keep their initial
`not-reviewed`/domain status where an exhaustive exact line range was not recorded. Per-root
evidence and reviewed function/range details are in `artifacts/review-audit/findings/*`, the
functional matrix, and `artifacts/review-audit/ledger.jsonl`.

### Recorded audit domains and ranges

- **Syntax/text/scanner/parser:** current `Scanner.cs` 1–2468 fully read in 1229, `Parser.cs`
  has explicit partial ranges plus the `a7508c5` binding-rest/trailing-comma scope independently
  verified by Boyle II (scoped APPROVE; follow-up emit/recovery residual AUD-0138); Laplace's
  PRS-03 constructor-recovery prototype remains unmerged; prior full reports cover the
  identical-SHA `SourceText*`, `JsStringCodec` and `JsStringLiteralDecoder`; parser/scanner
  findings TSTR-01..05 are confirmed-should-fix (AUD-0082).
- **Compilation/project/module resolution:** whole-file audits recorded for `ModuleGraph.cs`,
  `ModuleResolver.cs`, `PackageJsonInfo.cs`, `ModuleFormat.cs`, `Compilation.cs`,
  `ExternalHelperDiagnostics.cs`, with targeted `ProjectLoader*`, option/schema, CLI and tool
  coverage; the new `BDAE-1346-01..03` automatic-`types` exports residuals were independently
  confirmed by Parfit on frozen `a7508c5` and remain open. `ModuleBinder.StrictMode.cs` (1–1585 full) and `ModuleBinder.Diagnostics.cs` (1–415 full) were read by Beauvoir, yielding 6 executable candidates (4 Medium, 2 Low; AUD-0156..0161) independently confirmed 6/6 by Huygens, with all remaining observations deduplicated to older owners.
- **Relations/types/binder:** whole-file reviews of `DeferredTypes.cs`, current `Symbols.cs`
  (1–1820) and `TemplateLiteralType.cs` (1–1458), `Checker.Helpers.cs` (1–13025 plus a new
  1–6500 pass whose 7 AHB candidates were independently confirmed 7/7 by Halley), Dalton's
  `DeferredTypes.cs` 1–4024 and `TypeMapper.cs` 1–770 read (DTM-1346-01..04 confirmed by
  Pasteur; DTM-1346-05 merged to BTW3-04), Hypatia/Nash `TypeResolver.cs` 1–5000 and
  Helmholtz/Aristotle 5001–10000, broad `ModuleBinder.cs` coverage, and new continuous
  `Checker.cs` 8085–31113 passes (Godel/Dirac/Carson/Aquinas; the 7447–8084 prefix was already
  read by Mencius).
- **Flow/checker/classes/decorators/enums:** broad `Checker.Flow.cs`, class-body, class-flow,
  enum/decorator and expression audits; Socrates' new `Checker.Classes.cs:1000–8500` pass
  produced 9 executable MID findings independently confirmed 9/9 by Arendt (final 7 High, 2 Medium);
  Bohr's `Checker.Flow.cs:1–5000` (8 candidates; Peirce confirmed 7 and merged 1 to H06) and Goodall's 5001–10056 (4 candidates confirmed by Pauli) cover the full Flow file; multiple independent follow-up retests remain on record.
- **Emit/declarations/source maps:** whole-file and targeted audits across declaration
  inference/serialization, JavaScript emitter transforms, `CodeWriter.cs`, enums and source
  maps; 1229 completed full current reads of StandardDecorators, Using, ClassFeatures,
  Modules, OptionalChains, the three ObjectRest files, Jsx.Helpers and LogicalAssignments.
- **Tools/engineering:** all 4 Harness sources, heldout-v7/v8 and all 9 `eng/*.ps1` files
  plus all five Conformance core files were fully read and independently verified.
- **Unfinished queue:** full line-by-line review of unscoped methods/files, closure of the
  no pending verification entries; 114 confirmed should-fix items plus blockers AUD-0065/AUD-0087/AUD-0093,
  residual variance soundness, r6 real-project failures, post-`129e523` performance recovery,
  and any claim of 100% repository coverage.

## Functional audit matrix

| ID | Domain | Function / behavior | Primary C# locations | Go reference | Status | Reviewed range / coverage | Findings | Independent verification | Owner |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| F-REL-01 | Semantic | Type relation dispatcher, recursion and relation-passed cache | Checker.Helpers.cs TypeRelations; RelationCache.cs | checker/relater.go isTypeRelatedTo/isSimpleTypeRelatedTo | in-progress | auditor-relations-wave2/4, auditor-cache-concurrency-wave4 and verifier-relations-wave4 targeted slices | prior relation fixes; full dispatcher not certified | focused verifiers; full-domain residual open | relations-auditor |
| F-REL-02 | Semantic | Variance, property/method/constructor signature compatibility | Checker.Helpers.cs; TsType.cs | checker/relater.go signaturesRelatedTo | reviewed-with-findings | auditor-zod-order-1205; verifier-variance-soundness-1205; verifier-variance-final-1229 (TsType variance/conditional ranges); auditor-helpers-bdae2db-1346 (Checker.Helpers.cs 1–6500); verifier-helpers-1346 | AUD-0032/AUD-0064 rejected-resolved (fixed); AUD-0074 V-01..V-09 residual; AUD-0131..0137 confirmed 7/7 | verifier-variance-final + current-fixes2 confirmed residuals; Halley confirmed 7/7 | relations-auditor |
| F-REL-03 | Semantic | Intersection/union reduction and keyed pair comparisons | UnionOrIntersectionPropertyResolver.cs; Checker.Helpers.cs | checker/relater.go structuredTypeRelatedTo | in-progress | auditor-relations-wave3/4; verifier-type-relations-wave3; verifier-relations-wave4 targeted; auditor-unionprops-modulesymbols-1346 (UnionOrIntersectionPropertyResolver full, ModuleSymbols full) | prior fixes; union/intersection residual families open; AUD-0162 UPM-1346-01 High confirmed by Nietzsche (18 serial calls) | Nietzsche confirmed UPM-1346-01; full coverage pending | relations-auditor |
| F-REL-04 | Semantic | Conditional, mapped, template-literal and deferred type materialization | DeferredTypes.cs; TemplateLiteralType.cs; TypeResolver.cs | checker/types.go; checker/inference.go | reviewed-with-findings | auditor-deferred-symbols; auditor-bundled-types-wave3; verifier-deferred-symbols*; verifier-current-fixes2 (conditional/mapped); auditor-deferred-typemapper-1346 (DeferredTypes 1–4024 full, TypeMapper 1–770 full) | conditional/alias fixes; AUD-0074 variance residuals; AUD-0143..0146 confirmed 4/4 High; AUD-0147 rejected as BTW3-04 duplicate; AUD-0171..0173 confirmed 3/3 by Aristotle | Pasteur confirmed DTM-0143..0146; Aristotle confirmed TR2; final variance rerun fails V-02..V-05 | relations-auditor |
| F-REL-05 | Semantic | Generic instantiation, substitution and inference variance | TypeMapper.cs; Checker.Helpers.cs; Checker.cs | checker/mapper.go; checker/inference.go | reviewed-with-findings | auditor-zod-order-1205; verifier-zod-rootcause-1205; verifier-current-fixes2; auditor-checker-delta-1229; verifier-checker-delta-1229; RestoreBaselineWave0916Tests; auditor-helpers-bdae2db-1346 (Checker.Helpers 1–6500; Checker.cs targeted ranges); verifier-helpers-1346; auditor-deferred-typemapper-1346 (TypeMapper 1–770 full); auditor-checker-mid-1346 (Checker.cs 8085–14000); auditor-checker-mid2-1346 (14001–19000); auditor-checker-mid3-1346 (19001–24000); auditor-checker-tail-1346 (24001–31113) | AUD-0064 rejected-resolved (fixed); AUD-0074 residual; AUD-0087 confirmed-blocker High; AUD-0131..0137 confirmed 7/7; AUD-0143..0146 confirmed 4/4 High; AUD-0147 duplicate; AUD-0163/0171..0173 confirmed; AUD-0174..0175 confirmed by Jason; AUD-0176..0179 confirmed by Hooke; AUD-0180..0182 confirmed 3/3 by Epicurus | verifier-checker-delta confirmed 8/8 with dedup corrections; Halley confirmed 7/7; Pasteur confirmed DTM-0143..0146; Nash/Aristotle confirmed TRF/TR2; Tesla confirmed ACM; Jason/Hooke confirmed; Epicurus confirmed AUCT | relations-auditor |
| F-REL-06 | Semantic | Relation memoization, negative caches, active-pair termination and reentrancy | RelationCache.cs; Checker.cs; Checker.Helpers.cs | checker/relater.go relation caches | in-progress | auditor-cache-concurrency-wave4; auditor-relations-wave4; RelationCache targeted | prior cache fixes; unclosed cycle/termination cases | focused fixes verified; full-domain review pending | relations-auditor |
| F-FLOW-01 | Semantic | Flow-state representation, branch joins and aliasing | Checker.Flow.cs | checker/flow.go | reviewed-with-findings | auditor-flow-wave4; verifier-flow-wave4; auditor-residual-core2-1229 loop precheck; verifier-core2-1229; auditor-flow-first-half-1346 (Flow 1–5000); auditor-flow-second-half-1346 (Flow 5001–10056) | prior fixes; AUD-0079 confirmed (RCO2-01 High among 8/8); AUD-0148..0154 confirmed 7 new roots; AUD-0155 H06 duplicate; AUD-0164..0167 confirmed 4/4 by Pauli | verifier-core2 rebuilt 43 fixtures/86 calls confirmed 8/8; Peirce confirmed 7/8 with duplicate; Pauli confirmed AFS 4/4 | flow-auditor |
| F-FLOW-02 | Semantic | Assignment and captured assignment propagation | Checker.Flow.cs | checker/flow.go | in-progress | auditor-flow-wave3/4/5; verifier-flow-fixes-wave3 targeted; auditor-flow-first-half-1346 (Flow 1–5000); auditor-flow-second-half-1346 (Flow 5001–10056) | prior fixes; AUD-0148..0154 confirmed; AUD-0164..0167 confirmed 4/4 by Pauli; full Flow 1–10056 read, closure pending | Pauli confirmed 4/4; full Flow 1–10056 read, closure pending | flow-auditor |
| F-FLOW-03 | Semantic | Type guards, discriminants, instanceof/typeof and truthiness narrowing | Checker.Flow.cs | checker/flow.go | reviewed-with-findings | auditor-flow-wave5; auditor-residual-semantics-1205 (Jumps 1-652, Robustness 1-735); verifier-residual-semantics-1229 | AUD-0073 confirmed 5/5 (3 High,1 Medium,1 Low) | independent verifier-residual-semantics confirmed | flow-auditor |
| F-FLOW-04 | Semantic | Default parameters/initializers, definite assignment, asserts-this | Checker.Flow.cs; Checker.Helpers.cs | checker/flow.go | reviewed-with-findings | verifier-current-1205; verifier-current-fixes2-1205; verifier-variance-final-1229; auditor-checker-delta-1229 (CD1229-01/06/07); verifier-checker-delta-1229 | AUD-0060/0061/0064 rejected-resolved (fixed); AUD-0075 contextual false positives; AUD-0087 confirmed-blocker High | verifier-checker-delta confirmed 8/8 | flow-auditor |
| F-FLOW-05 | Semantic | Loops, for-in/of, switch exhaustiveness and return/jump analysis | Checker.Flow.cs; Checker.Jumps.cs; Checker.Enums.cs | checker/flow.go; checker/checker.go | reviewed-with-findings | auditor-residual-semantics-1205 (Jumps 1-652 etc); verifier-residual-semantics-1229; auditor-checker-delta-1229; verifier-core2-1229 | AUD-0073 confirmed (RES1205-01..05); AUD-0079 confirmed (RCO2-01 High among 8/8) | independent verifiers confirmed both groups | flow-auditor |
| F-FLOW-06 | Semantic | Depth limits and malformed-tree robustness | Checker.Robustness.cs | checker/checker.go recursion guards | reviewed-with-findings | auditor-residual-semantics-1205 (Checker.Robustness 1-735); verifier-residual-semantics-1229 | grammar/robustness gaps recorded AUD-0073 confirmed | independent verifier-residual-semantics rebuilt 17 fixtures | flow-auditor |
| F-SYN-01 | Syntax | Scanner tokenization, trivia, literals, JSX and recovery | Syntax/Scanner.cs; Syntax/Token.cs | parser/scanner.go | reviewed-with-findings | auditor-text-scanner-wave5; auditor-text-string-1229 (Scanner 1-2468 full); verifier-legacy-confirmed-1229; verifier-text-string-1229 | AUD-0001 rejected-resolved (fixed); AUD-0082 confirmed High (TSTR-02) | verifier-legacy FIXED-EXACT; verifier-text-string confirmed 5/5 | syntax-emit-auditor |
| F-SYN-02 | Syntax | Parser grammar, member/statement recovery and diagnostic ordering | Syntax/Parser.cs | parser/parser.go | reviewed-with-findings | auditor-parser-core-wave2; auditor-parser-expressions; auditor-text-string-1229 Parser partial ranges; verifier-text-string-1229; auditor-residual-semantics-1205; prototype-cr206-binding-rest-1346; verifier-cr206-a7508c5-1346; verifier-binding-rest-a7508c5-1346; verifier-binding-rest-parent-diff-1346; auditor-cr206-residuals-1346; prototype-prs03-constructor-recovery-1346 (unmerged) | AUD-0073/0082 confirmed High; CR2-06 core closed (scoped); AUD-0138 emit/declaration residuals and AUD-0139..0142 broad binding/rest/recovery residuals open; Laplace PRS-03 unmerged | independent TSTR/RES verifiers confirmed; Boyle II scoped APPROVE on core CR2-06; Planck broad REJECT; McClintock parent diff confirms 0 strict regressions and 114 diagnostic/5 emit improvements; keep a7508c5 | syntax-emit-auditor |
| F-SYN-03 | Syntax | Text position mapping, UTF-16 spans and string literal decoding | Text/*; StringUtil/* | core/text.go; core/utf8.go | reviewed-with-findings | prior full reports for six small files (identical SHA); auditor-residual-core-1205 JSON/BOM; verifier-residual-core-1229 | AUD-0068 confirmed High; AUD-0082 scanner text paths confirmed | verifier-residual-core 6/6; verifier-text-string 5/5 | main |
| F-SYN-04 | Syntax | Object-literal duplicate/spread diagnostics TS1117/TS2783 | Checker.cs; Checker.Helpers.cs | checker/checker.go checkObjectLiteral | reviewed-with-findings | verifier-object-literal; verifier-legacy-confirmed-1229 (AUD-45/46/47) | AUD-45/46/47 confirmed-should-fix | verifier-legacy STILL-FAIL confirmed | object-literal-verifier |
| F-EMIT-01 | Emit | Declaration emission shape, visibility, computed keys and portability | Emit/DeclarationEmitter*.cs; DeclarationType.cs | checker/emitresolver.go; printer | reviewed-with-findings | auditor-declaration-wave2..5; auditor-residual-emit-1205 (RE1205-01..13); auditor-residual-syntax-emit-1205 | AUD-0069 confirmed 13/13 (10 High,3 Medium) | verifier-emit-1229 rebuilt/confirmed | syntax-emit-auditor |
| F-EMIT-02 | Emit | Declaration inference and closure serialization | Emit/DeclarationEmitter.Inference.cs; DeclarationEmitter.Closure.cs | checker/inference.go; checker/printer.go | reviewed-with-findings | auditor-residual-emit-1205 (Inference/Closure); verifier-emit-1229 | AUD-0069 confirmed High (noUnchecked/scope/signature/closure) | verifier-emit-1229 confirmed | syntax-emit-auditor |
| F-EMIT-03 | Emit | JavaScript core emit, comments and formatting | Emit/JavaScriptEmitter.cs; JavaScriptEmitter.Comments.cs; CodeWriter.cs | printer/* | reviewed-with-findings | auditor-emit-*; auditor-js-emitter-core-wave2/4; verifier-emit-1229; auditor-jsx-1230 + verifier-jsx-1230; auditor-jsemitter-delta-1230 + verifier-jsemitter-delta-1230 (70/70 hunks) | AUD-0069/0090/0092 confirmed High | independent verifiers confirmed all | syntax-emit-auditor |
| F-EMIT-04 | Emit | Modules, namespaces, imports/exports and helper elision | Emit/JavaScriptEmitter.Modules.cs; JavaScriptEmitter.Namespace.cs; JavaScriptEmitter.Helpers.cs | printer; checker/exports.go | reviewed-with-findings | auditor-residual-syntax-emit-1205; verifier-private-static-1229 (RSE 7/7); auditor-emitter-modules-optchains-1229 (Modules full); verifier-emitter-modules-optchains | AUD-0070 and AUD-0086 confirmed High | verifier-private-static + emitter-modules confirmed | syntax-emit-auditor |
| F-EMIT-05 | Emit | Decorators, class features, static blocks, using and legacy transforms | Emit/JavaScriptEmitter.Decorators.cs; StandardDecorators.cs; ClassFeatures.cs; Using.cs | printer/transforms | reviewed-with-findings | auditor-residual-syntax-emit-1205; verifier-private-static-1229 (RSE 7/7); auditor-standard-decorators-1229; verifier-standard-decorators-1229 (6/6); auditor-classfeatures-1229; verifier-classfeatures-1229 | AUD-0070/0083/0084 confirmed High | three independent verifiers confirmed | syntax-emit-auditor |
| F-EMIT-06 | Emit | Optional chains, logical assignments, object rest/spread and JSX | Emit/JavaScriptEmitter.OptionalChains.cs; ObjectRest*.cs; Jsx*.cs | printer/transforms | reviewed-with-findings | auditor-emitter-modules-optchains-1229; verifier-emitter-modules-optchains-1229; auditor-object-rest-1230 + verifier-object-rest-1230; auditor-jsx-1230 + verifier-jsx-1230 (Jsx.Helpers 1-751, LogicalAssignments 1-785 full) | AUD-0086/0088/0090 confirmed; AJ1230-02 linked to JSE4-06 | independent verifiers confirmed all three groups | syntax-emit-auditor |
| F-EMIT-07 | Emit | Source map ranges and VLQ encoding | Emit/SourceMap/* | sourcemap/* | reviewed-with-findings | auditor-sourcemap-segments-wave4; auditor-sourcemap-text; verifier-sourcemap-* | prior source-map fixes and residual ranges | verifier-sourcemap reports partial | syntax-emit-auditor |
| F-EMIT-08 | Emit | Type printing and enum constant evaluation | Emit/TypePrinter.cs; EnumConstantEvaluator.cs | checker/printer.go; checker/evaluator | reviewed-with-findings | auditor-residual-emit-1205; verifier-emit-1229 (precedence/enum runtime) | AUD-0069 confirmed 13/13 incl. TypePrinter and enum path conflicts | verifier-emit-1229 confirmed | syntax-emit-auditor |
| F-BIND-01 | Semantic | Binder symbols/scopes, namespaces, ambient globals and declaration merging | ModuleBinder*.cs; Symbols.cs; SymbolLinks.cs | binder/binder.go | reviewed-with-findings | auditor-module-binder-wave2/5; auditor-residual-core-1205; auditor-residual-core2-1229 (Symbols 1-1820); verifier-core2-1229; verifier-residual-core-1229 | AUD-0067/0068 confirmed High; AUD-0079 confirmed 8/8 | verifier-residual-core + core2 confirmed | class-module-verifier |
| F-BIND-02 | Semantic | Module/export binding, strict-mode diagnostics and augmentation | ModuleBinder*.cs; ModuleSymbols.cs | binder/binder.go; checker/exports.go | reviewed-with-findings | auditor-module-binder-wave5; auditor-residual-semantics-1205 (ModuleGraph 1-965); verifier-residual-core-1229; verifier-residual-semantics-1229; auditor-modulebinder-strictdiag-1346 (StrictMode 1–1585 full, Diagnostics 1–415 full) | AUD-0067/0068/0073 confirmed High; AUD-0156..0161 confirmed 6/6 | verifier-residual-core 6/6 and verifier-residual-semantics 5/5 confirmed; Huygens confirmed 6/6 | class-module-verifier |
| F-CLS-01 | Semantic | Class declarations, member resolution, inheritance and mixins | Checker.Classes.cs; Checker.Classes.Heritage.cs | checker/checker.go | reviewed-with-findings | auditor-class-core-wave2; auditor-class-bodies-wave3/4; auditor-residual-classdiag-1205; verifier-classdiag-1229; auditor-heritage-1230 + verifier-heritage-1230 (Heritage 1–1024 full); auditor-classes-middle-bdae2db-1346 (Checker.Classes.cs 1000–8500); verifier-classes-middle-1346 | AUD-0072 confirmed; AUD-0091 confirmed 2/2 High; AUD-0122..0130 confirmed 9/9 (7 High, 2 Medium) | independent verifiers confirmed prior; Arendt confirmed 9/9 | class-module-verifier |
| F-CLS-02 | Semantic | Accessibility, override, accessor/property and constructor diagnostics | Checker.ClassDiagnostics.cs; Checker.SuperCalls.cs | checker/checker.go; checker/grammarchecks.go | reviewed-with-findings | auditor-residual-classdiag-1205 (ClassDiagnostics 2439-2825 plus targeted; SuperCalls 1-493 full) | AUD-0072 confirmed: CD1205-01/SUP1205-01 new, CD1205-02 overlaps REL2-05 | verifier-classdiag-1229 rebuilt 33 fixtures/66 calls CONFIRMED | class-module-verifier |
| F-CLS-03 | Semantic | Overload resolution and implementation compatibility | Checker.Classes.cs; Checker.Helpers.cs | checker/checker.go | in-progress | auditor-overloads-classes-wave5; auditor-visibility-overloads-wave2 | prior overload/visibility gaps | focused verifiers partial | main |
| F-CLS-04 | Semantic | Decorator checking and metadata | Checker.Decorators.cs | checker/checker.go | reviewed-with-findings | auditor-residual-semantic2-1205 (Decorators 1-2618 full); auditor-decorators; verifier-semantic2-1229 | AUD-0071 confirmed 11/11 (5 High,6 Medium) | independent verifier-semantic2 confirmed + ENU-01 Node runtime | main |
| F-DECL-01 | Semantic | Enums, destructuring assignments, grammar diagnostics and super calls | Checker.Enums.cs; Checker.DestructuringAssignments.cs; Checker.Grammar.cs; Checker.SuperCalls.cs | checker/checker.go; checker/grammarchecks.go | reviewed-with-findings | auditor-residual-semantic2-1205 (Enums 1-861, Destructuring 1-1126); verifier-semantic2-1229 (11/11); auditor-residual-semantics-1205; verifier-residual-semantics-1229 | AUD-0071 confirmed 11/11 (5 High,6 Medium); AUD-0073 confirmed 5/5 | independent verifiers confirmed behavior + ENU-01 Node runtime | main |
| F-MOD-01 | Project | Module specifier resolution, package.json exports/types and extension rules | Project/ModuleResolver.cs; PackageJsonInfo.cs; ModuleFormat.cs; PathUtilities.cs | module/resolver.go; core/nodemodules.go | reviewed-with-findings | auditor-module-resolver-1229 (ModuleResolver 1-1920 full, PackageJsonInfo 1-173 full); verifier-module-resolver-1229; auditor-residual-core-1205; verifier-residual-core-1229 | AUD-0067/0068 confirmed High; AUD-0085 confirmed 8/8 | verifier-residual-core + verifier-module-resolver confirmed | class-module-verifier |
| F-MOD-02 | Project | tsconfig loading, extends, option parsing and validation | Project/ProjectLoader.cs; ProjectLoader.Extends.cs; CompilerOptions.cs; CompilerOptionValidator.cs | execute/tsc; core/compileroptions.go; project | reviewed-with-findings | auditor-residual-core-1205 (CompilerOptions 1–347, Schema 1–898, Validator 1–506, ProjectLoader 1–1556, Extends 1–907); verifier-legacy-confirmed-1229; auditor-project-resolution-residual-bdae2db-1346; verifier-bdae1346-a7508c5-1346 | AUD-0007/48/49/50 rejected-resolved (fixed); AUD-51/AUD-0078 residual; AUD-0119..0121 confirmed Medium | verifier-legacy FIXED-EXACT/PARTIAL confirmed; Parfit independently confirmed BDAE bundle | main |
| F-MOD-03 | Compilation | Program graph construction, parse/check/emit orchestration and diagnostics | Compilation/Compilation.cs; ModuleGraph.cs; ExternalHelperDiagnostics.cs | project/program.go; execute/tsc/compile.go | reviewed-with-findings | auditor-residual-core-1205 (Compilation 1-2460, ModuleGraph 1-965, JsonModuleParser 1-425, ExternalHelper 1-1166); verifier-residual-core-1229 (33 cases) | AUD-0067/0068 confirmed High (6/6) | verifier-residual-core independently reproduced all requested cases | main |
| F-DIAG-01 | Diagnostics | Diagnostic model, spans, message catalog and ordering | Diagnostics/Diagnostic.cs; DiagnosticMessages.Generated.cs; Semantic/SemanticDiagnosticContext.cs | diagnostics/*; checker/checker.go | reviewed-with-findings | auditor-residual-core-1205 (Diagnostic.cs 1-288); verifier-legacy-confirmed-1229 directives/text-UTF8 groups | AUD-0001/0002/0006/0053/0054 rejected-resolved (fixed) | verifier-legacy-confirmed FIXED-EXACT | main |
| F-ENV-01 | Semantic | Bundled library loading, default libs and feature checks | Bundled/BundledLibs.cs; Semantic/BundledLibraryLoader.cs; Bundled/Libs/* | bundled/*; checker/checker.go | reviewed-with-findings | auditor-residual-core-1205 (BundledLibs 1-49, BundledLibraryLoader 1-820) | no new 1205 finding; older lib/reference residuals remain ledger | auditor only; independent pending | main |
| F-CLI-01 | CLI | CLI argument/file/config handling, exit codes and output paths | src/TypeScriptCS.Cli/Program.cs | execute/tsc/*; cmd/tsgo/* | reviewed-with-findings | auditor-cli-tools-1205 (Program.cs 1-1043, LargeStackExecution.cs 1-34, csproj 1-28) | AUD-0065 confirmed-blocker (empty declarationDir fixed; null bool/help/version residual open) | Pascal independently verified on frozen a7508c5 | main |
| F-TOOL-01 | Tools | Conformance runner, manifests, baselines and regression gate | tools/Conformance/*.cs | n/a (tscs verification harness) | reviewed-with-findings | auditor-conformance-1229 (5 files/5,029 lines full); verifier-conformance-1229 | AUD-0066 confirmed-should-fix (TOOLS-1205-01..06); AUD-0081 confirmed 6/6 (2 Medium,4 Low) | verifier-conformance rebuilt 9 fixtures; Kuhn confirmed TOOLS residuals | main |
| F-TOOL-02 | Tools | Held-out generators, robustness corpus/runner and diagnostic generator | tools/Conformance/heldout-*.ps1; tools/Harness/*.cs; tools/Generators/*.cs | n/a (tscs verification harness) | reviewed-with-findings | auditor-harness-eng-1229 full (Harness/heldout 6 files); verifier-harness-eng-1229 | AUD-0080 confirmed 12/12 (10 Medium,2 Low); AUD-0066 confirmed-should-fix | verifier-harness-eng confirmed dirty-HEAD/rotation/etc probes | main |
| F-ENG-01 | Engineering | Verify, conformance, real-project, VSCode and benchmark scripts | eng/*.ps1 | n/a (project verification harness) | reviewed-with-findings | auditor-harness-eng-1229 all 9 eng scripts 1-end; verifier-harness-eng-1229 | AUD-0080 confirmed 12/12 | verifier-harness-eng confirmed | main |

## Product and correctness source file matrix

Every `.cs`, `.ps1`, project, solution, build-property, global configuration and upstream lock file. `Bundled/Libs/*.d.ts` are registered individually in the complete repository registry as frozen vendored inputs.

| ID | Domain | File | Lines | Status | Reviewed lines/functions | Findings | Independent verification | Owner | Next action |
| --- | --- | --- | ---: | --- | --- | --- | --- | --- | --- |
| SRC-001 | Build/Config | `Directory.Build.props` | 21 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-002 | Build/Config | `TypeScriptCS.slnx` | 8 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-003 | Engineering | `eng/benchmark.ps1` | 33 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-004 | Engineering | `eng/bootstrap-oracle.ps1` | 52 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-005 | Engineering | `eng/competitor-bench.ps1` | 1803 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-006 | Engineering | `eng/conformance.ps1` | 188 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-007 | Engineering | `eng/generate-diagnostics.ps1` | 14 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-008 | Engineering | `eng/profile.ps1` | 67 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-009 | Engineering | `eng/real-projects.ps1` | 1305 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-010 | Engineering | `eng/verify.ps1` | 24 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-011 | Engineering | `eng/vscode-check.ps1` | 804 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-012 | Build/Config | `global.json` | 7 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-013 | CLI | `src/TypeScriptCS.Cli/Program.cs` | 581 | not-reviewed | — | — | pending | main | queue |
| SRC-014 | CLI | `src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj` | 28 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-015 | Semantic | `src/TypeScriptCS.Core/Bundled/BundledLibs.cs` | 49 | not-reviewed | — | — | pending | main | queue |
| SRC-016 | Compilation | `src/TypeScriptCS.Core/Compilation/Compilation.cs` | 1754 | not-reviewed | — | — | pending | main | queue |
| SRC-017 | Compilation | `src/TypeScriptCS.Core/Compilation/CompilerExitCodes.cs` | 27 | not-reviewed | — | — | pending | main | queue |
| SRC-018 | Compilation | `src/TypeScriptCS.Core/Compilation/ExternalHelperDiagnostics.cs` | 530 | not-reviewed | — | — | pending | main | queue |
| SRC-019 | Compilation | `src/TypeScriptCS.Core/Compilation/ModuleGraph.cs` | 781 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-020 | Build/Config | `src/TypeScriptCS.Core/CompilerVersion.cs` | 7 | not-reviewed | — | — | pending | main | queue |
| SRC-021 | Diagnostics | `src/TypeScriptCS.Core/Diagnostics/Diagnostic.cs` | 275 | not-reviewed | — | — | pending | main | queue |
| SRC-022 | Diagnostics | `src/TypeScriptCS.Core/Diagnostics/DiagnosticMessages.Generated.cs` | 2158 | not-reviewed | — | — | pending | main | queue |
| SRC-023 | Emit | `src/TypeScriptCS.Core/Emit/CodeWriter.cs` | 274 | not-reviewed | — | — | pending | main | queue |
| SRC-024 | Emit | `src/TypeScriptCS.Core/Emit/DeclarationEmitter.BindingPatterns.cs` | 198 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-025 | Emit | `src/TypeScriptCS.Core/Emit/DeclarationEmitter.Closure.cs` | 814 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-026 | Emit | `src/TypeScriptCS.Core/Emit/DeclarationEmitter.Inference.cs` | 3278 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-027 | Emit | `src/TypeScriptCS.Core/Emit/DeclarationEmitter.Serialization.cs` | 215 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-028 | Emit | `src/TypeScriptCS.Core/Emit/DeclarationEmitter.Visibility.cs` | 699 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-029 | Emit | `src/TypeScriptCS.Core/Emit/DeclarationEmitter.cs` | 3325 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-030 | Emit | `src/TypeScriptCS.Core/Emit/DeclarationType.cs` | 419 | not-reviewed | — | — | pending | main | queue |
| SRC-031 | Emit | `src/TypeScriptCS.Core/Emit/EnumConstantEvaluator.cs` | 367 | not-reviewed | — | — | pending | main | queue |
| SRC-032 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitOptions.cs` | 76 | not-reviewed | — | — | pending | main | queue |
| SRC-033 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.ClassFeatures.cs` | 2617 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-034 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Comments.cs` | 451 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-035 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Decorators.cs` | 876 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-036 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Helpers.cs` | 1129 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-037 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Jsx.Helpers.cs` | 751 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-038 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Jsx.cs` | 1848 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-039 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.LegacyTransforms.cs` | 1027 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-040 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.LogicalAssignments.cs` | 739 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-041 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Modules.cs` | 2220 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-042 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Namespace.cs` | 1473 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-043 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.ObjectRest.Assignment.cs` | 1505 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-044 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.ObjectRest.Flatten.cs` | 1636 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-045 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.ObjectRest.cs` | 620 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-046 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.OptionalChains.cs` | 2153 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-047 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.StandardDecorators.cs` | 4939 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-048 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.StaticBlocks.cs` | 304 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-049 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Using.cs` | 407 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-050 | Emit | `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.cs` | 5866 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-051 | Emit | `src/TypeScriptCS.Core/Emit/SourceMap/Base64Vlq.cs` | 86 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-052 | Emit | `src/TypeScriptCS.Core/Emit/SourceMap/SourceMapBuilder.cs` | 408 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-053 | Emit | `src/TypeScriptCS.Core/Emit/SourceMap/SourceMapRanges.cs` | 456 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-054 | Emit | `src/TypeScriptCS.Core/Emit/TypePrinter.cs` | 851 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-055 | Project | `src/TypeScriptCS.Core/Project/CompilerOptionValidator.cs` | 403 | not-reviewed | — | — | pending | main | queue |
| SRC-056 | Project | `src/TypeScriptCS.Core/Project/CompilerOptions.cs` | 308 | not-reviewed | — | — | pending | main | queue |
| SRC-057 | Project | `src/TypeScriptCS.Core/Project/ModuleFormat.cs` | 236 | not-reviewed | — | — | pending | main | queue |
| SRC-058 | Project | `src/TypeScriptCS.Core/Project/ModuleResolver.cs` | 1613 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-059 | Project | `src/TypeScriptCS.Core/Project/PackageJsonInfo.cs` | 173 | not-reviewed | — | — | pending | main | queue |
| SRC-060 | Project | `src/TypeScriptCS.Core/Project/PathUtilities.cs` | 90 | not-reviewed | — | — | pending | main | queue |
| SRC-061 | Project | `src/TypeScriptCS.Core/Project/ProjectLoader.Extends.cs` | 481 | not-reviewed | — | — | pending | main | queue |
| SRC-062 | Project | `src/TypeScriptCS.Core/Project/ProjectLoader.cs` | 1036 | not-reviewed | — | — | pending | main | queue |
| SRC-063 | Semantic | `src/TypeScriptCS.Core/Semantic/BundledLibraryLoader.cs` | 691 | not-reviewed | — | — | pending | main | queue |
| SRC-064 | Semantic | `src/TypeScriptCS.Core/Semantic/CheckFlags.cs` | 88 | not-reviewed | — | — | pending | main | queue |
| SRC-065 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.ClassDiagnostics.cs` | 2418 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-066 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Classes.Heritage.cs` | 928 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-067 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Classes.cs` | 8239 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-068 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Decorators.cs` | 1604 | not-reviewed | — | — | pending | main | queue |
| SRC-069 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.DestructuringAssignments.cs` | 357 | not-reviewed | — | — | pending | main | queue |
| SRC-070 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Enums.cs` | 689 | not-reviewed | — | — | pending | main | queue |
| SRC-071 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Flow.cs` | 8836 | in-progress | — | — | pending | flow-auditor | flow/narrowing whole-file pass started |
| SRC-072 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Grammar.cs` | 112 | not-reviewed | — | — | pending | main | queue |
| SRC-073 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Helpers.cs` | 11722 | in-progress | — | — | pending | relations-auditor | relations/cache/instantiation slices queued |
| SRC-074 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Jumps.cs` | 357 | in-progress | — | — | pending | flow-auditor | flow/narrowing whole-file pass started |
| SRC-075 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.Robustness.cs` | 693 | in-progress | — | — | pending | flow-auditor | flow/narrowing whole-file pass started |
| SRC-076 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.SuperCalls.cs` | 317 | not-reviewed | — | — | pending | main | queue |
| SRC-077 | Semantic | `src/TypeScriptCS.Core/Semantic/Checker.cs` | 25496 | in-progress | — | — | pending | relations-auditor | relations/cache/instantiation slices queued |
| SRC-078 | Semantic | `src/TypeScriptCS.Core/Semantic/DeferredTypes.cs` | 3601 | in-progress | — | — | pending | relations-auditor | relations/cache/instantiation slices queued |
| SRC-079 | Semantic | `src/TypeScriptCS.Core/Semantic/FlowFlags.cs` | 105 | in-progress | — | — | pending | flow-auditor | flow/narrowing whole-file pass started |
| SRC-080 | Semantic | `src/TypeScriptCS.Core/Semantic/InferencePriority.cs` | 144 | not-reviewed | — | — | pending | main | queue |
| SRC-081 | Semantic | `src/TypeScriptCS.Core/Semantic/ModuleBinder.Diagnostics.cs` | 415 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-082 | Semantic | `src/TypeScriptCS.Core/Semantic/ModuleBinder.StrictMode.cs` | 1579 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-083 | Semantic | `src/TypeScriptCS.Core/Semantic/ModuleBinder.cs` | 6019 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-084 | Semantic | `src/TypeScriptCS.Core/Semantic/ModuleSymbols.cs` | 301 | in-progress | — | — | pending | class-module-verifier | high-risk probes and source localization |
| SRC-085 | Semantic | `src/TypeScriptCS.Core/Semantic/NoInferType.cs` | 98 | not-reviewed | — | — | pending | main | queue |
| SRC-086 | Semantic | `src/TypeScriptCS.Core/Semantic/ObjectFlags.cs` | 97 | not-reviewed | — | — | pending | main | queue |
| SRC-087 | Semantic | `src/TypeScriptCS.Core/Semantic/ObjectFlagsClassifier.cs` | 174 | not-reviewed | — | — | pending | main | queue |
| SRC-088 | Semantic | `src/TypeScriptCS.Core/Semantic/RelationCache.cs` | 79 | in-progress | — | — | pending | relations-auditor | relations/cache/instantiation slices queued |
| SRC-089 | Semantic | `src/TypeScriptCS.Core/Semantic/RelationFlags.cs` | 104 | not-reviewed | — | — | pending | main | queue |
| SRC-090 | Semantic | `src/TypeScriptCS.Core/Semantic/SemanticDiagnosticContext.cs` | 44 | not-reviewed | — | — | pending | main | queue |
| SRC-091 | Semantic | `src/TypeScriptCS.Core/Semantic/SymbolFlags.cs` | 492 | not-reviewed | — | — | pending | main | queue |
| SRC-092 | Semantic | `src/TypeScriptCS.Core/Semantic/SymbolLinks.cs` | 131 | not-reviewed | — | — | pending | main | queue |
| SRC-093 | Semantic | `src/TypeScriptCS.Core/Semantic/Symbols.cs` | 1721 | not-reviewed | — | — | pending | main | queue |
| SRC-094 | Semantic | `src/TypeScriptCS.Core/Semantic/TemplateLiteralType.cs` | 1250 | not-reviewed | — | — | pending | main | queue |
| SRC-095 | Semantic | `src/TypeScriptCS.Core/Semantic/TsType.cs` | 14873 | in-progress | — | — | pending | relations-auditor | relations/cache/instantiation slices queued |
| SRC-096 | Semantic | `src/TypeScriptCS.Core/Semantic/TypeFlags.cs` | 442 | not-reviewed | — | — | pending | main | queue |
| SRC-097 | Semantic | `src/TypeScriptCS.Core/Semantic/TypeMapper.cs` | 770 | in-progress | — | — | pending | relations-auditor | relations/cache/instantiation slices queued |
| SRC-098 | Semantic | `src/TypeScriptCS.Core/Semantic/TypeResolver.cs` | 14975 | in-progress | — | — | pending | relations-auditor | relations/cache/instantiation slices queued |
| SRC-099 | Semantic | `src/TypeScriptCS.Core/Semantic/UnionOrIntersectionPropertyResolver.cs` | 789 | in-progress | — | — | pending | relations-auditor | relations/cache/instantiation slices queued |
| SRC-100 | Syntax/Text | `src/TypeScriptCS.Core/StringUtil/JsStringCodec.cs` | 284 | not-reviewed | — | — | pending | main | queue |
| SRC-101 | Syntax/Text | `src/TypeScriptCS.Core/StringUtil/JsStringLiteralDecoder.cs` | 297 | not-reviewed | — | — | pending | main | queue |
| SRC-102 | Syntax/Text | `src/TypeScriptCS.Core/Syntax/NodeFlags.cs` | 81 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-103 | Syntax/Text | `src/TypeScriptCS.Core/Syntax/Parser.cs` | 7511 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-104 | Syntax/Text | `src/TypeScriptCS.Core/Syntax/Scanner.cs` | 2090 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-105 | Syntax/Text | `src/TypeScriptCS.Core/Syntax/SyntaxKind.cs` | 680 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-106 | Syntax/Text | `src/TypeScriptCS.Core/Syntax/SyntaxListBuilder.cs` | 59 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-107 | Syntax/Text | `src/TypeScriptCS.Core/Syntax/SyntaxNodes.cs` | 1704 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-108 | Syntax/Text | `src/TypeScriptCS.Core/Syntax/Token.cs` | 28 | in-progress | — | — | pending | syntax-emit-auditor | syntax/emit whole-file pass started |
| SRC-109 | Syntax/Text | `src/TypeScriptCS.Core/Text/PositionMap.cs` | 123 | not-reviewed | — | — | pending | main | queue |
| SRC-110 | Syntax/Text | `src/TypeScriptCS.Core/Text/SourceText.cs` | 221 | not-reviewed | — | — | pending | main | queue |
| SRC-111 | Syntax/Text | `src/TypeScriptCS.Core/Text/SourceTextDecoder.cs` | 158 | not-reviewed | — | — | pending | main | queue |
| SRC-112 | Syntax/Text | `src/TypeScriptCS.Core/Text/TextSpan.cs` | 12 | not-reviewed | — | — | pending | main | queue |
| SRC-113 | Build/Config | `src/TypeScriptCS.Core/TypeScriptCS.Core.csproj` | 24 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-114 | Tools/Conformance | `tools/Conformance/Baseline.cs` | 534 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-115 | Tools/Conformance | `tools/Conformance/Common.cs` | 142 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-116 | Tools/Conformance | `tools/Conformance/ConformanceRunner.cs` | 2216 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-117 | Tools/Conformance | `tools/Conformance/Inventory.cs` | 183 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-118 | Tools/Conformance | `tools/Conformance/Manifest.cs` | 141 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-119 | Tools/Conformance | `tools/Conformance/Models.cs` | 560 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-120 | Tools/Conformance | `tools/Conformance/OfficialTestParser.cs` | 224 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-121 | Tools/Conformance | `tools/Conformance/Program.cs` | 820 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-122 | Tools/Conformance | `tools/Conformance/Provenance.cs` | 157 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-123 | Tools/Conformance | `tools/Conformance/RegressionGate.cs` | 845 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-124 | Tools/Conformance | `tools/Conformance/SelfChecks.cs` | 1096 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-125 | Tools/Conformance | `tools/Conformance/TestConfiguration.cs` | 604 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-126 | Tools/Conformance | `tools/Conformance/TypeScriptCS.Conformance.csproj` | 9 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-127 | Tools/Conformance | `tools/Conformance/heldout-v7.ps1` | 335 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-128 | Tools/Conformance | `tools/Conformance/heldout-v8.ps1` | 479 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-129 | Tools/Generators | `tools/Generators/Diagnostics/Program.cs` | 129 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-130 | Tools/Generators | `tools/Generators/Diagnostics/TypeScriptCS.Generators.Diagnostics.csproj` | 9 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-131 | Tools/Harness | `tools/Harness/Program.cs` | 865 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-132 | Tools/Harness | `tools/Harness/RobustnessCorpus.cs` | 659 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-133 | Tools/Harness | `tools/Harness/RobustnessOptions.cs` | 148 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-134 | Tools/Harness | `tools/Harness/RobustnessRunner.cs` | 853 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-135 | Tools/Harness | `tools/Harness/TypeScriptCS.Harness.csproj` | 9 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |
| SRC-136 | Build/Config | `upstream.lock.json` | 29 | not-reviewed | — | — | pending | main | correctness/verification or build path queued |

## Complete repository file registry

Every git-tracked file has a class and status below. Product and harness files link to their detailed row; tests are the regression corpus; frozen inputs, assets, workflows and release-facing files remain unchanged during this wave.

| Path | Lines | Class / status | Owner / reference |
| --- | ---: | --- | --- |
| `.gitattributes` | 9 | repository metadata: registered | wave-maintenance |
| `.github/workflows/ci.yml` | 47 | frozen workflow: frozen-input | workflow-frozen |
| `.github/workflows/release.yml` | 336 | frozen workflow: frozen-input | workflow-frozen |
| `.gitignore` | 13 | repository metadata: registered | wave-maintenance |
| `AGENTS.md` | 20 | repository metadata: registered | wave-maintenance |
| `CONTRIBUTING.md` | 79 | repository metadata: registered | wave-maintenance |
| `Directory.Build.props` | 21 | product source: not-reviewed | SRC-001 / main |
| `LICENSE` | 55 | repository metadata: registered | wave-maintenance |
| `README.md` | 223 | repository metadata: registered | wave-maintenance |
| `SECURITY.md` | 46 | repository metadata: registered | wave-maintenance |
| `STATE.md` | 90 | repository metadata: registered | wave-maintenance |
| `THIRD_PARTY_NOTICES.md` | 26 | repository metadata: registered | wave-maintenance |
| `TypeScriptCS.slnx` | 8 | product source: not-reviewed | SRC-002 / main |
| `assets/CASCADIA_CODE_LICENSE.txt` | 94 | frozen release asset: frozen-input | release-asset-frozen |
| `assets/icon-128.png` | binary | frozen release asset: frozen-input | release-asset-frozen |
| `assets/icon-256.png` | binary | frozen release asset: frozen-input | release-asset-frozen |
| `assets/icon-512.png` | binary | frozen release asset: frozen-input | release-asset-frozen |
| `assets/icon.png` | binary | frozen release asset: frozen-input | release-asset-frozen |
| `assets/icon.svg` | 247 | frozen release asset: frozen-input | release-asset-frozen |
| `benchmarks/conformance/heldout-20261223-stratified.json` | 667 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/heldout-20261224-stratified-v2.json` | 667 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/heldout-20261224-stratified-v3.json` | 667 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/heldout-20261224-stratified-v4.json` | 667 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/heldout-20261224-stratified-v5.json` | 667 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/heldout-20261224-stratified-v6.json` | 667 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/heldout-20261224-stratified-v7.json` | 865 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/heldout-20261225-stratified-v8.json` | 865 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/manifest.json` | 177 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave1-baseline.json` | 48 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave2-baseline.json` | 1273 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave2-summary.json` | 483 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave3-baseline.json` | 964 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave3-summary.json` | 953 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave4-baseline.json` | 921 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave4-summary.json` | 917 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave5-baseline.json` | 2995 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave5-summary.json` | 2143 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave6-baseline.json` | 2959 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/conformance/wave6-summary.json` | 2265 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/fixtures/smoke/src/generic.ts` | 3 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/fixtures/smoke/src/huge.ts` | 2 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/fixtures/smoke/src/index.ts` | 11 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/fixtures/smoke/tsconfig.json` | 14 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/configs/fp-ts/check.tsconfig.json` | 19 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/configs/fp-ts/emit.tsconfig.json` | 20 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/configs/ts-pattern/check.tsconfig.json` | 13 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/configs/ts-pattern/emit.tsconfig.json` | 14 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/configs/type-fest/check.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/configs/zod/check.tsconfig.json` | 25 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/configs/zod/emit.tsconfig.json` | 26 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/manifest.json` | 106 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/sources/fp-ts.json` | 630 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/sources/ts-pattern.json` | 115 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/sources/type-fest.json` | 1100 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261223/sources/zod.json` | 455 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/configs/class-transformer/check.tsconfig.json` | 18 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/configs/class-transformer/emit.tsconfig.json` | 21 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/configs/sonner/check.tsconfig.json` | 16 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/configs/sonner/emit.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/configs/tsdoc/check.tsconfig.json` | 16 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/configs/tsdoc/emit.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/configs/tsyringe/check.tsconfig.json` | 25 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/configs/tsyringe/emit.tsconfig.json` | 26 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/manifest.json` | 127 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/sources/class-transformer.json` | 185 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/sources/sonner.json` | 1190 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/sources/tsdoc.json` | 310 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r2/sources/tsyringe.json` | 365 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/configs/class-transformer/check.tsconfig.json` | 18 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/configs/class-transformer/emit.tsconfig.json` | 21 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/configs/sonner/check.tsconfig.json` | 16 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/configs/sonner/emit.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/configs/tsdoc/check.tsconfig.json` | 16 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/configs/tsdoc/emit.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/configs/tsyringe/check.tsconfig.json` | 25 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/configs/tsyringe/emit.tsconfig.json` | 26 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/manifest.json` | 131 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/sources/class-transformer.json` | 915 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/sources/sonner.json` | 1190 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/sources/tsdoc.json` | 310 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r3/sources/tsyringe.json` | 365 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/configs/cmdk/check.tsconfig.json` | 19 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/configs/cmdk/emit.tsconfig.json` | 20 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/configs/floating-ui/check.tsconfig.json` | 28 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/configs/floating-ui/emit.tsconfig.json` | 29 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/configs/is/check.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/configs/is/emit.tsconfig.json` | 18 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/configs/valtio/check.tsconfig.json` | 22 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/configs/valtio/emit.tsconfig.json` | 20 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/manifest.json` | 149 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/sources/cmdk.json` | 2975 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/sources/floating-ui.json` | 2015 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/sources/is.json` | 935 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224-r4/sources/valtio.json` | 590 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/configs/class-transformer/check.tsconfig.json` | 18 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/configs/class-transformer/emit.tsconfig.json` | 21 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/configs/sonner/check.tsconfig.json` | 14 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/configs/sonner/emit.tsconfig.json` | 15 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/configs/tsdoc/check.tsconfig.json` | 16 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/configs/tsdoc/emit.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/configs/tsyringe/check.tsconfig.json` | 25 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/configs/tsyringe/emit.tsconfig.json` | 26 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/manifest.json` | 126 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/sources/class-transformer.json` | 185 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/sources/sonner.json` | 635 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/sources/tsdoc.json` | 310 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261224/sources/tsyringe.json` | 365 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/README.md` | 190 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/configs/class-validator/check.tsconfig.json` | 18 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/configs/class-validator/emit.tsconfig.json` | 21 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/configs/ky/check.tsconfig.json` | 27 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/configs/ky/emit.tsconfig.json` | 30 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/configs/lit/check.tsconfig.json` | 41 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/configs/lit/emit.tsconfig.json` | 44 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/configs/react-hook-form/check.tsconfig.json` | 28 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/configs/react-hook-form/emit.tsconfig.json` | 29 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/manifest.json` | 137 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/sources/class-validator.json` | 7415 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/sources/ky.json` | 185 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/sources/lit.json` | 2375 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/sources/react-hook-form.json` | 855 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r5/summary.json` | 244 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/configs/hono/check.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/configs/hono/emit.tsconfig.json` | 20 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/configs/routing-controllers/check.tsconfig.json` | 18 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/configs/routing-controllers/emit.tsconfig.json` | 21 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/configs/ts-essentials/check.tsconfig.json` | 14 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/configs/ts-essentials/emit.tsconfig.json` | 17 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/configs/vue/check.tsconfig.json` | 31 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/configs/vue/emit.tsconfig.json` | 34 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/manifest.json` | 130 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/sources/hono.json` | 1410 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/sources/routing-controllers.json` | 16435 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/sources/ts-essentials.json` | 380 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `benchmarks/real-projects/20261225-r6/sources/vue.json` | 3080 | frozen benchmark/conformance input: frozen-input | frozen-oracle-input |
| `docs/architecture/phase-one.md` | 103 | documentation/reference: registered | wave-maintenance |
| `docs/architecture/text-model-decision.md` | 464 | documentation/reference: registered | wave-maintenance |
| `docs/architecture/tsgo-alignment-20261224.md` | 402 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0001-first-slice.md` | 79 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0002-runtime-modes.md` | 61 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0003-emitter-buffer-profile.md` | 48 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0004-official-conformance-wave1.md` | 58 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0005-official-conformance-wave2.md` | 193 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0006-official-conformance-wave3.md` | 47 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0007-official-conformance-wave4.md` | 42 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0008-official-conformance-wave5.md` | 253 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0009-syntax-performance-wave4.md` | 51 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0010-official-conformance-final-expanded.md` | 41 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0011-text-stringutil-hotpaths.md` | 194 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0012-scanner-hotpaths.md` | 224 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0013-overnight-alignment-rejections.md` | 39 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0014-overload-relation-existing-test-conflict.md` | 43 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0015-official-heldout-v6-and-performance-wave.md` | 175 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0016-v010-postrelease-correctness-wave.md` | 199 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0017-tscs-overnight-correctness-verification-and-performance.md` | 447 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0018-tscs-structural-performance-sprint.md` | 340 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0019-tscs-correctness-wave.md` | 114 | documentation/reference: registered | wave-maintenance |
| `docs/history/experiments/0020-tscs-incremental-watch-lsp.md` | 107 | documentation/reference: registered | wave-maintenance |
| `docs/history/index.md` | 101 | documentation/reference: registered | wave-maintenance |
| `docs/history/logs/20261222-overnight-goal.md` | 142 | documentation/reference: registered | wave-maintenance |
| `docs/history/logs/20261223-six-hour-continuation.md` | 341 | documentation/reference: registered | wave-maintenance |
| `docs/history/logs/20261225-correctness-goal.md` | 641 | documentation/reference: registered | wave-maintenance |
| `docs/history/logs/20261225-nightly-tscs-goal.md` | 154 | documentation/reference: registered | wave-maintenance |
| `docs/history/logs/20261225-performance-sprint.md` | 84 | documentation/reference: registered | wave-maintenance |
| `docs/releases/v0.3.0.md` | 28 | documentation/reference: registered | wave-maintenance |
| `docs/releases/v0.3.1.md` | 29 | documentation/reference: registered | wave-maintenance |
| `docs/research/benchmark-design.md` | 65 | documentation/reference: registered | wave-maintenance |
| `docs/research/checker-gap-map.md` | 383 | documentation/reference: registered | wave-maintenance |
| `docs/research/conformance-regression-gate.md` | 251 | documentation/reference: registered | wave-maintenance |
| `docs/research/conformance-runner.md` | 245 | documentation/reference: registered | wave-maintenance |
| `docs/research/extra-probes.md` | 99 | documentation/reference: registered | wave-maintenance |
| `docs/research/remaining-gaps-20261224.md` | 88 | documentation/reference: registered | wave-maintenance |
| `docs/research/remaining-gaps-20261225.md` | 145 | documentation/reference: registered | wave-maintenance |
| `eng/benchmark.ps1` | 33 | product source: not-reviewed | SRC-003 / main |
| `eng/bootstrap-oracle.ps1` | 52 | product source: not-reviewed | SRC-004 / main |
| `eng/competitor-bench.ps1` | 1803 | product source: not-reviewed | SRC-005 / main |
| `eng/conformance.ps1` | 188 | product source: not-reviewed | SRC-006 / main |
| `eng/generate-diagnostics.ps1` | 14 | product source: not-reviewed | SRC-007 / main |
| `eng/profile.ps1` | 67 | product source: not-reviewed | SRC-008 / main |
| `eng/real-projects.ps1` | 1305 | product source: not-reviewed | SRC-009 / main |
| `eng/verify.ps1` | 24 | product source: not-reviewed | SRC-010 / main |
| `eng/vscode-check.ps1` | 804 | product source: not-reviewed | SRC-011 / main |
| `global.json` | 7 | product source: not-reviewed | SRC-012 / main |
| `src/TypeScriptCS.Cli/Program.cs` | 581 | product source: not-reviewed | SRC-013 / main |
| `src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj` | 28 | product source: not-reviewed | SRC-014 / main |
| `src/TypeScriptCS.Core/Bundled/BundledLibs.cs` | 49 | product source: not-reviewed | SRC-015 / main |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.d.ts` | 20 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.decorators.d.ts` | 382 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.decorators.legacy.d.ts` | 20 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.dom.asynciterable.d.ts` | 18 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.dom.d.ts` | 45125 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.dom.iterable.d.ts` | 18 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.collection.d.ts` | 159 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.core.d.ts` | 595 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.d.ts` | 26 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.generator.d.ts` | 75 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.iterable.d.ts` | 603 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.promise.d.ts` | 79 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.proxy.d.ts` | 126 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.reflect.d.ts` | 142 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.symbol.d.ts` | 44 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2015.symbol.wellknown.d.ts` | 324 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2016.array.include.d.ts` | 114 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2016.d.ts` | 19 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2016.full.d.ts` | 21 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2016.intl.d.ts` | 29 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.arraybuffer.d.ts` | 19 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.d.ts` | 24 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.date.d.ts` | 29 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.full.d.ts` | 21 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.intl.d.ts` | 42 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.object.d.ts` | 47 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.sharedmemory.d.ts` | 133 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.string.d.ts` | 47 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2017.typedarrays.d.ts` | 51 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2018.asyncgenerator.d.ts` | 75 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2018.asynciterable.d.ts` | 51 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2018.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2018.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2018.intl.d.ts` | 80 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2018.promise.d.ts` | 28 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2018.regexp.d.ts` | 35 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2019.array.d.ts` | 77 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2019.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2019.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2019.intl.d.ts` | 21 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2019.object.d.ts` | 31 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2019.string.d.ts` | 35 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2019.symbol.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.bigint.d.ts` | 763 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.d.ts` | 25 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.date.d.ts` | 40 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.intl.d.ts` | 471 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.number.d.ts` | 26 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.promise.d.ts` | 45 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.sharedmemory.d.ts` | 97 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.string.d.ts` | 42 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2020.symbol.wellknown.d.ts` | 39 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2021.d.ts` | 21 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2021.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2021.intl.d.ts` | 164 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2021.promise.d.ts` | 46 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2021.string.d.ts` | 31 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2021.weakref.d.ts` | 76 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2022.array.d.ts` | 119 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2022.d.ts` | 23 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2022.error.d.ts` | 73 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2022.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2022.intl.d.ts` | 143 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2022.object.d.ts` | 24 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2022.regexp.d.ts` | 37 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2022.string.d.ts` | 23 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2023.array.d.ts` | 922 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2023.collection.d.ts` | 19 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2023.d.ts` | 20 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2023.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2023.intl.d.ts` | 62 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.arraybuffer.d.ts` | 63 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.collection.d.ts` | 27 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.d.ts` | 24 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.object.d.ts` | 27 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.promise.d.ts` | 33 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.regexp.d.ts` | 23 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.sharedmemory.d.ts` | 66 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2024.string.d.ts` | 27 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2025.collection.d.ts` | 94 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2025.d.ts` | 23 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2025.float16.d.ts` | 443 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2025.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2025.intl.d.ts` | 200 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2025.iterator.d.ts` | 146 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2025.promise.d.ts` | 32 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es2025.regexp.d.ts` | 30 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es5.d.ts` | 4599 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.es6.d.ts` | 21 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.array.d.ts` | 33 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.collection.d.ts` | 47 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.d.ts` | 27 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.date.d.ts` | 21 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.decorators.d.ts` | 26 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.disposable.d.ts` | 191 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.error.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.full.d.ts` | 22 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.intl.d.ts` | 107 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.sharedmemory.d.ts` | 23 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.temporal.d.ts` | 485 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.esnext.typedarrays.d.ts` | 90 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.scripthost.d.ts` | 320 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.webworker.asynciterable.d.ts` | 18 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.webworker.d.ts` | 15606 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.webworker.importscripts.d.ts` | 21 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Bundled/Libs/lib.webworker.iterable.d.ts` | 18 | vendored TypeScript library: frozen-input | frozen-vendored |
| `src/TypeScriptCS.Core/Compilation/Compilation.cs` | 1754 | product source: not-reviewed | SRC-016 / main |
| `src/TypeScriptCS.Core/Compilation/CompilerExitCodes.cs` | 27 | product source: not-reviewed | SRC-017 / main |
| `src/TypeScriptCS.Core/Compilation/ExternalHelperDiagnostics.cs` | 530 | product source: not-reviewed | SRC-018 / main |
| `src/TypeScriptCS.Core/Compilation/ModuleGraph.cs` | 781 | product source: in-progress | SRC-019 / class-module-verifier |
| `src/TypeScriptCS.Core/CompilerVersion.cs` | 7 | product source: not-reviewed | SRC-020 / main |
| `src/TypeScriptCS.Core/Diagnostics/Diagnostic.cs` | 275 | product source: not-reviewed | SRC-021 / main |
| `src/TypeScriptCS.Core/Diagnostics/DiagnosticMessages.Generated.cs` | 2158 | product source: not-reviewed | SRC-022 / main |
| `src/TypeScriptCS.Core/Emit/CodeWriter.cs` | 274 | product source: not-reviewed | SRC-023 / main |
| `src/TypeScriptCS.Core/Emit/DeclarationEmitter.BindingPatterns.cs` | 198 | product source: in-progress | SRC-024 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/DeclarationEmitter.Closure.cs` | 814 | product source: in-progress | SRC-025 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/DeclarationEmitter.Inference.cs` | 3278 | product source: in-progress | SRC-026 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/DeclarationEmitter.Serialization.cs` | 215 | product source: in-progress | SRC-027 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/DeclarationEmitter.Visibility.cs` | 699 | product source: in-progress | SRC-028 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/DeclarationEmitter.cs` | 3325 | product source: in-progress | SRC-029 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/DeclarationType.cs` | 419 | product source: not-reviewed | SRC-030 / main |
| `src/TypeScriptCS.Core/Emit/EnumConstantEvaluator.cs` | 367 | product source: not-reviewed | SRC-031 / main |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitOptions.cs` | 76 | product source: not-reviewed | SRC-032 / main |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.ClassFeatures.cs` | 2617 | product source: in-progress | SRC-033 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Comments.cs` | 451 | product source: in-progress | SRC-034 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Decorators.cs` | 876 | product source: in-progress | SRC-035 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Helpers.cs` | 1129 | product source: in-progress | SRC-036 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Jsx.Helpers.cs` | 751 | product source: in-progress | SRC-037 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Jsx.cs` | 1848 | product source: in-progress | SRC-038 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.LegacyTransforms.cs` | 1027 | product source: in-progress | SRC-039 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.LogicalAssignments.cs` | 739 | product source: in-progress | SRC-040 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Modules.cs` | 2220 | product source: in-progress | SRC-041 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Namespace.cs` | 1473 | product source: in-progress | SRC-042 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.ObjectRest.Assignment.cs` | 1505 | product source: in-progress | SRC-043 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.ObjectRest.Flatten.cs` | 1636 | product source: in-progress | SRC-044 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.ObjectRest.cs` | 620 | product source: in-progress | SRC-045 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.OptionalChains.cs` | 2153 | product source: in-progress | SRC-046 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.StandardDecorators.cs` | 4939 | product source: in-progress | SRC-047 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.StaticBlocks.cs` | 304 | product source: in-progress | SRC-048 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.Using.cs` | 407 | product source: in-progress | SRC-049 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/JavaScriptEmitter.cs` | 5866 | product source: in-progress | SRC-050 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/SourceMap/Base64Vlq.cs` | 86 | product source: in-progress | SRC-051 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/SourceMap/SourceMapBuilder.cs` | 408 | product source: in-progress | SRC-052 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/SourceMap/SourceMapRanges.cs` | 456 | product source: in-progress | SRC-053 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Emit/TypePrinter.cs` | 851 | product source: in-progress | SRC-054 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Project/CompilerOptionValidator.cs` | 403 | product source: not-reviewed | SRC-055 / main |
| `src/TypeScriptCS.Core/Project/CompilerOptions.cs` | 308 | product source: not-reviewed | SRC-056 / main |
| `src/TypeScriptCS.Core/Project/ModuleFormat.cs` | 236 | product source: not-reviewed | SRC-057 / main |
| `src/TypeScriptCS.Core/Project/ModuleResolver.cs` | 1613 | product source: in-progress | SRC-058 / class-module-verifier |
| `src/TypeScriptCS.Core/Project/PackageJsonInfo.cs` | 173 | product source: not-reviewed | SRC-059 / main |
| `src/TypeScriptCS.Core/Project/PathUtilities.cs` | 90 | product source: not-reviewed | SRC-060 / main |
| `src/TypeScriptCS.Core/Project/ProjectLoader.Extends.cs` | 481 | product source: not-reviewed | SRC-061 / main |
| `src/TypeScriptCS.Core/Project/ProjectLoader.cs` | 1036 | product source: not-reviewed | SRC-062 / main |
| `src/TypeScriptCS.Core/Semantic/BundledLibraryLoader.cs` | 691 | product source: not-reviewed | SRC-063 / main |
| `src/TypeScriptCS.Core/Semantic/CheckFlags.cs` | 88 | product source: not-reviewed | SRC-064 / main |
| `src/TypeScriptCS.Core/Semantic/Checker.ClassDiagnostics.cs` | 2418 | product source: in-progress | SRC-065 / class-module-verifier |
| `src/TypeScriptCS.Core/Semantic/Checker.Classes.Heritage.cs` | 928 | product source: in-progress | SRC-066 / class-module-verifier |
| `src/TypeScriptCS.Core/Semantic/Checker.Classes.cs` | 8239 | product source: in-progress | SRC-067 / class-module-verifier |
| `src/TypeScriptCS.Core/Semantic/Checker.Decorators.cs` | 1604 | product source: not-reviewed | SRC-068 / main |
| `src/TypeScriptCS.Core/Semantic/Checker.DestructuringAssignments.cs` | 357 | product source: not-reviewed | SRC-069 / main |
| `src/TypeScriptCS.Core/Semantic/Checker.Enums.cs` | 689 | product source: not-reviewed | SRC-070 / main |
| `src/TypeScriptCS.Core/Semantic/Checker.Flow.cs` | 8836 | product source: in-progress | SRC-071 / flow-auditor |
| `src/TypeScriptCS.Core/Semantic/Checker.Grammar.cs` | 112 | product source: not-reviewed | SRC-072 / main |
| `src/TypeScriptCS.Core/Semantic/Checker.Helpers.cs` | 11722 | product source: in-progress | SRC-073 / relations-auditor |
| `src/TypeScriptCS.Core/Semantic/Checker.Jumps.cs` | 357 | product source: in-progress | SRC-074 / flow-auditor |
| `src/TypeScriptCS.Core/Semantic/Checker.Robustness.cs` | 693 | product source: in-progress | SRC-075 / flow-auditor |
| `src/TypeScriptCS.Core/Semantic/Checker.SuperCalls.cs` | 317 | product source: not-reviewed | SRC-076 / main |
| `src/TypeScriptCS.Core/Semantic/Checker.cs` | 25496 | product source: in-progress | SRC-077 / relations-auditor |
| `src/TypeScriptCS.Core/Semantic/DeferredTypes.cs` | 3601 | product source: in-progress | SRC-078 / relations-auditor |
| `src/TypeScriptCS.Core/Semantic/FlowFlags.cs` | 105 | product source: in-progress | SRC-079 / flow-auditor |
| `src/TypeScriptCS.Core/Semantic/InferencePriority.cs` | 144 | product source: not-reviewed | SRC-080 / main |
| `src/TypeScriptCS.Core/Semantic/ModuleBinder.Diagnostics.cs` | 415 | product source: in-progress | SRC-081 / class-module-verifier |
| `src/TypeScriptCS.Core/Semantic/ModuleBinder.StrictMode.cs` | 1579 | product source: in-progress | SRC-082 / class-module-verifier |
| `src/TypeScriptCS.Core/Semantic/ModuleBinder.cs` | 6019 | product source: in-progress | SRC-083 / class-module-verifier |
| `src/TypeScriptCS.Core/Semantic/ModuleSymbols.cs` | 301 | product source: in-progress | SRC-084 / class-module-verifier |
| `src/TypeScriptCS.Core/Semantic/NoInferType.cs` | 98 | product source: not-reviewed | SRC-085 / main |
| `src/TypeScriptCS.Core/Semantic/ObjectFlags.cs` | 97 | product source: not-reviewed | SRC-086 / main |
| `src/TypeScriptCS.Core/Semantic/ObjectFlagsClassifier.cs` | 174 | product source: not-reviewed | SRC-087 / main |
| `src/TypeScriptCS.Core/Semantic/RelationCache.cs` | 79 | product source: in-progress | SRC-088 / relations-auditor |
| `src/TypeScriptCS.Core/Semantic/RelationFlags.cs` | 104 | product source: not-reviewed | SRC-089 / main |
| `src/TypeScriptCS.Core/Semantic/SemanticDiagnosticContext.cs` | 44 | product source: not-reviewed | SRC-090 / main |
| `src/TypeScriptCS.Core/Semantic/SymbolFlags.cs` | 492 | product source: not-reviewed | SRC-091 / main |
| `src/TypeScriptCS.Core/Semantic/SymbolLinks.cs` | 131 | product source: not-reviewed | SRC-092 / main |
| `src/TypeScriptCS.Core/Semantic/Symbols.cs` | 1721 | product source: not-reviewed | SRC-093 / main |
| `src/TypeScriptCS.Core/Semantic/TemplateLiteralType.cs` | 1250 | product source: not-reviewed | SRC-094 / main |
| `src/TypeScriptCS.Core/Semantic/TsType.cs` | 14873 | product source: in-progress | SRC-095 / relations-auditor |
| `src/TypeScriptCS.Core/Semantic/TypeFlags.cs` | 442 | product source: not-reviewed | SRC-096 / main |
| `src/TypeScriptCS.Core/Semantic/TypeMapper.cs` | 770 | product source: in-progress | SRC-097 / relations-auditor |
| `src/TypeScriptCS.Core/Semantic/TypeResolver.cs` | 14975 | product source: in-progress | SRC-098 / relations-auditor |
| `src/TypeScriptCS.Core/Semantic/UnionOrIntersectionPropertyResolver.cs` | 789 | product source: in-progress | SRC-099 / relations-auditor |
| `src/TypeScriptCS.Core/StringUtil/JsStringCodec.cs` | 284 | product source: not-reviewed | SRC-100 / main |
| `src/TypeScriptCS.Core/StringUtil/JsStringLiteralDecoder.cs` | 297 | product source: not-reviewed | SRC-101 / main |
| `src/TypeScriptCS.Core/Syntax/NodeFlags.cs` | 81 | product source: in-progress | SRC-102 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Syntax/Parser.cs` | 7511 | product source: in-progress | SRC-103 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Syntax/Scanner.cs` | 2090 | product source: in-progress | SRC-104 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Syntax/SyntaxKind.cs` | 680 | product source: in-progress | SRC-105 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Syntax/SyntaxListBuilder.cs` | 59 | product source: in-progress | SRC-106 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Syntax/SyntaxNodes.cs` | 1704 | product source: in-progress | SRC-107 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Syntax/Token.cs` | 28 | product source: in-progress | SRC-108 / syntax-emit-auditor |
| `src/TypeScriptCS.Core/Text/PositionMap.cs` | 123 | product source: not-reviewed | SRC-109 / main |
| `src/TypeScriptCS.Core/Text/SourceText.cs` | 221 | product source: not-reviewed | SRC-110 / main |
| `src/TypeScriptCS.Core/Text/SourceTextDecoder.cs` | 158 | product source: not-reviewed | SRC-111 / main |
| `src/TypeScriptCS.Core/Text/TextSpan.cs` | 12 | product source: not-reviewed | SRC-112 / main |
| `src/TypeScriptCS.Core/TypeScriptCS.Core.csproj` | 24 | product source: not-reviewed | SRC-113 / main |
| `tests/TypeScriptCS.Tests/AliasedArrayNarrowingRegressionTests.cs` | 83 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AliasedTypeGuardNarrowingWaveTests.cs` | 59 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AllowImportingTsExtensionsWaveTests.cs` | 84 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AmbientModuleNamespaceScopeRegressionTests.cs` | 112 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AmbientModuleResolutionTests.cs` | 72 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AnyTypePredicateNarrowingRegressionTests.cs` | 147 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ArgumentMissingPropertyDiagnosticWaveTests.cs` | 46 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ArrayIsArrayNegativeNarrowingRegressionTests.cs` | 168 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AssertThisNarrowingRegressionTests.cs` | 212 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AssertionWeakObjectRegressionTests.cs` | 80 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AssignmentTypeNarrowingWaveTests.cs` | 71 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AsyncGenericEmptyReturnRegressionTests.cs` | 64 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AsyncMethodReturnedObjectLiteralInferenceTests.cs` | 54 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AsyncReturnWave4Tests.cs` | 89 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AwaitIntersectionRegressionTests.cs` | 111 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AwaitOperandContextRegressionTests.cs` | 39 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/AwaitUnwrapWaveTests.cs` | 48 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/BundledLibsTests.cs` | 30 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CallConstructAssignmentWaveTests.cs` | 31 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CallableUnionSubtypeReductionRegressionTests.cs` | 123 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CanonicalInferenceRegressionTests.cs` | 36 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CapturedBranchAssignmentTests.cs` | 27 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CheckFlagsAlignmentTests.cs` | 112 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CheckerDeepRecursionWaveTests.cs` | 98 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CheckerFuzzRobustnessTests.cs` | 137 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CircularInlineMappedTupleDepthRegressionTests.cs` | 44 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CircularSimplifyingConditionalRegressionTests.cs` | 62 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassFunctionMergeWave11Tests.cs` | 154 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassMemberVisibilityRelationRegressionTests.cs` | 289 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassPrivateFieldDiagnosticsWaveTests.cs` | 188 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassPropertyInitializerThisContextTests.cs` | 54 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassStaticBlockParserWaveTests.cs` | 39 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassStaticBlockWaveTests.cs` | 208 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassTransformerGenericWaveTests.cs` | 109 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassTransformerResidualWaveTests.cs` | 185 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassTransformerSemanticsRegressionTests.cs` | 233 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ClassValidatorLegacyDecoratorWaveTests.cs` | 174 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CmdkGenericWaveTests.cs` | 188 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CmdkResidualWaveTests.cs` | 211 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CodeWriterTests.cs` | 35 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CommaConditionNarrowingRegressionTests.cs` | 29 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CommonJsEnumExportWaveTests.cs` | 36 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CommonJsImportElisionWaveTests.cs` | 54 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CompilationTests.cs` | 150 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ComputedEnumMemberPropertyKeyRegressionTests.cs` | 56 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ComputedIndexContextWaveTests.cs` | 59 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ComputedKeyDeclarationSerializationTests.cs` | 213 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ComputedObjectLiteralKeyRegressionTests.cs` | 50 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConditionalEmitLayoutRegressionTests.cs` | 50 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConditionalInferUnionRegressionTests.cs` | 99 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConditionalTruthinessRegressionTests.cs` | 31 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConstArrayTupleAssertionRegressionTests.cs` | 76 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConstTupleUnionContextualCallbackRegressionTests.cs` | 57 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConstructSignatureVoidReturnTests.cs` | 35 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConstructorOverloadResolutionRegressionTests.cs` | 284 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConstructorParametersUtilityTypeRegressionTests.cs` | 49 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ConstructorTypeArgumentAndGeneratorReturnWaveTests.cs` | 81 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextFlowWave2Tests.cs` | 172 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextFlowWave3Tests.cs` | 110 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualArrowReturnWave11Tests.cs` | 134 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualConstRegressionTests.cs` | 162 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualDefaultParameterRegressionTests.cs` | 119 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualExpressionRegistrationStabilityWaveTests.cs` | 200 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualFlowOverloadWaveTests.cs` | 281 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualGenericInstantiationRegressionTests.cs` | 133 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualMembersWave4Tests.cs` | 293 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualReturnWideningWave11Tests.cs` | 38 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ContextualTypePropagationRegressionTests.cs` | 299 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ControlResolverInferenceRegressionTests.cs` | 142 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CrossModuleClassMethodOverloadRegressionTests.cs` | 101 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/CrossModuleReturnInferenceRegressionTests.cs` | 81 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationComputedProbeTests.cs` | 122 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationDirWaveTests.cs` | 79 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationEmitterAdvancedTests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationEmitterHour2Tests.cs` | 162 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationEmitterPrecisionTests.cs` | 92 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationEmitterVariableAllocationWaveTests.cs` | 71 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationInferenceWave7Tests.cs` | 103 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationPortabilityWaveTests.cs` | 224 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationProbeWaveTests.cs` | 170 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclarationWave6Tests.cs` | 433 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclareGlobalModuleScopeRegressionTests.cs` | 105 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclareGlobalNameCollisionTests.cs` | 20 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeclaredAndArrayMemberRegressionTests.cs` | 55 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DecoratorMetadataImportElisionWaveTests.cs` | 77 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DecoratorSemanticWaveTests.cs` | 95 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DecoratorTypeParameterScopeRegressionTests.cs` | 28 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeepImportChainRegressionTests.cs` | 99 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DeepParenthesisParsingWaveTests.cs` | 54 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DefaultFunctionOverloadRegressionTests.cs` | 85 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DefaultParameterAndInitializerFlowRegressionTests.cs` | 242 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DefaultTypeExportWaveTests.cs` | 132 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DefiniteAssignmentAndNarrowingWaveTests.cs` | 181 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DestructuredIntersectionFlowRegressionTests.cs` | 50 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DiagnosticDirectiveTests.cs` | 41 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DiagnosticMessagesTests.cs` | 33 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DomAccessorReadonlyTests.cs` | 18 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DottedNamespaceWave12Tests.cs` | 323 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/DynamicImportTypeRegressionTests.cs` | 263 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EitherAliasRelationWave11Tests.cs` | 40 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EitherOptionUnionAccessRegressionTests.cs` | 38 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ElementTypeMappedConditionalRegressionTests.cs` | 131 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EmitAllocationRegressionTests.cs` | 103 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EmitBufferAndScannerRegressionTests.cs` | 211 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EmitCommentFidelityWaveTests.cs` | 204 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EmitLineBreakAndOverloadWaveTests.cs` | 104 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EmitPathOptimizationTests.cs` | 158 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EmitterCommentFormattingWaveTests.cs` | 134 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EmitterDeepRecursionWaveTests.cs` | 49 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EmptyImportClauseWaveTests.cs` | 59 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EnumConditionTruthinessWaveTests.cs` | 47 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EnumEmitterWaveTests.cs` | 263 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EnumSemanticWaveTests.cs` | 320 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EnumSwitchExhaustivenessRegressionTests.cs` | 294 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/Es5LibraryFeatureDiagnosticsRegressionTests.cs` | 72 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/EvolvingArrayInferenceRegressionTests.cs` | 105 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExcessiveDepthDiagnosticsRegressionTests.cs` | 70 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExploratoryV9ClassDiagnosticsRegressionTests.cs` | 279 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExploratoryV9ControlFlowRegressionTests.cs` | 207 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExploratoryV9GrammarRegressionTests.cs` | 325 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExploratoryV9JsxRegressionTests.cs` | 140 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExploratoryV9TypeDiagnosticsRegressionTests.cs` | 145 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExportBindingPatternWaveTests.cs` | 77 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExportEqualsNamespaceTypeWaveTests.cs` | 69 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ExtendContextualTypingRegressionTests.cs` | 121 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FieldErrorsRecordNeverRegressionTests.cs` | 95 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FloatingArrowInheritanceRegressionTests.cs` | 133 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FloatingUiMethodBodyWaveTests.cs` | 173 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FloatingUiUnionInferenceWaveTests.cs` | 253 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FlowBooleanLiteralWaveTests.cs` | 272 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FlowCapturedDefiniteAssignmentWaveTests.cs` | 53 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FlowDiscriminantWave4Tests.cs` | 258 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FlowFlagsAlignmentTests.cs` | 77 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FlowNarrowingWave7Tests.cs` | 151 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FlowResidualWave8Tests.cs` | 64 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FlowWhileNarrowingTests.cs` | 24 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ForInNarrowingRegressionTests.cs` | 86 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ForLoopFlowRegressionTests.cs` | 53 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ForOfIterableDiagnosticWaveTests.cs` | 35 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ForOfIterableElementWaveTests.cs` | 80 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FormModeLiteralInferenceRegressionTests.cs` | 94 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FpTsConstructorContextWave8Tests.cs` | 38 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FpTsEmitPrecisionWaveTests.cs` | 142 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FpTsGenericSignatureWaveTests.cs` | 141 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FpTsOrderingWave5Tests.cs` | 96 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FpTsOverloadWave7Tests.cs` | 119 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FpTsResidualWave11Tests.cs` | 324 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FpTsResidualWave8Tests.cs` | 113 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FunctionExpandoRegressionTests.cs` | 29 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FunctionInterfaceAssignabilityRegressionTests.cs` | 103 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FunctionLikeObjectMemberWaveTests.cs` | 63 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FunctionLiteralReturnInferenceRegressionTests.cs` | 125 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/FunctionObjectAssignabilityTests.cs` | 28 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericAliasDiagnosticTraceTests.cs` | 137 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericConstraintRegressionsTests.cs` | 65 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericFormValuesInferenceRegressionTests.cs` | 125 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericFunctionConstraintCallRegressionTests.cs` | 46 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericInferenceWave11Tests.cs` | 208 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericInferenceWave3Tests.cs` | 308 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericPrivateIndexedAccessWaveTests.cs` | 72 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericRestTupleInferenceRegressionTests.cs` | 56 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericRuleValueInferenceRegressionTests.cs` | 99 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericTupleRestProjectionRegressionTests.cs` | 45 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericTypeAssertionConstraintWaveTests.cs` | 105 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GenericUnionConstraintInferenceTests.cs` | 137 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GlobalNamespaceAugmentationWaveTests.cs` | 104 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GlobalThisPropertyNarrowingRegressionTests.cs` | 18 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/GrammarDiagnosticsAfterParseRecoveryWaveTests.cs` | 92 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutDecoratorGrammarWaveTests.cs` | 204 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutDiagnosticWideningWaveTests.cs` | 123 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutExportEqualsMappedPropertyTests.cs` | 67 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutFollowupRegressionTests.cs` | 78 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutModuleGrammarWaveTests.cs` | 217 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutModuleWaveTests.cs` | 44 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutNamespaceAndCircularConditionalRegressionTests.cs` | 83 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutNamespaceClassScopeTests.cs` | 52 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutNodeInteropWaveTests.cs` | 51 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutParserWaveTests.cs` | 59 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutResidualWaveTests.cs` | 166 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutTypeResidualWaveTests.cs` | 403 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV3ParserWaveTests.cs` | 211 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV4ClassDiagnosticsWaveTests.cs` | 338 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV4DecoratorScopeWaveTests.cs` | 158 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV4GrammarDiagnosticsWaveTests.cs` | 239 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5AbstractInstantiationRegressionTests.cs` | 150 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5AwaitUnaryParserRegressionTests.cs` | 155 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5BooleanBitwiseOperatorRegressionTests.cs` | 132 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5ContextualCallbackRegressionTests.cs` | 31 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5ControlFlowNarrowingRegressionTests.cs` | 107 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5DecoratorAndExponentiationRegressionTests.cs` | 177 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5DecoratorGrammarRegressionTests.cs` | 89 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5DecoratorUsedBeforeDeclarationRegressionTests.cs` | 163 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5FlowTypeGuardRegressionTests.cs` | 113 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5JsxResidualRegressionTests.cs` | 176 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5MappedTypeRegressionTests.cs` | 150 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5MappedTypeRelationsRegressionTests.cs` | 197 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5NoInferRegressionTests.cs` | 153 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5NullableInferenceRegressionTests.cs` | 117 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5ParameterPropertyBindingPatternRegressionTests.cs` | 80 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5ParserRecoveryRegressionTests.cs` | 91 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5SyntaxGrammarRegressionTests.cs` | 119 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV5TypePredicateRecoveryRegressionTests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6ClassAndReturnFlowRegressionTests.cs` | 250 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6ClassComputedNameRegressionTests.cs` | 25 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6ControlFlowRegressionTests.cs` | 53 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6ControlFlowResidualRegressionTests.cs` | 265 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6GenericInferenceResidualRegressionTests.cs` | 72 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6IntersectionInferenceRegressionTests.cs` | 45 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6JsxClassMemberRegressionTests.cs` | 142 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6ModuleBinderRegressionTests.cs` | 115 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6ParserGrammarRegressionTests.cs` | 54 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6PrivateNameDeclarationRegressionTests.cs` | 146 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6ProtoAssignmentRegressionTests.cs` | 67 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6StrictModeRegressionTests.cs` | 159 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6TypeRelationDiagnosticsRegressionTests.cs` | 67 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV6YieldDelegationRegressionTests.cs` | 39 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7AccessorConstructorInferenceTests.cs` | 149 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7AssertionTypeParameterTests.cs` | 31 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7CallSignatureInheritanceTests.cs` | 184 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7CapturedUnassignedTests.cs` | 80 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7ClassAccessorVisibilityTests.cs` | 53 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7ClassHeritageConstructorTests.cs` | 30 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7ClassHeritageCycleTests.cs` | 198 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7DeclarationBindingUnusedTests.cs` | 216 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7EmptyTupleIndexRegressionTests.cs` | 30 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7ImportAttributesRegressionTests.cs` | 312 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7IntersectionUnionNarrowingTests.cs` | 59 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7JsxContextualTypingTests.cs` | 181 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7LegacyDecoratorGlobalTypesTests.cs` | 71 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7MappedTupleRelationTests.cs` | 136 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7MergedExportConsistencyTests.cs` | 51 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7NestedSameShapeTupleRegressionTests.cs` | 80 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7NonNullAssertionTests.cs` | 24 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7OperatorAndTypeQueryTests.cs` | 138 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7ParserRecoveryTests.cs` | 113 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7PartialTypePredicateTests.cs` | 40 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7StandardDecoratorGrammarTests.cs` | 27 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7StrictReservedIdentifierTests.cs` | 40 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7SuperCallThisOrderTests.cs` | 46 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV7TypeQueryParameterTests.cs` | 30 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8AbstractOverloadImplementationTests.cs` | 50 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8ClassHeritageTypeArgumentTests.cs` | 223 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8ConditionalEqualityAndJsxTests.cs` | 293 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8DeclarationSerializationDiagnosticsTests.cs` | 124 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8DecoratorComputedMethodTests.cs` | 54 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8DecoratorGrammarRegressionTests.cs` | 31 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8ImportHelpersDiagnosticsTests.cs` | 244 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8InferTypesDiagnosticsTests.cs` | 142 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8JsxEmptyPropsChildrenTests.cs` | 50 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8MappedTypeRelationRegressionTests.cs` | 74 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8NoLibGlobalTypesTests.cs` | 37 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8NodeNextRootedFixturesTests.cs` | 501 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8PrivateIdentifierAccessTests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8RecursiveConstraintInstantiationTests.cs` | 87 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8SwitchTrueNarrowingTests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8ThisPredicateDisplayTests.cs` | 47 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8UmdGlobalConflictTests.cs` | 59 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HeldoutV8VerbatimModuleSyntaxImportEqualsTests.cs` | 194 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/HktConditionalWave5Tests.cs` | 146 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ImplicitAnyInterfaceMemberWaveTests.cs` | 75 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ImplicitArgumentsWave3Tests.cs` | 99 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ImportHelpersEmitWaveTests.cs` | 454 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ImportSpecifierReservedKeywordParserTests.cs` | 46 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ImportSpecifiersSyntaxSuppressionRegressionTests.cs` | 75 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ImportValueGlobalTypeFallbackRegressionTests.cs` | 74 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ImportedConstDiscriminantTests.cs` | 52 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/InOperatorObjectNarrowingTests.cs` | 20 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/InOperatorOptionalPropertyRegressionTests.cs` | 72 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/IndexedDiscriminantFlowRegressionTests.cs` | 46 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/InferenceCandidateModelWave11Tests.cs` | 127 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/InferenceCandidateSetIntegrationWave12Tests.cs` | 157 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/InheritedGenericSubstitutionWaveTests.cs` | 256 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/InstanceofNominalNarrowingWaveTests.cs` | 52 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/InterfaceHeritageAssignabilityWaveTests.cs` | 101 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/IntersectionComparisonKeyRegressionTests.cs` | 303 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/IntersectionReductionDiagnosticsRegressionTests.cs` | 65 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/IsProjectResidualWaveTests.cs` | 135 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/IterableIntersectionSpreadRegressionTests.cs` | 135 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JavaScriptEmitterPerformanceTests.cs` | 95 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JavaScriptEmitterPreAnalyzeWaveTests.cs` | 281 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JavaScriptFormattingProbeTests.cs` | 52 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsStringCodecTests.cs` | 39 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsStringLiteralDecoderTests.cs` | 50 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsxChildrenSpreadContextWaveTests.cs` | 283 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsxConformanceTests.cs` | 711 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsxGenericContextWaveTests.cs` | 127 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsxPipelineTests.cs` | 424 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsxPropsIndentationWaveTests.cs` | 228 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsxRecoveryExtraWaveTests.cs` | 97 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/JsxSemanticWaveTests.cs` | 334 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/KeyOfArrayRegressionTests.cs` | 183 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/KeyOfMappedIndexRegressionTests.cs` | 24 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/KeyedAccessAndSymbolForRegressionTests.cs` | 47 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/KyResidualRegressionTests.cs` | 121 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LegacyAccessorDecoratorConflictWaveTests.cs` | 83 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LegacyCommonJsAsyncImportTests.cs` | 147 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LegacyDecoratorEmitterRegressionTests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LegacyParameterDecoratorDiagnosticsWaveTests.cs` | 79 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LexicalLetBindingDiagnosticsWaveTests.cs` | 40 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LexicalTemporalDeadZoneWaveTests.cs` | 60 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LibDomInterfaceMergeTests.cs` | 69 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LitClassLiteralOverrideRegressionTests.cs` | 106 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LitConditionalLibraryRegressionTests.cs` | 162 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LitConstructorHeritageRegressionTests.cs` | 146 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LitDirectiveInferenceRegressionTests.cs` | 247 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LitDomInferenceRegressionTests.cs` | 138 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LitEmitResidualWaveTests.cs` | 175 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LitImplicitAnyInferenceRegressionTests.cs` | 88 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LitPrivateAccessorDecoratorEmitWaveTests.cs` | 146 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LiteralEqualityNarrowingRegressionTests.cs` | 91 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LocalEnumBindingWaveTests.cs` | 347 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/LocalTypeDeclarationsWaveTests.cs` | 48 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MappedAccessorSyntaxWaveTests.cs` | 250 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MappedNonNullableIndexTests.cs` | 23 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MappedTypeHeritageRegressionTests.cs` | 45 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MappedTypeReadonlyRequiredWaveTests.cs` | 193 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MappedTypeUnionRegressionTests.cs` | 148 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MappedUndefinedExclusionTests.cs` | 57 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MappedUnionCompatibilityRegressionTests.cs` | 217 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MapperInstantiationWave11Tests.cs` | 241 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MemberResolutionWaveTests.cs` | 310 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MergedClassInterfaceDefaultsWaveTests.cs` | 80 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MetaPropertyWaveTests.cs` | 57 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MethodBivarianceRegressionTests.cs` | 35 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MethodLazyCacheReturnTypeRegressionTests.cs` | 29 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MissingPropertyFlowWaveTests.cs` | 28 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MissingReturnInferenceWaveTests.cs` | 78 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModernClassFeatureEmitterTests.cs` | 200 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModernCommonJsEmitterTests.cs` | 164 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModernEmitterPrecisionTests.cs` | 395 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModernJavaScriptEmitterTests.cs` | 142 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModernJsxEmitterTests.cs` | 107 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModernLogicalAssignmentTests.cs` | 111 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModernStatementEmitterTests.cs` | 92 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModernUsingAndDecoratorEmitterTests.cs` | 171 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModuleAugmentationWaveTests.cs` | 380 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModuleEmitterGroundTruthTests.cs` | 190 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModuleGraphDirectiveScanWaveTests.cs` | 267 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModuleNamespaceImplementsRegressionTests.cs` | 91 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModuleOptionWave1Tests.cs` | 928 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ModuleTests.cs` | 842 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/MutableDiscriminantAliasFlowRegressionTests.cs` | 110 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamedTupleMemberResolutionWaveTests.cs` | 34 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceClassScopeRegressionTests.cs` | 377 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceEmitterWave6Tests.cs` | 324 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceMemberMergeWave11Tests.cs` | 98 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceMemberMergeWave12Tests.cs` | 269 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceMemberRecoveryAndLibraryMergeWaveTests.cs` | 126 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceMemberTypeScopeRegressionTests.cs` | 25 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespacePropertyFlowNarrowingRegressionTests.cs` | 361 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceSiblingTypeResolutionWaveTests.cs` | 64 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceTypeConflictWave12Tests.cs` | 360 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NamespaceVisibilityWave11Tests.cs` | 166 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NestedGenericInferenceWaveTests.cs` | 250 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NestedNamespaceImportResolutionWaveTests.cs` | 77 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NoUncheckedIndexedAccessRegressionTests.cs` | 172 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NodeExportEqualsDefaultImportTests.cs` | 99 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NodeFlagsAlignmentTests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NodeNextJsonModuleRegressionTests.cs` | 306 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NonNullAssertionReturnInferenceRegressionTests.cs` | 226 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NonNullDiscriminantFlowRegressionTests.cs` | 51 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NonNullEqualityNarrowingWaveTests.cs` | 49 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NonNullableArrayIndexRegressionTests.cs` | 149 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NonNullableIndexedOptionalRegressionTests.cs` | 38 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NonNullableInferenceWave7Tests.cs` | 40 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NonNullableNormalizationWave12Tests.cs` | 214 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/NumericEnumMemberValueWaveTests.cs` | 63 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectFlagsAlignmentTests.cs` | 53 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectFlagsClassifierTests.cs` | 80 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectLiteralContextAllocationRegressionTests.cs` | 100 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectLiteralContextCertificateTests.cs` | 107 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectLiteralDiagnosticsRegressionTests.cs` | 163 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectLiteralFastPathMatchingTests.cs` | 51 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectRestAndSpreadBindingTests.cs` | 137 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectRestLoweringWaveTests.cs` | 540 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ObjectSpreadDuplicateDiagnosticWaveTests.cs` | 94 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/OptionalArgumentWaveTests.cs` | 42 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/OptionalChainNullishDownlevelWaveTests.cs` | 341 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/OptionalPropertyRelationRegressionTests.cs` | 111 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/OptionalTupleRegressionTests.cs` | 51 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/OptionalUnionPropertyNarrowingRegressionTests.cs` | 49 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/OverloadRelationWave12Tests.cs` | 212 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/OverloadedContextualArrowWave11Tests.cs` | 37 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/OverloadedContextualMethodWave11Tests.cs` | 194 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/PackageModuleResolverTests.cs` | 146 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParallelEmitWaveTests.cs` | 81 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParallelModuleCheckingTests.cs` | 193 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParenthesizedTrailingCommentRegressionTests.cs` | 69 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserAdvancedAndRecoveryTests.cs` | 360 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserAmbiguousTypeArgumentTests.cs` | 30 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserDeclarationTests.cs` | 344 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserDeepRecursionWaveTests.cs` | 221 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserExtraWaveTests.cs` | 280 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserFuzzRobustnessTests.cs` | 256 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserGenericArrowTemplateTests.cs` | 134 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserModifierStorageRegressionTests.cs` | 91 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserRecoveryTests.cs` | 267 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserScannerPerformanceTests.cs` | 230 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserTemplateRegexTests.cs` | 176 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserTests.cs` | 86 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ParserWave2SyntaxTests.cs` | 475 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/PerformanceSyntaxTests.cs` | 81 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/PositionMapTests.cs` | 58 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/PrimitivePropertyAlignmentTests.cs` | 76 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/PrimitiveWrapperAssignabilityWaveTests.cs` | 91 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/PrivateUnionVisibilityWave12Tests.cs` | 62 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ProgramGlobalTypeQueryRegressionTests.cs` | 56 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ProjectLoaderConfigWaveTests.cs` | 233 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/R5TypeOnlyModuleEmitTests.cs` | 149 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/React19JsxNamespaceRegressionTests.cs` | 164 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReactHookFormDefaultAsyncArrowTests.cs` | 31 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReactHookFormGetRegressionTests.cs` | 77 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReadonlyIndexSignatureWave12Tests.cs` | 43 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReadonlyTupleUnionAssignabilityRegressionTests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RealProjectNonStrictSpreadRegressionTests.cs` | 28 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RealProjectRegressionTests.cs` | 58 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RealProjectSemanticWave2Tests.cs` | 251 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RealProjectSemanticWaveTests.cs` | 38 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RecursiveAliasBoundaryDiagnosticsTests.cs` | 168 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RecursiveAnonymousWideningRegressionTests.cs` | 39 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RecursiveConditionalInstantiationRegressionTests.cs` | 66 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RecursiveFieldErrorsRelationRegressionTests.cs` | 97 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RecursiveGenericAliasSubstitutionWaveTests.cs` | 79 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RecursiveMappedOmitDepthRegressionTests.cs` | 77 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReduceAndMemoInferenceWaveTests.cs` | 216 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReduceOverloadSelectionRegressionTests.cs` | 164 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReexportValueElisionWaveTests.cs` | 197 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReferenceDirectiveDiagnosticWaveTests.cs` | 224 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReferenceExpressionDiagnosticWaveTests.cs` | 57 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RegisterOptionsCompatibilityRegressionTests.cs` | 128 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RegularExpressionEscapeWaveTests.cs` | 38 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RelationCacheAlignmentTests.cs` | 58 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RelationFlagsAlignmentTests.cs` | 67 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RequiredIntersectionMappedRegressionTests.cs` | 150 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ReverseMappedIntersectionContextualWaveTests.cs` | 272 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/RewriteRelativeImportExtensionsWaveTests.cs` | 162 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ScannerPerformanceWaveTests.cs` | 357 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ScannerTests.cs` | 59 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticBundleAndSmokeTests.cs` | 201 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticCheckerWave2Tests.cs` | 489 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticCliExitCodeTests.cs` | 78 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticConformanceTests.cs` | 98 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticGapWaveTests.cs` | 245 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticOptionWave6Tests.cs` | 564 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticTypeRelationsTests.cs` | 45 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticUnicodeModuleTests.cs` | 160 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SemanticWave3ConformanceTests.cs` | 352 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SetMapArrayLiteralWideningTests.cs` | 63 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SkipLibCheckWaveTests.cs` | 123 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SonnerRegressionWaveTests.cs` | 109 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceDecodingTests.cs` | 191 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceMapConformanceTests.cs` | 439 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceMapDeclarationEmitTests.cs` | 247 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceMapElseIfWaveTests.cs` | 44 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceMapFidelityWaveTests.cs` | 159 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceMapRealProjectRegressionTests.cs` | 102 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceMapResidualWaveTests.cs` | 128 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceMapTests.cs` | 86 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SourceTextTests.cs` | 51 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StandardDecoratorWaveTests.cs` | 698 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StandardParameterDecoratorWaveTests.cs` | 72 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StaticThisTypeWaveTests.cs` | 231 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StrictPropertyInitializationWaveTests.cs` | 30 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StrictSubtypeNarrowingRegressionTests.cs` | 100 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StringIndexSignatureErrorWaveTests.cs` | 96 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StringLiteralSemanticTests.cs` | 43 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StringLiteralValueTests.cs` | 50 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/StringSymbolIndexSignatureRegressionTests.cs` | 100 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SuppressedSyntaxDiagnosticRegressionTests.cs` | 120 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SwitchCaseComparabilityWaveTests.cs` | 90 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SwitchLoopReturnFlowWaveTests.cs` | 352 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SymbolFlagsAlignmentTests.cs` | 522 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SymbolLinksAlignmentTests.cs` | 78 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SymbolMergeAlignmentWave10Tests.cs` | 238 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SyntaxBundledLibrariesTests.cs` | 25 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SyntaxKindAndScannerTests.cs` | 177 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/SyntaxTextRepresentationTests.cs` | 90 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TemplateLiteralTypesWave12Tests.cs` | 283 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TestCompiler.cs` | 143 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TextLineStartHotPathTests.cs` | 73 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TextPerformanceWaveTests.cs` | 105 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ThenableAwaitRegressionTests.cs` | 163 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ThisRelationWave11Tests.cs` | 164 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ThisSubstitutionCacheRegressionTests.cs` | 156 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TruthinessVoidNarrowingWaveTests.cs` | 60 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TsIgnoreWaveTests.cs` | 62 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TsPatternGenericWaveTests.cs` | 165 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TsPatternResidualWaveTests.cs` | 349 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TsdocResidualWaveTests.cs` | 280 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeAliasLinksAlignmentTests.cs` | 40 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeDefaultArgumentWave10Tests.cs` | 58 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeDirectiveResolutionWaveTests.cs` | 588 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeFestConstraintRegressionTests.cs` | 205 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeFlagsAlignmentTests.cs` | 372 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeFlagsIntegrationWave10Tests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeMapperAlignmentTests.cs` | 458 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeParameterConstraintDiagnosticsWaveTests.cs` | 215 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypePredicateGenericFunctionNarrowingRegressionTests.cs` | 69 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypePredicateIntersectionNarrowingRegressionTests.cs` | 46 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypePredicateIntersectionNarrowingWaveTests.cs` | 271 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeQueryGlobalSymbolResolutionRegressionTests.cs` | 103 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeQueryIntersectionRegressionTests.cs` | 83 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeReferencedPathExpansionTests.cs` | 82 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeRelationsAllocationWaveTests.cs` | 158 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeRelationsWave2Tests.cs` | 101 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeRelationsWave3Tests.cs` | 149 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeRelationsWave4Tests.cs` | 145 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeRelationsWaveTests.cs` | 237 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeRepresentationWave8Tests.cs` | 28 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeResolutionCachingWaveTests.cs` | 296 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeResolverObjectCacheTests.cs` | 84 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeResolverSemanticRegressionTests.cs` | 170 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/TypeScriptCS.Tests.csproj` | 18 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UmdGlobalTypeAccessWaveTests.cs` | 98 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UnionConstructorAlignmentTests.cs` | 94 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UnionInferenceAlignmentTests.cs` | 105 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UnionIntersectionPropertyWave12Tests.cs` | 88 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UnionOrIntersectionPropertyResolverTests.cs` | 555 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UnionTypeConstructionStabilityWaveTests.cs` | 301 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UniqueSymbolAwaitFlowRegressionTests.cs` | 74 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UnknownNegatedPredicateRegressionTests.cs` | 57 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UnusedPrivatePropertyRegressionTests.cs` | 195 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UseFormHandleSubmitRegressionTests.cs` | 102 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UseStateOverloadFlowRegressionTests.cs` | 235 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/Usings.cs` | 1 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/UtilityTypeAlignmentWave10Tests.cs` | 100 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/V5ParameterAndClassGrammarRegressionTests.cs` | 281 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/V7TopLevelAwaitReservedWordRegressionTests.cs` | 113 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/V8FlowNarrowingRegressionTests.cs` | 161 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ValtioFlowRegressionTests.cs` | 164 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ValtioResidualWaveTests.cs` | 217 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VoidCallArityRegressionTests.cs` | 98 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VoidEqualityNarrowingTests.cs` | 20 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VoidFunctionReturnInferenceWaveTests.cs` | 66 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VoidNullishAndArrayUnionRegressionTests.cs` | 173 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VoidParameterArityTests.cs` | 30 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VscodeInstantiationCycleRegressionTests.cs` | 158 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VscodeModuleAugmentationRegressionTests.cs` | 269 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VscodeParserClustersRegressionTests.cs` | 272 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VueCallableSignatureRegressionTests.cs` | 141 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VueHelperCallInferenceRegressionTests.cs` | 76 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VueParserEnumRegressionTests.cs` | 110 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/VueVNodeMembersRegressionTests.cs` | 128 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/WatchComponentCastRegressionTests.cs` | 155 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/WatchInternalInferenceRegressionTests.cs` | 208 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/WorkMetricsTests.cs` | 38 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ZodContextualCallbackWaveTests.cs` | 67 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ZodEmitPrecisionWaveTests.cs` | 202 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ZodInterfaceConflictWaveTests.cs` | 239 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ZodPossiblyUndefinedWaveTests.cs` | 197 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ZodPromiseNarrowingWaveTests.cs` | 168 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ZodSemanticWaveTests.cs` | 86 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ZodV3ChecksWave5Tests.cs` | 152 | regression tests: registered | regression-suite |
| `tests/TypeScriptCS.Tests/ZodV3EnumConstructorWaveTests.cs` | 299 | regression tests: registered | regression-suite |
| `tools/Bench/README.md` | 155 | repository metadata: registered | wave-maintenance |
| `tools/Bench/workloads.json` | 64 | repository metadata: registered | wave-maintenance |
| `tools/Conformance/Baseline.cs` | 534 | product source: not-reviewed | SRC-114 / main |
| `tools/Conformance/Common.cs` | 142 | product source: not-reviewed | SRC-115 / main |
| `tools/Conformance/ConformanceRunner.cs` | 2216 | product source: not-reviewed | SRC-116 / main |
| `tools/Conformance/Inventory.cs` | 183 | product source: not-reviewed | SRC-117 / main |
| `tools/Conformance/Manifest.cs` | 141 | product source: not-reviewed | SRC-118 / main |
| `tools/Conformance/Models.cs` | 560 | product source: not-reviewed | SRC-119 / main |
| `tools/Conformance/OfficialTestParser.cs` | 224 | product source: not-reviewed | SRC-120 / main |
| `tools/Conformance/Program.cs` | 820 | product source: not-reviewed | SRC-121 / main |
| `tools/Conformance/Provenance.cs` | 157 | product source: not-reviewed | SRC-122 / main |
| `tools/Conformance/RegressionGate.cs` | 845 | product source: not-reviewed | SRC-123 / main |
| `tools/Conformance/SelfChecks.cs` | 1096 | product source: not-reviewed | SRC-124 / main |
| `tools/Conformance/TestConfiguration.cs` | 604 | product source: not-reviewed | SRC-125 / main |
| `tools/Conformance/TypeScriptCS.Conformance.csproj` | 9 | product source: not-reviewed | SRC-126 / main |
| `tools/Conformance/heldout-v7.ps1` | 335 | product source: not-reviewed | SRC-127 / main |
| `tools/Conformance/heldout-v8.ps1` | 479 | product source: not-reviewed | SRC-128 / main |
| `tools/Generators/Diagnostics/Program.cs` | 129 | product source: not-reviewed | SRC-129 / main |
| `tools/Generators/Diagnostics/TypeScriptCS.Generators.Diagnostics.csproj` | 9 | product source: not-reviewed | SRC-130 / main |
| `tools/Harness/Program.cs` | 865 | product source: not-reviewed | SRC-131 / main |
| `tools/Harness/README.md` | 64 | repository metadata: registered | wave-maintenance |
| `tools/Harness/RobustnessCorpus.cs` | 659 | product source: not-reviewed | SRC-132 / main |
| `tools/Harness/RobustnessOptions.cs` | 148 | product source: not-reviewed | SRC-133 / main |
| `tools/Harness/RobustnessRunner.cs` | 853 | product source: not-reviewed | SRC-134 / main |
| `tools/Harness/TypeScriptCS.Harness.csproj` | 9 | product source: not-reviewed | SRC-135 / main |
| `upstream.lock.json` | 29 | product source: not-reviewed | SRC-136 / main |
| `docs/research/feature-audit-status.md` | 0 | audit matrix: live | wave-maintenance |

Registry generated for snapshot `74cf97b` at 2026-12-25T21:07:12+08:00.

