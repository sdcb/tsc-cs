using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ValtioFlowRegressionTests
{
    [Fact]
    public void ContextualTupleUnionSpreadNarrowsAssignedBinding()
    {
        const string source = """
            type Path = (string | symbol)[]
            type Op =
              | [op: 'set', path: Path, value: unknown, prevValue: unknown]
              | [op: 'delete', path: Path, prevValue: unknown]

            declare let op: Op | undefined
            declare const prop: string | symbol
            declare function notifyUpdate(op: Op | undefined): void

            function repro(): void {
              let newOp: Op | undefined
              if (op) {
                newOp = [...op]
                newOp[1] = [prop, ...(newOp[1] as Path)]
              }
              notifyUpdate(newOp)
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualTupleUnionArrayLiteralsPreserveUnionMatchingAndRejectBadElements()
    {
        const string validSource = """
            type Pair =
              | [kind: 'a', count: number]
              | [kind: 'b', label: string]

            function pick(flag: boolean): Pair {
              let pair: Pair
              pair = ['a', 1]
              pair = ['b', 'ok']
              return flag ? pair : ['a', 2]
            }
            """;

        Assert.Empty(CompileCheck(validSource));

        const string invalidSource = """
            type Pair =
              | [kind: 'a', count: number]
              | [kind: 'b', label: string]

            let pair: Pair
            pair = ['a', 'wrong']
            """;

        var diagnostic = Assert.Single(CompileCheck(invalidSource));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type '[\"a\", string]' is not assignable to type 'Pair'.", diagnostic.Message);
    }

    [Fact]
    public void IncompatibleContextualTupleUnionSpreadStillReportsAssignmentError()
    {
        const string source = """
            type Path = (string | symbol)[]
            type Op =
              | [op: 'set', path: Path, value: unknown, prevValue: unknown]
              | [op: 'delete', path: Path, prevValue: unknown]
            type ShortOp =
              | [op: 'set', path: Path]
              | [op: 'delete', path: Path]

            declare let shortOp: ShortOp | undefined

            function repro(): void {
              let newOp: Op | undefined
              if (shortOp) {
                newOp = [...shortOp]
              }
              newOp?.[1]
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void FailedTupleUnionSpreadDoesNotNarrowAwayUndefined()
    {
        const string source = """
            type Path = (string | symbol)[]
            type Op =
              | [op: 'set', path: Path, value: unknown, prevValue: unknown]
              | [op: 'delete', path: Path, prevValue: unknown]
            type ShortOp =
              | [op: 'set', path: Path]
              | [op: 'delete', path: Path]

            declare let shortOp: ShortOp | undefined
            declare const prop: string | symbol

            function repro(): void {
              let newOp: Op | undefined
              if (shortOp) {
                newOp = [...shortOp]
              }
              newOp[1] = [prop, ...(newOp[1] as Path)]
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 2322);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 18048);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["noEmit"] = true,
                ["noUncheckedIndexedAccess"] = true,
                ["exactOptionalPropertyTypes"] = true,
                ["skipLibCheck"] = true,
                ["skipDefaultLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-valtio-flow-regression",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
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

