using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NamespaceAliasTargetResolutionRegressionTests
{
    [Fact]
    public void ImportedNamespacePrefixResolvesAliasConflictTargetFlags()
    {
        var valueConflict = Compile(
            ("a.ts", "export var v = 1;\n"),
            ("b.ts", """
                import * as G from "./a";
                namespace N {
                  var x = 1;
                  import x = G.v;
                }
                """));
        var diagnostic = Assert.Single(valueConflict);
        Assert.Equal("b.ts", diagnostic.File);
        Assert.Equal(2440, diagnostic.Code);
        Assert.Equal("Import declaration conflicts with local declaration of 'x'.", diagnostic.Message);

        var typeConflict = Compile(
            ("a.ts", "export interface I {}\n"),
            ("b.ts", """
                import * as G from "./a";
                namespace N {
                  interface X {}
                  import X = G.I;
                }
                """));
        var typeDiagnostic = Assert.Single(typeConflict);
        Assert.Equal(2440, typeDiagnostic.Code);
        Assert.Equal("Import declaration conflicts with local declaration of 'X'.", typeDiagnostic.Message);

        var namedNamespace = Compile(
            ("a.ts", "export namespace G { export var v = 1; }\n"),
            ("b.ts", """
                import { G } from "./a";
                namespace N {
                  var x = 1;
                  import x = G.v;
                }
                """));
        Assert.Equal(2440, Assert.Single(namedNamespace).Code);

        Assert.Empty(Compile(
            ("a.ts", "export var v = 1;\n"),
            ("b.ts", """
                import * as G from "./a";
                namespace N {
                  import x = G.v;
                  export var y = x;
                }
                """)));
    }

    [Fact]
    public void DeepNonCyclicAliasChainKeepsResolvingTargetFlags()
    {
        var declarations = new List<string>
        {
            "namespace N {",
            "  export var v = 1;",
            "  export import A1 = N.v;",
        };
        for (var level = 2; level <= 17; level++)
        {
            declarations.Add($"  export import A{level} = N.A{level - 1};");
        }

        declarations.Add("  var x = 1;");
        declarations.Add("  import x = N.A17;");
        declarations.Add("}");

        var conflict = Compile(("main.ts", string.Join("\n", declarations) + "\n"));
        Assert.Equal(2440, Assert.Single(conflict).Code);

        declarations[^2] = "  import y = N.A17;";
        Assert.Empty(Compile(("main.ts", string.Join("\n", declarations) + "\n")));
    }

    [Fact]
    public void DeepImportedNamespaceRootAliasChainKeepsResolvingTargetFlags()
    {
        var declarations = new List<string>
        {
            "import * as G from \"./a\";",
            "namespace N {",
            "  export import A1 = G.Base;",
        };
        for (var level = 2; level <= 17; level++)
        {
            declarations.Add($"  export import A{level} = N.A{level - 1};");
        }

        declarations.Add("}");
        declarations.Add("namespace M {");
        declarations.Add("  var x = 1;");
        declarations.Add("  import x = N.A17.v;");
        declarations.Add("}");

        var conflict = Compile(
            ("a.ts", "export namespace Base { export var v = 1; }\n"),
            ("b.ts", string.Join("\n", declarations) + "\n"));
        Assert.Equal("b.ts", Assert.Single(conflict).File);
        Assert.Equal(2440, conflict[0].Code);

        declarations[^2] = "  import y = N.A17.v;";
        Assert.Empty(Compile(
            ("a.ts", "export namespace Base { export var v = 1; }\n"),
            ("b.ts", string.Join("\n", declarations) + "\n")));
    }

    [Fact]
    public void CircularNamespaceAliasesReportTs2303WithoutRecursionLoop()
    {
        var self = Compile(("main.ts", """
            namespace N {
              export import A = N.A;
            }
            """));
        Assert.Equal(
            ("main.ts", 2, 3, 2303, "Circular definition of import alias 'A'."),
            Assert.Single(self));

        var pair = Compile(("main.ts", """
            namespace N {
              export import A = N.B;
              export import B = N.A;
            }
            """));
        Assert.Equal(2, pair.Length);
        Assert.Equal(
            [
                ("main.ts", 2, 3, 2303, "Circular definition of import alias 'A'."),
                ("main.ts", 3, 3, 2303, "Circular definition of import alias 'B'."),
            ],
            pair);
    }

    private static (string File, int Line, int Column, int Code, string Message)[] Compile(
        params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-alias-target",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["compilerOptions"] = new Dictionary<string, object?>
                    {
                        ["noEmit"] = true,
                        ["strict"] = true,
                        ["target"] = "esnext",
                        ["module"] = "esnext",
                        ["moduleResolution"] = "bundler",
                    },
                    ["files"] = files.Select(static file => file.Path).ToArray(),
                }));
            foreach (var (path, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, path), content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate =>
                        string.Equals(candidate.Source.FilePath, diagnostic.FilePath, StringComparison.OrdinalIgnoreCase));
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (
                        Path.GetRelativePath(directory, diagnostic.FilePath).Replace('\\', '/'),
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
