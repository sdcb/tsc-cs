using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8ClassHeritageTypeArgumentTests
{
    [Fact]
    public void ReportsHeldoutV8MissingBaseTypeArguments()
    {
        const string source = """
            // @target: es2015
            // @strict: false

            class A<T1, T2> {
                constructor(private map: (value: T1) => T2) {

                }
            }

            class B extends A {
                constructor() { super(value => String(value)); }
            }
            """;

        var diagnostics = CompilePositions(source, strict: true);

        Assert.Equal(
            [
                (10, 17, 1, 2314, "Generic type 'A<T1, T2>' requires 2 type argument(s)."),
                (11, 27, 5, 7006, "Parameter 'value' implicitly has an 'any' type."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsTooManyTypeArgumentsWithTheFullHeritageSpan()
    {
        const string source = """
            class Base<T1, T2> {}
            class TooMany extends Base<string, number, boolean> {}
            class Defaulted<T1, T2 = string> {}
            class DefaultedTooMany extends Defaulted<string, string, string> {}
            """;

        var diagnostics = CompilePositions(source);

        Assert.Equal(
            [
                (2, 23, 29, 2314, "Generic type 'Base<T1, T2>' requires 2 type argument(s)."),
                (4, 32, 33, 2707, "Generic type 'Defaulted<T1, T2>' requires between 1 and 2 type arguments."),
            ],
            diagnostics);
    }

    [Fact]
    public void AcceptsValidGenericNamespaceAndDefaultTypeArguments()
    {
        const string source = """
            class Pair<T1, T2> {}
            class GenericControl extends Pair<string, number> {}
            class GenericDerived<T> extends Pair<T, T> {}
            namespace N {
                export class Item<T1, T2> {}
                export class NestedControl extends Item<string, number> {}
            }
            class NamespaceControl extends N.Item<string, number> {}
            class Defaulted<T = string> {}
            class DefaultControl extends Defaulted {}
            class PartialDefault<T, U = string> {}
            class PartialDefaultControl extends PartialDefault<number> {}
            """;

        Assert.Empty(CompilePositions(source));
    }

    [Fact]
    public void ReportsNamespaceAndImplementsBasesOnceAndSkipsCycles()
    {
        const string source = """
            namespace N {
                export class Base<T1, T2> {}
                export class Missing extends Base {}
                export class TooMany extends Base<string, string, string> {}
            }
            class Self<T> extends Self {}
            class MixedBase<T1, T2> {}
            interface Marker {}
            class Mixed extends MixedBase implements Marker {}
            """;

        var diagnostics = CompilePositions(source);

        Assert.Equal(
            [
                (3, 34, 4, 2314, "Generic type 'Base<T1, T2>' requires 2 type argument(s)."),
                (4, 34, 28, 2314, "Generic type 'Base<T1, T2>' requires 2 type argument(s)."),
                (6, 7, 4, 2506, "'Self' is referenced directly or indirectly in its own base expression."),
                (9, 21, 9, 2314, "Generic type 'MixedBase<T1, T2>' requires 2 type argument(s)."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsImportedClassHeritageArityUsingTheTargetName()
    {
        var diagnostics = CompileProject(
            ("mod.ts", """
                export class ImportedBase<T1, T2> {}
                export default class DefaultBase<T1, T2> {}
                """),
            ("index.ts", """
                import DefaultBase, { ImportedBase as AliasBase } from "./mod";
                import * as NamespaceModule from "./mod";
                class AliasMissing extends AliasBase {}
                class DefaultTooMany extends DefaultBase<string, number, boolean> {}
                class NamespaceMissing extends NamespaceModule.ImportedBase {}
                class ValidDefault extends DefaultBase<string, number> {}
                """));

        Assert.Equal(
            [
                (3, 28, 9, 2314, "Generic type 'ImportedBase<T1, T2>' requires 2 type argument(s)."),
                (4, 30, 36, 2314, "Generic type 'DefaultBase<T1, T2>' requires 2 type argument(s)."),
                (5, 32, 28, 2314, "Generic type 'ImportedBase<T1, T2>' requires 2 type argument(s)."),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int SpanLength, int Code, string Message)[] CompilePositions(
        string source,
        bool strict = false)
    {
        var diagnostics = TestCompiler.CompileDiagnostics(
            source,
            target: "es2015",
            strict: strict,
            sortByFile: false);
        return diagnostics
            .Select(diagnostic =>
            {
                var (line, column) = GetLineColumn(source, diagnostic.Span.Start);
                return (line, column, diagnostic.Span.Length, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }

    private static (int Line, int Column) GetLineColumn(string source, int position)
    {
        var line = 1;
        var lineStart = 0;
        for (var index = 0; index < position; index++)
        {
            if (source[index] != '\n')
            {
                continue;
            }

            line++;
            lineStart = index + 1;
        }

        return (line, position - lineStart + 1);
    }

    private static (int Line, int Column, int SpanLength, int Code, string Message)[] CompileProject(
        (string Path, string Content) first,
        (string Path, string Content) second)
    {
        var files = new[] { first, second };
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["module"] = "esnext",
                ["strict"] = false,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });

        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heritage-arity",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, relativePath), content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate =>
                        candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (
                        position.Line + 1,
                        position.Character + 1,
                        diagnostic.Span.Length,
                        diagnostic.Code,
                        diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

