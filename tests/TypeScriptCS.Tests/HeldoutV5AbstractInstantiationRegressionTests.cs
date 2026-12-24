using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5AbstractInstantiationRegressionTests
{
    [Fact]
    public void ReportsAbstractInstantiationOfLocalScopeClass()
    {
        var diagnostics = CompileCheck("""
            (() => {
                abstract class A {}
                class B extends A {}
                new A();
                new B();
            })()
            """);

        Assert.Equal(
            [(4, 5, 2511, "Cannot create an instance of an abstract class.")],
            diagnostics);
    }

    [Fact]
    public void ReportsAbstractClassPropertiesAndAbstractUnionInstantiations()
    {
        var diagnostics = CompileCheck("""
            class ConcreteA {}
            class ConcreteB {}
            abstract class AbstractA { a: string; }
            abstract class AbstractB { b: string; }

            type Abstracts = typeof AbstractA | typeof AbstractB;
            type Concretes = typeof ConcreteA | typeof ConcreteB;
            type ConcretesOrAbstracts = Concretes | Abstracts;

            declare const cls1: ConcretesOrAbstracts;
            declare const cls2: Abstracts;
            declare const cls3: Concretes;

            new cls1(); // should error
            new cls2(); // should error
            new cls3(); // should work

            [ConcreteA, AbstractA, AbstractB].map(cls => new cls()); // should error
            [AbstractA, AbstractB, ConcreteA].map(cls => new cls()); // should error
            [ConcreteA, ConcreteB].map(cls => new cls()); // should work
            [AbstractA, AbstractB].map(cls => new cls()); // should error
            """);

        Assert.Equal(
            [
                (3, 28, 2564, "Property 'a' has no initializer and is not definitely assigned in the constructor."),
                (4, 28, 2564, "Property 'b' has no initializer and is not definitely assigned in the constructor."),
                (14, 1, 2511, "Cannot create an instance of an abstract class."),
                (15, 1, 2511, "Cannot create an instance of an abstract class."),
                (18, 46, 2511, "Cannot create an instance of an abstract class."),
                (19, 46, 2511, "Cannot create an instance of an abstract class."),
                (21, 35, 2511, "Cannot create an instance of an abstract class."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsAbstractInstantiationThroughClassValuesAndAliases()
    {
        var diagnostics = CompileCheck("""
            abstract class AbstractA {}
            class ConcreteB {}

            new AbstractA();
            const AbstractCtor = AbstractA;
            new AbstractCtor();

            new ConcreteB();
            const ConcreteCtor = ConcreteB;
            new ConcreteCtor();
            """);

        Assert.Equal(
            [
                (4, 1, 2511, "Cannot create an instance of an abstract class."),
                (6, 1, 2511, "Cannot create an instance of an abstract class."),
            ],
            diagnostics);
    }

    [Fact]
    public void AcceptsLiteralElementAssignmentInAbstractConstructorAtStrictMode()
    {
        var diagnostics = CompileCheck("""
            abstract class Schema<T> {
              "~standard": { version: number };
              constructor() {
                this["~standard"] = { version: 1 };
              }
              identity(value: T): T {
                return value;
              }
            }
            """, strict: true);

        Assert.Empty(diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source, bool strict = false)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
            ["noEmit"] = true,
        };
        if (strict)
        {
            compilerOptions["strict"] = true;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-abstract", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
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
