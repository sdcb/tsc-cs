using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class GenericAliasDiagnosticTraceTests
{
    [Fact]
    public void ReportsArgumentWiseTraceForSameGenericInterfaceAssignmentsInBothDirections()
    {
        var diagnostics = CompileCheck("""
            interface Foo<T> {
                frobble(value: T): T;
            }

            function f<T, U>(fooU: Foo<U>, fooT: Foo<T>) {
                fooT = fooU;
                fooU = fooT;
            }
            """);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.Equal(
            [
                (6, 5, "Type 'Foo<U>' is not assignable to type 'Foo<T>'.\n" +
                    "  Type 'U' is not assignable to type 'T'.\n" +
                    "    'T' could be instantiated with an arbitrary type which could be unrelated to 'U'."),
                (7, 5, "Type 'Foo<T>' is not assignable to type 'Foo<U>'.\n" +
                    "  Type 'T' is not assignable to type 'U'.\n" +
                    "    'U' could be instantiated with an arbitrary type which could be unrelated to 'T'."),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Message)));
    }

    [Fact]
    public void ReportsArgumentWiseTraceForMaterializedHeldoutCase()
    {
        var diagnostics = CompileCheck("""
            interface Foo<T> {
                frobble(value: T): T;
            }

            function f<T, U>(): Foo<U> {
                var x!: Foo<T>;
                var y!: Foo<U>;
                x = y; // should be an error
                return x;
            }

            class C<T> {
                f<U>(): Foo<U> {
                    var x!: Foo<T>;
                    var y!: Foo<U>;
                    x = y; // should be an error
                    return x;
                }
            }
            """, target: "es2015", strict: null, noErrorTruncation: true, sortByFile: false);

        Assert.Equal(4, diagnostics.Length);
        Assert.Equal(
            [
                (8, 5, 2322, "Type 'Foo<U>' is not assignable to type 'Foo<T>'.\n" +
                    "  Type 'U' is not assignable to type 'T'.\n" +
                    "    'T' could be instantiated with an arbitrary type which could be unrelated to 'U'."),
                (9, 5, 2322, "Type 'Foo<T>' is not assignable to type 'Foo<U>'.\n" +
                    "  Type 'T' is not assignable to type 'U'.\n" +
                    "    'U' could be instantiated with an arbitrary type which could be unrelated to 'T'."),
                (16, 9, 2322, "Type 'Foo<U>' is not assignable to type 'Foo<T>'.\n" +
                    "  Type 'U' is not assignable to type 'T'.\n" +
                    "    'T' could be instantiated with an arbitrary type which could be unrelated to 'U'."),
                (17, 9, 2322, "Type 'Foo<T>' is not assignable to type 'Foo<U>'.\n" +
                    "  Type 'T' is not assignable to type 'U'.\n" +
                    "    'U' could be instantiated with an arbitrary type which could be unrelated to 'T'."),
            ],
            diagnostics);
    }

    [Fact]
    public void KeepsCompatibleSameAliasAssignmentsClean()
    {
        var diagnostics = CompileCheck("""
            type Foo<T> = { frobble: (value: T) => T };

            function same<T>(left: Foo<T>, right: Foo<T>) {
                right = left;
                left = right;
            }

            interface Provider<T> {
                get(): T;
            }

            function widen<T, U extends T>(source: Provider<U>, target: Provider<T>) {
                target = source;
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void KeepsTransparentGenericAliasStructuralTrace()
    {
        var diagnostics = CompileCheck("""
            type Foo<T> = { frobble: (value: T) => T };

            function f<T, U>(fooU: Foo<U>, fooT: Foo<T>) {
                fooT = fooU;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 5, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type 'Foo<U>' is not assignable to type 'Foo<T>'.\n" +
            "  Types of property 'frobble' are incompatible.\n" +
            "    Type '(value: U) => U' is not assignable to type '(value: T) => T'.\n" +
            "      Types of parameters 'value' and 'value' are incompatible.\n" +
            "        Type 'T' is not assignable to type 'U'.\n" +
            "          'U' could be instantiated with an arbitrary type which could be unrelated to 'T'.",
            diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string target = "es2022",
        bool? strict = true,
        bool noErrorTruncation = false,
        bool sortByFile = true) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: target,
            strict: strict,
            noErrorTruncation: noErrorTruncation,
            sortByFile: sortByFile);
}
