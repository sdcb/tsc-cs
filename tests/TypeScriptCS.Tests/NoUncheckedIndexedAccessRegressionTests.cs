using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NoUncheckedIndexedAccessRegressionTests
{
    [Fact]
    public void MappedTypeIndexSignatureAddsUndefinedOnlyForFallbackKeys()
    {
        const string source = """
            type Alignment = (string & {}) | "left" | "center" | "right";
            type Alignments = Record<Alignment, string>;
            const a: Alignments = { left: "align-left", center: "align-center", right: "align-right", other: "align-other" };
            a.left.length;
            a.other.length;
            a["left"].length;
            a["other"].length;
            """;

        var diagnostics = CompileCheck(source, noUncheckedIndexedAccess: true);

        Assert.Equal(
            [
                (5, 1, 18048, "'a.other' is possibly 'undefined'."),
                (7, 1, 2532, "Object is possibly 'undefined'."),
            ],
            diagnostics);
    }

    [Fact]
    public void IndexSignaturePropertyAndElementAccessFollowPinnedSemantics()
    {
        const string source = """
            declare const map: { [k: string]: number };
            map.x.toFixed();
            map["x"].toFixed();
            const n: number = map.x;
            map.x = 1;
            map.x = undefined;
            map.x!.toFixed();
            declare const arr: string[];
            arr[0].toUpperCase();
            const first: string = arr[0];
            arr[0] = "x";
            declare const tup: [number, string];
            tup[0].toFixed();
            tup[1].length;
            declare const rest: [number, ...string[]];
            rest[0].toFixed();
            rest[1].length;
            """;

        var diagnostics = CompileCheck(source, noUncheckedIndexedAccess: true);

        Assert.Equal(
            [
                (2, 1, 18048, "'map.x' is possibly 'undefined'."),
                (3, 1, 2532, "Object is possibly 'undefined'."),
                (4, 7, 2322, "Type 'number | undefined' is not assignable to type 'number'.\n  Type 'undefined' is not assignable to type 'number'."),
                (6, 1, 2322, "Type 'undefined' is not assignable to type 'number'."),
                (9, 1, 2532, "Object is possibly 'undefined'."),
                (10, 7, 2322, "Type 'string | undefined' is not assignable to type 'string'.\n  Type 'undefined' is not assignable to type 'string'."),
                (17, 1, 2532, "Object is possibly 'undefined'."),
            ],
            diagnostics);
    }

    [Fact]
    public void OmittedOptionKeepsExistingStrictNullChecksBehavior()
    {
        const string source = """
            declare const map: { [k: string]: number };
            const n: number = map.x;
            map.x.toFixed();
            map["x"].toFixed();
            """;

        Assert.Empty(CompileCheck(source, noUncheckedIndexedAccess: null));
    }

    [Fact]
    public void ExplicitFalseOverridesInheritedNoUncheckedIndexedAccess()
    {
        const string source = """
            declare const map: { [k: string]: number };
            const n: number = map.x;
            map.x.toFixed();
            """;

        var directory = CreateTempProjectDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "base.json"), """
                {"compilerOptions":{"target":"es2015","strict":true,"noEmit":true,"skipDefaultLibCheck":true,"noUncheckedIndexedAccess":true}}
                """);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"extends":"./base.json","compilerOptions":{"noUncheckedIndexedAccess":false},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);

            var project = ProjectLoader.Load(directory);
            Assert.False(project.Options.NoUncheckedIndexedAccess ?? true);
            Assert.False(project.Options.EffectiveNoUncheckedIndexedAccess);
            var result = Compiler.CompileProject(project, emit: false);
            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool? noUncheckedIndexedAccess)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (noUncheckedIndexedAccess.HasValue)
        {
            compilerOptions["noUncheckedIndexedAccess"] = noUncheckedIndexedAccess.Value;
        }

        var directory = CreateTempProjectDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["compilerOptions"] = compilerOptions,
                    ["files"] = new[] { "index.ts" },
                }));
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

    private static string CreateTempProjectDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-no-unchecked-indexed-access-regression",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

