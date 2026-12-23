using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class SymbolMergeAlignmentWave10Tests
{
    [Fact]
    public void ReportsFlagsBasedDiagnosticsForVariableAndBlockScopedMerges()
    {
        const string source = """
            var a: number;
            let a: string;
            let b: number;
            var b: string;
            let c: number;
            let c: string;
            let d: number;
            namespace d { export const value = 1; }
            var e: number;
            namespace e { export const value = 1; }
            namespace f { export const value = 1; }
            var f: string;
            """;

        var (result, diagnostics) = CompileCheck(source);
        Assert.Equal(
            [
                (1, 5, 1, 2300, "Duplicate identifier 'a'."),
                (2, 5, 1, 2300, "Duplicate identifier 'a'."),
                (3, 5, 1, 2451, "Cannot redeclare block-scoped variable 'b'."),
                (4, 5, 1, 2451, "Cannot redeclare block-scoped variable 'b'."),
                (5, 5, 1, 2451, "Cannot redeclare block-scoped variable 'c'."),
                (6, 5, 1, 2451, "Cannot redeclare block-scoped variable 'c'."),
                (7, 5, 1, 2451, "Cannot redeclare block-scoped variable 'd'."),
                (8, 11, 1, 2451, "Cannot redeclare block-scoped variable 'd'."),
                (9, 5, 1, 2300, "Duplicate identifier 'e'."),
                (10, 11, 1, 2300, "Duplicate identifier 'e'."),
                (11, 11, 1, 2300, "Duplicate identifier 'f'."),
                (12, 5, 1, 2300, "Duplicate identifier 'f'."),
            ],
            Describe(result, diagnostics));
    }

    [Fact]
    public void ReportsFlagsBasedDiagnosticsForEnumMerges()
    {
        const string source = """
            enum A { X }
            const enum A { Y }
            const enum B { X }
            enum B { Y }
            namespace C { export const x = 1; }
            const enum C { X }
            const enum D { X }
            namespace D { export const x = 1; }
            enum E { X }
            function E() {}
            var F: number;
            enum F { X }
            """;

        var (result, diagnostics) = CompileCheck(source);
        Assert.Equal(
            [
                (1, 6, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (2, 12, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (3, 12, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (4, 6, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (5, 11, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (6, 12, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (7, 12, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (8, 11, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (9, 6, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (10, 10, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (11, 5, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (12, 6, 1, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
            ],
            Describe(result, diagnostics));
    }

    [Fact]
    public void PreservesSupportedMergesThroughTheFlagsPath()
    {
        const string source = """
            function merged(): string { return "x"; }
            namespace merged { export const value = 42; }
            function afterFunction(): number { return 1; }
            namespace afterFunction { export const value = 1; }
            class C { a: number = 1; }
            interface C { b: string; }
            interface I { a: number; }
            class I { b: string = ""; }
            function overload(x: string): string;
            function overload(x: number): number;
            function overload(x: string | number): string | number { return x; }
            enum E { A }
            namespace E { export const value = 1; }
            namespace En { export const value = 1; }
            enum En { B }
            const f: string = merged();
            const fv: number = merged.value;
            const c: C = { a: 1, b: "b" };
            const i: I = { a: 1, b: "b" };
            const o: string | number = overload(1);
            const ev: number = E.A + E.value;
            const env: number = En.B + En.value;
            """;

        var (result, diagnostics) = CompileCheck(source);
        Assert.Empty(diagnostics);

        var values = Assert.Single(result.Files).Semantics.Values;
        var types = Assert.Single(result.Files).Semantics.Types;

        var mergedFlags = SymbolFlagsAdapter.GetFlags(values["merged"]);
        Assert.True(mergedFlags.HasAll(SymbolFlags.Function | SymbolFlags.ValueModule));
        Assert.Single(values["merged"].FunctionDeclarations);

        Assert.Equal(SymbolFlags.Class, SymbolFlagsAdapter.GetFlags(types["C"]));
        Assert.Contains(Assert.IsType<ObjectType>(types["C"].Type).Properties, static property => property.Name == "b");
        Assert.Equal(SymbolFlags.Class, SymbolFlagsAdapter.GetFlags(types["I"]));
        Assert.Contains(Assert.IsType<ObjectType>(types["I"].Type).Properties, static property => property.Name == "a");

        Assert.Equal(3, values["overload"].FunctionDeclarations.Count);
        var enumFlags = SymbolFlagsAdapter.GetFlags(values["E"]);
        Assert.True(enumFlags.HasAll(SymbolFlags.RegularEnum | SymbolFlags.ValueModule));
        var namespaceFirstEnumFlags = SymbolFlagsAdapter.GetFlags(values["En"]);
        Assert.True(namespaceFirstEnumFlags.HasAll(SymbolFlags.RegularEnum | SymbolFlags.ValueModule));
    }

    [Fact]
    public void ReportsTypeSpaceConflictsLikeUpstream()
    {
        const string source = """
            class C {}
            class C {}
            interface I {}
            type I = number;
            type T = string;
            interface T {}
            """;

        var (result, diagnostics) = CompileCheck(source);
        Assert.Equal(
            [
                (1, 7, 1, 2300, "Duplicate identifier 'C'."),
                (2, 7, 1, 2300, "Duplicate identifier 'C'."),
                (3, 11, 1, 2300, "Duplicate identifier 'I'."),
                (4, 6, 1, 2300, "Duplicate identifier 'I'."),
                (5, 6, 1, 2300, "Duplicate identifier 'T'."),
                (6, 11, 1, 2300, "Duplicate identifier 'T'."),
            ],
            Describe(result, diagnostics));
    }

    [Fact]
    public void MergesOverloadsAndReportsEveryDuplicateImplementation()
    {
        const string source = """
            function good(x: string): string;
            function good(x: any): any { return x; }
            function bad(x: string): string { return x; }
            function bad(x: number): number { return x; }
            """;

        var (result, diagnostics) = CompileCheck(source);
        Assert.Equal(
            [
                (3, 10, 3, 2393, "Duplicate function implementation."),
                (4, 10, 3, 2393, "Duplicate function implementation."),
            ],
            Describe(result, diagnostics));
        var values = Assert.Single(result.Files).Semantics.Values;
        Assert.Equal(2, values["good"].FunctionDeclarations.Count);
    }

    [Fact]
    public void ReportsInstantiatedNamespaceLocatedBeforeMergedClassOrFunction()
    {
        const string source = """
            namespace F { export const value = 1; }
            function F() {}
            namespace C { export const value = 1; }
            class C {}
            namespace U { export interface I {} }
            function U() {}
            """;

        var (result, diagnostics) = CompileCheck(source);
        Assert.Equal(
            [
                (1, 11, 1, 2434, "A namespace declaration cannot be located prior to a class or function with which it is merged."),
                (3, 11, 1, 2434, "A namespace declaration cannot be located prior to a class or function with which it is merged."),
            ],
            Describe(result, diagnostics));
    }

    private static (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-symbol-merge-wave10", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"skipDefaultLibCheck":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostics = result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
            return (result, diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int Line, int Column, int Length, int Code, string Message)[] Describe(
        CompilationResult result,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        var file = Assert.Single(result.Files);
        return diagnostics
            .Select(diagnostic =>
            {
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Span.Length, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }
}

