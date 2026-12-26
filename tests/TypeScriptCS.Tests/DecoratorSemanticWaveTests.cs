using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DecoratorSemanticWaveTests
{
    [Fact]
    public void ReportsClassDecoratorArityErrors()
    {
        var diagnostics = CompileCheck("""
            @(() => {})
            @((a: any) => {})
            @((a: any, b: any) => {})
            @((a: any, b: any, c: any) => {})
            @((a: any, b: any, c: any, ...d: any[]) => {})
            class C1 {}
            """);

        Assert.Equal(
            [(1, 2, 1238), (4, 1, 1238), (5, 1, 1238)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Unable to resolve signature of class decorator when called as an expression.\n" +
            "  The runtime will invoke the decorator with 2 arguments, but the decorator expects 0.",
            diagnostics[0].Message);
        Assert.Contains("but the decorator expects 3.", diagnostics[1].Message);
        Assert.Contains("but the decorator expects at least 3.", diagnostics[2].Message);
    }

    [Fact]
    public void AcceptsPrivateStaticFieldAccessThroughThisInStaticBlock()
    {
        var diagnostics = CompileCheck("""
            declare let dec: any;

            @dec
            class D {
                static #field1 = 0;
                static {
                    this.#field1;
                    this.#field1 = 1;
                }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesGenericEnvironmentAndReturnContextInNestedFunctions()
    {
        var diagnostics = CompileCheck("""
            export {};
            function boundMethodLogger<This, Args extends any[], Return>(source: string, bound = true) {
                return function loggedDecorator(
                    target: (this: This, ...args: Args) => Return,
                    context: ClassMethodDecoratorContext<This, (this: This, ...args: Args) => Return>
                ): ((this: This, ...args: Args) => Return) {
                    return function (this, ...args) {
                        return target.apply(this, args);
                    };
                };
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsStandardClassDecoratorContractDiagnostics()
    {
        var diagnostics = CompileCheck("""
            function badTarget(target: string) {}
            function badReturn(target: Function, context: any) { return 1; }
            function dec() {}
            @badTarget
            class A {}
            @badReturn
            class B {}
            @dec
            class C {}
            """);

        Assert.Equal(
            [(4, 2, 1238), (6, 2, 1270), (8, 1, 1329)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Unable to resolve signature of class decorator when called as an expression.\n" +
            "  Argument of type 'typeof A' is not assignable to parameter of type 'string'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Decorator function return type 'number' is not assignable to type 'void | typeof B'.",
            diagnostics[1].Message);
        Assert.StartsWith("'dec' accepts too few arguments", diagnostics[2].Message);
    }

    [Fact]
    public void ReportsStandardMemberDecoratorContractDiagnostics()
    {
        var diagnostics = CompileCheck("""
            function wrongTarget(target: string, context: string) {}
            function wrongReturn(target: Function, context: any) { return 1; }
            function zero() {}
            class C {
              @wrongTarget method() {}
              @wrongReturn method2() {}
              @zero method3() {}
              @wrongTarget field = 1;
            }
            """);

        Assert.Equal(
            [(5, 4, 1241), (6, 4, 1270), (7, 3, 1329), (8, 4, 1240)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Unable to resolve signature of method decorator when called as an expression.\n" +
            "  Argument of type '() => void' is not assignable to parameter of type 'string'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Decorator function return type 'number' is not assignable to type 'void | (() => void)'.",
            diagnostics[1].Message);
        Assert.Equal(
            "Unable to resolve signature of property decorator when called as an expression.\n" +
            "  Argument of type 'undefined' is not assignable to parameter of type 'string'.",
            diagnostics[3].Message);
    }

    [Fact]
    public void ReportsLegacyMemberAndParameterDecoratorContractDiagnostics()
    {
        var diagnostics = CompileCheck("""
            function wrongTarget(target: string, key: string, descriptor: any) {}
            function wrongReturn(target: any, key: any, descriptor: any) { return 1; }
            function propReturn(target: any, key: any) { return 1; }
            function paramIndex(target: any, key: any, index: 0) {}
            function paramReturn(target: any, key: any, index: number) { return 1; }
            class C {
              @wrongTarget method() {}
              @wrongReturn method2() {}
              @propReturn field = 1;
              constructor(@paramIndex b: number, @paramReturn a: number) {}
            }
            """, experimentalDecorators: true);

        Assert.Equal(
            [(7, 4, 1241), (8, 4, 1270), (9, 4, 1271), (10, 39, 1271)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Unable to resolve signature of method decorator when called as an expression.\n" +
            "  Argument of type 'C' is not assignable to parameter of type 'string'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Decorator function return type 'number' is not assignable to type 'void | TypedPropertyDescriptor<() => void>'.",
            diagnostics[1].Message);
        Assert.Equal(
            "Decorator function return type is 'number' but is expected to be 'void' or 'any'.",
            diagnostics[2].Message);
        Assert.Equal(diagnostics[2].Message, diagnostics[3].Message);
    }

    [Fact]
    public void ReportsDecoratorGrammarAndLegacyOverloadDiagnostics()
    {
        var grammar = CompileCheck("""
            declare function dec(): any;
            @dec()()
            class C {}
            """);
        var grammarDiagnostic = Assert.Single(grammar);
        Assert.Equal((2, 2, 1497), (grammarDiagnostic.Line, grammarDiagnostic.Column, grammarDiagnostic.Code));

        var overload = CompileCheck("""
            function dec(target: any, key: any, descriptor: any) {}
            class C {
              @dec
              method(value: string): void;
              method(value: any) {}
            }
            """, experimentalDecorators: true);
        var overloadDiagnostic = Assert.Single(overload);
        Assert.Equal((3, 3, 1249), (overloadDiagnostic.Line, overloadDiagnostic.Column, overloadDiagnostic.Code));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool experimentalDecorators = false) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            strict: null,
            sortByFile: false,
            module: "esnext",
            experimentalDecorators: experimentalDecorators);

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-decorator-semantic-wave", Guid.NewGuid().ToString("N"));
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

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
