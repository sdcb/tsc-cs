using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class ClassFunctionMergeWave11Tests
{
    [Fact]
    public void ReportsClassFunctionMergeGrammarDiagnostics()
    {
        const string source = """
            class ClassFn {}
            function ClassFn() {}
            """;

        var (diagnostics, _) = Compile(source, strict: true);
        Assert.Collection(
            diagnostics,
            classDiagnostic =>
            {
                Assert.Equal((1, 7, 2813), (classDiagnostic.Line, classDiagnostic.Column, classDiagnostic.Code));
                Assert.Equal("Class declaration cannot implement overload list for 'ClassFn'.", classDiagnostic.Message);
            },
            functionDiagnostic =>
            {
                Assert.Equal((2, 10, 2814), (functionDiagnostic.Line, functionDiagnostic.Column, functionDiagnostic.Code));
                Assert.Equal("Function with bodies can only merge with classes that are ambient.", functionDiagnostic.Message);
            });
    }

    [Fact]
    public void ReportsClassFunctionMergeRegardlessOfDeclarationOrder()
    {
        const string source = """
            function Reversed() {}
            class Reversed {}
            """;

        var (diagnostics, _) = Compile(source, strict: true);
        Assert.Collection(
            diagnostics,
            functionDiagnostic => Assert.Equal(2814, functionDiagnostic.Code),
            classDiagnostic => Assert.Equal(2813, classDiagnostic.Code));
    }

    [Fact]
    public void AmbientClassFunctionNamespaceMergeIsCallableAndConstructable()
    {
        const string source = """
            declare class Ambient { z: number; }
            declare function Ambient(): string;
            namespace Ambient { export const extra = 1; }
            const value: number = new Ambient().z;
            const called: string = Ambient();
            const extra: number = Ambient.extra;
            declare function Reversed(): string;
            declare class Reversed { w: number; }
            namespace Reversed { export const extra = 1; }
            const reversedValue: number = new Reversed().w;
            const reversedCalled: string = Reversed();
            const reversedExtra: number = Reversed.extra;
            declare class Generic<T> { value: T; }
            declare function Generic<T>(value: T): Generic<T>;
            const genericCall: number = Generic(1).value;
            const genericNew: string = new Generic<string>().value;
            """;

        var (diagnostics, result) = Compile(source, strict: true);
        var ambient = Assert.Single(result.Files).Semantics.Values["Ambient"];
        var flags = SymbolFlagsAdapter.GetFlags(ambient);
        Assert.True(flags.HasAll(SymbolFlags.Class | SymbolFlags.Function | SymbolFlags.ValueModule));
        Assert.NotNull(ambient.ClassDeclaration);
        Assert.Single(ambient.FunctionDeclarations);
        var ambientType = Assert.IsType<ObjectType>(ambient.Type);
        Assert.Single(ambientType.CallSignatures);
        Assert.Single(ambientType.ConstructSignatures);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void HandlesClassFunctionMergeInsideNamespaces()
    {
        const string source = """
            namespace Nested {
              class C {}
              function C() {}
            }
            declare namespace AmbientNested {
              class C { value: number; }
              function C(): string;
            }
            const nestedValue: number = new AmbientNested.C().value;
            const nestedCall: string = AmbientNested.C();
            """;

        var (diagnostics, _) = Compile(source, strict: true);
        Assert.Collection(
            diagnostics,
            classDiagnostic =>
            {
                Assert.Equal((2, 9, 2813), (classDiagnostic.Line, classDiagnostic.Column, classDiagnostic.Code));
                Assert.Equal("Class declaration cannot implement overload list for 'C'.", classDiagnostic.Message);
            },
            functionDiagnostic =>
            {
                Assert.Equal((3, 12, 2814), (functionDiagnostic.Line, functionDiagnostic.Column, functionDiagnostic.Code));
                Assert.Equal("Function with bodies can only merge with classes that are ambient.", functionDiagnostic.Message);
            });
    }

    private static ((int Line, int Column, int Code, string Message)[] Diagnostics, CompilationResult Result) Compile(
        string source,
        bool strict)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["strict"] = strict,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-class-function-merge", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostics = result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
            return (diagnostics, result);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
