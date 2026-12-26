namespace TypeScriptCS.Tests;

public sealed class EvolvingArrayInferenceRegressionTests
{
    [Fact]
    public void PushEvolutionReachesDownstreamCallbacksThroughTopLevelArrow()
    {
        const string source = """
            interface Rect { left: number; right: number; y: number; height: number }

            function getBoundingRect(rects: Rect[]): Rect {
              return rects[0];
            }

            export function getRectsByLine(rects: Rect[]) {
              const sortedRects = rects.slice().sort((a, b) => a.y - b.y);
              const groups = [];
              let prevRect: Rect | null = null;
              for (let i = 0; i < sortedRects.length; i++) {
                const rect = sortedRects[i];
                if (!prevRect || rect.y - prevRect.y > prevRect.height / 2) {
                  groups.push([rect]);
                } else {
                  groups[groups.length - 1].push(rect);
                }
                prevRect = rect;
              }
              return groups.map(getBoundingRect);
            }

            export const inlineLike = (rects: Rect[]): number[] => {
              const lines = getRectsByLine(rects);
              const invalidLines: string[] = lines;
              lines.map(rect => rect.missing);
              return [lines[0].left];
            };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);

        Assert.Equal(
            [(25, 9, 2322), (26, 26, 2339)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Contains("Type 'Rect[]' is not assignable to type 'string[]'.", diagnostics[0].Message);
        Assert.Contains("Property 'missing' does not exist on type 'Rect'.", diagnostics[1].Message);
    }

    [Fact]
    public void PushEvolutionUnionsMultipleElementTypes()
    {
        const string source = """
            function collect() {
              const values = [];
              values.push(1);
              values.push('two');
              values.push({flag: true});
              values.map(value => {
                const invalidBoolean: boolean = value;
                return invalidBoolean;
              });
              const invalidArray: string[] = values;
              return values;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);

        Assert.Equal(
            [(7, 11, 2322), (10, 9, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Contains("Type 'string | number | { flag: boolean; }' is not assignable to type 'boolean'.", diagnostics[0].Message);
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 7006);
    }

    [Fact]
    public void UntouchedEmptyArrayKeepsAnyArrayFallback()
    {
        const string source = """
            function untouched() {
              const empty = [];
              const mapped = empty.map(item => item.missing);
              const invalidNumber: number = empty;
              return mapped;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);

        Assert.Equal(
            [
                (2, 9, 7034, "Variable 'empty' implicitly has type 'any[]' in some locations where its type cannot be determined."),
                (3, 18, 7005, "Variable 'empty' implicitly has an 'any[]' type."),
                (4, 9, 2322, "Type 'any[]' is not assignable to type 'number'."),
                (4, 33, 7005, "Variable 'empty' implicitly has an 'any[]' type."),
            ],
            diagnostics.Select(static diagnostic =>
                (diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Message)).ToArray());
    }
}
