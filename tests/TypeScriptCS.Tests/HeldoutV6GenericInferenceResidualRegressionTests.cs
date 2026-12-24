using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6GenericInferenceResidualRegressionTests
{
    [Fact]
    public void TupleConstraintContextuallyTypesArrayCallbackParameter()
    {
        const string source = """
            function f<T extends [(p1: number) => number]>(p: T): T {
                return p;
            }
            var v = f([x => x]);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void GenericMappedAndConditionalInferenceProducesNoResidualDiagnostics()
    {
        const string source = """
            type Boxified<T> = { [P in keyof T]: { value: T[P]} };

            declare function unboxify<T>(obj: Boxified<T>): T;

            function foo<U, V>(obj: { u: { value: U }, v: { value: V } }) {
                return unboxify(obj);
            }

            let qq = foo({ u: { value: 10 }, v: { value: 'hello'} });

            // From #42385
            interface Targets<A> {
                left: A
                right: A
            }
            type Target = keyof Targets<any>
            type Result<F extends Target, A> = Targets<A>[F]

            type LR<F extends Target, L, R> = [F] extends ["left"] ? L : R

            interface Ops<F extends Target> {
                _f: F
                str: Result<F, string>
                num: Result<F, number>
                lr<I, O>(a: Result<F, I>, o: Result<F, O>): Result<F, LR<F, I, O>>
                dict: <P>(p: {[k in keyof P]: Result<F, P[k]>}) => Result<F, P>
            }
            const left: Ops<"left"> = {} as any
            const right: Ops<"right"> = {} as any

            const ok = <F extends Target>(at: Ops<F>) => ({lr: at.lr(at.str, at.num)})
            const orphaned = <F extends Target>(at: Ops<F>) => at.dict(ok(at))

            const leftOk = ok(left)
            const leftOrphaned = orphaned(left)

            const rightOk = ok(right)
            const rightOrphaned = orphaned(right)
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v6-generic-inference-residual",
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
            Directory.Delete(directory, recursive: true);
        }
    }
}

