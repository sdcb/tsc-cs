using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ClassTransformerGenericWaveTests
{
    [Fact]
    public void NonStrictUnconstrainedCallerUsesApparentRecordConstraintForOverloadReturn()
    {
        var diagnostics = CompileCheck(MinimalSource, strict: false);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StrictUnconstrainedCallerFallsBackToConstraintForOverloadApplicability()
    {
        var diagnostics = CompileCheck(MinimalSource, strict: true);

        Assert.Equal([2769, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal([(Line: 9, Column: 34), (Line: 12, Column: 57)], diagnostics
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column))
            .ToArray());
        Assert.All(diagnostics, static diagnostic =>
            Assert.Contains("Argument of type 'T' is not assignable to parameter of type", diagnostic.Message));
    }

    [Fact]
    public void NonStrictUnconstrainedCallerStillRejectsUnrelatedReturnType()
    {
        const string source = """
            type Plain = Record<string, any>;
            class C {
              m<T extends Plain, P>(object: T, plainObject: P): T;
              m<T extends Plain, P>(object: T, plainObjects: P[]): T[];
              m<T extends Plain, P>(object: T, plainObject: P | P[]): T | T[] { return null as any; }
            }
            declare const c: C;
            function bad<T>(object: T, plainObject: Plain | Plain[]): number {
              return c.m(object, plainObject);
            }
            """;

        var diagnostics = CompileCheck(source, strict: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((Line: 9, Column: 3, Code: 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'T' is not assignable to type 'number'.", diagnostic.Message);
    }

    private const string MinimalSource = """
        type Plain = Record<string, any>;
        class C {
          classToPlainFromExist<T extends Plain, P>(object: T, plainObject: P, options?: any): T;
          classToPlainFromExist<T extends Plain, P>(object: T, plainObjects: P[], options?: any): T[];
          classToPlainFromExist<T extends Plain, P>(object: T, plainObject: P | P[], options?: any): T | T[] { return null as any; }
        }
        declare const c: C;
        function forward<T>(object: T, plainObject: Plain | Plain[], options?: any): Plain | Plain[] {
          return c.classToPlainFromExist(object, plainObject, options);
        }
        function id<U extends Plain>(value: U): U { return value; }
        function forwardGeneric<T>(value: T): Plain { return id(value); }
        """;

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source, bool strict)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2018",
                ["strict"] = strict,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });

        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-class-transformer-generic-wave",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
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
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
