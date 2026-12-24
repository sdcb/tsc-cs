using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class GenericTypeAssertionConstraintWaveTests
{
    [Fact]
    public void ReportsConstrainedTypeParameterAssignmentsAndAssertions()
    {
        const string source = """
            class A {
              foo() { return ""; }
            }
            class B extends A {
              bar() { return 1; }
            }
            class C extends A {
              baz() { return 1; }
            }
            var a: A;
            var b: B;
            var c: C;
            function foo2<T extends A>(x: T) {
              var y = x;
              y = a;
              y = b;
              y = c;
              y = <T>a;
              y = <T>b;
              y = <T>c;
            }
            """;

        Assert.Equal(
            [
                (2322, "Type 'A' is not assignable to type 'T'.\n" +
                       "  'A' is assignable to the constraint of type 'T', but 'T' could be instantiated with a different subtype of constraint 'A'."),
                (2322, "Type 'B' is not assignable to type 'T'.\n" +
                       "  'B' is assignable to the constraint of type 'T', but 'T' could be instantiated with a different subtype of constraint 'A'."),
                (2322, "Type 'C' is not assignable to type 'T'.\n" +
                       "  'C' is assignable to the constraint of type 'T', but 'T' could be instantiated with a different subtype of constraint 'A'."),
                (2352, "Conversion of type 'B' to type 'T' may be a mistake because neither type sufficiently overlaps with the other. If this was intentional, convert the expression to 'unknown' first.\n" +
                       "  'B' is assignable to the constraint of type 'T', but 'T' could be instantiated with a different subtype of constraint 'A'."),
                (2352, "Conversion of type 'C' to type 'T' may be a mistake because neither type sufficiently overlaps with the other. If this was intentional, convert the expression to 'unknown' first.\n" +
                       "  'C' is assignable to the constraint of type 'T', but 'T' could be instantiated with a different subtype of constraint 'A'."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void AllowsAssertionsWhenSourceMatchesPrimitiveOrUnionConstraintConstituents()
    {
        const string source = """
            class A { foo = ""; }
            class B extends A { bar = 1; }
            class C extends A { baz = 1; }
            function primitiveUnion<K extends PropertyKey>(x: string | symbol) { return x as K; }
            function primitiveConstraint<K extends string>(x: string | symbol) { return x as K; }
            function unionAllowed<T extends A | B>(x: B) { return x as T; }
            function unionRejected<T extends A | B>(x: C) { return x as T; }
            function intersectionAllowed<T extends A & B>(x: A) { return x as T; }
            """;

        Assert.Equal(
            [
                (2352, "Conversion of type 'C' to type 'T' may be a mistake because neither type sufficiently overlaps with the other. If this was intentional, convert the expression to 'unknown' first.\n" +
                       "  'C' is assignable to the constraint of type 'T', but 'T' could be instantiated with a different subtype of constraint 'A | B'."),
            ],
            CompileCheck(source));
    }

    private static IReadOnlyList<(int Code, string Message)> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-generic-assertion", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(static diagnostic => (diagnostic.Code, diagnostic.Message))
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
