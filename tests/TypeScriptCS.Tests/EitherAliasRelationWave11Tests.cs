using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class EitherAliasRelationWave11Tests
{
    [Fact]
    public void DoesNotBindNestedCallableParameterToUnresolvedOuterTypeParameter()
    {
        const string source = """
            interface Left<E> { readonly _tag: "Left"; readonly left: E }
            interface Right<A> { readonly _tag: "Right"; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>;
            interface IO<A> { (): A }
            interface IOEither<E, A> extends IO<Either<E, A>> {}
            declare const of: <A>(a: A) => IO<A>;
            declare const ioFlatMap: {
              <A, B>(f: (a: A) => IO<B>): (ma: IO<A>) => IO<B>;
              <A, B>(ma: IO<A>, f: (a: A) => IO<B>): IO<B>;
            };
            declare const ioEitherFlatMap: {
              <A, E2, B>(f: (a: A) => IOEither<E2, B>): <E1>(ma: IOEither<E1, A>) => IOEither<E1 | E2, B>;
              <E1, A, E2, B>(ma: IOEither<E1, A>, f: (a: A) => IOEither<E2, B>): IOEither<E1 | E2, B>;
            };
            export const bracketW: <E1, A, E2, B, E3>(
              acquire: IOEither<E1, A>,
              use: (a: A) => IOEither<E2, B>,
              release: (a: A, e: Either<E2, B>) => IOEither<E3, void>
            ) => IOEither<E1 | E2 | E3, B> = (acquire, use, release) =>
              ioEitherFlatMap(acquire, (a) => ioFlatMap(use(a), (e) => ioEitherFlatMap(release(a, e), () => of(e))));
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-either-alias-wave11", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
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
            Directory.Delete(directory, recursive: true);
        }
    }
}
