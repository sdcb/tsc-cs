# Experiment 0022: AUD-0143..0146 deferred-type repair

- **Date:** 2026-12-27
- **Base:** clean main at 942988f48b3e4862dd35034e32866a82542cfb89
- **Status:** revised repair candidate; independent verification pending

## Verification history and rejected attempts

The first AUD-0143..0146 repair
(SHA-256 BFD3DC373E1692B020861C1602E4D1A866A85A477B6223B99090BDEFC7AD3740)
materialized structured conditionals as branch unions, enumerated the full
string | number | symbol domain for M<any>, omitted tuple apparent members, and
added a second mutable recursion-slot registry in DeferredTypes.cs. It was
rejected by independent verification on d4a7742 because adversarial exact fell
to 48/69 and exit to 53/69, including 5 exact and 9 exit regressions.

The later repair (SHA-256
A4C8C816226B8156BDA3B555EC25D35B45390ADF77ABB5F83D88CFB76B1B2E8D)
replayed cleanly on 2a816ae and reached 130/150 exact and 138/150 exit, but
independent verification still rejected it:

- adv40_nested_generic_mapped_conditional.ts exited 2 instead of 0 because
  TypeRelations.IsAssignableToCore decomposed a union target before simplifying
  an indexed access over a generic mapped type.
- adv26_recursive_self_indexed.ts and adv27_recursive_self_indexed_multi.ts
  exited 0 instead of reporting TS2615 because
  InstantiateTypeAliasWithPossibleMappedSlot published an eager slot for a
  recursive self-indexed mapped template.
- adv38_nested_indexed_mapped_generic.ts also missed the indexed-mapped
  simplification, causing the wrong outer display chain.

The third repair (SHA-256
F784CE735B4FF85CE0F239BB20D03D11BCF1B8721552F82E686111D6036F6191)
retained the conditional, mapped-any, tuple, and recursion fixes and passed the
150-fixture matrix, custom40, controls, and the five targeted probes. The
independent verifier report at
C:/Users/sdfly/AppData/Local/Temp/tscs-verifier-aud0143-0146-independent-20261227-de5dc60e/independent-verification-report.md
on 1822bbd recorded 3332/3332 xUnit tests, 131/150 exact / 138/150 exit on the
150 fixtures (baseline 68/92, zero regressions), 25/40 exact / 34/40 exit on
custom40 (baseline 11/26, 14 improvements, zero regressions), 4/4 checkmode
and 4/4 emit controls, and 5/5 exact on adv26/27/28/38/40.

That verifier still returned PARTIAL because:

- literal-key element access (leaf["value"]) and destructuring
  (const { value, label } = leaf) both regressed from oracle exit 2 to
  candidate exit 0 instead of reporting TS2615;
- namespace-qualified self references (N.Self<T>[K]) still produced TS2589;
- reordered recursive arguments (Self<U, T>[K]) still produced TS2322 instead
  of the oracle's TS2615;
- the author's earlier 132/150 count used a uniform --strict invocation and
  missed --exactOptionalPropertyTypes for mapped-optional-object-exact.ts and
  overlap-giw505-tuple-exact.ts. The verifier's per-fixture CLI option replay
  is authoritative.

Rejected fix attempts during the earlier repair:

- Moving only the indexed-mapped simplification ahead of union decomposition
  fixed adv40, but adv38 still printed the conditional expression instead of
  the oracle's default-constraint union.
- Returning a TypeAliasReference for the self-indexed alias while still eagerly
  building all mapped members produced exit 0. The accepted path publishes
  members lazily and tracks active mapped-property resolution.
- Always printing the default-constraint union broke the previously exact
  cond21-mapped-generic-conditional.ts assertion-origin diagnostic. The repair
  preserves that assertion-origin distinction.

## Revised repair

The revised candidate is applied on clean 942988f48b3e4862dd35034e32866a82542cfb89.
It was fully verified on 2047f0c and clean-applies to 5e4a75f and 0e11260. It
preserves the proven conditional, mapped-any, tuple, and recursive-alias
improvements and replaces the shape-local self-index handling with the
following root fixes:

- Self-indexed mapped aliases are classified from resolved semantics instead of
  one exact syntax spelling. While a mapped alias body is inside its deferred
  template boundary, a recursive reference to the same alias remains a
  TypeAliasReference; after ResolveTypeAlias completes, the resolved mapped
  template is walked for an indexed access over that alias reference. This
  covers qualified references, parenthesized forms, identity remaps, nested
  aliases, and conditional/tuple wrappers where syntax is still lazy.
- Self-indexed mapped members are published through lazy property lookup with
  an active (mapped type, property) resolution guard corresponding to
  typescript-go getTypeOfMappedSymbol's pushTypeResolution/popTypeResolution
  behavior. The cycle error is cached only after TS2615 is actually reported;
  an unreported circular result propagates through wrapper lookups and union
  property construction so an earlier accessibility/missing-property precheck
  cannot cache an ErrorType and swallow the access-site diagnostic.
- The diagnostic context now tracks generic member-request locations instead
  of only dot-property accesses. Literal-key element access uses
  ObjectType.GetProperty, destructuring binding elements supply their binding
  name span (and assignment patterns their pattern span), and optional-access
  flow resolution publishes its member-request span. Repeated access to the
  same already-reported mapped property remains silent, matching the oracle.

Product changes retain pinned microsoft/typescript-go provenance comments.
Permanent coverage is in
tests/TypeScriptCS.Tests/Aud0143To0146DeferredTypesRegressionTests.cs: the two
new facts cover literal element access, optional dot/bracket access,
destructuring, duplicate access, namespace-qualified aliases, and clean
keyof/identity/unused controls.

## Verification (final candidate)

Release solution build: 0 warnings, 0 errors.

Targeted xUnit filter Aud0143To0146DeferredTypesRegressionTests: 8/8 passed.
Full Release xUnit on 942988f: 3353/3353 passed, 0 failed, 0 skipped.

Serial pinned-oracle replay on clean 942988f compared oracle, clean baseline,
and candidate with separate input/output trees and hashes recorded in
evidence/matrix-origin942. All 594 calls were strictly serial; overlaps, timeouts,
input drift, and tool drift were all 0.

| Suite | Exact | Exit | Baseline exact/exit | Exact regressions | Exit regressions |
| --- | ---: | ---: | ---: | ---: | ---: |
| new29 | 22/29 | 24/29 | 12/18 | 0 | 0 |
| auditor42 | 33/42 | 35/42 | 18/22 | 0 | 0 |
| adversarial | 67/69 | 69/69 | 33/46 | 0 | 0 |
| adversarial-mini | 5/6 | 6/6 | 5/6 | 0 | 0 |
| stress | 4/4 | 4/4 | 0/0 | 0 | 0 |
| **Total** | **131/150** | **138/150** | **68/92** | **0** | **0** |

Custom40: 25/40 exact, 34/40 exit; baseline 11/26; 14 improvements; zero exact
or exit regressions; 15 pre-existing residual mismatches.

Checkmode controls: 4/4 exact and 4/4 exit, with no candidate files emitted.
Emit controls: 4/4 exact, 4/4 exit, and 4/4 candidate output trees byte-equal
to the oracle. Targeted probes adv26/adv27/adv28/adv38/adv40: 5/5 exact.

The 13 verifier extra probes are 8/13 exact and 10/13 exit (clean 942988f
baseline 1/13 exact and 9/13 exit), with zero exact or exit regressions against
clean 942988f. Compared with the rejected patch they
improve self_bracket.ts, self_destructure.ts, and self_qualified.ts to exact;
self_alias_default, self_identity_remap, self_nested_alias, self_parenthesized,
and mapped_conditional_optional remain exact. The remaining five are
pre-existing gaps: four mapped-conditional residuals and self_reordered_args.ts
(oracle TS2615 vs candidate TS2322, both exit 2).

A 14-fixture follow-up suite covering optional accesses, renamed/quoted/default
and parameter/assignment destructuring, duplicate-access caching, qualified
aliases, and keyof/unused controls is 13/14 exact and 14/14 exit (clean
942988f baseline 0/14 exact and 12/14 exit), with zero exact or exit
regressions; the sole exact residual is self_reordered_args.ts.

Known residuals outside these gates:

- The 150-fixture matrix still has 19 pre-existing exact mismatches across
  new29 (7), auditor42 (9, including mapped-optional-object-exact and
  overlap-giw505-tuple-exact under their real exactOptionalPropertyTypes
  flags), adversarial (2), and adversarial-mini (1, duplicate r23). None were
  introduced by this patch.
- Custom40 retains the 15 pre-existing admissibility/display mismatches:
  adv01, adv04, adv05, adv06, adv13, adv15, adv19, adv22, adv23, adv25,
  adv30, adv31, adv33, adv35, and adv39.
- Reordered self-index arguments and whole-object enumeration of dynamic
  mapped members (for example spread or structural assignability) remain
  narrower than the pinned checker; they are unchanged baseline gaps and do
  not affect the verified access/destructuring blockers.
