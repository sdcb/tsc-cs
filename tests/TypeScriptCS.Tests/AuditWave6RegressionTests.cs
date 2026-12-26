using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AuditWave6RegressionTests
{
    [Fact]
    public void FreshEmptyObjectEqualityDoesNotOverlapWithNonNullableShapes()
    {
        var emptyArray = TestCompiler.CompileDiagnostics("const x = {} === [];");
        Assert.Equal([2367, 2839], emptyArray.Select(static d => d.Code).ToArray());
        Assert.Contains("'{}'", emptyArray[0].Message);
        Assert.Contains("have no overlap.", emptyArray[0].Message);

        Assert.Equal([2367, 2839], TestCompiler.CompileDiagnostics("const x = [] === {};").Select(static d => d.Code).ToArray());
        Assert.Equal([2367, 2839], TestCompiler.CompileDiagnostics("const x = {} === ([] as []);").Select(static d => d.Code).ToArray());
        Assert.Equal([2367, 2839], TestCompiler.CompileDiagnostics("interface A { a: number } declare const a: A; const x = a === {};").Select(static d => d.Code).ToArray());
        Assert.Equal([2367, 2839], TestCompiler.CompileDiagnostics("declare const arr: number[]; const x = arr === {};").Select(static d => d.Code).ToArray());

        Assert.Equal([2839], TestCompiler.CompileDiagnostics("const x = {} === {};").Select(static d => d.Code).ToArray());
        Assert.Equal([2839], TestCompiler.CompileDiagnostics("declare const e: {}; const x = e === {};").Select(static d => d.Code).ToArray());
        Assert.Equal([2839], TestCompiler.CompileDiagnostics("const x = [] === [];").Select(static d => d.Code).ToArray());
        Assert.Equal([2839], TestCompiler.CompileDiagnostics("declare const fn: () => void; const x = fn === {};").Select(static d => d.Code).ToArray());
        Assert.Equal([2839], TestCompiler.CompileDiagnostics("interface I { a?: number } declare const i: I; const x = i === {};").Select(static d => d.Code).ToArray());
    }

    [Fact]
    public void VoidZeroComparisonsNarrowUndefinedOperands()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function optional(o?: { x: string }) {
              if (o?.x === void 0) return "";
              return o.x;
            }
            declare let x: string | undefined;
            function local() {
              if (x === void 0) return "";
              return x.toUpperCase();
            }
            """));
    }

    [Fact]
    public void BracketDeletePreservesOracleElementFlowBehavior()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(x: { inner?: { a?: string } }) {
              if (x["inner"]?.a) {
                delete x["inner"];
                return x["inner"].a.toUpperCase();
              }
              return "";
            }
            """));
    }

    [Fact]
    public void NestedDestructuringDefaultReportsOnlyTheFailingDefaultType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "let b=0; ({a:{b=\"bad\"}={b:1}} = {a:undefined} as {a?:{b:number}});",
            target: "es2022"));
        Assert.Equal((1, 15, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);

        var variableForm = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const x: { a?: { b?: number } } = { a: undefined };
            let b = 0;
            ({ a: { b = "bad" } = { b: 1 } } = x);
            """));
        Assert.Equal(2322, variableForm.Code);
        Assert.Equal("Type 'string' is not assignable to type 'number'.", variableForm.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "let b=0; ({a:{b=1}={b:1}} = {a:undefined} as {a?:{b:number}});"));
    }

    [Fact]
    public void CommaRightOperandUsesContextualType()
    {
        var variable = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare function side(): void; type T={a:number}; const x:T=(side(), {a:\"bad\"});"));
        Assert.Equal((1, 71, 2322), (variable.Line, variable.Column, variable.Code));
        Assert.Equal("Type 'string' is not assignable to type 'number'.", variable.Message);

        var returned = TestCompiler.CompileDiagnosticsWithPositions(
            "type T={a:number}; function f():T { return (0, {a:\"bad\"}); }");
        Assert.Equal(
            [(1, 45, 2695), (1, 49, 2322)],
            returned.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var argument = TestCompiler.CompileDiagnosticsWithPositions(
            "type T={a:number}; declare function f(x:T):void; f((0,{a:\"bad\"}));");
        Assert.Equal(
            [(1, 53, 2695), (1, 56, 2322)],
            argument.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var chained = TestCompiler.CompileDiagnosticsWithPositions(
            "type T={a:number}; const x:T=(1, 2, {a:\"bad\"});");
        Assert.Equal(
            [(1, 31, 2695), (1, 31, 2695), (1, 38, 2322)],
            chained.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type T=(x:number)=>number; const f:T=((0 as any),(x)=>x);"));
    }

    [Fact]
    public void IndirectCallCommasAreExemptFromTs2695()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const obj: { m(...args: any[]): any };
            (0, obj.m)();
            (0, obj.m)?.();
            (0, obj.m)`x`;
            """));

        foreach (var source in new[]
        {
            "declare const f: () => void; (0, f)();",
            "declare const f: () => void; (0, f)?.();",
            "declare const f: (...args: any[]) => any; (0, f)`x`;",
            "declare const obj: { m(): void }; (0, obj.m);",
            "declare const obj: { m(): void }; (1, obj.m)();",
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal(2695, diagnostic.Code);
        }
    }

    [Fact]
    public void LegacyDecoratorsOnBodylessAccessorsReportTs1206()
    {
        foreach (var (source, column) in new[]
        {
            ("declare function dec(...args: any[]): any;\nabstract class C { @dec abstract get x(): number; }", 20),
            ("declare function dec(...args: any[]): any;\nabstract class C { @dec abstract set x(v: number); }", 20),
            ("declare function dec(...args: any[]): any;\ndeclare class C { @dec get x(): number; }", 19),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
                source,
                experimentalDecorators: true));
            Assert.Equal((2, column, 1206), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
            Assert.Equal("Decorators are not valid here.", diagnostic.Message);
        }

        var method = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare function dec(...args: any[]): any;\nabstract class C { @dec abstract m(): void; }",
            experimentalDecorators: true));
        Assert.Equal((2, 20, 1249), (method.Line, method.Column, method.Code));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            abstract class C { @dec get x() { return 1; } }
            abstract class D { @dec set x(v: number) {} }
            """, experimentalDecorators: true));
    }

    [Fact]
    public void UnreachableJumpsDoNotMarkLabelsUsed()
    {
        foreach (var (source, line, column) in new[]
        {
            ("function f() { L: { if (false) break L; } }", 1, 16),
            ("function f() {\n  L: { if (false) break L; }\n}", 2, 3),
            ("function f() { L: { return 1; break L; } }", 1, 16),
            ("function f() { L: { while (true) {} break L; } }", 1, 16),
            ("function f() { L: while (false) { continue L; } }", 1, 16),
            ("function f() { L: { if (true) return; break L; } }", 1, 16),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
                source,
                allowUnusedLabels: false));
            Assert.Equal((line, column, 7028), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
            Assert.Equal("Unused label.", diagnostic.Message);
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function dynamic(c: boolean) { L: { if (c) break L; } }
            function numericZero() { L: { if (0) break L; } }
            function numericOne() { L: { if (1) break L; } }
            function nonliteral() { const c = false; L: { if (c) break L; } }
            """, allowUnusedLabels: false));

        var liveUnused = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function f() { L: { } }",
            allowUnusedLabels: false));
        Assert.Equal(7028, liveUnused.Code);
    }

    [Fact]
    public void PropertyDecoratorExpressionsReportLaterNamespaceAndStaticMemberInitialization()
    {
        var namespaceProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class C { @dec(N.B) x = 1; }
            namespace N { export let B = 1; }
            """));
        Assert.Equal((2, 18, 2729), (namespaceProperty.Line, namespaceProperty.Column, namespaceProperty.Code));
        Assert.Equal("Property 'B' is used before its initialization.", namespaceProperty.Message);

        var staticField = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class C {
              @dec(C.x) y = 1;
              static x = 2;
            }
            """);
        Assert.Equal(
            [(3, 8, 2449), (3, 10, 2729)],
            staticField.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var legacyStatic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class C {
              @dec(C.x) y = 1;
              static x = 2;
            }
            """, experimentalDecorators: true));
        Assert.Equal((3, 10, 2729), (legacyStatic.Line, legacyStatic.Column, legacyStatic.Code));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            namespace N { export let B = 1; }
            class C { @dec(N.B) x = 1; }
            """));

        var staticMethod = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class D {
              @dec(D.m) x = 1;
              static m() {}
            }
            """));
        Assert.Equal((3, 8, 2449), (staticMethod.Line, staticMethod.Column, staticMethod.Code));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class C {
              static x = 2;
              @dec(C.x) y = 1;
            }
            """, experimentalDecorators: true));
    }

    [Fact]
    public void EnumShiftInitializersReportTs6807Simplification()
    {
        foreach (var (source, line, column, suffix) in new[]
        {
            ("const enum E { A = 1 << 32 }", 1, 20, "1 << 0"),
            ("enum E { A = -1 >>> 33 }", 1, 14, "-1 >>> 1"),
            ("const enum E { A = 1 << Infinity }", 1, 20, "1 << NaN"),
            ("const s = 32;\nconst enum E { A = 1 << s }", 2, 20, "1 << 0"),
            ("const enum E { A = 1 << (16 + 16) }", 1, 20, "1 << 0"),
            ("const enum E { A = (1) << 32 }", 1, 20, "(1) << 0"),
            ("let x = 0;\nenum E { A = (x = 1) << 32 }", 2, 14, "(x = 1) << 0"),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((line, column, 6807), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
            Assert.Equal(
                $"This operation can be simplified. This shift is identical to `{suffix}`.",
                diagnostic.Message);
        }

        var constAssignment = TestCompiler.CompileDiagnosticsWithPositions(
            "let x = 0;\nconst enum E { A = (x = 1) << 32 }");
        Assert.Equal(
            [(2, 20, 2474), (2, 20, 6807)],
            constAssignment.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const enum E { A = 1 << 31, B = 8 >>> 1 }
            const enum F { A = 2 * (1 << 32) }
            const enum G { A = 1 << NaN }
            const x = 1 << 32;
            """));

        var parenthesized = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("const enum E { A = (1 << 32) }"));
        Assert.Equal((1, 21, 6807), (parenthesized.Line, parenthesized.Column, parenthesized.Code));
        var doubleParenthesized = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("const enum E { A = ((1 << 32)) }"));
        Assert.Equal((1, 22, 6807), (doubleParenthesized.Line, doubleParenthesized.Column, doubleParenthesized.Code));
    }

    [Fact]
    public void AccessorDecoratorsDeferForwardDeclarationChecks()
    {
        const string source = """
            declare function dec(...args: any[]): any;
            class C { @dec(E.A) get x() { return 1; } }
            enum E { A = 1 }
            """;
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source, experimentalDecorators: true));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class C { @dec(E.A) set x(v: number) {} }
            enum E { A = 1 }
            class D { @dec(X) get x() { return 1; } }
            const X = 1;
            class E2 { @dec(D2) get x() { return 1; } }
            class D2 {}
            """));

        var method = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class C { @dec(E.A) m() {} }
            enum E { A = 1 }
            """));
        Assert.Equal((2, 16, 2450), (method.Line, method.Column, method.Code));
    }

    [Fact]
    public void OptionalBindingPatternImplementationParametersReportTs2463()
    {
        foreach (var (source, line, column) in new[]
        {
            ("function f({ x }?: { x: number }) {}", 1, 12),
            ("class C { m({ x }?: { x: number }) {} }", 1, 13),
            ("const f = ([x]?: [number]) => {};", 1, 12),
            ("class C { constructor({ x }?: { x: number }) {} }", 1, 23),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((line, column, 2463), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
            Assert.Equal(
                "A binding pattern parameter cannot be optional in an implementation signature.",
                diagnostic.Message);
        }

        var setter = TestCompiler.CompileDiagnosticsWithPositions(
            "class C { set p({ x }?: { x: number }) {} }");
        Assert.Equal([(1, 17, 2463), (1, 22, 1051)], setter.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function signature({ x }?: { x: number }): void;
            function initialized({ x }: { x: number } = { x: 1 }, y?: number) {}
            function simple(y?: number) {}
            interface I { m({ x }?: { x: number }): void; }
            abstract class C { abstract m({ x }?: { x: number }): void; }
            """));
    }

    [Fact]
    public void EffectiveResolveJsonModuleControlsDiscoveryAndReferenceValidation()
    {
        var discovered = CompileProject(
            """
            {
              "compilerOptions": {
                "module": "esnext",
                "moduleResolution": "bundler",
                "target": "es2022",
                "rootDir": ".",
                "outDir": "out"
              },
              "include": ["data/*.json"]
            }
            """,
            ("data/d.json", "{\"x\":1}"));
        Assert.Empty(discovered.Diagnostics);
        Assert.Contains("out/data/d.json", discovered.Emitted.Keys);

        var referenced = CompileProject(
            """
            {
              "compilerOptions": {
                "module": "nodenext",
                "moduleResolution": "nodenext",
                "target": "es2022",
                "noEmit": true
              },
              "files": ["main.ts"]
            }
            """,
            ("main.ts", "/// <reference path=\"./data/d.json\" />\nconst x = 1;\n"),
            ("data/d.json", "{\"x\":1}"));
        Assert.Empty(referenced.Diagnostics);

        var explicitFalse = CompileProject(
            """
            {
              "compilerOptions": {
                "moduleResolution": "bundler",
                "resolveJsonModule": false,
                "noEmit": true
              },
              "include": ["data/*.json"]
            }
            """,
            ("data/d.json", "{\"x\":1}"));
        Assert.Equal(18003, Assert.Single(explicitFalse.Diagnostics).Code);
    }

    [Fact]
    public void ExplicitSelfReferenceReportsTs1006OnlyForExplicitExtensions()
    {
        foreach (var reference in new[] { "./main.ts", "./sub/../main.ts" })
        {
            var result = CompileProject(
                """
                { "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
                """,
                ("main.ts", $"/// <reference path=\"{reference}\" />\n"));
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(("main.ts", 1, 22, 1006, "A file cannot have a reference to itself."), diagnostic);
        }

        var extensionless = CompileProject(
            """
            { "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
            """,
            ("main.ts", "/// <reference path=\"./main\" />\n"));
        Assert.Empty(extensionless.Diagnostics);

        var missing = CompileProject(
            """
            { "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
            """,
            ("main.ts", "/// <reference path=\"./missing.ts\" />\n"));
        Assert.Equal(6053, Assert.Single(missing.Diagnostics).Code);
    }

    [Fact]
    public void NeverReturningCallsKeepSyntacticallyReachableBreakLabelUse()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function stop(): never;
            const holder = { stop };
            function direct() { L: { stop(); break L; } }
            function method() { L: { holder.stop(); break L; } }
            """, allowUnusedLabels: false));

        var afterReturn = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f() { L: { return; break L; } }
            """, allowUnusedLabels: false));
        Assert.Equal(7028, afterReturn.Code);

        var deadCondition = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f() { L: { if (false) break L; } }
            """, allowUnusedLabels: false));
        Assert.Equal(7028, deadCondition.Code);
    }

    [Fact]
    public void PropertyDecoratorOrderingHonorsFunctionBoundaries()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            function f() { class C { @dec(N.B) x = 1; } }
            const g = () => { class C { @dec(N.B) x = 1; } };
            namespace N { export let B = 1; }
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class C {
              @dec((() => N.B)()) x = 1;
              @dec((function () { return N.B; })()) y = 2;
            }
            namespace N { export let B = 1; }
            """));

        var statementIife = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            (() => {
              class C { @dec(N.B) x = 1; }
            })();
            namespace N { export let B = 1; }
            """));
        Assert.Equal(2729, statementIife.Code);

        var selfIife = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            class C { @dec((() => C.x)()) x = 1; static x = 2; }
            """));
        Assert.Equal(2449, selfIife.Code);

        var selfStaticInFunction = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            function f() { class C { @dec(C.x) y = 1; static x = 2; } }
            """);
        Assert.Equal([2449, 2729], selfStaticInFunction.Select(static d => d.Code).ToArray());

        var legacySelfInFunction = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            function f() { class C { @dec(C.x) y = 1; static x = 2; } }
            """, experimentalDecorators: true));
        Assert.Equal(2729, legacySelfInFunction.Code);

        var asyncIife = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...args: any[]): any;
            (async () => { class C { @dec(N.B) x = 1; } })();
            namespace N { export let B = 1; }
            """));
        Assert.Equal(2729, asyncIife.Code);
    }

    [Fact]
    public void CrossFileNamespaceMergeRequiresInstantiatedNonAmbientNamespace()
    {
        const string config = """
            { "compilerOptions": { "strict": true, "noEmit": true }, "files": ["a.ts", "b.ts"] }
            """;

        Assert.Empty(CompileProject(
            config,
            ("a.ts", "class C {}"),
            ("b.ts", "namespace C { interface I {} }")).Diagnostics);

        Assert.Empty(CompileProject(
            """{ "compilerOptions": { "strict": true, "noEmit": true }, "files": ["a.ts", "b.d.ts"] }""",
            ("a.ts", "class C {}"),
            ("b.d.ts", "declare namespace C { interface I {} }")).Diagnostics);

        var instantiated = CompileProject(
            config,
            ("a.ts", "class C {}"),
            ("b.ts", "namespace C { const y = 1; }")).Diagnostics;
        var diagnostic = Assert.Single(instantiated);
        Assert.Equal(
            ("b.ts", 1, 11, 2433, "A namespace declaration cannot be in a different file from a class or function with which it is merged."),
            diagnostic);
    }

    [Fact]
    public void ModuleResolverNormalizesSelfNamesAndLegacyPackageSubpaths()
    {
        const string nodeNext = """
            {
              "compilerOptions": {
                "strict": true,
                "noEmit": true,
                "module": "nodenext",
                "moduleResolution": "nodenext"
              },
              "files": ["main.ts"]
            }
            """;

        Assert.Empty(CompileProject(
            nodeNext,
            ("package.json", "{\"name\":\"pkg\",\"type\":\"module\",\"exports\":{\".\":\"./index.d.ts\",\"./sub\":\"./sub.d.ts\"}}"),
            ("index.d.ts", "export const value: number;"),
            ("sub.d.ts", "export const value: string;"),
            ("main.ts", "import { value as n } from 'pkg/';\nimport { value as s } from 'pkg/sub/';\nexport const a: number = n; export const b: string = s;\n")).Diagnostics);

        var externalTrailing = CompileProject(
            nodeNext,
            ("package.json", "{\"type\":\"module\"}"),
            ("node_modules/pkg/package.json", "{\"name\":\"pkg\",\"type\":\"module\",\"exports\":{\".\":\"./index.d.ts\",\"./sub\":\"./sub.d.ts\"}}"),
            ("node_modules/pkg/index.d.ts", "export const value: number;"),
            ("node_modules/pkg/sub.d.ts", "export const value: string;"),
            ("main.ts", "import { value } from 'pkg/sub/';\n")).Diagnostics;
        Assert.Equal(
            ("main.ts", 1, 23, 2307, "Cannot find module 'pkg/sub/' or its corresponding type declarations."),
            Assert.Single(externalTrailing));

        const string legacy = """
            {
              "compilerOptions": {
                "strict": true,
                "noEmit": true,
                "module": "nodenext",
                "moduleResolution": "nodenext"
              },
              "files": ["main.ts"]
            }
            """;
        Assert.Empty(CompileProject(
            legacy,
            ("package.json", "{\"type\":\"commonjs\"}"),
            ("node_modules/pkg/package.json", "{\"name\":\"pkg\",\"types\":\"index.d.ts\"}"),
            ("node_modules/pkg/index.d.ts", "export const root: number;"),
            ("node_modules/pkg/sub.d.ts", "export const value: string;"),
            ("node_modules/other.d.ts", "export const sibling: boolean;"),
            ("main.ts", "import { value } from 'pkg/./sub';\nimport { value as v2 } from 'pkg/a/../sub';\nimport { value as v3 } from 'pkg//sub';\nimport { sibling } from 'pkg/../other';\n")).Diagnostics);
    }

    [Fact]
    public void RelativeExtensionSuggestionsFollowOracleProbeOrder()
    {
        const string config = """
            {
              "compilerOptions": {
                "strict": true,
                "noEmit": true,
                "module": "nodenext",
                "moduleResolution": "nodenext",
                "allowJs": true,
                "resolveJsonModule": true
              },
              "files": ["main.mts"]
            }
            """;

        var jsonOnly = Assert.Single(CompileProject(
            config,
            ("main.mts", "import value from './foo';\n"),
            ("foo.json", "{\"x\":1}")).Diagnostics);
        Assert.Equal(2835, jsonOnly.Code);
        Assert.Contains("Did you mean './foo.json'?", jsonOnly.Message);

        var mtsWins = Assert.Single(CompileProject(
            config,
            ("main.mts", "import value from './foo';\n"),
            ("foo.ts", "export default 1;"),
            ("foo.mts", "export default 1;")).Diagnostics);
        Assert.Equal(2835, mtsWins.Code);
        Assert.Contains("Did you mean './foo.mjs'?", mtsWins.Message);
    }

    [Fact]
    public void DeclarationEmitterPreservesLiteralDefaultExportsAndTrailingCommas()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "declaration": true,
                "emitDeclarationOnly": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """;

        var literal = CompileProject(config, ("index.ts", "export default 1;\n"));
        var literalDeclaration = Assert.Contains("out/index.d.ts", literal.Emitted);
        Assert.Equal(
            "declare const _default = 1;\nexport default _default;\n",
            literalDeclaration);

        var commas = CompileProject(
            config,
            ("index.ts", """
                const A = 1;
                const v = 2;
                export { A, v, };
                export function f({ a, b, }: { a: number; b: number }) { return a + b; }
                export function g([a, b,]: [number, number]) { return a + b; }
                """));
        var commaDeclaration = Assert.Contains("out/index.d.ts", commas.Emitted);
        Assert.Contains("export { A, v, };", commaDeclaration);
        Assert.Contains("{ a, b, }", commaDeclaration);
        Assert.Contains("[a, b,]", commaDeclaration);

        var sparse = CompileProject(
            config,
            ("index.ts", "const sparse = [1, , 2];\nconst onlyHole = [,];\nconst mixed = ['x', , 2];\n"));
        var sparseDeclaration = Assert.Contains("out/index.d.ts", sparse.Emitted);
        Assert.Contains("declare const sparse: (number | undefined)[];", sparseDeclaration);
        Assert.Contains("declare const onlyHole: undefined[];", sparseDeclaration);
        Assert.Contains("declare const mixed: (string | number | undefined)[];", sparseDeclaration);
    }

    [Fact]
    public void JavaScriptEmitterHandlesLiteralFieldsShorthandDefaultsAndUninitializedNamespaces()
    {
        var shorthand = CompileProject("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "esnext",
                "strict": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", """
                let val: number;
                declare const source: { val?: number };
                ({ val = 64 } = source);
                export { val };
                """));
        var shorthandJs = shorthand.Emitted["out/index.js"];
        Assert.Contains("({ val = 64 } = source)", shorthandJs);

        var literals = CompileProject("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "strict": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", """
                class LiteralBox { "alpha" = 11; 2 = 22; static "gamma" = 44; }
                export { LiteralBox };
                """));
        var literalsJs = literals.Emitted["out/index.js"];
        Assert.Contains("this[\"alpha\"] = 11", literalsJs);
        Assert.Contains("this[2] = 22", literalsJs);
        Assert.Contains("LiteralBox[\"gamma\"] = 44", literalsJs);

        var namespaceEmitter = CompileProject("""
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "commonjs",
                "strict": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", "namespace Shell { export let pending: number; }\nexport { Shell };\n"));
        var namespaceJs = namespaceEmitter.Emitted["out/index.js"];
        Assert.Contains("function (Shell)", namespaceJs);
        Assert.Contains("Shell || (Shell = {})", namespaceJs);

        var hoistedParameter = CompileProject("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "strict": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", """
                let hits = 0;
                const get = () => { hits++; return { v: "ok" }; };
                const f = (x = get()?.v) => {};
                f();
                console.log(hits);
                """));
        var hoistedParameterJs = hoistedParameter.Emitted["out/index.js"];
        Assert.Contains("var _a;", hoistedParameterJs);
        Assert.Contains("if (x === void 0)", hoistedParameterJs);
        Assert.Contains("(_a = get()) === null || _a === void 0 ? void 0 : _a.v", hoistedParameterJs);
    }

    [Fact]
    public void JavaScriptEmitterShadowsCommonJsImportsInCatchAndLoopScopes()
    {
        var result = CompileProject("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "strict": true,
                "outDir": "out"
              },
              "files": ["index.ts", "dep.ts"]
            }
            """,
            ("dep.ts", "export const item = 4;\nexport const key = 'imported';\n"),
            ("index.ts", """
                import { item, key } from './dep';
                let seen: any;
                try { throw 17; } catch (item) { seen = item; }
                let sum = 0;
                for (let item = 2; item < 5; item++) sum += item;
                for (const item of [6, 7]) sum += item;
                let joined = '';
                const record: any = { left: 1, right: 2 };
                for (const key in record) joined += key;
                console.log(seen, item);
                console.log(sum, item);
                console.log(joined, key);
                """));
        var js = result.Emitted["out/index.js"];
        Assert.Contains("catch (item)", js);
        Assert.Contains("seen = item;", js);
        Assert.DoesNotContain("seen = dep_1.item", js);
        Assert.Contains("for (let item = 2; item < 5; item++)", js);
        Assert.Contains("sum += item;", js);
        Assert.Contains("for (const key in record)", js);
        Assert.Contains("joined += key;", js);
        Assert.Contains("console.log(seen, dep_1.item);", js);
        Assert.Contains("console.log(sum, dep_1.item);", js);
        Assert.Contains("console.log(joined, dep_1.key);", js);
    }

    [Fact]
    public void JavaScriptEmitterHoistsLogicalAssignmentParameterDefaults()
    {
        var result = CompileProject("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "strict": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", """
                let hits = 0;
                const source = () => { hits++; return { v: 0 }; };
                let got: any;
                const run = (x = source().v ||= 71) => { got = x; };
                run();
                console.log(hits, got);
                """));
        var js = result.Emitted["out/index.js"];
        Assert.Contains("const run = (x) =>", js);
        Assert.Contains("var _a;", js);
        Assert.Contains("if (x === void 0)", js);
        Assert.Contains("(_a = source()).v || (_a.v = 71)", js);
    }

    [Fact]
    public void JavaScriptEmitterHandlesErasureWrappersAroundPrivateAssignmentTargets()
    {
        var result = CompileProject("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "strict": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", """
                class Vault {
                  #secret = 3;
                  setA(v: number) { (this.#secret) = v; }
                  setB(v: number) { (this.#secret as number) = v; }
                  setC(v: number) { (this.#secret!) = v; }
                  setD(v: number) { (<number>this.#secret) = v; }
                  read() { return this.#secret; }
                }
                const vault = new Vault();
                vault.setA(8); vault.setB(9); vault.setC(10); vault.setD(11);
                console.log(vault.read());
                """));
        var js = result.Emitted["out/index.js"];
        Assert.Contains("__classPrivateFieldSet(this, _Vault_secret,", js);
        Assert.DoesNotContain("__classPrivateFieldGet(this, _Vault_secret) = ", js);
    }

    [Fact]
    public void JavaScriptEmitterEmitsStaticAutoAccessorDecoratorMembersWithoutClassDecorators()
    {
        const string source = """
            let initThis: any;
            let initCount = 0;
            const events: any[] = [];
            function mark(value: any, context: any): void {
              events.push(["apply", context.name, context.kind, context.static, !!(value && value.get && value.set)]);
              context.addInitializer(function (this: any) { initCount++; initThis = this; });
            }
            class DecoratorBox { @mark static accessor amount = 13; }
            (DecoratorBox as any).amount = 17;
            events.push(["value", (DecoratorBox as any).amount, "init", initCount, "thisIsBox", initThis === DecoratorBox]);
            console.log(JSON.stringify(events));
            """;

        foreach (var target in new[] { "es2022", "es2015" })
        {
            var result = CompileProject($$"""
                {
                  "compilerOptions": {
                    "target": "{{target}}",
                    "module": "commonjs",
                    "strict": true,
                    "outDir": "out"
                  },
                  "files": ["index.ts"]
                }
                """,
                ("index.ts", source));
            var js = result.Emitted["out/index.js"];
            Assert.Contains("static get amount()", js);
            Assert.Contains("static set amount(value)", js);
            Assert.Contains("__esDecorate(", js);
            Assert.Contains(target == "es2022" ? "static #amount_accessor_storage" : "_DecoratorBox_amount_accessor_storage", js);
        }
    }

    [Fact]
    public void VerbatimCjsNamespaceExportOnlyReportsInstantiatedNamespaces()
    {
        var (diagnostics, _) = CompileProject("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "isolatedModules": false,
                "verbatimModuleSyntax": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["types.ts"]
            }
            """,
            ("types.ts", """
                export interface Date {}
                export namespace TypesOnly {
                  export type T = any;
                }
                export namespace Value {
                  export const x = 1;
                }
                """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("types.ts", 5, 1, 1287), (diagnostic.File, diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void SelfReferentialTypeParameterConstraintDefersIndexedAccessValidation()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type Fns = Record<string, (...params: unknown[]) => unknown>;
            type Map<T extends Fns> = { [K in keyof T]: T[K] };
            type AllArg<T extends Fns> = { [K in keyof T]: Parameters<T[K]> };
            function fn<T extends { x: Map<T["x"]> }>(sliceIndex: T): AllArg<T["x"]> {
              return null!;
            }
            """));
    }

    [Fact]
    public void ExportImportAliasInsideNamespaceExposesTargetMembers()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            namespace Z.M {
              export function bar() { return ""; }
            }
            namespace A.M {
              export import M = Z.M;
              export function bar() {}
              M.bar();
            }
            """));
    }

    [Fact]
    public void UniqueSymbolComputedDestructuringMatchesDeclaredProperty()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const Key = Symbol();
            interface Context { [Key]: string; }
            export const withContext = ({ [Key]: value }: Context) => value;
            const check: string = withContext(null!);
            """));
    }

    [Fact]
    public void GenericRestArrayConstraintAcceptsTupleAndAnyGenericArguments()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            interface Option<T> {
              zip<O extends Array<Option<any>>>(...others: O): Option<[T, ...O]>;
            }
            type UnzipOption<T> = T extends Option<infer V> ? V : never;
            type UnzipOptionArray<T> = {
              [K in keyof T]: T[K] extends Option<any> ? UnzipOption<T[K]> : never;
            };
            declare const first: Option<number>;
            declare const second: Option<string>;
            declare const third: Option<boolean>;
            const zipped = first.zip(second, third);
            type Check = UnzipOptionArray<[Option<string>, Option<boolean>]>;
            const values: [string, boolean] = null! as Check;
            """));
    }

    [Fact]
    public void InferredMethodReturnTypeUsesMemberGuardAssignmentNarrowing()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class C {
              private _document: Promise<string> | undefined;
              getDocument() {
                if (!this._document) {
                  this._document = Promise.resolve("x");
                }
                return this._document;
              }
            }
            const value: Promise<string> = new C().getDocument();
            """));

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            class C {
              private _document: Promise<string> | undefined;
              getDocument() { return this._document; }
            }
            const value: Promise<string> = new C().getDocument();
            """));
        Assert.Equal(2322, diagnostic.Code);
    }

    private static (
        (string File, int Line, int Column, int Code, string Message)[] Diagnostics,
        Dictionary<string, string> Emitted) CompileProject(string config, params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-audit-wave6-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            var diagnostics = result.Diagnostics
                .Select(diagnostic =>
                {
                    var file = result.Files.FirstOrDefault(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    if (file is null)
                    {
                        return (Path.GetFileName(diagnostic.FilePath), 0, 0, diagnostic.Code, diagnostic.Message);
                    }

                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (
                        Path.GetFileName(diagnostic.FilePath),
                        position.Line + 1,
                        position.Character + 1,
                        diagnostic.Code,
                        diagnostic.Message);
                })
                .OrderBy(static diagnostic => diagnostic.Item1, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Item2)
                .ThenBy(static diagnostic => diagnostic.Item3)
                .ThenBy(static diagnostic => diagnostic.Item4)
                .ToArray();
            var emitted = result.EmittedFiles.ToDictionary(
                path => Path.GetRelativePath(directory, path).Replace('\\', '/'),
                File.ReadAllText,
                StringComparer.Ordinal);
            return (diagnostics, emitted);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
