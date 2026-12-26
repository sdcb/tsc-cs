using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AuditWaveRegressionTests
{
    [Fact]
    public void DeclarationEmitterSerializesNamespaceDynamicImportAndAbstractConstructorTypes()
    {
        using var namespaceProject = TemporaryProject.Create(
            new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["declaration"] = true,
                ["outDir"] = "out",
                ["skipLibCheck"] = true,
            },
            ("dep.ts", "export class Widget { value = 1; }\n"),
            ("main.ts", """
                import * as ns from "./dep";
                export const namespaceCopy = ns;
                export const dynamicCopy = import("./dep");
                export const widget = new ns.Widget();
                """ + "\n"));

        var namespaceResult = Compiler.CompileProject(ProjectLoader.Load(namespaceProject.Directory));
        Assert.False(namespaceResult.HasErrors);
        Assert.Equal(
            "import * as ns from \"./dep\";\n" +
            "export declare const namespaceCopy: typeof ns;\n" +
            "export declare const dynamicCopy: Promise<typeof ns>;\n" +
            "export declare const widget: ns.Widget;\n",
            File.ReadAllText(Path.Combine(namespaceProject.Directory, "out", "main.d.ts")));

        using var typeProject = TemporaryProject.Create(
            new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["declaration"] = true,
                ["outDir"] = "out",
                ["skipLibCheck"] = true,
            },
            ("attr-target.d.ts", "export interface Item { value: string; }\n"),
            ("main.ts", """
                export type AbstractCtor = abstract new () => object;
                export type Attr = import("./attr-target", { with: { foo: "bar" } }).Item;
                """ + "\n"));

        var typeResult = Compiler.CompileProject(ProjectLoader.Load(typeProject.Directory));
        Assert.False(typeResult.HasErrors);
        Assert.Equal(
            "export type AbstractCtor = abstract new () => object;\n" +
            "export type Attr = import(\"./attr-target\", { with: { foo: \"bar\" } }).Item;\n",
            File.ReadAllText(Path.Combine(typeProject.Directory, "out", "main.d.ts")));
    }

    [Fact]
    public void DeclarationEmitterParenthesizesFunctionUnionsAndIntersectionArrays()
    {
        using var project = TemporaryProject.Create(
            new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["declaration"] = true,
                ["outDir"] = "out",
                ["skipLibCheck"] = true,
            },
            ("types.ts", """
                export interface A { a: number; }
                export interface B { b: string; }
                export declare const values: (A & B)[];
                """ + "\n"),
            ("main.ts", """
                import { values, type A, type B } from "./types";
                export const copy = values;
                const first: (x: number) => number = x => x;
                const second: (x: string) => string = x => x;
                export function pick(flag: boolean) { return flag ? first : second; }
                """ + "\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        Assert.False(result.HasErrors);
        Assert.Equal(
            "import { type A, type B } from \"./types\";\n" +
            "export declare const copy: (A & B)[];\n" +
            "export declare function pick(flag: boolean): ((x: number) => number) | ((x: string) => string);\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "main.d.ts")));
    }

    [Fact]
    public void EnumEvaluatorMatchesOracleForMergedEscapedPrecisionAndRadixValues()
    {
        using var project = TemporaryProject.Create(
            new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["outDir"] = "out",
                ["skipLibCheck"] = true,
            },
            ("index.ts", """
                export enum Merged { A = 1 }
                export enum Merged { B }
                export enum Names {
                  "a\nb" = 1,
                  "unicode\u0041" = 2,
                }
                export enum Pow { Value = 10 ** 23 }
                export enum Radix { Hex = 0x10000000000000000, Next }
                export enum Fast { Exact = 2 ** 62 }
                export enum Escaped {
                  VT = "\v",
                  Null = "\0",
                  NullDigit = "\x008",
                  Accent = "é",
                }
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        Assert.False(result.HasErrors);
        var javaScript = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
        Assert.Contains("Merged[Merged[\"B\"] = 0]", javaScript);
        Assert.Contains("Names[Names[\"a\\nb\"] = 1]", javaScript);
        Assert.Contains("Names[Names[\"unicodeA\"] = 2] = \"unicodeA\";", javaScript);
        Assert.Contains("Pow[Pow[\"Value\"] = 1e+23]", javaScript);
        Assert.Contains("Radix[Radix[\"Hex\"] = 18446744073709552000]", javaScript);
        Assert.Contains("Radix[Radix[\"Next\"] = 18446744073709552000]", javaScript);
        Assert.Contains("Fast[Fast[\"Exact\"] = 4611686018427388000]", javaScript);
        Assert.Contains("Escaped[\"VT\"] = \"\\v\";", javaScript);
        Assert.Contains("Escaped[\"Null\"] = \"\\0\";", javaScript);
        Assert.Contains("Escaped[\"NullDigit\"] = \"\\x008\";", javaScript);
        Assert.Contains("Escaped[\"Accent\"] = \"\\u00E9\";", javaScript);
    }

    [Fact]
    public void DestructuringAssignmentDiagnosticsMatchOracle()
    {
        var cases = new (string Source, (int Line, int Column, int Code, string Message)[] Expected)[]
        {
            (
                "const o: { readonly x: number } = { x: 1 };\n({ x: o.x } = { x: 2 });\n",
                [(2, 9, 2540, "Cannot assign to 'x' because it is a read-only property.")]
            ),
            (
                "const o: { x: number } | undefined = { x: 1 };\n({ x: o?.x } = { x: 2 });\n",
                [(2, 7, 2779, "The left-hand side of an assignment expression may not be an optional property access.")]
            ),
            (
                "[1] = [1];\n",
                [(1, 2, 2364, "The left-hand side of an assignment expression must be a variable or a property access.")]
            ),
            (
                "const x = 1;\n[x] = [2];\n",
                [(2, 2, 2588, "Cannot assign to 'x' because it is a constant.")]
            ),
            (
                "let o: { a: number } | null = null;\n({} = o);\n",
                [(2, 2, 2531, "Object is possibly 'null'.")]
            ),
            (
                "let a: number;\n({ a } = 1 as any as number);\n",
                [(2, 4, 2339, "Property 'a' does not exist on type 'Number'.")]
            ),
            (
                "let a: any;\n[...a, a] = [1, 2];\n",
                [(2, 2, 2462, "A rest element must be last in a destructuring pattern.")]
            ),
            (
                "let a: number;\n[a] = 123;\n",
                [(2, 1, 2488, "Type '123' must have a '[Symbol.iterator]()' method that returns an iterator.")]
            ),
            (
                "let a: number;\n({ a } = { a: \"bad\" });\n",
                [(2, 4, 2322, "Type 'string' is not assignable to type 'number'.")]
            ),
            (
                "({ missing } = { missing: 1 });\n",
                [(1, 4, 18004, "No value exists in scope for the shorthand property 'missing'. Either declare one or provide an initializer.")]
            ),
        };

        foreach (var (source, expected) in cases)
        {
            Assert.Equal(expected, TestCompiler.CompileDiagnosticsWithPositions(source));
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "let a: number;\n[a = 1] = [] as [];\n"));
    }

    [Fact]
    public void ClassCoreGrammarFlowAndSuperDiagnosticsMatchOracle()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class C {
              x: number;
              constructor(src: { x: number }) {
                ({ x: this.x } = src);
              }
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class C {
              static a: number;
              static { this.a = 1; }
              static b = C.a;
            }
            """));

        Assert.Equal(
            [(2, 17, 2729, "Property 'a' is used before its initialization.")],
            TestCompiler.CompileDiagnosticsWithPositions("""
                class C {
                  static { this.a = 1; }
                  static a: number;
                }
                """));

        Assert.Equal(
            [(1, 15, 1052, "A 'set' accessor parameter cannot have an initializer."),
             (1, 15, 7032, "Property 'x' implicitly has type 'any', because its set accessor lacks a parameter type annotation.")],
            TestCompiler.CompileDiagnosticsWithPositions("class C { set x(v = 1) {} }"));

        Assert.Equal(
            [(1, 24, 1016, "A required parameter cannot follow an optional parameter.")],
            TestCompiler.CompileDiagnosticsWithPositions("function f(a?: number, b: number) {}"));
        Assert.Equal(
            [(1, 21, 2706, "Required type parameters may not follow optional type parameters.")],
            TestCompiler.CompileDiagnosticsWithPositions("class C<T = string, U> {}"));

        Assert.Equal(
            [(1, 11, 2871, "This expression is always nullish.")],
            TestCompiler.CompileDiagnosticsWithPositions("const x = null ?? 1;"));
        Assert.Equal(
            [(1, 11, 2869, "Right operand of ?? is unreachable because the left operand is never nullish.")],
            TestCompiler.CompileDiagnosticsWithPositions("const x = 1 ?? 2;"));

        Assert.Equal(
            [(2, 3, 2393, "Duplicate function implementation."),
             (3, 3, 2393, "Duplicate function implementation.")],
            TestCompiler.CompileDiagnosticsWithPositions("class C {\n  m() {}\n  m() {}\n}"));

        Assert.Equal(
            [(4, 9, 17009, "'super' must be called before accessing 'this' in the constructor of a derived class.")],
            TestCompiler.CompileDiagnosticsWithPositions("""
                class B { y = 1; }
                class C extends B {
                  constructor() {
                    ({ [this.y]() {} });
                    super();
                  }
                }
                """));
        Assert.Equal(
            [(4, 11, 1034, "'super' must be followed by an argument list or member access.")],
            TestCompiler.CompileDiagnosticsWithPositions("""
                class B {}
                class C extends B {
                  constructor() {
                    (super)();
                  }
                }
                """));
    }

    [Fact]
    public void OptionControlledFlowAndErasableSyntaxDiagnosticsMatchOracle()
    {
        Assert.Equal(
            [(3, 3, 7027, "Unreachable code detected.")],
            CompileProjectDiagnostics(
                new Dictionary<string, object?> { ["strict"] = true, ["noEmit"] = true, ["allowUnreachableCode"] = false },
                ("index.ts", "function f() {\n  return;\n  const x = 1;\n}\n")));
        Assert.Equal(
            [(1, 1, 7028, "Unused label.")],
            CompileProjectDiagnostics(
                new Dictionary<string, object?> { ["strict"] = true, ["noEmit"] = true, ["allowUnusedLabels"] = false },
                ("index.ts", "a: while (false) {}\n")));
        Assert.Equal(
            [(3, 5, 7029, "Fallthrough case in switch.")],
            CompileProjectDiagnostics(
                new Dictionary<string, object?> { ["strict"] = true, ["noEmit"] = true, ["noFallthroughCasesInSwitch"] = true },
                ("index.ts", "function f(x: number) {\n  switch (x) {\n    case 1:\n      x++;\n    case 2:\n      return;\n  }\n}\n")));

        Assert.Equal(
            [(1, 6, 1294, "This syntax is not allowed when 'erasableSyntaxOnly' is enabled."),
             (2, 23, 1294, "This syntax is not allowed when 'erasableSyntaxOnly' is enabled.")],
            CompileProjectDiagnostics(
                new Dictionary<string, object?> { ["strict"] = true, ["noEmit"] = true, ["erasableSyntaxOnly"] = true },
                ("index.ts", "enum E { A }\nclass C { constructor(public x: number) {} }\n")));
    }

    [Fact]
    public void EnumConstantVariablesFoldWithoutDiagnostics()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const S = "a";
            const N = 1;
            enum E { A = S, B = N, C }
            """));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("enum E { A = 0x10000000000000000, B }"));
    }

    [Fact]
    public void DeclarationEmitterHandlesAsyncImportsExternalTypeRenamesAndBarrelNamespaces()
    {
        using var asyncProject = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("dep.ts", "export class Widget { value = 1; }\n"),
            ("main.ts", """
                import * as ns from "./dep";
                export const promised = Promise.resolve(ns);
                export const loaded = (async () => await import("./dep"))();
                export async function widget() {
                  const models = await import("./dep");
                  return models.Widget;
                }
                """ + "\n"));

        var asyncResult = Compiler.CompileProject(ProjectLoader.Load(asyncProject.Directory));
        Assert.False(asyncResult.HasErrors);
        Assert.Equal(
            "import * as ns from \"./dep\";\n" +
            "export declare const promised: Promise<typeof ns>;\n" +
            "export declare const loaded: Promise<typeof ns>;\n" +
            "export declare function widget(): Promise<typeof ns.Widget>;\n",
            File.ReadAllText(Path.Combine(asyncProject.Directory, "out", "main.d.ts")));

        using var externalProject = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("dep.ts", """
                export interface A { a: number; }
                export interface B { b: string; }
                export declare const funcs: ((x: A) => B)[];
                """ + "\n"),
            ("main.ts", "import { funcs } from \"./dep\";\nexport const copy = funcs;\n"));

        var externalResult = Compiler.CompileProject(ProjectLoader.Load(externalProject.Directory));
        Assert.False(externalResult.HasErrors);
        Assert.Equal(
            "export declare const copy: ((x: import(\"./dep\").A) => import(\"./dep\").B)[];\n",
            File.ReadAllText(Path.Combine(externalProject.Directory, "out", "main.d.ts")));

        using var barrelProject = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("dep.ts", "export class Widget { value = 1; }\n"),
            ("barrel.ts", "export * as Models from \"./dep\";\n"),
            ("main.ts", """
                import { Models } from "./barrel";
                export const widget = new Models.Widget();
                """ + "\n"));

        var barrelResult = Compiler.CompileProject(ProjectLoader.Load(barrelProject.Directory));
        Assert.False(barrelResult.HasErrors);
        Assert.Equal(
            "import { Models } from \"./barrel\";\n" +
            "export declare const widget: Models.Widget;\n",
            File.ReadAllText(Path.Combine(barrelProject.Directory, "out", "main.d.ts")));
    }

    [Fact]
    public void ConstAndAmbientConditionalEnumInitializersReportOracleDiagnostics()
    {
        Assert.Equal(
            [(2, 7, 2474, "const enum member initializers must be constant expressions.")],
            TestCompiler.CompileDiagnosticsWithPositions("export const enum E {\n  A = true ? 1 : 2,\n}\n"));
        Assert.Equal(
            [(2, 7, 1066, "In ambient enum declarations member initializer must be constant expression.")],
            TestCompiler.CompileDiagnosticsWithPositions("export declare enum E {\n  A = true ? 1 : 2,\n}\n"));
    }

    [Fact]
    public void ConstructorDestructuringDefiniteAssignmentKeepsPathSensitivity()
    {
        foreach (var source in new[]
                 {
                     "class C {\n  x: number;\n  constructor(src: { x: number }, cond: boolean) {\n    if (cond) ({ x: this.x } = src);\n  }\n}\n",
                     "class C {\n  x: number;\n  constructor(src: { x: number }, cond: boolean) {\n    if (cond) return;\n    ({ x: this.x } = src);\n  }\n}\n",
                     "class C {\n  x: number;\n  constructor(src: { x: number }, cond: boolean) {\n    while (cond) ({ x: this.x } = src);\n  }\n}\n",
                 })
        {
            Assert.Equal(
                [(2, 3, 2564, "Property 'x' has no initializer and is not definitely assigned in the constructor.")],
                TestCompiler.CompileDiagnosticsWithPositions(source));
        }
    }

    [Fact]
    public void LabelUsageAndAmbientErasableSyntaxFollowOracle()
    {
        Assert.Empty(CompileProjectDiagnostics(
            new Dictionary<string, object?>
            {
                ["strict"] = true,
                ["noEmit"] = true,
                ["allowUnusedLabels"] = false,
            },
            ("index.ts", "a: while (true) { continue a; }\n")));

        Assert.Equal(
            [(3, 3, 7027, "Unreachable code detected.")],
            CompileProjectDiagnostics(
                new Dictionary<string, object?>
                {
                    ["strict"] = true,
                    ["noEmit"] = true,
                    ["allowUnreachableCode"] = false,
                },
                ("index.ts", "function f() {\n  return;\n  const x = 1;\n  const y = 2;\n}\n")));

        var erasable = new Dictionary<string, object?>
        {
            ["strict"] = true,
            ["noEmit"] = true,
            ["erasableSyntaxOnly"] = true,
        };
        Assert.Empty(CompileProjectDiagnostics(erasable, ("index.ts", "declare enum E { A }\n")));
        Assert.Empty(CompileProjectDiagnostics(erasable, ("index.ts", "declare const enum E { A }\n")));
        Assert.Empty(CompileProjectDiagnostics(erasable, ("index.ts", "declare namespace N { enum E { A } }\n")));
        Assert.Equal(
            [(1, 11, 1294, "This syntax is not allowed when 'erasableSyntaxOnly' is enabled.")],
            CompileProjectDiagnostics(erasable, ("index.ts", "namespace N { console.log(1); }\n")));
        Assert.Equal(
            [(2, 1, 1294, "This syntax is not allowed when 'erasableSyntaxOnly' is enabled.")],
            CompileProjectDiagnostics(
                erasable,
                ("index.ts", "declare namespace N { const X: number; }\nimport X = N.X;\n")));
        Assert.Equal(
            [(2, 1, 1294, "This syntax is not allowed when 'erasableSyntaxOnly' is enabled.")],
            CompileProjectDiagnostics(
                new Dictionary<string, object?>
                {
                    ["strict"] = true,
                    ["noEmit"] = true,
                    ["erasableSyntaxOnly"] = true,
                    ["module"] = "commonjs",
                },
                ("index.ts", "const x = 1;\nexport = x;\n")));
    }

    [Fact]
    public void EnumConstantVariablesRespectScopeOrderQualifiedNamesAndSpecialNumbers()
    {
        Assert.Equal(
            [(2, 14, 18033, "Type 'string' is not assignable to type 'number' as required for computed enum member values.")],
            TestCompiler.CompileDiagnosticsWithPositions("const S = \"a\" as const;\nenum E { A = S }"));
        Assert.Equal(
            [(2, 14, 18033, "Type 'boolean' is not assignable to type 'number' as required for computed enum member values.")],
            TestCompiler.CompileDiagnosticsWithPositions("const B = true;\nenum E { A = B }"));

        using var project = TemporaryProject.Create(
            new Dictionary<string, object?>
            {
                ["strict"] = true,
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["outDir"] = "out",
                ["skipLibCheck"] = true,
            },
            ("index.ts", """
                const S = "outer";
                function f() {
                  const S = "inner";
                  enum Local { A = S }
                }
                const N = Infinity;
                enum Special { A = N, B }
                namespace NS { export const X = 2; }
                enum FromNamespace { Y = NS.X, Z }
                enum Source { X = 1 }
                const Alias = Source.X;
                enum FromOther { Y = Alias, Z }
                enum Forward { A = Late }
                const Late = 1;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        var javaScript = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
        Assert.Contains("Local[\"A\"] = \"inner\";", javaScript);
        Assert.Contains("Special[Special[\"A\"] = Infinity] = \"A\";", javaScript);
        Assert.Contains("Special[Special[\"B\"] = Infinity] = \"B\";", javaScript);
        Assert.Contains("FromNamespace[FromNamespace[\"Y\"] = 2] = \"Y\";", javaScript);
        Assert.Contains("FromNamespace[FromNamespace[\"Z\"] = 3] = \"Z\";", javaScript);
        Assert.Contains("FromOther[FromOther[\"Y\"] = 1] = \"Y\";", javaScript);
        Assert.Contains("FromOther[FromOther[\"Z\"] = 2] = \"Z\";", javaScript);
        Assert.Contains("Forward[Forward[\"A\"] = Late] = \"A\";", javaScript);
        Assert.DoesNotContain("Forward[Forward[\"A\"] = 1]", javaScript);
    }

    [Fact]
    public void AssertionFlowTargetsUseDottedNamesAndExplicitReceiverTypes()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            interface Box { assertTruthy(): asserts this; }
            function f(box: Box) { box.assertTruthy(); }
            """));
        Assert.Equal(
            [(2, 31, 2775, "Assertions require every name in the call target to be declared with an explicit type annotation."),
             (2, 31, 18047, "'box' is possibly 'null'.")],
            TestCompiler.CompileDiagnosticsWithPositions("""
                interface Box { assertTruthy(): asserts this; }
                function f(box: Box | null) { box.assertTruthy(); }
                """));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class Delegate {
              private assertSelf(): asserts this {}
              run() { this.assertSelf(); }
            }
            """));
    }

    [Fact]
    public void ParserWave2BlockerRegressionsMatchOracle()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare namespace string { export interface Foo { a: number } }
            type PrimitiveNamespace = string.Foo;
            type KeywordTuple = [type: string, class: number, default?: boolean];
            namespace A.type {}
            declare const x: any;
            declare const y: any;
            declare const xs: any[];
            for (const { a = x in y } of xs) {}
            class C {
              #x = 1;
              get(): typeof this.#x { throw 0; }
              "\u0063onstructor"(value: number) {}
            }
            new C(1);
            async function f() {
              type FunctionType = (await: string) => void;
              type MappedType = { [await in keyof any]: any };
            }
            """));

        Assert.Equal(
            [(1, 10, 2693, "'string' only refers to a type, but is being used as a value here.")],
            TestCompiler.CompileDiagnosticsWithPositions("type T = string.Foo;"));
        Assert.Equal(
            [(1, 11, 2392, "Multiple constructor implementations are not allowed."),
             (1, 28, 2392, "Multiple constructor implementations are not allowed.")],
            TestCompiler.CompileDiagnosticsWithPositions(
                "class C { constructor() {} \"\\u0063onstructor\"() {} }"));
        Assert.Equal(
            [(2, 13, 1212, "Identifier expected. 'yield' is a reserved word in strict mode.")],
            TestCompiler.CompileDiagnosticsWithPositions(
                "function* g() {\n  type F = (yield: string) => void;\n}"));
        Assert.Equal(
            [(1, 13, 1005, "'=' expected.")],
            TestCompiler.CompileDiagnosticsWithPositions(
                "import type \"./mod\";",
                module: "esnext"));
    }

    [Theory]
    [InlineData("nodenext")]
    [InlineData("node20")]
    public void CommonJsNamespaceImportSeesEsmModuleExportsProperties(string moduleKind)
    {
        using var project = TemporaryProject.Create(
            new Dictionary<string, object?>
            {
                ["strict"] = true,
                ["noEmit"] = true,
                ["module"] = moduleKind,
                ["moduleResolution"] = "nodenext",
                ["skipLibCheck"] = true,
            },
            ("esm.mts", "const api = { x: 42 }; export { api as \"module.exports\" }; export const other = 1;\n"),
            ("main.cts", "import * as ns from \"./esm.mjs\";\nconst x: number = ns.x;\nconst bad: string = ns.x;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void AmbientLiteralAndReadonlyInitializersFollowOracle()
    {
        var options = new Dictionary<string, object?>
        {
            ["strict"] = true,
            ["noEmit"] = true,
            ["target"] = "esnext",
        };

        foreach (var source in new[]
                 {
                     "declare const b = true; declare const f = false;",
                     "declare const b = 1n; declare const n = -0x10n;",
                     "declare class C { readonly x = 1; readonly y = \"a\"; }",
                     "declare class C { readonly x = true; readonly y = 1n; }",
                     "declare enum E { A = 1 } declare class C { readonly x = E.A; readonly y = E[\"A\"]; }",
                     "declare const x = -1;",
                 })
        {
            Assert.Empty(CompileProjectDiagnostics(options, ("index.ts", source)));
        }

        Assert.Equal(
            [(1, 19, 1254, "A 'const' initializer in an ambient context must be a string or numeric literal or literal enum reference.")],
            CompileProjectDiagnostics(options, ("index.ts", "declare const x = +1;")));
        Assert.Equal(
            [(1, 19, 1254, "A 'const' initializer in an ambient context must be a string or numeric literal or literal enum reference.")],
            CompileProjectDiagnostics(options, ("index.ts", "declare const x = (1);")));
        Assert.Equal(
            [(1, 27, 1039, "Initializers are not allowed in ambient contexts.")],
            CompileProjectDiagnostics(options, ("index.ts", "declare const x: number = 1;")));
        Assert.Equal(
            [(1, 40, 1039, "Initializers are not allowed in ambient contexts.")],
            CompileProjectDiagnostics(options, ("index.ts", "declare class C { readonly x: number = 1; }")));
    }

    [Fact]
    public void MissingSemicolonSpellingSuggestionsUseOracleDistance()
    {
        var options = new Dictionary<string, object?> { ["strict"] = true, ["noEmit"] = true };
        Assert.Equal(
            [(1, 1, 1434, "Unexpected keyword or identifier.")],
            CompileProjectDiagnostics(options, ("index.ts", "foo 1;")));
        Assert.Equal(
            [(1, 1, 1434, "Unexpected keyword or identifier.")],
            CompileProjectDiagnostics(options, ("index.ts", "bar 1;")));
        Assert.Equal(
            [(1, 1, 1435, "Unknown keyword or identifier. Did you mean 'return'?")],
            CompileProjectDiagnostics(options, ("index.ts", "retrn 1;")));
    }

    [Fact]
    public void ClassHeritageMissingNamesMatchOracle()
    {
        var options = new Dictionary<string, object?>
        {
            ["strict"] = true,
            ["noEmit"] = true,
            ["module"] = "esnext",
            ["moduleResolution"] = "bundler",
        };

        Assert.Equal(
            [(1, 17, 2304, "Cannot find name 'MissingBase'.")],
            CompileProjectDiagnostics(options, ("index.ts", "class C extends MissingBase {}")));
        Assert.Equal(
            [(1, 17, 2304, "Cannot find name 'MissingBase'.")],
            CompileProjectDiagnostics(options, ("index.ts", "class C extends MissingBase<string> {}")));
        Assert.Equal(
            [(1, 17, 2304, "Cannot find name 'MissingBase'."),
             (1, 29, 1172, "'extends' clause already seen.")],
            CompileProjectDiagnostics(options, ("index.ts", "class C extends MissingBase extends Other {}")));
        Assert.Equal(
            [(1, 56, 2339, "Property 'Missing' does not exist on type 'typeof N'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", "namespace N { export class Base {} } class C extends N.Missing {}")));
    }

    [Fact]
    public void ClassMemberAccessibilityMatchesOracle()
    {
        var diagnostics = CompileProjectDiagnostics(
            new Dictionary<string, object?> { ["strict"] = true, ["noEmit"] = true },
            ("index.ts", """
                declare class C {
                  private secret: number;
                  protected item: number;
                  protected method(c: C): number;
                }
                declare const c: C;
                const a = c.secret;
                const b = c.item;
                const call = c.method(c);
                class D extends C {
                  bad = (c: C) => c.item;
                  good = (d: D) => d.item;
                }
                """));

        Assert.Equal(
            [(7, 13, 2341, "Property 'secret' is private and only accessible within class 'C'."),
             (8, 13, 2445, "Property 'item' is protected and only accessible within class 'C' and its subclasses."),
             (9, 16, 2445, "Property 'method' is protected and only accessible within class 'C' and its subclasses."),
             (11, 21, 2446, "Property 'item' is protected and only accessible through an instance of class 'D'. This is an instance of class 'C'.")],
            diagnostics);
    }

    [Fact]
    public void NamespaceExportAndMappedVisibilityMatchOracle()
    {
        var diagnostics = CompileProjectDiagnostics(
            new Dictionary<string, object?> { ["strict"] = true, ["noEmit"] = true, ["target"] = "esnext" },
            ("index.ts", """
                namespace N {
                  export const x = 1;
                  export let y = 1;
                }
                N.x = 1;
                N.x += 1;
                N.x++;
                N.y = 2;
                class C {
                  private x = 1;
                  protected y = 2;
                  public z = 3;
                }
                type K = keyof C;
                const goodK: K = "z";
                const badK: K = "x";
                type Mapped = { [P in keyof C]: C[P] };
                declare const mapped: Mapped;
                const leak = mapped.x;
                """));

        Assert.Equal(
            [(5, 3, 2540, "Cannot assign to 'x' because it is a read-only property."),
             (6, 3, 2540, "Cannot assign to 'x' because it is a read-only property."),
             (7, 3, 2540, "Cannot assign to 'x' because it is a read-only property."),
             (16, 7, 2322, "Type '\"x\"' is not assignable to type '\"z\"'."),
             (19, 21, 2339, "Property 'x' does not exist on type 'Mapped'.")],
            diagnostics);
    }

    [Fact]
    public void EmptyObjectExcessPropertyTargetsMatchOracle()
    {
        var options = new Dictionary<string, object?> { ["strict"] = true, ["noEmit"] = true };
        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("index.ts", """
                interface Empty {}
                type EmptyAlias = {};
                type EmptyMapped = { [K in never]: number };
                const a: {} = { x: "bad" };
                const b: Empty = { x: "bad" };
                const c: EmptyAlias = { x: "bad" };
                const d: EmptyMapped = { x: "bad" };
                const e: Pick<{ x: number }, never> = { x: "bad" };
                const f: Partial<Empty> = { x: "bad" };
                """)));
        Assert.Equal(
            [(2, 22, 2353, "Object literal may only specify known properties, and 'x' does not exist in type 'One'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", "interface One { a: number; }\nconst value: One = { x: 1 };")));
    }

    [Fact]
    public void OverloadFailureSelectionAndDisplayMatchOracle()
    {
        var options = new Dictionary<string, object?>
        {
            ["strict"] = true,
            ["noEmit"] = true,
            ["target"] = "esnext",
        };

        Assert.Equal(
            [(3, 1, 2554, "Expected 2-3 arguments, but got 0."),
             (4, 1, 2554, "Expected 2-3 arguments, but got 1."),
             (5, 12, 2554, "Expected 2-3 arguments, but got 4.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", """
                    declare function f(a: string, b: string): void;
                    declare function f(a: number, b: number, c: number): void;
                    f();
                    f(true);
                    f(1, 2, 3, 4);
                    """)));

        Assert.Equal(
            [(3, 20, 2345, "Argument of type 'boolean' is not assignable to parameter of type 'number'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", """
                    declare function f(a: string, b: string): "one";
                    declare function f(a: number): "two";
                    const r: "one" = f(true);
                    """)));

        Assert.Equal(
            [(1, 41, 2345, "Argument of type 'string' is not assignable to parameter of type 'number'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", "declare function f(b?: number): void; f(\"x\");")));
        Assert.Equal(
            [(1, 61, 2345, "Argument of type 'true' is not assignable to parameter of type 'string | number | undefined'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", "declare function f(b: string | number | undefined): void; f(true);")));
    }

    [Fact]
    public void NamespaceTypeofDecoratorAndJsxFixesMatchOracle()
    {
        var options = new Dictionary<string, object?>
        {
            ["strict"] = true,
            ["noEmit"] = true,
            ["target"] = "esnext",
            ["jsx"] = "preserve",
        };

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("index.ts", """
                namespace N {
                  export const x = 1;
                  export function f() {}
                  export type T = typeof x;
                  export type F = typeof f;
                }
                const ok: N.T = 1;
                const fn: N.F = () => {};
                """)));

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("index.ts", """
                declare const dec: (
                  value: undefined,
                  context: ClassFieldDecoratorContext<C, number>,
                ) => (value: number) => number;
                class C { @dec x = 1; }
                """)));

        Assert.Equal(
            [(3, 17, 2344, "Type 'number' does not satisfy the constraint 'string'.")],
            CompileProjectDiagnostics(
                options,
                ("index.tsx", """
                    declare namespace JSX { interface Element {} interface IntrinsicElements {} }
                    declare function Comp<T extends string>(props: { value: T }): JSX.Element;
                    const v = <Comp<number> value={1} />;
                    """)));

        Assert.Equal(
            [(3, 17, 2783, "'x' is specified more than once, so this usage will be overwritten.")],
            CompileProjectDiagnostics(
                options,
                ("index.tsx", """
                    declare namespace JSX { interface Element {} interface IntrinsicElements {} }
                    declare function Comp(props: { x: number }): JSX.Element;
                    const v = <Comp x={1} {...{ x: 2 }} />;
                    """)));
    }

    [Fact]
    public void MergedNamespaceBlocksKeepLexicalScopesIsolatedAndExposeOnlyExports()
    {
        var options = new Dictionary<string, object?>
        {
            ["strict"] = true,
            ["noEmit"] = true,
            ["target"] = "esnext",
        };

        Assert.Equal(
            [(7, 17, 2304, "Cannot find name 'Secret'."),
             (8, 17, 2304, "Cannot find name 'Alias'."),
             (9, 18, 2304, "Cannot find name 'value'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", """
                    namespace N {
                      interface Secret {}
                      type Alias = number;
                      const value = 1;
                    }
                    namespace N {
                      export let a: Secret;
                      export let b: Alias;
                      export let c = value;
                    }
                    """)));

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("index.ts", """
                namespace N { interface P { a: number } type Q = number; const x = 1; function f() {} class C {} enum E { A } }
                namespace N { interface P { b: string } type Q = string; const x = 2; function f() { return 1; } class C {} enum E { B } export const y = x; }
                """)));

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("index.ts", """
                namespace N { export interface P { a: number } export type Q = P; export namespace B { export interface R { b: string } } }
                namespace N { export let p: P; export let q: Q; export namespace B { export let r: R; } }
                """)));

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("index.ts", """
                namespace N {
                  interface Base { a: number }
                  class Parent { a = 1; }
                  class Child extends Parent implements Base { a = 1; get value(): Base { return { a: 2 }; } }
                  export namespace B { export class Nested extends Parent implements Base { a = 3; get value(): Base { return { a: 4 }; } } }
                  class StaticThis { static a = 1; static b = this.a; }
                }
                """)));

        Assert.Equal(
            [(1, 142, 2353, "Object literal may only specify known properties, and 'outer' does not exist in type 'P'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", "namespace A { interface P { outer: number } export namespace B { export interface P { b: number } } export namespace B { export let x: P = { outer: 1 }; } }")));

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("index.ts", "namespace A { interface P { outer: number } export namespace B { export interface P { b: number } } export namespace B { export let x: P = { b: 1 }; } }")));

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("index.ts", "declare namespace N { interface P {} } declare namespace N { export let x: P; }")));
    }

    [Fact]
    public void NamespaceExportConsistencyAndAugmentationRulesMatchOracle()
    {
        var options = new Dictionary<string, object?>
        {
            ["strict"] = true,
            ["noEmit"] = true,
            ["target"] = "esnext",
            ["module"] = "esnext",
            ["moduleResolution"] = "bundler",
        };

        Assert.Equal(
            [(1, 18, 2395, "Individual declarations in merged declaration 'N' must be all exported or all local."),
             (2, 11, 2395, "Individual declarations in merged declaration 'N' must be all exported or all local."),
             (3, 19, 2694, "Namespace 'N' has no exported member 'I'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", """
                    export namespace N { export interface I { a: number } }
                    namespace N { export interface J { b: string } }
                    export type T = N.I;
                    export type U = N.J;
                    """)));

        Assert.Equal(
            [(2, 20, 2395, "Individual declarations in merged declaration 'B' must be all exported or all local."),
             (3, 13, 2395, "Individual declarations in merged declaration 'B' must be all exported or all local."),
             (6, 14, 2694, "Namespace 'A.B' has no exported member 'J'.")],
            CompileProjectDiagnostics(
                options,
                ("index.ts", """
                    namespace A {
                      export namespace B { export interface I { a: number } }
                      namespace B { export interface J { b: string } }
                    }
                    type T = A.B.I;
                    type U = A.B.J;
                    """)));

        Assert.Equal(
            [(3, 3, 2666, "Exports and export assignments are not permitted in module augmentations.")],
            CompileProjectDiagnostics(
                options,
                ("mod.ts", "export interface Foo { a: number; }"),
                ("aug.ts", """
                    import "./mod";
                    declare module "./mod" {
                      export {};
                    }
                    """)));

        Assert.Equal(
            [(3, 3, 2666, "Exports and export assignments are not permitted in module augmentations."),
             (3, 28, 2353, "Object literal may only specify known properties, and 'b' does not exist in type 'Foo'.")],
            CompileProjectDiagnostics(
                options,
                ("mod.ts", "export interface Foo { a: number; }"),
                ("aug.ts", """
                    import "./mod";
                    declare module "./mod" {
                      export {};
                      interface Foo { b: string; }
                    }
                    """),
                ("case.ts", """
                    import { Foo } from "./mod";
                    const ok: Foo = { a: 1 };
                    const extra: Foo = { a: 1, b: "x" };
                    """)));

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("mod.ts", "export interface Foo { a: number; }"),
            ("aug.ts", """
                import "./mod";
                declare module "./mod" {
                  interface Foo { b: string; }
                }
                """),
            ("case.ts", """
                import { Foo } from "./mod";
                const ok: Foo = { a: 1, b: "x" };
                """)));
    }

    [Fact]
    public void ModuleResolutionWave3ConfigTypesRootsAndExportsMatchOracle()
    {
        static Dictionary<string, object?> Options() => new()
        {
            ["strict"] = true,
            ["noEmit"] = true,
            ["target"] = "esnext",
            ["module"] = "esnext",
            ["moduleResolution"] = "bundler",
        };

        var configDirOptions = Options();
        configDirOptions["baseUrl"] = ".";
        configDirOptions["paths"] = new Dictionary<string, object?>
        {
            ["@x/*"] = new[] { "${configDir}/src/*" },
        };
        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            configDirOptions,
            ["main.ts"],
            ("src/foo.ts", "export const x = 1;"),
            ("main.ts", "import { x } from '@x/foo'; const y: number = x;")));

        var typeRootsOptions = Options();
        typeRootsOptions["typeRoots"] = new[] { "types" };
        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            typeRootsOptions,
            ["main.ts"],
            ("types/foo/index.d.ts", "export declare const x: number;"),
            ("types/bar.d.ts", "export declare const y: number;"),
            ("main.ts", "import { x } from 'foo'; import { y } from 'bar'; const z: number = x + y;")));

        var typesVersionOptions = Options();
        typesVersionOptions["types"] = new[] { "pkg" };
        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            typesVersionOptions,
            ["main.ts"],
            ("node_modules/@types/pkg/package.json", "{\"types\":\"index.d.ts\",\"typesVersions\":{\"*\":{\"index.d.ts\":[\"./v2/index.d.ts\"]}}}"),
            ("node_modules/@types/pkg/index.d.ts", "declare const MAGIC: 'root';"),
            ("node_modules/@types/pkg/v2/index.d.ts", "declare const MAGIC: 1;"),
            ("main.ts", "const v: 1 = MAGIC;")));

        var exportsOrderOptions = Options();
        exportsOrderOptions["types"] = new[] { "pkg/sub/x" };
        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            exportsOrderOptions,
            ["main.ts"],
            ("node_modules/@types/pkg/package.json", "{\"exports\":{\"/*\":\"./wrong/*.d.ts\",\"./sub/*\":\"./right/*.d.ts\"}}"),
            ("node_modules/@types/pkg/wrong/x.d.ts", "declare const VALUE: number;"),
            ("node_modules/@types/pkg/right/x.d.ts", "declare const VALUE: string;"),
            ("main.ts", "const v: string = VALUE;")));

        var tsTargetOptions = Options();
        tsTargetOptions["types"] = new[] { "pkg" };
        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            tsTargetOptions,
            ["main.ts"],
            ("node_modules/@types/pkg/package.json", "{\"types\":\"./index.ts\"}"),
            ("node_modules/@types/pkg/index.ts", "declare const MAGIC: number;"),
            ("main.ts", "const v: number = MAGIC;")));

        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            Options(),
            ["main.ts"],
            ("node_modules/pkg/package.json", "{\"types\":\"./index.d.ts\",\"typesVersions\":{\"*\":{\"index.d.ts\":[\"./v2/index.d.ts\"]}}}"),
            ("node_modules/pkg/index.d.ts", "export declare const x: 'root';"),
            ("node_modules/pkg/v2/index.d.ts", "export declare const x: 'v2';"),
            ("main.ts", "import { x } from 'pkg'; const v: 'v2' = x;")));

        Assert.Equal(
            [(1, 19, 2307, "Cannot find module 'foo' or its corresponding type declarations.")],
            CompileProjectDiagnosticsWithRoots(
                Options(),
                ["main.ts"],
                ("node_modules/@types/foo/package.json", "{\"exports\":{\".\":\"./index.ts\"}}"),
                ("node_modules/@types/foo/index.ts", "export declare const x: number;"),
                ("main.ts", "import { x } from 'foo'; const n: number = x;")));

        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            Options(),
            ["main.ts"],
            ("node_modules/@types/foo/package.json", "{\"exports\":{\".\":\"./index.d.ts\"}}"),
            ("node_modules/@types/foo/index.d.ts", "export declare const x: number;"),
            ("main.ts", "import { x } from 'foo'; const n: number = x;")));

        Assert.Equal(
            [(1, 19, 5097, "An import path can only end with a '.ts' extension when 'allowImportingTsExtensions' is enabled.")],
            CompileProjectDiagnosticsWithRoots(
                Options(),
                ["main.ts"],
                ("node_modules/pkg/package.json", "{\"exports\":{\"./*.omg\":\"./*\"}}"),
                ("node_modules/pkg/foo.ts", "export declare const x: number;"),
                ("main.ts", "import { x } from 'pkg/foo.ts.omg'; const n: number = x;")));
    }

    [Fact]
    public void StarReExportsResolveAliasesAndTypeOnlyWrappersBeforeReportingAmbiguity()
    {
        var options = new Dictionary<string, object?>
        {
            ["target"] = "es2022",
            ["module"] = "esnext",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipLibCheck"] = true,
        };

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("a.ts", "export const x = 1;\n"),
            ("b.ts", "import { x } from \"./a\";\nexport { x };\n"),
            ("main.ts", "export * from \"./a\";\nexport * from \"./b\";\n")));

        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("a.ts", "export const x = 1;\n"),
            ("b.ts", "export type * from \"./a\";\n"),
            ("main.ts", "export * from \"./a\";\nexport * from \"./b\";\n")));

        Assert.Equal(
            [(2, 1, 2308, "Module \"./a\" has already exported a member named 'x'. Consider explicitly re-exporting to resolve the ambiguity.")],
            CompileProjectDiagnostics(
                options,
                ("a.ts", "export const x = 1;\n"),
                ("b.ts", "export const x = 2;\n"),
                ("main.ts", "export * from \"./a\";\nexport * from \"./b\";\n")));
    }

    [Fact]
    public void LocalExportSpecifiersReportTypeOnlySafetyDiagnostics()
    {
        Dictionary<string, object?> Options(string flag, bool enabled = true) => new()
        {
            ["target"] = "es2022",
            ["module"] = "esnext",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipLibCheck"] = true,
            [flag] = enabled,
        };

        const string localInterface = "interface T {}\nexport { T };\n";
        Assert.Equal(
            [(2, 10, 1205, "Re-exporting a type when 'isolatedModules' is enabled requires using 'export type'.")],
            CompileProjectDiagnostics(Options("isolatedModules"), ("main.ts", localInterface)));
        Assert.Equal(
            [(2, 10, 1205, "Re-exporting a type when 'verbatimModuleSyntax' is enabled requires using 'export type'.")],
            CompileProjectDiagnostics(Options("verbatimModuleSyntax"), ("main.ts", localInterface)));

        Assert.Equal(
            [(2, 10, 1205, "Re-exporting a type when 'verbatimModuleSyntax' is enabled requires using 'export type'.")],
            CompileProjectDiagnostics(
                Options("verbatimModuleSyntax"),
                ("dep.ts", "export interface T {}\n"),
                ("main.ts", "import type { T } from \"./dep\";\nexport { T };\n")));

        Assert.Equal(
            [(2, 10, 1448, "'NS' resolves to a type-only declaration and must be re-exported using a type-only re-export when 'verbatimModuleSyntax' is enabled.")],
            CompileProjectDiagnostics(
                Options("verbatimModuleSyntax"),
                ("dep.ts", "export interface T {}\n"),
                ("main.ts", "import type * as NS from \"./dep\";\nexport { NS };\n")));

        Assert.Empty(CompileProjectDiagnostics(
            Options("isolatedModules"),
            ("dep.ts", "export interface T {}\n"),
            ("main.ts", "import type { T } from \"./dep\";\nexport { T };\n")));
        Assert.Empty(CompileProjectDiagnostics(
            Options("isolatedModules"),
            ("main.ts", "enum E { A }\nexport { E };\n")));
    }

    [Fact]
    public void ResolvedTsxModuleWithoutJsxReportsTs6142BeforeExtensionDiagnostics()
    {
        Dictionary<string, object?> Options(bool jsx = false)
        {
            var options = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            };
            if (jsx)
            {
                options["jsx"] = "preserve";
            }

            return options;
        }

        using var implicitProject = TemporaryProject.CreateWithRoots(
            Options(),
            ["main.ts"],
            ("main.ts", "import { C } from \"./dep\";\nconst value: number = C;\n"),
            ("dep.tsx", "export const C = 1;\n"));
        var implicitDiagnostic = Assert.Single(CompileProjectDiagnostics(implicitProject));
        var resolvedPath = Path.GetFullPath(Path.Combine(implicitProject.Directory, "dep.tsx")).Replace('\\', '/');
        Assert.Equal((1, 19, 6142), (implicitDiagnostic.Line, implicitDiagnostic.Column, implicitDiagnostic.Code));
        Assert.Equal(
            $"Module './dep' was resolved to '{resolvedPath}', but '--jsx' is not set.",
            implicitDiagnostic.Message);

        Assert.Equal(
            [(1, 19, 6142)],
            CompileProjectDiagnosticsWithRoots(
                    Options(),
                    ["main.ts"],
                    ("main.ts", "import { C } from \"./dep.tsx\";\nconst value: number = C;\n"),
                    ("dep.tsx", "export const C = 1;\n"))
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());

        Assert.Equal(
            [(1, 19, 5097)],
            CompileProjectDiagnosticsWithRoots(
                    Options(jsx: true),
                    ["main.ts"],
                    ("main.ts", "import { C } from \"./dep.tsx\";\nconst value: number = C;\n"),
                    ("dep.tsx", "export const C = 1;\n"))
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
    }

    [Fact]
    public void StaticModuleReferencesAreScheduledBeforeDynamicImportsForUmdGlobals()
    {
        var options = new Dictionary<string, object?>
        {
            ["target"] = "es2022",
            ["module"] = "esnext",
            ["moduleResolution"] = "bundler",
            ["noEmit"] = true,
            ["skipLibCheck"] = true,
        };

        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            options,
            ["main.ts", "use.ts"],
            ("d1.d.ts", "export as namespace G;\nexport declare const a: number;\n"),
            ("d2.d.ts", "export as namespace G;\nexport declare const b: string;\n"),
            ("main.ts", "const lazy = () => import(\"./d1\");\nimport type { b } from \"./d2\";\nvoid lazy; void (null as unknown as typeof b);\n"),
            ("use.ts", "const value: string = G.b;\nvoid value;\n")));

        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            options,
            ["main.ts", "use.ts"],
            ("d1.d.ts", "export as namespace G;\nexport declare const a: number;\n"),
            ("d2.d.ts", "export as namespace G;\nexport declare const b: string;\n"),
            ("main.ts", "const lazy = () => import(\"./d1\");\nexport { b } from \"./d2\";\nvoid lazy;\n"),
            ("use.ts", "const value: string = G.b;\nvoid value;\n")));
    }

    [Fact]
    public void EmittableDeclarationImportsSuggestImplementationSources()
    {
        Dictionary<string, object?> Options(string module, string? moduleResolution = null, bool allowTs = false)
        {
            var options = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = module,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            };
            if (moduleResolution is not null)
            {
                options["moduleResolution"] = moduleResolution;
            }

            if (allowTs)
            {
                options["allowImportingTsExtensions"] = true;
            }

            return options;
        }

        static (int Line, int Column, int Code, string Message)[] One(
            IReadOnlyList<(int Line, int Column, int Code, string Message)> diagnostics) =>
            diagnostics.ToArray();

        var bundler = Options("esnext", "bundler");
        Assert.Equal(
            [(1, 19, 2846, "A declaration file cannot be imported without 'import type'. Did you mean to import an implementation file './dep.js' instead?")],
            One(CompileProjectDiagnosticsWithRoots(
                bundler,
                ["main.ts"],
                ("main.ts", "import { x } from \"./dep.d.ts\";\nexport const y = x;\n"),
                ("dep.d.ts", "export declare const x: number;\n"))));
        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            bundler,
            ["main.ts"],
            ("main.ts", "import type { x } from \"./dep.d.ts\";\nexport type Y = typeof x;\n"),
            ("dep.d.ts", "export declare const x: number;\n")));
        Assert.Empty(CompileProjectDiagnosticsWithRoots(
            bundler,
            ["main.ts"],
            ("main.ts", "import \"./dep.d.ts\";\nexport const z = 1;\n"),
            ("dep.d.ts", "export declare const x: number;\n")));
        Assert.Equal(
            [(1, 19, 2846, "A declaration file cannot be imported without 'import type'. Did you mean to import an implementation file './dep.ts' instead?")],
            One(CompileProjectDiagnosticsWithRoots(
                Options("esnext", "bundler", allowTs: true),
                ["main.ts"],
                ("main.ts", "import { x } from \"./dep.d.ts\";\nexport const y = x;\n"),
                ("dep.d.ts", "export declare const x: number;\n"))));
        Assert.Equal(
            [(1, 19, 2846, "A declaration file cannot be imported without 'import type'. Did you mean to import an implementation file './dep.cjs' instead?")],
            One(CompileProjectDiagnosticsWithRoots(
                bundler,
                ["main.ts"],
                ("main.ts", "import { x } from \"./dep.d.cts\";\nexport const y = x;\n"),
                ("dep.d.cts", "export declare const x: number;\n"))));

        var nodeNext = Options("nodenext", "nodenext");
        Assert.Equal(
            [(1, 19, 2846, "A declaration file cannot be imported without 'import type'. Did you mean to import an implementation file './dep.mjs' instead?")],
            One(CompileProjectDiagnosticsWithRoots(
                nodeNext,
                ["main.mts"],
                ("main.mts", "import { x } from \"./dep.d.mts\";\nexport const y = x;\n"),
                ("dep.d.mts", "export declare const x: number;\n"))));
        Assert.Equal(
            [(1, 19, 2846, "A declaration file cannot be imported without 'import type'. Did you mean to import an implementation file './dep' instead?")],
            One(CompileProjectDiagnosticsWithRoots(
                nodeNext,
                ["main.cts"],
                ("main.cts", "import { x } from \"./dep.d.mts\";\nexport const y = x;\n"),
                ("dep.d.mts", "export declare const x: number;\n"))));
    }

    [Fact]
    public void AssertsReturnTypesRequireSameLinePredicateLookahead()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type asserts = string; let x: asserts;",
            target: "esnext"));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type asserts = string; function f(x: asserts): asserts { return x; }",
            target: "esnext"));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "function f(x: unknown): asserts x is string { return; }\nfunction g(): asserts this { return; }",
            target: "esnext"));

        Assert.Equal(
            [(1, 10, 2391), (1, 15, 2304)],
            TestCompiler.CompileDiagnosticsWithPositions(
                    "function f(): asserts;",
                    target: "esnext")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
    }

    [Fact]
    public void TopLevelReturnIsACheckedSuppressibleDiagnostic()
    {
        Assert.Equal(
            [(1, 1, 1108), (1, 8, 2304)],
            TestCompiler.CompileDiagnosticsWithPositions("return missing;", target: "esnext")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 1, 1108), (1, 17, 2322)],
            TestCompiler.CompileDiagnosticsWithPositions("return 1; const x: string = 1;", target: "esnext")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 15, 1108), (1, 22, 2304)],
            TestCompiler.CompileDiagnosticsWithPositions("namespace N { return missing; }", target: "esnext")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "// @ts-ignore\nreturn missing;",
            target: "esnext"));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "// @ts-nocheck\nreturn missing;",
            target: "esnext"));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "// @ts-expect-error\nreturn missing;",
            target: "esnext"));

        Assert.Equal(
            [(3, 7, 2322)],
            TestCompiler.CompileDiagnosticsWithPositions(
                    "// @ts-ignore\nreturn 1;\nconst x: string = 1;",
                    target: "esnext")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());

        var noCheck = new Dictionary<string, object?>
        {
            ["target"] = "es2022",
            ["noEmit"] = true,
            ["noCheck"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        Assert.Empty(CompileProjectDiagnostics(noCheck, ("index.ts", "return missing;")));
    }

    [Fact]
    public void TrailingVariableCommaDoesNotBlockTopLevelReturnChecking()
    {
        Assert.Equal(
            [(1, 6, 1009), (2, 1, 1108)],
            TestCompiler.CompileDiagnosticsWithPositions("var a,\nreturn;", target: "es2015")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(3, 1, 1108)],
            TestCompiler.CompileDiagnosticsWithPositions(
                    "// @ts-ignore\nvar a,\nreturn;",
                    target: "es2015")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "// @ts-nocheck\nvar a,\nreturn;",
            target: "es2015"));

        var noCheck = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["noCheck"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        Assert.Empty(CompileProjectDiagnostics(noCheck, ("index.ts", "var a,\nreturn;")));

        var defaultOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        var programDiagnostics = CompileProjectDiagnostics(
            defaultOptions,
            ("a.ts", "var a,\nreturn;"),
            ("b.ts", "const broken: = value;"));
        var syntaxDiagnostic = Assert.Single(programDiagnostics);
        Assert.Equal(1110, syntaxDiagnostic.Code);
        Assert.Equal(1, syntaxDiagnostic.Line);
    }

    [Fact]
    public void ArrowNewlineAndNestedNamespaceReturnDiagnosticsMatchOracle()
    {
        Assert.Equal(
            [(3, 1, 1200, "Line terminator not permitted before arrow.")],
            TestCompiler.CompileDiagnosticsWithPositions(
                "type asserts = string;\nconst f = (): asserts\n=> \"x\";",
                target: "esnext"));
        Assert.Equal(
            [
                (1, 17, 1108, "A 'return' statement can only be used within a function body."),
                (1, 24, 2304, "Cannot find name 'missing'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions(
                "namespace N { { return missing; } }",
                target: "esnext"));
    }

    [Fact]
    public void ReferenceLibDirectivesUseExactLibNamesAndReportUnknownEntries()
    {
        var options = new Dictionary<string, object?>
        {
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };

        static string Source(string libName) =>
            $"/// <reference lib=\"{libName}\" />\nconst x = Temporal.Now.instant();\n";

        Assert.Equal(
            [
                (1, 21, 2727, "Cannot find lib definition for 'subdir/esnext.temporal'. Did you mean 'esnext.temporal'?"),
                (2, 11, 2304, "Cannot find name 'Temporal'."),
            ],
            CompileProjectDiagnostics(options, ("main.ts", Source("subdir/esnext.temporal"))));
        Assert.Equal(
            [
                (1, 21, 2726, "Cannot find lib definition for 'lib.esnext.temporal'."),
                (2, 11, 2304, "Cannot find name 'Temporal'."),
            ],
            CompileProjectDiagnostics(options, ("main.ts", Source("lib.esnext.temporal"))));
        Assert.Equal(
            [
                (1, 21, 2726, "Cannot find lib definition for 'bogus'."),
                (2, 11, 2304, "Cannot find name 'Temporal'."),
            ],
            CompileProjectDiagnostics(options, ("main.ts", Source("bogus"))));

        Assert.Empty(CompileProjectDiagnostics(options, ("main.ts", Source("esnext.temporal"))));
        Assert.Empty(CompileProjectDiagnostics(options, ("main.ts", Source("ESNEXT.TEMPORAL"))));
        Assert.Empty(CompileProjectDiagnostics(options, ("main.ts", Source("lib.esnext.temporal.d.ts"))));
    }

    [Fact]
    public void DefaultedParametersBeforeRestStayOptionalInDeclarations()
    {
        using var functionProject = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("index.ts", "export function f(a?: number, b = 1, ...rest: string[]): void {}\n"));
        var functionResult = Compiler.CompileProject(ProjectLoader.Load(functionProject.Directory));
        Assert.False(functionResult.HasErrors);
        Assert.Equal(
            "export declare function f(a?: number, b?: number, ...rest: string[]): void;\n",
            File.ReadAllText(Path.Combine(functionProject.Directory, "out", "index.d.ts")));

        using var methodProject = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("index.ts", """
                export class C { m(a?: number, b = 1, ...rest: string[]): void {} }
                export const g = (a?: number, b = 1, ...rest: string[]): void => {};
                """ + "\n"));
        var methodResult = Compiler.CompileProject(ProjectLoader.Load(methodProject.Directory));
        Assert.False(methodResult.HasErrors);
        var methodDeclaration = File.ReadAllText(Path.Combine(methodProject.Directory, "out", "index.d.ts"));
        Assert.Contains("m(a?: number, b?: number, ...rest: string[]): void;", methodDeclaration);
        Assert.Contains("export declare const g: (a?: number, b?: number, ...rest: string[]) => void;", methodDeclaration);
    }

    [Fact]
    public void EnumDeclarationEvaluatesConstInItsInnermostNamespaceScope()
    {
        using var project = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("index.ts", """
                namespace A { export const X = 1; }
                export namespace B { export const X = 5; export enum E { Y = X } }
                """ + "\n"));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        Assert.False(result.HasErrors);
        Assert.Equal(
            "export declare namespace B {\n" +
            "    const X = 5;\n" +
            "    enum E {\n" +
            "        Y = 5\n" +
            "    }\n" +
            "}\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
    }

    [Fact]
    public void AwaitUnwrapsTypedPromiseAnnotationsInDeclarationInference()
    {
        using var project = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("index.ts", """
                export async function f(p: Promise<number>) { const x = await p; return x; }
                export const g = async (p: Promise<string>) => await p;
                """ + "\n"));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        Assert.False(result.HasErrors);
        Assert.Equal(
            "export declare function f(p: Promise<number>): Promise<number>;\n" +
            "export declare const g: (p: Promise<string>) => Promise<string>;\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
    }

    [Fact]
    public void OptionalParametersContributeUndefinedToInferredDeclarationReturns()
    {
        using var project = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("index.ts", """
                export function f(x?: number) { return x; }
                export class C { m(x?: number) { return x; } }
                export const g = function (x?: number) { return x; };
                export const h = (x?: number) => { return x; };
                export const k = (x?: number) => x;
                """ + "\n"));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        Assert.False(result.HasErrors);
        Assert.Equal(
            "export declare function f(x?: number): number | undefined;\n" +
            "export declare class C {\n" +
            "    m(x?: number): number | undefined;\n" +
            "}\n" +
            "export declare const g: (x?: number) => number | undefined;\n" +
            "export declare const h: (x?: number) => number | undefined;\n" +
            "export declare const k: (x?: number) => number | undefined;\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
    }

    [Fact]
    public void DeclarationInferenceSubstitutesGenericReceiverMembers()
    {
        using var project = TemporaryProject.Create(
            CreateDeclarationOptions(),
            ("index.ts", """
                export interface Box<T> { value: T; get(): T; }
                export class Holder<T> { value!: T; get(): T { return this.value; } }
                export type Alias<T> = { value: T; get(): T };
                export interface Dict<T> { [k: string]: T; }
                declare const box: Box<number>;
                declare const holder: Holder<string>;
                declare const alias: Alias<boolean>;
                declare const dict: Dict<string>;
                export const a = box.value;
                export const b = box.get();
                export const c = holder.value;
                export const d = holder.get();
                export const e = alias.value;
                export const f = alias.get();
                export const g = dict["k"];
                """ + "\n"));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        Assert.False(result.HasErrors);
        Assert.Equal(
            "export interface Box<T> {\n" +
            "    value: T;\n" +
            "    get(): T;\n" +
            "}\n" +
            "export declare class Holder<T> {\n" +
            "    value: T;\n" +
            "    get(): T;\n" +
            "}\n" +
            "export type Alias<T> = {\n" +
            "    value: T;\n" +
            "    get(): T;\n" +
            "};\n" +
            "export interface Dict<T> {\n" +
            "    [k: string]: T;\n" +
            "}\n" +
            "export declare const a: number;\n" +
            "export declare const b: number;\n" +
            "export declare const c: string;\n" +
            "export declare const d: string;\n" +
            "export declare const e: boolean;\n" +
            "export declare const f: boolean;\n" +
            "export declare const g: string;\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
    }

    [Fact]
    public void ConfigDirTemplateUsesCaseSensitiveReplacementWithNormalizedSeparators()
    {
        using var uppercaseFiles = TemporaryProject.CreateRaw(
            """
            {
              "compilerOptions": { "noEmit": true },
              "files": ["${CONFIGDIR}/a.ts"]
            }
            """,
            ("a.ts", "const x: number = 'bad';\n"));
        var uppercaseFilesResult = Compiler.CompileProject(ProjectLoader.Load(uppercaseFiles.Directory), emit: false);
        var missing = Assert.Single(uppercaseFilesResult.Diagnostics, static diagnostic => diagnostic.Code == 6053);
        Assert.Contains("${CONFIGDIR}/a.ts", missing.Message.Replace('\\', '/'));
        Assert.DoesNotContain(uppercaseFilesResult.Diagnostics, static diagnostic => diagnostic.Code == 2322);

        using var uppercaseOutDir = TemporaryProject.CreateRaw(
            """
            {
              "compilerOptions": { "target": "es2022", "module": "esnext", "outDir": "${CONFIGDIR}/out" },
              "files": ["a.ts"]
            }
            """,
            ("a.ts", "export const x = 1;\n"));
        var uppercaseOutDirResult = Compiler.CompileProject(ProjectLoader.Load(uppercaseOutDir.Directory));
        Assert.False(uppercaseOutDirResult.HasErrors);
        Assert.True(File.Exists(Path.Combine(uppercaseOutDir.Directory, "${CONFIGDIR}", "out", "a.js")));
        Assert.False(File.Exists(Path.Combine(uppercaseOutDir.Directory, "out", "a.js")));

        using var adjacentSuffix = TemporaryProject.CreateRaw(
            """
            {
              "compilerOptions": { "noEmit": true },
              "files": ["${configDir}x/a.ts"]
            }
            """,
            ("x/a.ts", "export const x = 1;\n"));
        Assert.False(Compiler.CompileProject(ProjectLoader.Load(adjacentSuffix.Directory), emit: false).HasErrors);
    }

    [Fact]
    public void DirectFileEmissionRootIncludesResolvedJsonModules()
    {
        using var project = TemporaryProject.CreateRaw(
            "{}",
            ("src/main.ts", "import d from \"../data/d.json\";\nexport const a = d.x;\n"),
            ("data/d.json", "{\n  \"x\": 1\n}"));
        var compilerProject = new CompilerProject
        {
            ConfigPath = string.Empty,
            Directory = project.Directory,
            Options = new CompilerOptions
            {
                Module = "esnext",
                ModuleResolution = "bundler",
                Target = "es2022",
                ResolveJsonModule = true,
                OutDir = Path.Combine(project.Directory, "out"),
            },
            SourceFiles = [Path.Combine(project.Directory, "src", "main.ts")],
        };

        var result = Compiler.CompileProject(compilerProject);

        Assert.False(result.HasErrors);
        Assert.True(File.Exists(Path.Combine(project.Directory, "out", "src", "main.js")));
        var jsonPath = Path.Combine(project.Directory, "out", "data", "d.json");
        Assert.True(File.Exists(jsonPath));
        Assert.Equal("{\n  \"x\": 1\n}\n", File.ReadAllText(jsonPath));
    }

    [Fact]
    public void RootDirContainmentValidatesImportedProgramFilesWithReasonChains()
    {
        using var explicitRoot = TemporaryProject.CreateRawIn(
            "app",
            """
            {
              "compilerOptions": {
                "rootDir": "src",
                "outDir": "out",
                "module": "esnext",
                "moduleResolution": "bundler",
                "noEmit": true
              },
              "files": ["src/main.ts"]
            }
            """,
            ("app/src/main.ts", "import { x } from \"../../shared/dep\";\nexport const y = x;\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));
        var explicitResult = Compiler.CompileProject(
            ProjectLoader.Load(Path.Combine(explicitRoot.Directory, "app")),
            emit: false);
        var explicitDiagnostic = Assert.Single(explicitResult.Diagnostics, static diagnostic => diagnostic.Code == 6059);
        var rootPath = explicitRoot.Directory.Replace('\\', '/');
        Assert.EndsWith("/app/src/main.ts", explicitDiagnostic.FilePath.Replace('\\', '/'));
        Assert.Equal(
            $"File '{rootPath}/shared/dep.ts' is not under 'rootDir' '{rootPath}/app/src'. 'rootDir' is expected to contain all source files.",
            explicitDiagnostic.Message);

        using var implicitRoot = TemporaryProject.CreateRawIn(
            "app",
            """
            {
              "compilerOptions": {
                "outDir": "out",
                "module": "esnext",
                "moduleResolution": "bundler",
                "noEmit": true
              },
              "files": ["src/main.ts"]
            }
            """,
            ("app/src/main.ts", "import { x } from \"../../shared/dep\";\nexport const y = x;\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));
        var implicitResult = Compiler.CompileProject(
            ProjectLoader.Load(Path.Combine(implicitRoot.Directory, "app")),
            emit: false);
        var implicitDiagnostic = Assert.Single(implicitResult.Diagnostics, static diagnostic => diagnostic.Code == 6059);
        var implicitRootPath = implicitRoot.Directory.Replace('\\', '/');
        Assert.Equal(
            $"File '{implicitRootPath}/shared/dep.ts' is not under 'rootDir' '{implicitRootPath}/app'. 'rootDir' is expected to contain all source files.",
            implicitDiagnostic.Message);

        using var mixedRoot = TemporaryProject.CreateRawIn(
            "app",
            """
            {
              "compilerOptions": {
                "rootDir": "src",
                "outDir": "out",
                "module": "esnext",
                "moduleResolution": "bundler",
                "noEmit": true
              },
              "files": ["src/main.ts", "../shared/dep.ts"]
            }
            """,
            ("app/src/main.ts", "import { x } from \"../../shared/dep\";\nexport const y = x;\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));
        var mixedResult = Compiler.CompileProject(
            ProjectLoader.Load(Path.Combine(mixedRoot.Directory, "app")),
            emit: false);
        var mixedDiagnostic = Assert.Single(mixedResult.Diagnostics, static diagnostic => diagnostic.Code == 6059);
        var mixedRootPath = mixedRoot.Directory.Replace('\\', '/');
        Assert.Equal(
            $"File '{mixedRootPath}/shared/dep.ts' is not under 'rootDir' '{mixedRootPath}/app/src'. 'rootDir' is expected to contain all source files.\n" +
            "  The file is in the program because:\n" +
            $"    Imported via \"../../shared/dep\" from file '{mixedRootPath}/app/src/main.ts'\n" +
            "    Part of 'files' list in tsconfig.json",
            mixedDiagnostic.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImplicitRootContainmentHonorsSourceRootAndMapRootTriggers(bool useSourceRoot)
    {
        var rootOption = useSourceRoot
            ? "\"sourceRoot\": \"/src\","
            : "\"mapRoot\": \"maps\",";
        var config =
            "{\"compilerOptions\":{\"sourceMap\":true," + rootOption +
            "\"noEmit\":true,\"module\":\"esnext\",\"moduleResolution\":\"bundler\"}," +
            "\"files\":[\"src/main.ts\"]}";
        using var root = TemporaryProject.CreateRawIn(
            "app",
            config,
            ("app/src/main.ts", "import { x } from \"../../shared/dep\";\nexport const y = x;\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(Path.Combine(root.Directory, "app")), emit: false);

        var diagnostic = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 6059);
        Assert.EndsWith("/app/src/main.ts", diagnostic.FilePath.Replace('\\', '/'));
        Assert.Contains("/shared/dep.ts", diagnostic.Message.Replace('\\', '/'), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InvalidSourceMapRootsDoNotEmitRootDirContainmentDiagnostic(bool useSourceRoot)
    {
        var rootOption = useSourceRoot
            ? "\"sourceRoot\": \"/src\","
            : "\"mapRoot\": \"maps\",";
        var config =
            "{\"compilerOptions\":{\"sourceMap\":false," + rootOption +
            "\"noEmit\":true,\"module\":\"esnext\",\"moduleResolution\":\"bundler\"}," +
            "\"files\":[\"src/main.ts\"]}";
        using var root = TemporaryProject.CreateRawIn(
            "app",
            config,
            ("app/src/main.ts", "import { x } from \"../../shared/dep\";\nexport const y = x;\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(Path.Combine(root.Directory, "app")), emit: false);

        var expectedCode = useSourceRoot ? 5051 : 5069;
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == expectedCode);
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Code == 6059);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnrelatedOptionErrorSuppressesRootDirContainmentDiagnostic(bool useSourceRoot)
    {
        var rootOption = useSourceRoot
            ? "\"sourceRoot\": \"/src\","
            : "\"mapRoot\": \"maps\",";
        var config =
            "{\"compilerOptions\":{\"sourceMap\":true," + rootOption +
            "\"emitDeclarationOnly\":true,\"noEmit\":true,\"module\":\"esnext\",\"moduleResolution\":\"bundler\"}," +
            "\"files\":[\"src/main.ts\"]}";
        using var root = TemporaryProject.CreateRawIn(
            "app",
            config,
            ("app/src/main.ts", "import { x } from \"../../shared/dep\";\nexport const y = x;\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(Path.Combine(root.Directory, "app")), emit: false);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(5069, diagnostic.Code);
    }

    [Fact]
    public void UnknownCompilerOptionDoesNotSuppressRootDirContainmentDiagnostic()
    {
        var config =
            "{\"compilerOptions\":{\"sourceMap\":true,\"sourceRoot\":\"/src\",\"bogus\":true," +
            "\"noEmit\":true,\"module\":\"esnext\",\"moduleResolution\":\"bundler\"}," +
            "\"files\":[\"src/main.ts\"]}";
        using var root = TemporaryProject.CreateRawIn(
            "app",
            config,
            ("app/src/main.ts", "import { x } from \"../../shared/dep\";\nexport const y = x;\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(Path.Combine(root.Directory, "app")), emit: false);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 5023);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 6059);
    }

    [Theory]
    [InlineData("./missing.ts", 6053)]
    [InlineData("./data.css", 6054)]
    [InlineData("./missing", 6231)]
    [InlineData("./helper.js", 6504)]
    public void ReferencePathIncludeErrorsDoNotSuppressRootDirContainment(
        string referencePath,
        int expectedReferenceCode)
    {
        var config =
            "{\"compilerOptions\":{\"sourceMap\":true,\"sourceRoot\":\"/src\"," +
            "\"noEmit\":true,\"module\":\"esnext\",\"moduleResolution\":\"bundler\"}," +
            "\"files\":[\"src/main.ts\"]}";
        using var root = TemporaryProject.CreateRawIn(
            "app",
            config,
            ("app/src/main.ts",
                $"/// <reference path=\"{referencePath}\" />\nimport {{ x }} from \"../../shared/dep\";\nexport const n: number = x;\n"),
            ("app/src/data.css", "body { color: red; }\n"),
            ("app/src/helper.js", "export const h = 1;\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(Path.Combine(root.Directory, "app")), emit: false);

        var diagnostics = result.Diagnostics.ToArray();
        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == expectedReferenceCode);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 6059);
    }

    [Theory]
    [InlineData("./missing.ts", 6053)]
    [InlineData("./data.css", 6054)]
    [InlineData("./missing", 6231)]
    [InlineData("./helper.js", 6504)]
    public void ReferencePathIncludeErrorsDoNotSuppressSemanticChecks(
        string referencePath,
        int expectedReferenceCode)
    {
        var config =
            "{\"compilerOptions\":{\"noEmit\":true,\"module\":\"esnext\"," +
            "\"moduleResolution\":\"bundler\"},\"files\":[\"src/main.ts\"]}";
        using var root = TemporaryProject.CreateRawIn(
            "app",
            config,
            ("app/src/main.ts",
                $"/// <reference path=\"{referencePath}\" />\nexport const n: number = \"bad\";\n"),
            ("app/src/data.css", "body { color: red; }\n"),
            ("app/src/helper.js", "export const h = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(Path.Combine(root.Directory, "app")), emit: false);

        var diagnostics = result.Diagnostics.ToArray();
        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == expectedReferenceCode);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void MissingConfiguredFileStillSuppressesRootDirContainmentAndSemanticChecks()
    {
        var config =
            "{\"compilerOptions\":{\"sourceMap\":true,\"sourceRoot\":\"/src\"," +
            "\"noEmit\":true,\"module\":\"esnext\",\"moduleResolution\":\"bundler\"}," +
            "\"files\":[\"src/main.ts\",\"src/missing.ts\"]}";
        using var root = TemporaryProject.CreateRawIn(
            "app",
            config,
            ("app/src/main.ts",
                "import { x } from \"../../shared/dep\";\nexport const n: number = \"bad\";\n"),
            ("shared/dep.ts", "export const x: number = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(Path.Combine(root.Directory, "app")), emit: false);

        var codes = result.Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray();
        Assert.Contains(6053, codes);
        Assert.DoesNotContain(6059, codes);
        Assert.DoesNotContain(2322, codes);
    }

    [Fact]
    public void DeclarationFileClassHeritageReportsCyclesArityAndMissingBases()
    {
        var options = new Dictionary<string, object?>
        {
            ["target"] = "esnext",
            ["noEmit"] = true,
            ["strict"] = true,
        };

        Assert.Equal(
            [(1, 15, 2506)],
            CompileProjectDiagnostics(options, ("main.d.ts", "declare class A extends A {}\n"))
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
        Assert.Equal(
            [(2, 25, 2314)],
            CompileProjectDiagnostics(options, ("main.d.ts", "declare class Base<T> {}\ndeclare class D extends Base {}\n"))
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
        Assert.Equal(
            [(1, 25, 2304)],
            CompileProjectDiagnostics(options, ("main.d.ts", "declare class D extends Missing {}\n"))
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
        Assert.Empty(CompileProjectDiagnostics(
            options,
            ("main.d.ts", "declare class Base<T> {}\ndeclare class D extends Base<number> {}\n")));
    }

    [Fact]
    public void ExportImportClassAliasStillChecksGenericHeritageArity()
    {
        var options = new Dictionary<string, object?>
        {
            ["target"] = "esnext",
            ["noEmit"] = true,
            ["strict"] = true,
        };
        var diagnostics = CompileProjectDiagnostics(
            options,
            ("main.ts", "namespace N { export class Base<T> {} }\nnamespace M { export import X = N.Base; }\nclass D extends M.X {}\n"));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 17, 2314), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Generic type 'Base<T>' requires 1 type argument(s).", diagnostic.Message);
    }

    private static Dictionary<string, object?> CreateDeclarationOptions() =>
        new()
        {
            ["target"] = "es2022",
            ["module"] = "esnext",
            ["moduleResolution"] = "bundler",
            ["strict"] = true,
            ["declaration"] = true,
            ["outDir"] = "out",
            ["skipLibCheck"] = true,
        };

    private static (int Line, int Column, int Code, string Message)[] CompileProjectDiagnostics(
        Dictionary<string, object?> compilerOptions,
        params (string Path, string Content)[] files)
    {
        using var project = TemporaryProject.Create(compilerOptions, files);
        return CompileProjectDiagnostics(project);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileProjectDiagnosticsWithRoots(
        Dictionary<string, object?> compilerOptions,
        IReadOnlyList<string> configuredFiles,
        params (string Path, string Content)[] files)
    {
        using var project = TemporaryProject.CreateWithRoots(compilerOptions, configuredFiles, files);
        return CompileProjectDiagnostics(project);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileProjectDiagnostics(
        TemporaryProject project)
    {
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        return result.Diagnostics
            .Select(diagnostic =>
            {
                var source = result.Files
                    .First(candidate =>
                        string.Equals(candidate.Source.FilePath, diagnostic.FilePath, StringComparison.OrdinalIgnoreCase))
                    .Source;
                var position = source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .OrderBy(static diagnostic => diagnostic.Item1)
            .ThenBy(static diagnostic => diagnostic.Item2)
            .ThenBy(static diagnostic => diagnostic.Item3)
            .ToArray();
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

        public string Directory { get; }

        public static TemporaryProject Create(
            Dictionary<string, object?> compilerOptions,
            params (string Path, string Content)[] files)
        {
            return CreateCore(
                compilerOptions,
                files.Select(static file => file.Path).ToArray(),
                files);
        }

        public static TemporaryProject CreateWithRoots(
            Dictionary<string, object?> compilerOptions,
            IReadOnlyList<string> configuredFiles,
            params (string Path, string Content)[] files)
        {
            return CreateCore(compilerOptions, configuredFiles, files);
        }

        public static TemporaryProject CreateRaw(
            string config,
            params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-audit-wave-regression",
                Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public static TemporaryProject CreateRawIn(
            string configDirectory,
            string config,
            params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-audit-wave-regression",
                Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Path.Combine(directory, configDirectory));
            File.WriteAllText(Path.Combine(directory, configDirectory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        private static TemporaryProject CreateCore(
            Dictionary<string, object?> compilerOptions,
            IReadOnlyList<string> configuredFiles,
            IReadOnlyList<(string Path, string Content)> files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-audit-wave-regression",
                Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = compilerOptions,
                ["files"] = configuredFiles,
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
