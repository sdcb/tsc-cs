namespace TypeScriptCS.Tests;

public sealed class HeldoutV7SuperCallThisOrderTests
{
    [Fact]
    public void ReportsThisArgumentEvaluatedBeforeSuperCall()
    {
        const string source = """
            class Base {
                constructor(c) { }
            }
            class D extends Base {
                private _t;
                constructor() {
                    super(this);
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false);

        Assert.Equal([(2, 17, 7006), (5, 13, 7008), (7, 15, 17009)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "'super' must be called before accessing 'this' in the constructor of a derived class.",
            diagnostics[2].Message);
    }

    [Fact]
    public void AllowsThisAfterSuperOrInBothBranches()
    {
        const string source = """
            declare const flag: boolean;
            class Base { }
            class D extends Base {
                x = 1;
                constructor() {
                    if (flag) super(); else super();
                    this.x = 2;
                }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }
}
