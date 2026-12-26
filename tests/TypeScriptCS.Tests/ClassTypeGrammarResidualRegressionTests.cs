using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ClassTypeGrammarResidualRegressionTests
{
    [Fact]
    public void UniqueSymbolTypesRequireAllowedDeclarationPlacement()
    {
        Assert.Equal(
            [(1, 5, 1332, "A variable whose type is a 'unique symbol' type must be 'const'.")],
            Compile("let x: unique symbol;"));
        Assert.Equal(
            [(1, 17, 1005, "'symbol' expected.")],
            Compile("type T = unique string;"));
        Assert.Equal(
            [(1, 15, 1330, "A property of an interface or type literal whose type is a 'unique symbol' type must be 'readonly'.")],
            Compile("interface I { x: unique symbol }"));
        Assert.Equal(
            [
                (1, 11, 1331, "A property of a class whose type is a 'unique symbol' type must be both 'static' and 'readonly'."),
                (1, 11, 2564, "Property 'x' has no initializer and is not definitely assigned in the constructor."),
            ],
            Compile("class C { x: unique symbol; }"));
        Assert.Equal(
            [(1, 10, 1335, "'unique symbol' types are not allowed here.")],
            Compile("type T = unique symbol;"));

        Assert.Empty(Compile("declare const x: unique symbol;"));
        Assert.Empty(Compile("declare class C { static readonly x: unique symbol; }"));
        Assert.Empty(Compile("interface I { readonly x: unique symbol; }"));
    }

    [Fact]
    public void TupleRestOptionalAndCombinedGrammarDiagnostics()
    {
        Assert.Equal(
            [(1, 24, 1265, "A rest element cannot follow another rest element.")],
            Compile("type T = [...number[], ...string[]];"));
        Assert.Equal(
            [(1, 11, 5085, "A tuple member cannot be both optional and rest.")],
            Compile("type T = [...a?: string[]];"));
        Assert.Equal(
            [(1, 24, 1266, "An optional element cannot follow a rest element.")],
            Compile("type T = [...number[], string?];"));
    }

    [Fact]
    public void TypeMemberInitializersRunSemanticRhsChecksAfterGrammarDiagnostics()
    {
        Assert.Equal(
            [
                (1, 15, 2322, "Type 'number' is not assignable to type 'string'."),
                (1, 27, 1246, "An interface property cannot have an initializer."),
            ],
            Compile("interface I { x: string = 1; }"));
        Assert.Equal(
            [
                (1, 27, 1246, "An interface property cannot have an initializer."),
                (1, 27, 2304, "Cannot find name 'missing'."),
            ],
            Compile("interface I { x: number = missing; }"));
        Assert.Equal(
            [
                (1, 12, 2322, "Type 'number' is not assignable to type 'string'."),
                (1, 24, 1247, "A type literal property cannot have an initializer."),
            ],
            Compile("type T = { x: string = 1 }"));
        Assert.Equal(
            [(1, 27, 1246, "An interface property cannot have an initializer.")],
            Compile("interface I { x: string = \"a\"; }"));
    }

    [Fact]
    public void ImportTypeModeMismatchIncludesEsmConversionHint()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-import-type-mode-hint",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                "{\"compilerOptions\":{\"strict\":true,\"target\":\"esnext\",\"module\":\"node16\"," +
                "\"moduleResolution\":\"node16\",\"noEmit\":true},\"files\":[\"main.ts\"]}");
            File.WriteAllText(Path.Combine(directory, "dep.mts"), "export type X = string;\n");
            File.WriteAllText(Path.Combine(directory, "main.ts"), "type X = import(\"./dep.mjs\").X;\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostic = Assert.Single(
                result.Diagnostics,
                item => Path.GetFileName(item.FilePath) == "main.ts");
            Assert.Equal(1542, diagnostic.Code);
            Assert.Equal(
                "Type import of an ECMAScript module from a CommonJS module must have a 'resolution-mode' attribute.\n" +
                "  To convert this file to an ECMAScript module, change its file extension to '.mts' or create a local package.json file with `{ \"type\": \"module\" }`.",
                diagnostic.Message.Replace("\r\n", "\n", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            module: "esnext",
            sortByFile: false);
}
