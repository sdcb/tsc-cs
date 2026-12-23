using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ZodV3ChecksWave5Tests
{
    [Fact]
    public void NarrowsFinalElseOfDiscriminatedUnionElseIfChainToNever()
    {
        var diagnostics = CompileCheck("""
            type Check =
              | { kind: "min"; value: number }
              | { kind: "max"; value: number }
              | { kind: "multipleOf"; value: bigint };
            declare function assertNever(value: never): never;
            function inspect(check: Check) {
              if (check.kind === "min") return check.value;
              else if (check.kind === "max") return check.value;
              else if (check.kind === "multipleOf") return check.value;
              else return assertNever(check);
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesBigintResultForBigintArithmeticComparison()
    {
        var diagnostics = CompileCheck("""
            function isMultiple(value: bigint, divisor: bigint) {
              return value % divisor !== BigInt(0);
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesIssueDataMembersAcrossDistributiveOmitAndSpread()
    {
        var diagnostics = CompileCheck("""
            type OmitKeys<T, K extends string> = Pick<T, Exclude<keyof T, K>>;
            type Issue =
              | { path: (string | number)[]; code: "too_big"; maximum: number; message?: string | undefined }
              | { path: (string | number)[]; code: "too_small"; minimum: number; message?: string | undefined };
            type StripPath<T extends object> = T extends any ? OmitKeys<T, "path"> : never;
            type IssueData = StripPath<Issue> & { path?: (string | number)[] };
            declare const stripped: StripPath<Issue>;
            const strippedCode: "too_big" | "too_small" = stripped.code;
            declare const issueData: IssueData;
            const dataCode: "too_big" | "too_small" = issueData.code;
            const full = { ...issueData, path: [] as (string | number)[] };
            const code: "too_big" | "too_small" = full.code;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AssignsUnionCodeObjectToCorrespondingIssueDataUnion()
    {
        var diagnostics = CompileCheck("""
            type IssueData =
              | { code: "too_big"; maximum: number; type: "array"; inclusive: true; exact: true; message?: string | undefined }
              | { code: "too_small"; minimum: number; type: "array"; inclusive: true; exact: true; message?: string | undefined };
            declare function addIssue(data: IssueData): void;
            function add(tooBig: boolean, bound: number, message: string | undefined) {
              addIssue({
                code: tooBig ? "too_big" : "too_small",
                maximum: bound,
                minimum: bound,
                type: "array",
                inclusive: true,
                exact: true,
                message,
              });
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ContextualizesArrayLiteralAppendedToDiscriminantChecks()
    {
        var diagnostics = CompileCheck("""
            type Check = { kind: "a"; value: number } | { kind: "b" };
            interface Def { checks: Check[]; }
            interface BaseDef extends Def {}
            class Base<D extends Def> { constructor(def: D) {} }
            class Derived extends Base<BaseDef> {
              plain() {
                return new Derived({ checks: [{ kind: "b" }] });
              }
              append(check: Check) {
                return new Derived({ checks: [...[] as Check[], check] });
              }
              clear() {
                return new Derived({ checks: [...([] as Check[]), { kind: "b" }] });
              }
            }
            """);

        Assert.Empty(diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-zodv3-checks-wave5", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        try
        {
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["target"] = "esnext",
                    ["module"] = "esnext",
                    ["strict"] = true,
                    ["exactOptionalPropertyTypes"] = true,
                    ["noEmit"] = true,
                    ["skipLibCheck"] = true,
                },
                ["files"] = new[] { "index.ts" },
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }
}


