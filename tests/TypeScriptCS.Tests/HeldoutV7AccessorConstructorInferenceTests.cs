namespace TypeScriptCS.Tests;

public sealed class HeldoutV7AccessorConstructorInferenceTests
{
    [Fact]
    public void InfersAutoAccessorsAssignedThroughElementAccessInConstructor()
    {
        const string source = """
            export class Cls {
                accessor x;
                accessor y;
                accessor z;

                accessor 0;

                constructor(seed: number) {
                    this['x'] = [seed];
                    this['y'] = { seed };
                    this['z'] = `${seed}`;

                    this[0] = [seed];
                }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "esnext"));
    }

    [Fact]
    public void InfersElementAccessKeysThroughAliasesEnumsNumericLiteralsAndStaticBlocks()
    {
        const string source = """
            const keyX = 'x';
            const aliasX = keyX;
            enum Keys { Y = 'y' }

            class AliasInference {
                accessor x;
                accessor y;
                accessor z;
                accessor 0x10;
                accessor ['literal'];
                static accessor stat;

                constructor(seed: number) {
                    const keyZ = 'z';
                    this[aliasX] = [seed];
                    this[Keys.Y] = { seed };
                    this[keyZ] = `${seed}`;
                    this[16] = [seed];
                    this['literal'] = [seed];
                }

                static {
                    const statKey = 'stat';
                    this[statKey] = 1;
                }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "esnext"));
    }

    [Fact]
    public void PreservesImplicitAnyForGenuinelyUninitializedAccessors()
    {
        const string source = """
            class Uninitialized {
                accessor missing;
                accessor assigned;
                constructor() {
                    this.assigned = 1;
                }
            }

            class StaticUninitialized {
                static accessor missing;
                static accessor assigned;
                static {
                    this.assigned = 1;
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext", sortByFile: false);

        Assert.Equal(
            [
                (2, 14, 7008, "Member 'missing' implicitly has an 'any' type."),
                (10, 21, 7008, "Member 'missing' implicitly has an 'any' type."),
            ],
            diagnostics);
    }

    [Fact]
    public void PreservesImplicitAnyForNullableUnreachableCompoundAndEmptyArrayAssignments()
    {
        const string source = """
            class Edge {
                accessor unassigned;
                accessor nullable;
                accessor unreachable;
                accessor emptyArray;
                accessor compound;
                accessor assigned;
                constructor(flag: boolean) {
                    this.nullable = null;
                    if (false) this.unreachable = 1;
                    this.emptyArray = [];
                    this.compound += 1;
                    this.assigned = 1;
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext", sortByFile: false);

        Assert.Equal(
            [
                (2, 14, 7008, "Member 'unassigned' implicitly has an 'any' type."),
                (3, 14, 7008, "Member 'nullable' implicitly has an 'any' type."),
                (4, 14, 7008, "Member 'unreachable' implicitly has an 'any' type."),
                (5, 14, 7008, "Member 'emptyArray' implicitly has an 'any[]' type."),
                (6, 14, 7008, "Member 'compound' implicitly has an 'any' type."),
            ],
            diagnostics);
    }

    [Fact]
    public void InfersStaticAccessorTypeForUseSites()
    {
        const string source = """
            class StaticTyped {
                static accessor count;
                static {
                    this.count = 1;
                }
            }

            const bad: string = StaticTyped.count;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext", sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((8, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostic.Message);
    }
}
