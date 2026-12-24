using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8RecursiveConstraintInstantiationTests
{
    [Fact]
    public void InstantiatesMutuallyRecursiveInterfaceConstraintsWithoutReenteringForever()
    {
        const string source = """
            interface A<T extends A<T, S>, S extends A<T, S>> { }
            interface B<T extends B<T, S>, S extends B<T, S>> extends A<B<T, S>, B<T, S>> { }
            """;

        var diagnostics = Check(source);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesLegalRecursiveConstraintsAndRecursiveGenericMembers()
    {
        const string source = """
            interface Comparable<T extends Comparable<T>> {
                compare(other: T): number;
            }
            interface Item extends Comparable<Item> {
                compare(other: Item): number;
            }
            interface Tree<T> {
                value: T;
                children: Tree<T>[];
            }
            declare const tree: Tree<string>;
            const first: string = tree.children[0].value;
            """;

        var diagnostics = Check(source);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsGenuineIncompatibleRecursiveConstraint()
    {
        const string source = """
            interface RecursiveConstraint<T extends RecursiveConstraint<T>> {
                value: T;
            }
            type Bad = RecursiveConstraint<string>;
            """;

        var diagnostics = Check(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2344, diagnostic.Code);
        Assert.Equal(
            "Type 'string' does not satisfy the constraint 'RecursiveConstraint<string>'.",
            diagnostic.Message);
    }

    [Fact]
    public void StopsExpandingRecursiveConstraintInstantiation()
    {
        const string source = """
            interface Expanding<T extends Expanding<Expanding<T>>> { }
            interface Wrapped extends Expanding<string> { }
            """;

        var diagnostics = Check(source);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> Check(string sourceText)
    {
        var source = SourceText.FromString(sourceText);
        var syntaxDiagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(source, syntaxDiagnostics);
        var checkerDiagnostics = new DiagnosticBag();
        _ = new Checker(syntax, checkerDiagnostics).Check();
        return syntaxDiagnostics.Diagnostics.Concat(checkerDiagnostics.Diagnostics).ToArray();
    }
}
