using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class InterfacePrimitiveHeritageRegressionTests
{
    private const string PrimitiveMessage =
        "An interface cannot extend a primitive type like '{0}'. It can only extend other named object types.";
    private const string InvalidHeritageMessage =
        "An interface can only extend an object type or intersection of object types with statically known members.";
    private const string EntityNameHeritageMessage =
        "An interface can only extend an identifier/qualified-name with optional type arguments.";

    [Theory]
    [InlineData("any")]
    [InlineData("string")]
    [InlineData("number")]
    [InlineData("boolean")]
    [InlineData("never")]
    [InlineData("unknown")]
    public void InterfaceExtendingPrimitiveKeywordReportsTs2840(string primitive)
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            $"interface Bad extends {primitive} {{}}\n",
            strict: false,
            sortByFile: false);

        Assert.Equal(
            [(1, 23, 2840, string.Format(PrimitiveMessage, primitive))],
            diagnostics);
    }

    [Theory]
    [InlineData("type X = number;", "X")]
    [InlineData("type X = 1;", "X")]
    [InlineData("enum X { A }", "X")]
    public void InterfaceExtendingNonObjectAliasOrEnumReportsTs2312(string declaration, string alias)
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            declaration + "\ninterface Bad extends " + alias + " {}\n",
            strict: false,
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2312, diagnostic.Code);
        Assert.Equal(InvalidHeritageMessage, diagnostic.Message);
        Assert.Equal(2, diagnostic.Line);
    }

    [Fact]
    public void InterfaceExtendingNamedObjectTypesRemainsValid()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            """
            interface Base { a: number }
            interface Extra { b: string }
            interface Good extends Base, Extra {}
            type Both = Base & Extra;
            interface AlsoGood extends Both {}
            """,
            strict: false,
            sortByFile: false));
    }

    [Fact]
    public void TypeAliasResolvingToAnyIsValidInterfaceHeritage()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type X = any;\ninterface Bad extends X {}\n",
            strict: false,
            sortByFile: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type X = any | number;\ninterface Bad extends X {}\n",
            strict: false,
            sortByFile: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type X = any & { tag: 1 };\ninterface Bad extends X {}\n",
            strict: false,
            sortByFile: false));

        Assert.Equal(
            [(1, 23, 2840, string.Format(PrimitiveMessage, "any"))],
            TestCompiler.CompileDiagnosticsWithPositions(
                "interface Bad extends any {}\n",
                strict: false,
                sortByFile: false));
    }

    [Fact]
    public void EntityNameReferencesResolvingToAnyRemainValidHeritage()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "interface Bad extends ReturnType<() => any> {}\n",
            strict: false,
            sortByFile: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type Choose<T> = T extends true ? any : string;\ninterface Bad extends Choose<true> {}\n",
            strict: false,
            sortByFile: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "namespace Defs { export type Any = any; }\ninterface Bad extends Defs.Any {}\n",
            strict: false,
            sortByFile: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "export {};\ntype Pick<T> = T extends true ? any : string;\ninterface Bad extends Pick<true> {}\n",
            strict: false,
            sortByFile: false));

        var imported = CompileProject(
            ("defs.ts", "export type Any = any;\n"),
            ("main.ts", "type Imported = import(\"./defs\").Any;\ninterface Bad extends Imported {}\n"));
        Assert.Empty(imported);
    }

    [Theory]
    [InlineData("interface Bad extends (any) {}\n", 1, 2499)]
    [InlineData("interface Bad extends (string) {}\n", 1, 2499)]
    [InlineData("type X = any;\ninterface Bad extends (X) {}\n", 2, 2499)]
    [InlineData("interface Bad extends (true extends true ? any : string) {}\n", 1, 2499)]
    [InlineData("interface Bad extends any | number {}\n", 1, 2312)]
    [InlineData("interface Bad extends number | any {}\n", 1, 2312)]
    [InlineData("interface Bad extends any & { tag: 1 } {}\n", 1, 2312)]
    [InlineData("interface Bad extends { tag: 1 } & any {}\n", 1, 2312)]
    [InlineData("type Pick<T> = T extends true ? any : string;\ninterface Bad extends Pick<true> {}\n", 2, 2312)]
    public void NonEntityNameOrCollidingAnyHeritageIsNotExempted(string source, int line, int code)
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            strict: false,
            sortByFile: false);

        var message = code == 2499 ? EntityNameHeritageMessage : InvalidHeritageMessage;
        Assert.Equal([(line, 23, code, message)], diagnostics);
    }

    [Fact]
    public void DirectImportTypeHeritageReportsTs2499()
    {
        var diagnostics = CompileProject(
            ("defs.ts", "export type Any = any;\n"),
            ("main.ts", "interface Bad extends import(\"./defs\").Any {}\n"));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("main.ts", 1, 23, 2499, EntityNameHeritageMessage), diagnostic);
    }

    private static IReadOnlyList<(string File, int Line, int Column, int Code, string Message)> CompileProject(
        params (string Name, string Content)[] files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = false,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = files.Select(static file => file.Name).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heritage-regression", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (name, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, name), content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (
                        Path.GetFileName(diagnostic.FilePath),
                        position.Line + 1,
                        position.Character + 1,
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
