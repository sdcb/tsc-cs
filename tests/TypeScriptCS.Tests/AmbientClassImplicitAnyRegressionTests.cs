namespace TypeScriptCS.Tests;

public sealed class AmbientClassImplicitAnyRegressionTests
{
    [Fact]
    public void AmbientClassPublicAndProtectedFieldsReportTS7008()
    {
        const string source = """
            declare class C {
              x;
              public a;
              private b;
              protected c;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [
                (2, 3, 7008, "Member 'x' implicitly has an 'any' type."),
                (3, 10, 7008, "Member 'a' implicitly has an 'any' type."),
                (5, 13, 7008, "Member 'c' implicitly has an 'any' type."),
            ],
            diagnostics);
    }

    [Fact]
    public void AmbientNamespaceAndModuleClassesReportPublicFieldTS7008()
    {
        const string source = """
            declare namespace N {
              class C { value; }
            }
            declare module "m" {
              class D { public token; private hidden; }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [
                (2, 13, 7008, "Member 'value' implicitly has an 'any' type."),
                (5, 20, 7008, "Member 'token' implicitly has an 'any' type."),
            ],
            diagnostics);
    }
}
