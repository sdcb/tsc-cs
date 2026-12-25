namespace TypeScriptCS.Tests;

public sealed class DefaultParameterAndInitializerFlowRegressionTests
{
    [Fact]
    public void DefaultInitializedParametersUseDeclaredTypeInBodyAndKeepOptionalSignature()
    {
        const string source = """
            function f(delay: number = 1) {
              if (delay >= 0) {
                return delay;
              }
              return delay;
            }

            const arrow = (delay: number = 1) => {
              if (delay >= 0) {
                return delay;
              }
              return delay;
            };

            class Delayer {
              public defaultDelay: number;
              constructor(defaultDelay: number) {
                this.defaultDelay = defaultDelay;
              }
              public trigger(task: () => void, delay: number = this.defaultDelay): void {
                if (delay >= 0) {
                  this.defaultDelay = delay;
                }
                if (delay >= 0 || this.defaultDelay === 0) {
                  this.defaultDelay = delay >= 0 ? delay : this.defaultDelay;
                }
                void task;
              }
            }

            function getPreviewChunks(beforeLen: number = 8, trim: boolean = true) {
              const start = Math.max(0, 8 - beforeLen);
              if (trim) {
                return start;
              }
              return start;
            }

            f();
            f(2);
            arrow();
            arrow(3);
            const delayer = new Delayer(1);
            delayer.trigger(() => {});
            delayer.trigger(() => {}, 2);
            getPreviewChunks();
            getPreviewChunks(4, false);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void RemovesUndefinedFromInitializedParametersOnlyWhenInitializerCannotBeUndefined()
    {
        const string source = """
            function withLiteralInitializer(delay: number | undefined = 1) {
              if (delay >= 0) {
                return delay;
              }
              return delay;
            }

            function withUndefinedInitializer(delay: number | undefined = undefined) {
              if (delay >= 0) {
                return delay;
              }
              return delay;
            }

            function withOptionalQuestion(delay?: number) {
              if (delay >= 0) {
                return delay;
              }
              return delay;
            }

            const arrow = (delay: number | undefined = 1) => {
              if (delay >= 0) {
                return delay;
              }
              return delay;
            };

            void withLiteralInitializer;
            void withUndefinedInitializer;
            void withOptionalQuestion;
            void arrow;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);

        Assert.Equal(new[] { 9, 16 }, diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, diagnostic => Assert.Equal(18048, diagnostic.Code));
    }

    [Fact]
    public void InfersUnannotatedDefaultParametersFromInitializerAndContextualType()
    {
        const string source = """
            function inferredNumber(x = 1) {
              const asString: string = x;
              if (x >= 0) {
                return x;
              }
              return x;
            }

            function inferredString(x = "a") {
              const asNumber: number = x;
              return x;
            }

            const contextualNumber: (x?: number) => void = (x = 1) => {
              if (x >= 0) {
                const n: number = x;
                void n;
              }
            };

            const contextualString: (x?: string) => void = (x = "a") => {
              if (x.length >= 0) {
                const s: string = x;
                void s;
              }
            };

            inferredNumber();
            inferredNumber(2);
            inferredString();
            contextualNumber();
            contextualString();
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);

        Assert.Equal(2, diagnostics.Length);
        Assert.Equal((2, 9, 2322), (diagnostics[0].Line, diagnostics[0].Column, diagnostics[0].Code));
        Assert.Contains("Type 'number' is not assignable to type 'string'", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Equal((10, 9, 2322), (diagnostics[1].Line, diagnostics[1].Column, diagnostics[1].Code));
        Assert.Contains("Type 'string' is not assignable to type 'number'", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnnotatedUnionInitializerAndAssignmentKeepDeclaredOptionalProperties()
    {
        const string source = """
            interface IScan {
              startHeader: string;
              commonAncestors: Date[];
              splitter?: Date;
              endFooter?: Date;
            }

            function fromInitializer() {
              let current: IScan | null = { startHeader: "x", commonAncestors: [] };
              if (current) {
                if (!current.splitter) {
                  current.splitter = new Date();
                }
                current.endFooter = new Date();
              }
            }

            function fromAssignment() {
              let current: IScan | null = null;
              for (let i = 0; i < 2; i++) {
                if (i === 0) {
                  current = { startHeader: "x", commonAncestors: [] };
                } else if (current && !current.splitter) {
                  current.splitter = new Date();
                } else if (current) {
                  current.endFooter = new Date();
                  current = null;
                }
              }
            }

            void fromInitializer;
            void fromAssignment;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void KeepsUnannotatedLetNarrowingAndRejectsIncompatibleInitializers()
    {
        const string source = """
            interface IScan {
              startHeader: string;
              commonAncestors: Date[];
              splitter?: Date;
            }

            function unannotatedLetNarrowing() {
              let current = {
                startHeader: "x",
                commonAncestors: [] as Date[],
                splitter: undefined as Date | undefined,
              };
              if (!current.splitter) {
                current.splitter = new Date();
              }
              const splitter: Date = current.splitter;
              let state = Math.random() ? "a" : 1;
              if (typeof state === "string") {
                const text: string = state;
                void text;
              }
              void splitter;
            }

            function incompatibleInitializer() {
              let current: IScan | null = { startHeader: 42, commonAncestors: [] };
              void current;
            }

            function incompatibleAssignment() {
              let current: IScan | null = null;
              current = { startHeader: 42, commonAncestors: [] };
              void current;
            }

            void unannotatedLetNarrowing;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.All(diagnostics, diagnostic => Assert.Contains("Type 'number' is not assignable to type 'string'", diagnostic.Message, StringComparison.Ordinal));
    }
}
