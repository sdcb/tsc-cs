using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class MappedAccessorSyntaxWaveTests
{
    private const string NoMappedGetSetSource =
        "type OH_NO = {\n" +
        "    get [K in WAT](): string\n" +
        "};\n";

    [Fact]
    public void ParserPreservesComputedGetterMappedLikeExpression()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(NoMappedGetSetSource, "index.ts"), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var alias = Assert.IsType<TypeAliasDeclarationSyntax>(Assert.Single(file.Statements));
        var objectType = Assert.IsType<ObjectTypeSyntax>(alias.Type);
        var accessor = Assert.IsType<MethodSignatureSyntax>(Assert.Single(objectType.Members));
        Assert.Equal(AccessorKind.Get, accessor.AccessorKind);

        var computed = Assert.IsType<ComputedPropertyNameSyntax>(accessor.Name);
        Assert.Equal("[K in WAT]", NoMappedGetSetSource[computed.Span.Start..computed.Span.End]);
        var binary = Assert.IsType<BinaryExpressionSyntax>(computed.Expression);
        Assert.Equal(SyntaxKind.InKeyword, binary.OperatorToken);
        Assert.Equal("K", Assert.IsType<IdentifierExpressionSyntax>(binary.Left).Value);
        Assert.Equal("WAT", Assert.IsType<IdentifierExpressionSyntax>(binary.Right).Value);
    }

    [Fact]
    public void ReportsOracleDiagnosticsForMappedLikeGetter()
    {
        var diagnostics = CompileCheck(NoMappedGetSetSource);

        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal(2464, diagnostic.Code);
                Assert.Equal(NoMappedGetSetSource.IndexOf("[K in WAT]", StringComparison.Ordinal), diagnostic.Span.Start);
                Assert.Equal("A computed property name must be of type 'string', 'number', 'symbol', or 'any'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2304, diagnostic.Code);
                Assert.Equal(NoMappedGetSetSource.IndexOf("K in WAT", StringComparison.Ordinal), diagnostic.Span.Start);
                Assert.Equal("Cannot find name 'K'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2304, diagnostic.Code);
                Assert.Equal(NoMappedGetSetSource.IndexOf("WAT", StringComparison.Ordinal), diagnostic.Span.Start);
                Assert.Equal("Cannot find name 'WAT'.", diagnostic.Message);
            });
    }

    [Fact]
    public void ValidatesComputedAccessorPropertyAndMethodNames()
    {
        const string source = """
            declare const flag: boolean;
            type InvalidForms = {
                [flag]: string;
                [flag](): string;
                get [flag](): string;
                set [flag](value: string);
            };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(4, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2464, diagnostic.Code));
    }

    [Fact]
    public void LeavesValidMappedTypesAndComputedAccessorsUnchanged()
    {
        const string source = """
            const literalKey = "value";
            declare const textKey: string;
            declare const numberKey: number;
            declare const symbolKey: unique symbol;
            declare const anyKey: any;
            declare const unionKey: string | number;
            declare const neverKey: never;
            enum KeyEnum { A = "a" }
            type Mapped<T> = { readonly [K in keyof T]?: T[K] };
            type Remapped<T> = { [K in keyof T as `get${string & K}`]-?: T[K] };
            type Accessors = {
                get [literalKey](): string;
                get [textKey](): string;
                get [numberKey](): number;
                get [symbolKey](): symbol;
                get [anyKey](): string;
                get [unionKey](): string;
                get [neverKey](): string;
                get [KeyEnum.A](): string;
                get [Symbol.iterator](): string;
                set [literalKey](value: string);
                get plain(): string;
                set plain(value: string);
            };
            type MappedValue = Mapped<{ a: number }>;
            type RemappedValue = Remapped<{ a: number }>;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void AllowsTypeOnlyNamespaceInTypeMemberComputedPropertyName()
    {
        const string source = """
            import type * as symbols from "./symbols";
            interface Matcher {
                [symbols.isVariadic]?: boolean;
            }
            """;

        Assert.Empty(CompileCheck(source, new Dictionary<string, string>
        {
            ["symbols.ts"] = "export const isVariadic: unique symbol = Symbol();",
        }));
    }

    [Fact]
    public void ReportsInvalidComputedPropertyNameKeyTypes()
    {
        const string source = """
            declare const flag: boolean;
            declare const objectKey: { value: string };
            declare const unknownKey: unknown;
            declare const nullableKey: string | undefined;
            declare const bigintKey: bigint;
            type Invalid = {
                get [flag](): string;
                set [objectKey](value: string);
                get [unknownKey](): string;
                get [nullableKey](): string;
                set [bigintKey](value: string);
            };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(5, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2464, diagnostic.Code));
    }

    [Fact]
    public void ReportsNameResolutionErrorsWithoutSpuriousTs2464()
    {
        const string source = """
            type Missing = {
                get [missingKey](): string;
                get [Left in Right](): string;
                set [missingLeft + missingRight](value: string);
            };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2304, 2464, 2304, 2304, 2304, 2304], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            [
                "Cannot find name 'missingKey'.",
                "A computed property name must be of type 'string', 'number', 'symbol', or 'any'.",
                "Cannot find name 'Left'.",
                "Cannot find name 'Right'.",
                "Cannot find name 'missingLeft'.",
                "Cannot find name 'missingRight'.",
            ],
            diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [Fact]
    public void StandaloneResolverEvaluatesComputedAccessorNameWithoutCheckerCallback()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(NoMappedGetSetSource, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var alias = Assert.IsType<TypeAliasDeclarationSyntax>(Assert.Single(file.Statements));
        var resolver = new TypeResolver(
            file.Source,
            diagnostics,
            new Dictionary<string, TypeSymbol>(StringComparer.Ordinal),
            new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));

        _ = resolver.ResolveType(alias.Type);

        var ordered = diagnostics.Diagnostics
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
        Assert.Equal([2464, 2304, 2304], ordered.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(
        string source,
        IReadOnlyDictionary<string, string>? additionalFiles = null)
    {
        var files = new List<string> { "index.ts" };
        if (additionalFiles is not null)
        {
            files.AddRange(additionalFiles.Keys);
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["noEmit"] = true,
                ["strict"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = files.ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-mapped-accessor-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            if (additionalFiles is not null)
            {
                foreach (var pair in additionalFiles)
                {
                    File.WriteAllText(Path.Combine(directory, pair.Key), pair.Value);
                }
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
