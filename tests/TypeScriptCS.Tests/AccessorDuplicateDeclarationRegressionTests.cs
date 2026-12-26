namespace TypeScriptCS.Tests;

public sealed class AccessorDuplicateDeclarationRegressionTests
{
    [Fact]
    public void ReportsOnlyConflictingAccessorDeclarationsInOrder()
    {
        Assert.Equal(
            [(2, 7, 2300), (3, 7, 2300)],
            Compile("""
                class C {
                  get x() { return 1; }
                  get x() { return 2; }
                  set x(v: number) {}
                }
                """));

        Assert.Equal(
            [(2, 7, 2300), (3, 7, 2300)],
            Compile("""
                class C {
                  set x(v: number) {}
                  set x(v: number) {}
                  get x() { return 1; }
                }
                """));

        Assert.Equal(
            [(2, 7, 2300), (3, 7, 2300), (4, 7, 2300)],
            Compile("""
                class C {
                  get x() { return 1; }
                  set x(v: number) {}
                  get x() { return 2; }
                }
                """));

        Assert.Empty(Compile("""
            class C {
              get x() { return 1; }
              set x(v: number) {}
            }
            """));

        Assert.Equal(
            [(2, 14, 2300), (3, 14, 2300)],
            Compile("""
                class C {
                  static get x() { return 1; }
                  static get x() { return 2; }
                  static set x(v: number) {}
                }
                """));
    }

    [Fact]
    public void PreservesOriginalSymbolStateAfterAccessorConflict()
    {
        Assert.Equal(
            [(2, 7, 2300), (3, 7, 2300), (4, 7, 2300), (5, 7, 2300)],
            Compile("""
                class C {
                  get x() { return 1; }
                  get x() { return 2; }
                  set x(v: number) {}
                  get x() { return 3; }
                }
                """));

        Assert.Equal(
            [(2, 7, 2300), (3, 7, 2300), (4, 7, 2300), (5, 7, 2300)],
            Compile("""
                class C {
                  get x() { return 1; }
                  set x(v: number) {}
                  set x(v: number) {}
                  get x() { return 2; }
                }
                """));

        Assert.Equal(
            Enumerable.Range(2, 9).Select(static line => (line, 7, 2300)).ToArray(),
            Compile("""
                class C {
                  get x() { return 1; }
                  get x() { return 2; }
                  set x(v: number) {}
                  get x() { return 3; }
                  set x(v: number) {}
                  get x() { return 4; }
                  set x(v: number) {}
                  get x() { return 5; }
                  set x(v: number) {}
                }
                """));
    }

    private static (int Line, int Column, int Code)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false)
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
            .ToArray();
}
