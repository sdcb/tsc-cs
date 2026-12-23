using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TsPatternGenericWaveTests
{
    [Fact]
    public void ClassTypeParameterIdentityIsStableAcrossDeclarationAndBody()
    {
        var diagnostics = CompileCheck("""
            type MatchState<output> =
              | { matched: true; value: output }
              | { matched: false; value: undefined };

            const unmatched: MatchState<never> = {
              matched: false,
              value: undefined,
            };

            class MatchExpression<input, output> {
              constructor(private input: input, private state: MatchState<output>) {}

              with(): MatchExpression<input, output> {
                if (this.state.matched) return this;
                return new MatchExpression<input, output>(this.input, unmatched);
              }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RecursiveGenericIntersectionAliasesTerminateAndRemainAssignable()
    {
        var diagnostics = CompileCheck("""
            type Matcher<input, narrowed, matcherType extends string = 'default'> = {
              match: <I>(value: I | input) => { matched: boolean };
              matcherType?: matcherType;
            };

            type OptionalP<input, pattern> = Matcher<input, pattern, 'default'>;

            type Chainable<pattern, omitted extends string = never> = pattern &
              Omit<
                {
                  optional<input>(): Chainable<
                    OptionalP<input, pattern>,
                    omitted | 'optional'
                  >;
                  and<input, const p2>(
                    pattern: p2
                  ): Chainable<Matcher<input, [pattern, p2]>, omitted>;
                },
                omitted
              >;

            declare const matcher: Chainable<Matcher<any, boolean>, never>;
            const same: Chainable<Matcher<any, boolean>, never> = matcher;
            const withoutOptional: Chainable<Matcher<any, boolean>, 'optional'> = matcher;

            type Alias<T> = T & { value: T };
            declare const alias: Alias<string>;
            const aliasAgain: Alias<string> = alias;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void GenericRestParameterInfersCompleteTupleOfArguments()
    {
        var diagnostics = CompileCheck("""
            type Pattern<a = unknown> = unknown extends a
              ? string | number | { readonly [key: PropertyKey]: unknown }
              : a;

            declare function intersection<
              input,
              const patterns extends readonly [Pattern<input>, ...Pattern<input>[]]
            >(...patterns: patterns): patterns;

            declare const first: { kind: 'a' };
            declare const second: { kind: 'b' };
            const both = intersection(first, second);
            const exact: readonly [{ kind: 'a' }, { kind: 'b' }] = both;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void GenericCallbackConstraintContextuallyTypesArrowParameters()
    {
        var diagnostics = CompileCheck("""
            type Matcher<input, narrowed> = {
              accept(value: input): narrowed;
            };

            declare function when<input, predicate extends (value: input) => unknown>(
              predicate: predicate
            ): Matcher<input, unknown>;

            declare function consume(value: Matcher<string, unknown>): void;
            consume(when((value) => value.length > 0));
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void OptionalLiteralContextPreservesLiteralThroughUndefinedUnion()
    {
        var diagnostics = CompileCheck("""
            type Protocol = { kind?: 'and' };
            declare function accept(value: Protocol): void;
            accept({ kind: 'and' });
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RecursiveGenericIntersectionStillRejectsIncompatibleArguments()
    {
        var diagnostics = CompileCheck("""
            type Chain<pattern, omitted extends string = never> = pattern & {
              and<input, p2>(): Chain<[pattern, p2], omitted>;
            };

            declare const bad: Chain<{ value: number }, never>;
            const target: Chain<{ value: string }, 'omitted'> = bad;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        using var project = TemporaryProject.Create(config, ("index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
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

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-ts-pattern-generic-wave", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
