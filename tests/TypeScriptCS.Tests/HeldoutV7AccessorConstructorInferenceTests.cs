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

    [Fact]
    public void InfersAccessorTypesWrittenFromForOfAndForInBindings()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            class FromValues {
              accessor value;
              constructor(values: number[]) {
                for (const value of values) {
                  this.value = value;
                }
              }
            }
            const badValue: string = new FromValues([]).value;

            class FromKeys {
              accessor key;
              constructor(keys: object) {
                for (const key in keys) {
                  this.key = key;
                }
              }
            }
            const badKey: number = new FromKeys({}).key;
            """,
            target: "esnext",
            strict: true,
            sortByFile: false);

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Line == 9 &&
            diagnostic.Code == 2322 &&
            diagnostic.Message.Contains("Type 'number | undefined' is not assignable to type 'string'.", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Line == 19 &&
            diagnostic.Code == 2322 &&
            diagnostic.Message.Contains("Type 'string | undefined' is not assignable to type 'number'.", StringComparison.Ordinal));
    }

    [Fact]
    public void InfersConstructorFlowTypesForFieldsAccessorsDestructuringAndGenerics()
    {
        const string source = """
            class Basic {
              value;
              accessor count;
              constructor() {
                this.value = 42;
                this.count = 1;
              }
            }

            const Expr = class {
              tag;
              constructor() { this.tag = "x"; }
            };

            class Condition {
              missing;
              union;
              constructor(flag: boolean) {
                if (flag) this.missing = 1;
                if (flag) this.union = 1;
                else this.union = "s";
              }
            }

            class Destructured {
              first;
              second;
              renamed;
              constructor(value: { a: number }) {
                [this.first, this.second] = [1, "s"] as [number, string];
                ({ a: this.renamed } = value);
              }
            }

            class Generic<T> {
              value;
              constructor(v: T) { this.value = v; }
            }

            const e1: string = new Basic().value;
            const e2: string = new Basic().count;
            const e3: number = new Expr().tag;
            const e4: string = new Condition(true).missing;
            const e5: boolean = new Condition(true).union;
            const e6: boolean = new Destructured({ a: 1 }).second;
            const e7: string = new Destructured({ a: 1 }).renamed;
            const e8: string = new Generic<number>(1).value;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            sortByFile: false)
            .Select(static diagnostic => (
                diagnostic.Line,
                diagnostic.Column,
                diagnostic.Code,
                Message: diagnostic.Message.Split('\n')[0].TrimEnd('\r')))
            .ToArray();

        Assert.Equal(
            [
                (40, 7, 2322, "Type 'number' is not assignable to type 'string'."),
                (41, 7, 2322, "Type 'number' is not assignable to type 'string'."),
                (42, 7, 2322, "Type 'string' is not assignable to type 'number'."),
                (43, 7, 2322, "Type 'number | undefined' is not assignable to type 'string'."),
                (44, 7, 2322, "Type 'string | number' is not assignable to type 'boolean'."),
                (45, 7, 2322, "Type 'string' is not assignable to type 'boolean'."),
                (46, 7, 2322, "Type 'number' is not assignable to type 'string'."),
                (47, 7, 2322, "Type 'number' is not assignable to type 'string'."),
            ],
            diagnostics);
    }

    [Fact]
    public void GatesInstanceConstructorFlowInferenceOnNoImplicitAny()
    {
        const string source = """
            class C {
              x;
              constructor() { this.x = 1; }
            }
            const bad: string = new C().x;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, noImplicitAny: false));

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            strict: false,
            noImplicitAny: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((5, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostic.Message);
    }
}
