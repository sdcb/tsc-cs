namespace TypeScriptCS.Tests;

public sealed class ForInOfThisTargetFlowRegressionTests
{
    [Fact]
    public void ForInOfThisAssignmentsUseAssignmentTargetFlow()
    {
        const string source = """
            class C {
              x;
              constructor() {
                for (this.x of [1]) {}
              }
            }
            class D {
              x: number;
              constructor() {
                for (this.x of [1]) {}
              }
            }
            class E {
              y;
              constructor() {
                for (this.y in {}) {}
              }
            }
            class F {
              y: number = 0;
              constructor() {
                for (this.y in {}) {}
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [
                (8, 3, 2564, "Property 'x' has no initializer and is not definitely assigned in the constructor."),
                (22, 10, 2405, "The left-hand side of a 'for...in' statement must be of type 'string' or 'any'."),
            ],
            diagnostics);
    }
}
