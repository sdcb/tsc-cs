using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SemanticCheckerWave2Tests
{
    [Fact]
    public void ReportsEnumEqualityOverlapDiagnostics()
    {
        const string source = """
            enum E1 {
                a = 1,
                b = 2,
            }
            enum E2 {
                a = 1 << 0,
                b = 1 << 1
            }
            function f1(v: E1) {
                if (v !== 0) {}
                if (v !== 1) {}
                if (v !== 2) {}
                if (v !== 3) {}
            }
            function f2(v: E2) {
                if (v !== 0) {}
                if (v !== 3) {}
            }
            """;
        var diagnostics = CompileCheck(source, strict: true);
        Assert.Equal([2367, 2367, 2367, 2367], diagnostics.Select(static d => d.Code).ToArray());
        Assert.Contains("types 'E1' and '0' have no overlap", diagnostics[0].Message);
        Assert.Contains("types 'E1' and '3' have no overlap", diagnostics[1].Message);
        Assert.Contains("types 'E2' and '0' have no overlap", diagnostics[2].Message);
        Assert.Contains("types 'E2' and '3' have no overlap", diagnostics[3].Message);
    }

    [Fact]
    public void SubstitutesGenericFunctionTypeParametersByIdentity()
    {
        const string source = """
            function f<T>(x: T): T { return null; }
            var r = <T>(x: T) => x;
            r = f;
            """;
        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'null' is not assignable to type 'T'.", diagnostic.Message);
        Assert.Contains("'T' could be instantiated with an arbitrary type which could be unrelated to 'null'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsStricterGenericConstraintAndInfersCallTypeArguments()
    {
        const string source = """
            var f = function <T, S extends T>(x: T, y: S): void {
                x = y
            }
            var g = function <T, S>(x: T, y: S): void { }
            g = f
            g(1, "")
            """;
        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Types of parameters 'y' and 'y' are incompatible.", diagnostic.Message);
        Assert.Contains("Type 'S' is not assignable to type 'T'.", diagnostic.Message);
        Assert.Contains("'T' could be instantiated with an arbitrary type which could be unrelated to 'S'.", diagnostic.Message);
    }

    [Fact]
    public void RemovesNullishFromConstrainedTypeParameters()
    {
        const string source = """
            declare function foo(p: string): void;
            function fn<T extends string | undefined, U extends string>(one: T, two: U) {
                let three = Boolean() ? one : two;
                foo(one!);
                foo(two!);
                foo(three!);
            }
            """;
        var diagnostics = CompileCheck(source, strict: true);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void EvaluatesMappedConditionalAndNonPrimitiveRelations()
    {
        const string source = """
            type A<T, V> = { [P in keyof T]: T[P] extends V ? 1 : 0; };
            type B<T, V> = { [P in keyof T]: T[P] extends V | object ? 1 : 0; };
            let a: A<{ a: 0 | 1 }, 0> = { a: 0 };
            let b: B<{ a: 0 | 1 }, 0> = { a: 0 };
            function foo<T, U>(x: T) {
                let a: object = x;
                let b: U | object = x;
            }
            """;
        var diagnostics = CompileCheck(source, strict: true);
        Assert.Equal([2322, 2322], diagnostics.Select(static d => d.Code).ToArray());
        Assert.Contains("Type 'T' is not assignable to type 'object'.", diagnostics[0].Message);
        Assert.Contains("Type 'T' is not assignable to type 'object | U'.", diagnostics[1].Message);
    }

    [Fact]
    public void ReportsExcessPropertyInsideSatisfiesRecord()
    {
        const string source = """
            export type Color = { r: number, g: number, b: number };
            export const Palette = {
                white: { r: 255, g: 255, b: 255 },
                black: { r: 0, g: 0, d: 0 },
                blue: { r: 0, g: 0, b: 255 },
            } satisfies Record<string, Color>;
            """;
        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2353, diagnostic.Code);
        Assert.Contains("'d' does not exist in type 'Color'", diagnostic.Message);
    }

    [Fact]
    public void NamedTypeAliasesRetainDisplayNames()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"target":"es2015","strict":true,"noEmit":true,"skipDefaultLibCheck":true},"files":["index.ts"]}""",
            ("index.ts", "export type Color = { r: number, g: number, b: number };\ndeclare let y: Color;\ndeclare let x: Record<string, Color>;\n"));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        Assert.Equal("Color", Assert.Single(result.Files).Semantics.Types["Color"].Type.DisplayName);
        Assert.Equal("Color", Assert.Single(result.Files).Semantics.Values["y"].Type.DisplayName);
        var recordType = Assert.IsType<TypeScriptCS.Semantic.ObjectType>(Assert.Single(result.Files).Semantics.Values["x"].Type);
        Assert.Equal("Color", recordType.IndexSignatures[0].ValueType.DisplayName);
    }

    [Fact]
    public void MergesArrayBufferDeclarationsAcrossEnabledLibraries()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"target":"esnext","strict":true,"noEmit":true,"skipDefaultLibCheck":true,"lib":["es2023","es2024.arraybuffer"]},"files":["index.ts"]}""",
            ("index.ts",
                "const buffer = new ArrayBuffer(8);\n" +
                "const buffer2 = buffer.transfer();\n" +
                "buffer.detached;\n" +
                "buffer2.detached;\n"));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        var bufferType = Assert.IsType<TypeScriptCS.Semantic.ObjectType>(
            Assert.Single(result.Files).Semantics.Values["buffer"].Type);
        Assert.True(
            bufferType.Properties.Any(static property => property.Name == "transfer"),
            string.Join(",", bufferType.Properties.Select(static property => property.Name)) + " :: " + string.Join(",", result.LoadedLibraryFiles));
        Assert.True(
            !result.HasErrors,
            string.Join(" | ", result.Diagnostics.Select(static diagnostic => diagnostic.Message)) +
            " :: " + string.Join(",", result.LoadedLibraryFiles));
    }

    [Fact]
    public void BindingPatternExpressionsPropagateDefiniteAssignment()
    {
        const string source = """
            {
                interface Window {
                    window: Window;
                }
                let foo: string | undefined;
                let window = {} as Window;
                window.window = window;
                const { [(() => { foo = ""; return 'window' as const })()]:
                    { [(() => { return 'window' as const })()]: bar } } = window;
                foo;
            }
            """;
        var diagnostics = CompileCheck(source, strict: true);
        Assert.True(
            diagnostics.Count == 0,
            string.Join(" | ", diagnostics.Select(static diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
    }

    [Fact]
    public void ClassExpressionHeritageResolvesEnclosingTypeParameters()
    {
        const string source = """
            class A<T> {
                genericVar: T
            }
            function B1<U>() {
                return class extends A<U> { }
            }
            class B2<V> {
                anon = class extends A<V> { }
            }
            """;
        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2564, diagnostic.Code);
        Assert.Contains("genericVar", diagnostic.Message);
    }

    [Fact]
    public void ReportsPropertyLevelMismatchForNonPrimitiveProperty()
    {
        const string source = """
            interface WithNonPrimitive {
                foo: object
            }
            var a: WithNonPrimitive = { foo: {bar: "bar"} };
            var b: WithNonPrimitive = {foo: "bar"};
            """;
        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'string' is not assignable to type 'object'.", diagnostic.Message);
    }

    [Fact]
    public void TracksDefiniteAssignmentAcrossConditionalAndLogicalOperators()
    {
        const string conditional = """
            let x: string | number | boolean;
            let cond: boolean;
            cond ? x = "" : x = 3;
            x;
            """;
        var conditionalDiagnostics = CompileCheck(conditional);
        var conditionalDiagnostic = Assert.Single(conditionalDiagnostics);
        Assert.Equal(2454, conditionalDiagnostic.Code);
        Assert.Contains("'cond'", conditionalDiagnostic.Message);

        const string logicalAnd = """
            let x: string | number | boolean;
            let cond: boolean;
            (x = "") && (x = 0);
            x;
            x = "";
            cond && (x = 0);
            x;
            """;
        var andDiagnostics = CompileCheck(logicalAnd);
        var andDiagnostic = Assert.Single(andDiagnostics);
        Assert.Equal(2454, andDiagnostic.Code);
        Assert.Contains("'cond'", andDiagnostic.Message);

        const string nullish = """
            let a: number;
            declare const o: { x: number } | undefined;
            o ?? (a = 1);
            a.toString();
            let x: { x: number } | boolean;
            if (x = o ?? true) {
                x;
            }
            """;
        var nullishDiagnostics = CompileCheck(nullish, strict: true);
        var nullishDiagnostic = Assert.Single(nullishDiagnostics);
        Assert.Equal(2454, nullishDiagnostic.Code);
        Assert.Contains("'a'", nullishDiagnostic.Message);
    }

    [Fact]
    public void NarrowsAssignmentsDiscriminantsAndElementAccess()
    {
        const string assignments = """
            let x: string | boolean | number;
            let obj: any;
            x = "";
            x = x.length;
            x;
            x = true;
            (x = "", obj).foo = (x = x.length);
            x;
            type D = { done: true, value: 1 } | { done: false, value: 2 };
            declare function fn(): D;
            let o: D;
            if ((o = fn()).done) {
                const y: 1 = o.value;
            }
            """;
        Assert.Empty(CompileCheck(assignments));

        const string elementAccess = """
            declare const config: {
                [key: string]: boolean | { prop: string };
            };
            if (typeof config['works'] !== 'boolean') {
                config.works.prop = 'test';
                config['works'].prop = 'test';
            }
            if (typeof config.works !== 'boolean') {
                config['works'].prop = 'test';
                config.works.prop = 'test';
            }
            """;
        Assert.Empty(CompileCheck(elementAccess, strict: true));
    }

    [Fact]
    public void ChecksDeleteOperatorAndReadonlyArrayAssignability()
    {
        const string deleteSource = """
            function f() {
                let x: { a?: number | string, b: number | string } = { b: 1 };
                delete x.a;
                delete x.b;
                delete x;
            }
            """;
        var deleteDiagnostics = CompileCheck(deleteSource);
        Assert.Equal([1102, 2703, 2790], deleteDiagnostics.Select(static d => d.Code).OrderBy(static c => c).ToArray());

        const string arraySource = """
            class A { a }
            class B extends A { b }
            class C<T> extends Array<T> { c }
            declare var ara: A[];
            declare var arb: B[];
            declare var cra: C<A>;
            declare var crb: C<B>;
            declare var rra: ReadonlyArray<A>;
            declare var rrb: ReadonlyArray<B>;
            rra = ara;
            rrb = arb;
            rra = arb;
            rrb = ara;
            rra = cra;
            rra = crb;
            rrb = crb;
            rrb = cra;
            """;
        var arrayDiagnostics = CompileCheck(arraySource, strict: false);
        Assert.Equal([7008, 7008, 7008, 2322, 2322], arrayDiagnostics.Select(static d => d.Code).ToArray());
        Assert.Contains("Property 'b' is missing in type 'A' but required in type 'B'.", arrayDiagnostics[3].Message);
        Assert.Contains("The types returned by 'concat(...)' are incompatible between these types.", arrayDiagnostics[4].Message);
    }

    [Fact]
    public void EvaluatesConditionalTypeRelaxingWithNamespacesAndDeepPartial()
    {
        const string source = """
            export type ElChildren =
              | ElChildren.Void
              | ElChildren.Text;
            export namespace ElChildren {
              export type Void = undefined;
              export type Text = string;
            }
            type Relax<C extends ElChildren> = C extends ElChildren.Text ? ElChildren.Text : C;
            export class Elem<C extends ElChildren> {
              constructor(private children_: Relax<C>) {}
            }
            new Elem(undefined as ElChildren.Void);
            new Elem('' as ElChildren.Text);
            new Elem('' as ElChildren.Void | ElChildren.Text);
            new Elem('' as ElChildren);
            interface I { a: string }
            type DeepPartial<T> = T extends object ? {[K in keyof T]?: DeepPartial<T[K]>} : T;
            declare function f<T>(t: T, partial: DeepPartial<T>): T;
            function g(p1: I, p2: Partial<I>): I {
              return f(p1, p2);
            }
            """;
        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ChecksCallAndNewGenericInstantiationAndClassExpressions()
    {
        const string source = """
            class GenericClass<T> {
                payload: T;
            }
            var genericObject = new GenericClass<{ greeting: string }>();
            function genericFunction<T>(object: GenericClass<T>, callback: (payload: T) => void) {
                callback(object.payload);
            }
            genericFunction(genericObject, ({greeting}) => {
                var s = greeting.toLocaleLowerCase();
            });
            let C = class extends class extends class { a = 1 } { b = 2 } { c = 3 };
            let c = new C();
            c.a;
            c.b;
            c.c;
            """;
        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2564, diagnostic.Code);
        Assert.Contains("Property 'payload' has no initializer", diagnostic.Message);
    }

    [Fact]
    public void SupportsParameterPropertiesOptionalMethodsAndInheritedSignatureConflicts()
    {
        const string source = """
            class Bar {
                a: number = 0;
                b?: number;
                constructor(public d?: number, public e = 10) {}
                g?(): number;
                h?() { return 2; }
            }
            function test2(x: Bar) {
                x.a; x.b; x.d; x.e;
                let g1 = x.g && x.g();
                let g2 = x.g ? x.g() : 0;
                let h1 = x.h && x.h();
                let h2 = x.h ? x.h() : 0;
            }
            """;
        Assert.Empty(CompileCheck(source, strict: true, strictNullChecks: true));

        const string inherited = """
            interface Foo { f(x: any): any; }
            interface Bar2 { f<T>(x: T): T; }
            interface Hello extends Foo, Bar2 {}
            """;
        var inheritedDiagnostics = CompileCheck(inherited);
        var inheritedDiagnostic = Assert.Single(inheritedDiagnostics);
        Assert.Equal(2320, inheritedDiagnostic.Code);
        Assert.Contains("Interface 'Hello' cannot simultaneously extend types 'Foo' and 'Bar2'.", inheritedDiagnostic.Message);
        Assert.Contains("Named property 'f' of types 'Foo' and 'Bar2' are not identical.", inheritedDiagnostic.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(
        string source,
        bool strict = false,
        bool strictNullChecks = false)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict)
        {
            compilerOptions["strict"] = true;
        }

        if (strictNullChecks)
        {
            compilerOptions["strictNullChecks"] = true;
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        using var project = TemporaryProject.Create(config, ("index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        return result.Diagnostics.OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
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

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
