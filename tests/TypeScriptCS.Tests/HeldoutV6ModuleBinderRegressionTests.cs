using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ModuleBinderRegressionTests
{
    [Fact]
    public void ReportsMultipleDefaultExportsFromFunctionAndExportAssignment()
    {
        const string source = """
            export default function Foo(){

            }

            export default {
                uhoh: "another default",
            };
            """;

        Assert.Equal(
            [
                (1, 25, 2528, "A module cannot have multiple default exports."),
                (5, 1, 2528, "A module cannot have multiple default exports."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void ReportsNamespaceImportAliasConflictingWithExportedLocalDeclaration()
    {
        const string source = """
            namespace M1 {
                export var q = 5;
                export var s = '';
            }
            namespace M1 {
                export import q = M1.s;
            }
            """;

        Assert.Equal(
            [
                (6, 5, 2440, "Import declaration conflicts with local declaration of 'q'."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void ReportsMultipleDefaultExportSpansInSourceOrderWhenAssignmentComesFirst()
    {
        const string source = """
            export default {
                first: true,
            };

            export default function Foo() {
            }
            """;

        Assert.Equal(
            [
                (1, 1, 2528, "A module cannot have multiple default exports."),
                (5, 25, 2528, "A module cannot have multiple default exports."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void AllowsNonExportedImportAliasInLaterMergedNamespaceBlock()
    {
        const string source = """
            namespace M1 {
                export var q = 5;
                export var s = '';
            }
            namespace M1 {
                import q = M1.s;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v6-module-binder", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var file = Assert.Single(result.Files);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Span.Length)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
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

