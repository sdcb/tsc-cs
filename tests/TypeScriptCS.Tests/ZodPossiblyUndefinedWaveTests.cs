using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ZodPossiblyUndefinedWaveTests
{
    [Fact]
    public void OptionalChainsShortCircuitWhileUncheckedAccessStillReportsNullishDiagnostics()
    {
        const string source = """
            declare const maybe: { value: number; nested: { text: string } } | undefined;
            declare const nullable: { value: number } | null;
            maybe?.value;
            maybe?.nested.text;
            nullable?.value;
            maybe.value;
            nullable.value;
            (maybe?.nested).text;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([18048, 18047, 2532], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("'maybe' is possibly 'undefined'.", diagnostics[0].Message);
        Assert.Contains("'nullable' is possibly 'null'.", diagnostics[1].Message);
        Assert.Equal("Object is possibly 'undefined'.", diagnostics[2].Message);
    }

    [Fact]
    public void OptionalChainConditionsNarrowTheReceiverAndRejectUnsafeElseAccess()
    {
        const string source = """
            declare const box: { payload?: { length: number; text?: string } } | undefined;
            if (box?.payload) {
              box.payload.length;
              box.payload.text?.length;
            }

            function unwrap(box: { payload?: { length: number; text?: string } } | undefined): number {
              if (!box?.payload) return 0;
              box.payload.text?.length;
              return box.payload.length;
            }

            function unsafeElse(box: { payload?: { length: number } } | undefined): void {
              if (box?.payload) {
              } else {
                box.payload.length;
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([18048, 18048], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("'box' is possibly 'undefined'.", diagnostics[0].Message);
        Assert.Contains("'box.payload' is possibly 'undefined'.", diagnostics[1].Message);
    }

    [Fact]
    public void OptionalChainComparisonsNarrowReceiversWithoutDroppingFalsyPrimitives()
    {
        const string source = """
            declare const box: { payload?: number; other: string } | undefined;
            if (box?.payload !== undefined) {
              box.other;
              box.payload.toFixed();
            }

            declare const count: number | undefined;
            if (count?.toFixed) {
              const narrowed: number = count;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsMissingPropertyErrorsForOptionalAccesses()
    {
        const string source = """
            declare const value: { present: number } | undefined;
            value?.missing;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("Property 'missing' does not exist", diagnostic.Message);
    }

    [Fact]
    public void OptionalChainsTreatVoidAsShortCircuitingWhileUncheckedAccessStillReportsMissingProperty()
    {
        const string source = """
            type Props = { reference?: string };
            declare const maybe: Props | void;
            maybe?.reference;
            maybe?.['reference'];
            maybe.reference;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("Property 'reference' does not exist on type 'void | Props'", diagnostic.Message);
        Assert.Contains("Property 'reference' does not exist on type 'void'", diagnostic.Message);
    }

    [Fact]
    public void NarrowsThisCacheAfterGuardAndAssignmentAcrossBranches()
    {
        const string source = """
            class GenericCache<T extends [string, ...string[]]> {
              _cache!: Set<T[number]> | undefined;
              _def!: { values: T };

              parse(input: { data: string }): boolean {
                if (!this._cache) {
                  this._cache = new Set<T[number]>(this._def.values);
                }
                return this._cache.has(input.data);
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void MergesDistinctNonNullishPropertyTypesAfterGuardAssignment()
    {
        const string source = """
            interface Shape {
              value: number;
            }

            class Sub implements Shape {
              value = 1;
            }

            class Holder {
              shape!: Shape | undefined;

              read(): number {
                if (!this.shape) {
                  this.shape = new Sub();
                }
                return this.shape.value;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NarrowsNestedPathsThroughIntersectionUnionsInsideLoops()
    {
        const string source = """
            type First = { code: "first"; path: (string | number)[] };
            type Second = { code: "second"; path: (string | number)[] };
            type Issue = (First | Second) & { message: string };

            function walk(issue: Issue): void {
              if (issue.code === "first") return;
              if (issue.path.length === 0) return;
              let index = 0;
              while (index < issue.path.length) {
                const part = issue.path[index];
                index++;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-zod-possibly-undefined-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"skipDefaultLibCheck":true,"skipLibCheck":true,"strict":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false).Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
