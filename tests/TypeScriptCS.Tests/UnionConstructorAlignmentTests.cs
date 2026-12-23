using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class UnionConstructorAlignmentTests
{
    [Fact]
    public void ConstructsUnionOfClassConstructorsAndPreservesUnionInstance()
    {
        const string source = """
            class A { a = 1; }
            class B { b = 2; }
            const Ctor = Math.random() > 0.5 ? A : B;
            const instance = new Ctor();
            const union: A | B = instance;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RejectsWrongAssignmentFromUnionConstructedInstance()
    {
        const string source = """
            class A { a = 1; }
            class B { b = 2; }
            const Ctor = Math.random() > 0.5 ? A : B;
            const instance = new Ctor();
            const wrong: string = instance;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("is not assignable to type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void MaterializesDeferredConstructorTypeFromGenericConstraintProperty()
    {
        const string source = """
            interface ZodTypeInternals<O = unknown, I = unknown> {
              output: O;
              input: I;
              parent?: ZodType;
              constr: new (def: any) => ZodType;
            }
            interface ZodType<O = unknown, I = unknown, Internals extends ZodTypeInternals<O, I> = ZodTypeInternals<O, I>> {
              _zod: Internals;
            }
            function clone<T extends ZodType>(inst: T) {
              const cloned = new inst._zod.constr(null);
              cloned._zod.parent = inst;
              return cloned;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = """
            {
              "compilerOptions": {
                "target": "es2020",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true,
                "types": []
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-union-constructor", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
