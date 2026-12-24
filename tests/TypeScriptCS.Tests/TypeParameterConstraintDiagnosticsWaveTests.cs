using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeParameterConstraintDiagnosticsWaveTests
{
    [Fact]
    public void ReportsCircularConstraintAndEmptyObjectFallbackForInvalidTypeParameterOperations()
    {
        const string source = """
            class A<T extends T> {
                foo() {
                    var x!: T;
                    var a = x.foo();
                    var b = new x(123);
                    var c = x[1];
                    var d = x();
                }
            }
            """;

        var diagnostics = CompileCheck(source, strict: false);
        Assert.Equal(
            [
                (1, 19, 2313, "Type parameter 'T' has a circular constraint."),
                (4, 19, 2339, "Property 'foo' does not exist on type 'T'."),
                (5, 21, 2351, "This expression is not constructable.\n  Type '{}' has no construct signatures."),
                (7, 17, 2349, "This expression is not callable.\n  Type '{}' has no call signatures."),
            ],
            diagnostics);
    }

    [Fact]
    public void KeepsInterfaceMemberReferencesOutsideMethodTypeParameterScope()
    {
        const string source = """
            interface I<T> {
                bad: W;
                ok<W extends T>(x: W): T;
            }
            """;

        var diagnostics = CompileCheck(source, strict: null);
        Assert.Equal(
            [
                (2, 10, 2304, "Cannot find name 'W'."),
            ],
            diagnostics);
    }

    [Fact]
    public void DetectsConstraintCyclesAndUsesStrictAwareApparentTypeFallback()
    {
        const string source = """
            class Pair<T extends U, U extends T> {}
            class A<T extends T, U extends T> {}
            class B<T extends U, U extends V, V extends T> {}
            class C<T extends T | string> {}
            class D<T extends { x: T }> {}
            class E<T extends T> {
                foo() {
                    var x!: T;
                    var b = new x(123);
                    var d = x();
                }
            }
            """;

        Assert.Equal(
            [
                (1, 22, 2313, "Type parameter 'T' has a circular constraint."),
                (1, 35, 2313, "Type parameter 'U' has a circular constraint."),
                (2, 19, 2313, "Type parameter 'T' has a circular constraint."),
                (3, 19, 2313, "Type parameter 'T' has a circular constraint."),
                (3, 32, 2313, "Type parameter 'U' has a circular constraint."),
                (3, 45, 2313, "Type parameter 'V' has a circular constraint."),
                (4, 19, 2313, "Type parameter 'T' has a circular constraint."),
                (6, 19, 2313, "Type parameter 'T' has a circular constraint."),
                (9, 21, 2351, "This expression is not constructable.\n  Type '{}' has no construct signatures."),
                (10, 17, 2349, "This expression is not callable.\n  Type '{}' has no call signatures."),
            ],
            CompileCheck(source, strict: false));

        var strictDiagnostics = CompileCheck(source, strict: true);
        Assert.Equal(10, strictDiagnostics.Length);
        Assert.Equal(
            "This expression is not constructable.\n  Type 'unknown' has no construct signatures.",
            strictDiagnostics[8].Message);
        Assert.Equal(
            "This expression is not callable.\n  Type 'unknown' has no call signatures.",
            strictDiagnostics[9].Message);
    }

    [Fact]
    public void MatchesPinnedConstraintScopeDiagnosticsAcrossClassInterfaceAndNestedFunctions()
    {
        const string source = """
            // Type parameters are in scope in their own and other type parameter lists
            // Some negative cases

            class C<T, U extends T, V extends U> {
                z: W; // error
                foo<W extends V>(x: W): T {
                    var r: T;
                    return x;
                }
            }

            interface I<T, U extends T, V extends U> {
                x: T;
                y: U;
                z: W; // error
                foo<W extends V>(x: W): T;
            }

            function foo<T, U extends T>(x: T, y: U): V { // error
                function bar<V extends T, W extends U>(): X { // error
                    function baz<X extends W, Y extends V>(a: X, b: Y): T {
                        x = y;
                        return y;
                    }
                }
            }

            function foo2<U extends T, T>(x: T, y: U): W { // error
                function bar<V extends T, W extends U>(): Y { // error
                    function baz<X extends W, Y extends V>(a: X, b: Y): T {
                        x = y;
                        return y;
                    }
                }
            }

            var f3 = <T, U extends T>(x: T, y: U) => {
                function bar<V extends T, W extends U>(r: X, s: Y) { // error
                    var g = <X extends W, Y extends V>(a: X, b: Y): T => {
                        x = y;
                        return y;
                    }
                }
            }

            var f4 = <U extends T, T>(x: V, y: X) => { // error
                function bar<V extends T, W extends U>() {
                    var g = <X extends W, Y extends V>(a: X, b: Y): T => {
                        x = y;
                        return y;
                    }
                }
            }
            """;

        var diagnostics = CompileCheck(source, strict: null);
        Assert.Equal(
            [
                (5, 8, 2304, "Cannot find name 'W'."),
                (15, 8, 2304, "Cannot find name 'W'."),
                (19, 43, 2304, "Cannot find name 'V'."),
                (20, 47, 2304, "Cannot find name 'X'."),
                (28, 44, 2304, "Cannot find name 'W'."),
                (29, 47, 2304, "Cannot find name 'Y'."),
                (38, 47, 2304, "Cannot find name 'X'."),
                (38, 53, 2304, "Cannot find name 'Y'."),
                (46, 30, 2304, "Cannot find name 'V'."),
                (46, 36, 2304, "Cannot find name 'X'."),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source, bool? strict)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict is not null)
        {
            compilerOptions["strict"] = strict.Value;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-constraint-diagnostics", Guid.NewGuid().ToString("N"));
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
