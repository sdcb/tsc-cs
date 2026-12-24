using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutDiagnosticWideningWaveTests
{
    [Fact]
    public void WidensFreshObjectLiteralInNeverArgumentDiagnosticLikeOracle()
    {
        const string source = """
            declare function fn(x: never): void;
            fn([1, 2, 3]);
            fn({ a: 1, b: 2 });
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [
                (2, 4, 2345, "Argument of type 'number[]' is not assignable to parameter of type 'never'."),
                (3, 4, 2345, "Argument of type '{ a: number; b: number; }' is not assignable to parameter of type 'never'."),
            ],
            diagnostics);
    }

    [Fact]
    public void WidensFreshObjectLiteralInNeverAssignmentsAndKeepsContextualLiterals()
    {
        const string source = """
            const target: "expected" = "actual";
            declare function over(x: "expected"): void;
            declare function over(x: number): void;
            over("actual");
            declare function litObj(x: { a: "good"; b: number }): void;
            litObj({ a: "good" });
            const neverObj: never = { a: 1, b: 2 };
            let neverAssigned: never;
            neverAssigned = { a: 1, b: 2 };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2769, 2345, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Type '\"actual\"' is not assignable to type '\"expected\"'.", diagnostics[0].Message);
        Assert.Contains("Argument of type 'string' is not assignable to parameter of type 'number'.", diagnostics[1].Message);
        Assert.Equal(
            "Argument of type '{ a: \"good\"; }' is not assignable to parameter of type '{ a: \"good\"; b: number; }'.",
            diagnostics[2].Message);
        Assert.Equal("Type '{ a: number; b: number; }' is not assignable to type 'never'.", diagnostics[3].Message);
        Assert.Equal("Type '{ a: number; b: number; }' is not assignable to type 'never'.", diagnostics[4].Message);
    }

    [Fact]
    public void TypesConstantTemplateLiteralsForSwitchComparability()
    {
        const string source = """
            switch (`abc${0}abc`) {
              case `abc`:
              case `123`:
              case `abc${0}abc`:
                break;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [
                (2, 8, 2678, "Type '\"abc\"' is not comparable to type '\"abc0abc\"'."),
                (3, 8, 2678, "Type '\"123\"' is not comparable to type '\"abc0abc\"'."),
            ],
            diagnostics);
    }

    [Fact]
    public void EvaluatesConstantTemplatesAndLeavesDynamicOrNonLiteralTemplatesAsString()
    {
        const string source = """
            const plain = `abc`;
            const okPlain: "abc" = plain;
            const badPlain: "def" = plain;
            const computed = `a${1 + 2}`;
            const okComputed: "a3" = computed;
            const ref = 4;
            const viaRef = `b${ref}`;
            const okViaRef: "b4" = viaRef;
            let dynamicPart = 1;
            const dynamicTemplate = `a${dynamicPart}`;
            const badDynamic: "a1" = dynamicTemplate;
            declare const declaredOne: 1;
            const declaredTemplate = `a${declaredOne}`;
            const badDeclared: "a1" = declaredTemplate;
            const boolTemplate = `a${true}`;
            const badBool: "atrue" = boolTemplate;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Type '\"abc\"' is not assignable to type '\"def\"'.", diagnostics[0].Message);
        Assert.Equal("Type 'string' is not assignable to type '\"a1\"'.", diagnostics[1].Message);
        Assert.Equal("Type 'string' is not assignable to type '\"a1\"'.", diagnostics[2].Message);
        Assert.Equal("Type 'string' is not assignable to type '\"atrue\"'.", diagnostics[3].Message);
    }

    [Fact]
    public void ContextuallyTypedTemplateArrayWidensFreshElement()
    {
        Assert.Empty(CompileCheck("""
            class Doc {
              content: string[] = [];
              compile() {
                const content = this?.content ?? [``];
                return content.map((value) => value.length);
              }
            }
            declare function literalTarget(values: "a"[]): void;
            literalTarget([`a`]);
            """));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-diagnostic-widening", Guid.NewGuid().ToString("N"));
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
