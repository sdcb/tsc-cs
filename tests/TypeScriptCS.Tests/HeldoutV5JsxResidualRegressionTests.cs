using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5JsxResidualRegressionTests
{
    [Fact]
    public void DiscriminatedUnionJsxElementHasNoFalse2322()
    {
        var diagnostics = CompileCheck(
            "discriminatedUnionJsxElement.tsx",
            """
            // Repro from #46021

            interface IData<MenuItemVariant extends ListItemVariant = ListItemVariant.OneLine> {
                menuItemsVariant?: MenuItemVariant;
            }

            function Menu<MenuItemVariant extends ListItemVariant = ListItemVariant.OneLine>(data: IData<MenuItemVariant>) {
                const listItemVariant = data.menuItemsVariant ?? ListItemVariant.OneLine;
                return <ListItem variant={listItemVariant} />;
            }

            type IListItemData = { variant: ListItemVariant.Avatar; } | { variant: ListItemVariant.OneLine; };

            enum ListItemVariant {
                OneLine,
                Avatar,
            }

            function ListItem(_data: IListItemData) {
                return null;
            }
            """,
            target: "es2015",
            strict: true,
            declaration: true,
            jsx: "preserve");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void JsxNamespacePrefixInNameReactMatchesOracleDiagnostics()
    {
        var diagnostics = CompileCheck(
            "jsxNamespacePrefixInNameReact.tsx",
            """
            declare var React: any;

            var justElement1 = <a:element />;
            var justElement2 = <a:element></a:element>;
            var justElement3 = <a:element attr={"value"}></a:element>;
            var justElement4 = <a:element>{"text"}</a:element>;
            var justElement5 = <a:element attr={"value"}>{"text"}</a:element>;

            var tooManySeparators1 = <a:ele:ment />;
            var tooManySeparators2 = <a:ele:ment></a:ele:ment>;
            var tooManySeparators3 = <a:ele:ment attr={"value"}></a:ele:ment>;
            var tooManySeparators4 = <a:ele:ment>{"text"}</a:ele:ment>;
            var tooManySeparators5 = <a:ele:ment attr={"value"}>{"text"}</a:ele:ment>;

            var justAttribute1 = <element a:attr={"value"} />;
            var justAttribute2 = <element a:attr={"value"}></element>;
            var justAttribute3 = <element a:attr={"value"}>{"text"}</element>;

            var both1 = <a:element a:attr={"value"} />;
            var both2 = <a:element k:attr={"value"}></a:element>;
            var both3 = <a:element a:attr={"value"}>{"text"}</a:element>;

            var endOfIdent1 = <a: attr={"value"} />;
            var endOfIdent2 = <a attr:={"value"} />;

            var beginOfIdent1 = <:a attr={"value"} />;
            var beginOfIdent2 = <a :attr={"value"} />;

            var upcaseComponent1 = <ns:Upcase />;  // Parsed as intrinsic
            var upcaseComponent2 = <Upcase:element />;  // Parsed as instrinsic
            """,
            target: "es2015",
            strict: false,
            declaration: false,
            jsx: "react");

        Assert.Equal(
            [
                (9, 32, 1003, "Identifier expected."),
                (10, 32, 1003, "Identifier expected."),
                (10, 45, 1005, "'>' expected."),
                (10, 50, 1005, "',' expected."),
                (10, 51, 1109, "Expression expected."),
                (11, 32, 1003, "Identifier expected."),
                (11, 60, 1005, "'>' expected."),
                (11, 65, 1005, "',' expected."),
                (11, 66, 1109, "Expression expected."),
                (12, 32, 1003, "Identifier expected."),
                (12, 53, 1005, "'>' expected."),
                (12, 58, 1005, "',' expected."),
                (12, 59, 1109, "Expression expected."),
                (13, 32, 1003, "Identifier expected."),
                (13, 68, 1005, "'>' expected."),
                (13, 73, 1005, "',' expected."),
                (13, 74, 1109, "Expression expected."),
                (23, 27, 1003, "Identifier expected."),
                (23, 29, 1005, "'...' expected."),
                (24, 27, 1003, "Identifier expected."),
                (26, 21, 1109, "Expression expected."),
                (26, 22, 1109, "Expression expected."),
                (26, 25, 1005, "',' expected."),
                (26, 38, 1005, "':' expected."),
                (26, 41, 1109, "Expression expected."),
                (26, 42, 1109, "Expression expected."),
                (27, 29, 1003, "Identifier expected."),
                (27, 31, 1005, "'...' expected."),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string fileName,
        string source,
        string target,
        bool strict,
        bool declaration,
        string jsx)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = target,
            ["jsx"] = jsx,
            ["noEmit"] = true,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict)
        {
            compilerOptions["strict"] = true;
        }

        if (declaration)
        {
            compilerOptions["declaration"] = true;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { fileName },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-jsx-residual", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, fileName), source);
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

