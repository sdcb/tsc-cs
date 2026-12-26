namespace TypeScriptCS.Tests;

public sealed class NamespaceDestructuringAliasConflictRegressionTests
{
    [Fact]
    public void DirectNamespaceDestructuringConflictsWithImportAlias()
    {
        var diagnostics = Compile("""
            namespace N {
              export var s = 1;
              let { q } = { q: 1 };
              import q = N.s;
            }
            """);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2440, diagnostic.Code);
        Assert.Equal("Import declaration conflicts with local declaration of 'q'.", diagnostic.Message);

        Assert.Equal(2440, Assert.Single(Compile("""
            namespace N {
              export var s = 1;
              let [q] = [1];
              import q = N.s;
            }
            """)).Code);

        Assert.Equal(2440, Assert.Single(Compile("""
            namespace N {
              export var s = 1;
              var { a: { q } } = { a: { q: 1 } };
              import q = N.s;
            }
            """)).Code);

        Assert.Equal(2440, Assert.Single(Compile("""
            namespace N {
              export var s = 1;
              const { a: q = 1 } = {};
              import q = N.s;
            }
            """)).Code);
    }

    [Fact]
    public void NonConflictingNamespaceDestructuringControlsRemainValid()
    {
        Assert.Empty(Compile("""
            namespace N {
              export var s = 1;
              let { q } = { q: 1 };
              import y = N.s;
            }
            """));

        Assert.Empty(Compile("""
            namespace N {
              export var s = 1;
              let { q } = { q: 1 };
              import y = N.s;
              export { q, y };
            }
            """));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);
}
