namespace TypeScriptCS.Tests;

public sealed class VueParserEnumRegressionTests
{
    [Fact]
    public void MutableEnumInitializersWidenToTheirEnumType()
    {
        var diagnostics = TestCompiler.CompileDiagnostics("""
            enum ExpParseMode {
              Normal,
              Params,
              Statements,
              Skip,
            }

            function createParser() {
              function onattribend(name: string) {
                let expParseMode = ExpParseMode.Normal
                if (name === 'for') {
                  expParseMode = ExpParseMode.Skip
                } else if (name === 'slot') {
                  expParseMode = ExpParseMode.Params
                } else if (name === 'on;') {
                  expParseMode = ExpParseMode.Statements
                }
                return createExp(expParseMode)
              }
              return onattribend
            }

            function createExp(parseMode = ExpParseMode.Normal) {
              if (parseMode !== ExpParseMode.Skip && parseMode === ExpParseMode.Statements) {
                return 1
              }
              if (parseMode === ExpParseMode.Params) {
                return 2
              }
              return 0
            }

            class Tokenizer {
              private state: ExpParseMode = ExpParseMode.Normal
              private baseState = ExpParseMode.Normal
              private stateStack: ExpParseMode[] = []
              start() {
                this.baseState = this.state
                if (this.baseState === ExpParseMode.Skip) {
                  this.baseState = ExpParseMode.Normal
                }
                this.state = this.stateStack.pop()!
              }
            }
            void createParser; void Tokenizer
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MutableEnumInitializersKeepStrictAssignability()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            enum Mode { A, B, C }
            let mutable = Mode.A
            mutable = Mode.B
            mutable = 5
            const literal = Mode.A
            if (literal === Mode.B) {}
            const annotated: Mode.A = Mode.A
            let copy = annotated
            copy = Mode.B
            """);

        Assert.Equal(
            [
                (4, 1, 2322, "Type '5' is not assignable to type 'Mode'."),
                (6, 5, 2367, "This comparison appears to be unintentional because the types 'Mode.A' and 'Mode.B' have no overlap."),
                (9, 1, 2322, "Type 'Mode.B' is not assignable to type 'Mode.A'."),
            ],
            diagnostics);
    }

    [Fact]
    public void StringAndCompositeEnumInitializersWidenTogether()
    {
        var diagnostics = TestCompiler.CompileDiagnostics("""
            enum Color { Red = "red", Blue = "blue" }
            let color = Color.Red
            color = Color.Blue
            const whole: Color = color

            class Holder {
              private value = Color.Red
              setBlue() { this.value = Color.Blue }
            }

            enum Mode { A, B }
            const box = { mode: Mode.A }
            box.mode = Mode.B
            const list = [Mode.A]
            list[0] = Mode.B
            const { mode } = box
            if (mode === Mode.B) {}
            void whole; void Holder
            """);

        Assert.Empty(diagnostics);
    }
}

