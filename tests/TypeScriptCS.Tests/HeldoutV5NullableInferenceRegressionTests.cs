using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5NullableInferenceRegressionTests
{
    [Fact]
    public void InfersNullableObjectTypesWithCommonBaseInGenericCalls()
    {
        const string source = """
            function equal<T>(a: T, b: T) { }

            let v = null!;

            type B = { foo: string }
            type D = { foo: string; bar: number }

            equal(v as B, v as undefined | D)
            equal(v as undefined | D, v as B)

            equal<undefined | B>(v as B, v as undefined | D)
            equal<undefined | B>(v as undefined | D, v as B)

            equal(v as B, v as undefined)
            equal(v as undefined, v as B)

            equal(v as B, v as D)
            equal(v as D, v as B)

            equal(v as B, v as B | undefined)
            equal(v as B | undefined, v as B)

            equal(v as 'a' | undefined, v as 'b');
            equal(v as 'a', v as 'b' | undefined);

            equal(v as 'a' | undefined, v as 'b' | null);
            equal(v as 'a' | null, v as 'b' | undefined);

            equal(v as string, v as string & { tag: 'foo' } | undefined);
            equal(v as string & { tag: 'foo' } | undefined, v as string);
            """;

        Assert.Empty(CompileCheck(source, "inferenceOfNullableObjectTypesWithCommonBase.ts"));
    }

    [Fact]
    public void SimpleCallInferenceCombinesCandidatesWithNullableCommonSupertype()
    {
        const string source = """
            function id<T>(a: T, b: T): T { return a; }
            declare let v: any;
            type B = { foo: string };
            type D = { foo: string; bar: number };
            class Holder {
                static forward = () => id(v as B, v as undefined | D);
                static reverse = () => id(v as undefined | D, v as B);
                static plain = () => id(v as D, v as B);
                static primitive = () => id(v as string, v as string & { tag: "foo" } | undefined);
            }
            let a: never = Holder.forward();
            let b: never = Holder.reverse();
            let c: never = Holder.plain();
            let d: never = Holder.primitive();
            """;

        Assert.Equal(
            [
                (11, 5, 2322, "Type 'B | undefined' is not assignable to type 'never'.\n  Type 'undefined' is not assignable to type 'never'."),
                (12, 5, 2322, "Type 'B | undefined' is not assignable to type 'never'.\n  Type 'undefined' is not assignable to type 'never'."),
                (13, 5, 2322, "Type 'B' is not assignable to type 'never'."),
                (14, 5, 2322, "Type 'string | undefined' is not assignable to type 'never'.\n  Type 'undefined' is not assignable to type 'never'."),
            ],
            CompileCheck(source, "nullableInferenceCommonBase.ts"));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string fileName)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { fileName },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-nullable-inference", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, fileName), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var file = result.Files.First(candidate => candidate.Source.FilePath.EndsWith(fileName, StringComparison.Ordinal));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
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

