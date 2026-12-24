using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ClassValidatorLegacyDecoratorWaveTests
{
    [Fact]
    public void AcceptsPropertyDecoratorWithStringPropertyNameUnderNonStrictFunctionTypes()
    {
        const string source = """
            function Allow(): PropertyDecorator {
                return function (object: object, propertyName: string): void {};
            }

            class Post {
                @Allow()
                title: string;
            }

            export {};
            """;

        Assert.Empty(CompileCheck(source, strict: false, experimentalDecorators: true));
    }

    [Fact]
    public void AcceptsBivariantFunctionParametersUnderNonStrictFunctionTypesButRejectsUnrelatedOnes()
    {
        const string source = """
            type Handler = (value: string | symbol) => void;
            declare const valid: (value: string) => void;
            const ok: Handler = valid;
            declare const invalid: (value: number) => void;
            const bad: Handler = invalid;
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: false));
        Assert.Equal((5, 2322), (diagnostic.Line, diagnostic.Code));
        Assert.StartsWith(
            "Type '(value: number) => void' is not assignable to type 'Handler'.\n" +
            "  Types of parameters 'value' and 'value' are incompatible.\n" +
            "    Type 'string | symbol' is not assignable to type 'number'.",
            diagnostic.Message);
    }

    [Fact]
    public void RejectsContravariantStringParameterUnderStrictFunctionTypes()
    {
        const string source = """
            type Handler = (value: string | symbol) => void;
            const handler: Handler = (value: string) => {};
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal(
            "Type '(value: string) => void' is not assignable to type 'Handler'.\n" +
            "  Types of parameters 'value' and 'value' are incompatible.\n" +
            "    Type 'string | symbol' is not assignable to type 'string'.\n" +
            "      Type 'symbol' is not assignable to type 'string'.",
            diagnostic.Message);
    }

    [Fact]
    public void KeepsMethodParametersBivariantWhileFunctionPropertiesStayStrict()
    {
        const string source = """
            interface Wide { m(value: string | symbol): void; f: (value: string | symbol) => void; }
            interface Narrow { m(value: string): void; f: (value: string) => void; }
            declare let wide: Wide;
            declare let narrow: Narrow;
            let narrowFromWide: Narrow = wide;
            let wideFromNarrow: Wide = narrow;
            """;

        Assert.Empty(CompileCheck(source, strict: false));

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal((6, 5, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type 'Narrow' is not assignable to type 'Wide'.\n" +
            "  Types of property 'f' are incompatible.\n" +
            "    Type '(value: string) => void' is not assignable to type '(value: string | symbol) => void'.\n" +
            "      Types of parameters 'value' and 'value' are incompatible.\n" +
            "        Type 'string | symbol' is not assignable to type 'string'.\n" +
            "          Type 'symbol' is not assignable to type 'string'.",
            diagnostic.Message);
    }

    [Fact]
    public void AcceptsCallbackBivarianceRestContextAndTypeAssertionsUnderNonStrictFunctionTypes()
    {
        const string source = """
            declare const results: (boolean | Promise<boolean>)[];
            const all = results.every((isValid: boolean) => isValid);
            const replaced = 'abc'.replace(/a/g, (x, y) => (y as string).toLowerCase());
            declare function consume(cb: (a: string, ...rest: [number, boolean]) => void): void;
            consume((a, b, c) => { const n: number = b; const flag: boolean = c; });
            """;

        Assert.Empty(CompileCheck(source, strict: false));

        const string restContext = """
            const replaced = 'abc'.replace(/a/g, (x, y) => (y as string).toLowerCase());
            declare function consume(cb: (a: string, ...rest: [number, boolean]) => void): void;
            consume((a, b, c) => { const n: number = b; const flag: boolean = c; });
            """;

        Assert.Empty(CompileCheck(restContext, strict: true));
    }

    [Fact]
    public void ReportsOutOfDomainNumericEnumLiteralInNonStrictAssignment()
    {
        const string source = """
            export enum PostType { Public, Private }
            export class Post { type!: PostType; }
            let post = new Post();
            post.type = 0;
            post.type = 99;
            declare let count: number;
            post.type = count;
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: false));
        Assert.Equal((5, 1, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type '99' is not assignable to type 'PostType'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool strict,
        bool experimentalDecorators = false)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2018",
                ["module"] = "commonjs",
                ["strict"] = strict,
                ["experimentalDecorators"] = experimentalDecorators,
                ["skipLibCheck"] = true,
                ["noEmit"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-class-validator-legacy-decorator", Guid.NewGuid().ToString("N"));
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

