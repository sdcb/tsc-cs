using System.Text;
using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AliasCycleAdversarialRegressionTests
{
    [Fact]
    public void AliasPrefixMemberCyclesResolveThroughIntermediateAliasTargets()
    {
        Assert.Equal(
            [
                ("main.ts", 3, 5, 2303, "Circular definition of import alias 'B'."),
                ("main.ts", 6, 3, 2303, "Circular definition of import alias 'C'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  export namespace T {
                    export import B = N.C;
                  }
                  export import A = N.T;
                  export import C = N.A.B;
                }
                """)));

        Assert.Equal(
            [
                ("main.ts", 4, 7, 2303, "Circular definition of import alias 'B'."),
                ("main.ts", 8, 3, 2303, "Circular definition of import alias 'C'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  export namespace T {
                    export namespace U {
                      export import B = N.C;
                    }
                  }
                  export import A = N.T;
                  export import C = N.A.U.B;
                }
                """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T { export var v = 1; }
              export import A = N.T;
              export import C = N.A.v;
              export var used = C;
            }
            """)));
    }

    [Fact]
    public void TopLevelExportedAliasMissingMembersReportTs2303AndTs2694()
    {
        Assert.Equal(
            [
                ("main.ts", 2, 3, 2303, "Circular definition of import alias 'A'."),
                ("main.ts", 2, 23, 2694, "Namespace 'N' has no exported member 'Missing'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  export import A = N.Missing;
                }
                """)));

        Assert.Equal(
            [
                ("main.ts", 3, 3, 2303, "Circular definition of import alias 'A'."),
                ("main.ts", 3, 25, 2694, "Namespace 'N.T' has no exported member 'Missing'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  export namespace T {}
                  export import A = N.T.Missing;
                }
                """)));

        Assert.Equal(
            [
                ("main.ts", 4, 25, 2694, "Namespace 'N' has no exported member 'Missing'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  export namespace T {}
                  export namespace M {
                    export import A = N.Missing;
                  }
                }
                """)));
    }

    [Fact]
    public void CrossFileAliasCyclesReportAllParticipatingAliases()
    {
        Assert.Equal(
            [
                ("a.ts", 1, 13, 2303, "Circular definition of import alias 'Self'."),
                ("a.ts", 2, 1, 2303, "Circular definition of import alias 'A'."),
            ],
            Compile(("a.ts", """
                import * as Self from "./a";
                export import A = Self.A.v;
                """)));

        Assert.Equal(
            [
                ("a.ts", 1, 10, 2303, "Circular definition of import alias 'B'."),
                ("a.ts", 2, 1, 2303, "Circular definition of import alias 'A'."),
                ("b.ts", 1, 10, 2303, "Circular definition of import alias 'A'."),
                ("b.ts", 2, 1, 2303, "Circular definition of import alias 'B'."),
            ],
            Compile(
                ("a.ts", """
                    import { B } from "./b";
                    export import A = B;
                    """),
                ("b.ts", """
                    import { A } from "./a";
                    export import B = A;
                    """)));

        Assert.Equal(
            [
                ("a.ts", 2, 1, 2303, "Circular definition of import alias 'A'."),
                ("a.ts", 2, 21, 2694, "Namespace '\"<DIR>/b\"' has no exported member 'A'."),
                ("b.ts", 2, 1, 2303, "Circular definition of import alias 'B'."),
                ("b.ts", 2, 21, 2694, "Namespace '\"<DIR>/a\"' has no exported member 'B'."),
            ],
            Compile(
                ("a.ts", """
                    import B = require("./b");
                    export import A = B.A;
                    """),
                ("b.ts", """
                    import A = require("./a");
                    export import B = A.B;
                    """)));

        Assert.Equal(
            [
                ("a.ts", 1, 10, 2303, "Circular definition of import alias 'A'."),
                ("b.ts", 1, 10, 2303, "Circular definition of import alias 'B'."),
            ],
            Compile(
                ("a.ts", """
                    export { B as A } from "./b";
                    """),
                ("b.ts", """
                    export { A as B } from "./a";
                    """)));
    }

    [Fact]
    public void NestedNamespaceScopesPreserveInheritedTargetsAndShadowing()
    {
        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export namespace M {
                export namespace X {
                  export import A = N.T;
                }
              }
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export import X = N.M.C;
              export namespace M {
                export namespace X {
                  export import A = N.T;
                }
                export namespace C {}
              }
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export namespace M {
                export namespace X {
                  export import A = N.T;
                }
                export namespace C {}
              }
              export import X = N.M.C;
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export import X = N.T;
              export namespace M {
                export namespace X {
                  export import A = N.T;
                }
              }
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export import A = N.T;
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export namespace M {
                export import A = N.T;
              }
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export import X = N.T;
              export namespace M {
                export namespace X { export var v = 1; }
                export import A = X.v;
                export var used = A;
              }
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace X { export namespace Y { export var v = 1; } }
              export namespace M {
                export import X = N.X.Y;
                export import A = X.v;
                export var used = A;
              }
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export import X = N.T;
              export namespace M {
                export namespace X { export namespace Y { export var v = 1; } }
                export import C = X.Y.v;
                export var used = C;
              }
            }
            """)));
    }

    [Fact]
    public void NamespaceShadowingPrefersNearestBlockDeclaration()
    {
        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace T {}
              export import X = N.M.C;
              export namespace M {
                export namespace X {
                  export import A = N.T;
                }
                export import C = X.A;
              }
            }
            """)));

        Assert.Equal(
            [
                ("main.ts", 6, 7, 2303, "Circular definition of import alias 'A'."),
                ("main.ts", 8, 5, 2303, "Circular definition of import alias 'C'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  export namespace T {}
                  export import X = N.T;
                  export namespace M {
                    export namespace X {
                      export import A = C;
                    }
                    export import C = X.A;
                  }
                }
                """)));

        Assert.Equal(
            [
                ("main.ts", 6, 27, 2694, "Namespace 'N' has no exported member 'C'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  export namespace T {}
                  export import X = N.T;
                  export namespace M {
                    export namespace X {
                      export import A = N.C;
                    }
                    export import C = X.A;
                  }
                }
                """)));
    }

    [Fact]
    public void RelativeAndNonExportedAliasesUseNamespaceMeaningAndExportVisibility()
    {
        Assert.Equal(
            [
                ("main.ts", 2, 3, 2303, "Circular definition of import alias 'A'."),
                ("main.ts", 3, 3, 2303, "Circular definition of import alias 'B'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  import A = B;
                  export import B = A;
                }
                """)));

        Assert.Equal(
            [
                ("main.ts", 2, 16, 2694, "Namespace 'N' has no exported member 'B'."),
                ("main.ts", 3, 16, 2694, "Namespace 'N' has no exported member 'A'."),
            ],
            Compile(("main.ts", """
                namespace N {
                  import A = N.B;
                  import B = N.A;
                }
                """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace S {}
              export import B = S;
              export namespace M {
                var B = 1;
                import A = B;
              }
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace A {
              export namespace B {
                export import X = Y;
                export import Y = Z;
                export namespace Z { export var v = 1; }
              }
            }
            """)));

        Assert.Empty(Compile(("main.ts", """
            namespace N {
              export namespace S { export var v = 1; }
              export import A = N.S;
              export import B = N.A.v;
              export var used = B;
            }
            """)));
    }

    [Fact]
    public void NestedNamespaceRequireCyclesReportOnlyTheParticipatingAliases()
    {
        Assert.Equal(
            [
                ("a.ts", 3, 3, 2303, "Circular definition of import alias 'A'."),
                ("b.ts", 3, 3, 2303, "Circular definition of import alias 'B'."),
            ],
            Compile(
                ("a.ts", """
                    import B = require("./b");
                    export namespace Outer {
                      export import A = B.Outer.B;
                    }
                    """),
                ("b.ts", """
                    import A = require("./a");
                    export namespace Outer {
                      export import B = A.Outer.A;
                    }
                    """)));
    }

    [Fact]
    public void ExportEqualsAndDefaultAssignmentCyclesIncludeImportAndAssignmentAliases()
    {
        Assert.Equal(
            [
                ("a.ts", 1, 1, 2303, "Circular definition of import alias 'B'."),
                ("a.ts", 2, 1, 2303, "Circular definition of import alias 'B'."),
                ("b.ts", 1, 1, 2303, "Circular definition of import alias 'A'."),
                ("b.ts", 2, 1, 2303, "Circular definition of import alias 'A'."),
            ],
            Compile(
                ("a.ts", """
                    import B = require("./b");
                    export = B;
                    """),
                ("b.ts", """
                    import A = require("./a");
                    export = A;
                    """)));

        Assert.Equal(
            [
                ("a.ts", 1, 8, 2303, "Circular definition of import alias 'B'."),
                ("a.ts", 2, 1, 2303, "Circular definition of import alias 'B'."),
                ("b.ts", 1, 8, 2303, "Circular definition of import alias 'A'."),
                ("b.ts", 2, 1, 2303, "Circular definition of import alias 'A'."),
            ],
            Compile(
                ("a.ts", """
                    import B from "./b";
                    export default B;
                    """),
                ("b.ts", """
                    import A from "./a";
                    export default A;
                    """)));
    }

    [Fact]
    public void ExportStarIntermediatesParticipateInAliasCycles()
    {
        Assert.Equal(
            [
                ("a.ts", 1, 10, 2303, "Circular definition of import alias 'A'."),
                ("c.ts", 1, 10, 2303, "Circular definition of import alias 'B'."),
            ],
            Compile(
                ("a.ts", """
                    export { B as A } from "./b";
                    """),
                ("b.ts", """
                    export * from "./c";
                    """),
                ("c.ts", """
                    export { A as B } from "./a";
                    """)));
    }

    [Fact]
    public void NonNamespaceImportEqualsValuesRetainTs2503()
    {
        Assert.Equal(
            [
                ("a.ts", 2, 12, 2503, "Cannot find namespace 'X'."),
            ],
            Compile(
                ("m.ts", """
                    export const X = 1;
                    """),
                ("a.ts", """
                    import { X } from "./m";
                    import Y = X.value;
                    """)));

        Assert.Equal(
            [
                ("a.ts", 2, 19, 2503, "Cannot find namespace 'X'."),
            ],
            Compile(
                ("m.ts", """
                    export const X = 1;
                    """),
                ("a.ts", """
                    import { X } from "./m";
                    export import Y = X;
                    """)));

        Assert.Equal(
            [
                ("a.ts", 2, 1, 2303, "Circular definition of import alias 'Y'."),
                ("a.ts", 2, 12, 2503, "Cannot find namespace 'X'."),
                ("a.ts", 3, 10, 2303, "Circular definition of import alias 'Y'."),
            ],
            Compile(
                ("m.ts", """
                    export const X = 1;
                    """),
                ("a.ts", """
                    import { X } from "./m";
                    import Y = X.value;
                    export { Y };
                    """)));

        Assert.Equal(
            [
                ("a.ts", 1, 20, 2307, "Cannot find module './missing' or its corresponding type declarations."),
            ],
            Compile(("a.ts", """
                import X = require("./missing");
                export import Y = X.Y;
                """)));
    }

    [Fact]
    public void CyclicAliasCollisionsKeepUnrelatedExportDiagnostics()
    {
        Assert.Equal(
            [
                ("a.ts", 1, 10, 2303, "Circular definition of import alias 'X'."),
                ("a.ts", 2, 1, 2303, "Circular definition of import alias 'Z'."),
                ("a.ts", 3, 10, 2305, "Module '\"./b\"' has no exported member 'Missing'."),
                ("b.ts", 1, 10, 2303, "Circular definition of import alias 'Z'."),
                ("b.ts", 2, 1, 2303, "Circular definition of import alias 'B'."),
            ],
            Compile(
                ("a.ts", """
                    import { B as X } from "./b";
                    export import Z = X;
                    export { Missing as X } from "./b";
                    """),
                ("b.ts", """
                    import { Z } from "./a";
                    export import B = Z;
                    """)));

        Assert.Equal(
            [
                ("a.ts", 1, 10, 2303, "Circular definition of import alias 'X'."),
                ("a.ts", 2, 1, 2303, "Circular definition of import alias 'Z'."),
                ("a.ts", 3, 10, 2304, "Cannot find name 'Missing'."),
                ("b.ts", 1, 10, 2303, "Circular definition of import alias 'Z'."),
                ("b.ts", 2, 1, 2303, "Circular definition of import alias 'B'."),
            ],
            Compile(
                ("a.ts", """
                    import { B as X } from "./b";
                    export import Z = X;
                    export { Missing as X };
                    """),
                ("b.ts", """
                    import { Z } from "./a";
                    export import B = Z;
                    """)));
    }

    [Fact]
    public void ExportEqualsDefaultStarNestedNamespaceAndCollisionControlsStayAcyclic()
    {
        Assert.Empty(Compile(
            ("a.ts", """
                import B = require("./b");
                export = B;
                """),
            ("b.ts", """
                export namespace Value { export var x = 1; }
                """)));

        Assert.Empty(Compile(
            ("a.ts", """
                import B from "./b";
                export default B;
                """),
            ("b.ts", """
                export default 1;
                """)));

        Assert.Empty(Compile(
            ("a.ts", """
                export { default } from "./b";
                """),
            ("b.ts", """
                export default 1;
                """)));

        Assert.Empty(Compile(
            ("a.ts", """
                import { N } from "./b";
                export import A = N;
                export var used = A.v;
                """),
            ("b.ts", """
                export * from "./c";
                """),
            ("c.ts", """
                export namespace N { export var v = 1; }
                """)));

        Assert.Empty(Compile(
            ("a.ts", """
                import B = require("./b");
                export namespace Outer {
                  export import A = B.Outer.Leaf;
                }
                """),
            ("b.ts", """
                export namespace Outer {
                  export namespace Leaf { export var v = 1; }
                }
                """)));

        Assert.Empty(Compile(
            ("a.ts", """
                import { X } from "./b";
                export { X as Y };
                """),
            ("b.ts", """
                export namespace X { export var v = 1; }
                """)));
    }

    [Fact]
    public void DeepAliasChainsStopAtTheBoundedTraversalDepth()
    {
        var source = new StringBuilder();
        source.AppendLine("namespace N {");
        source.AppendLine("  export namespace Leaf { export var v = 1; }");
        source.AppendLine("  export import A1 = N.Leaf;");
        for (var i = 2; i <= 600; i++)
        {
            source.Append("  export import A").Append(i)
                .Append(" = N.A").Append(i - 1).AppendLine(";");
        }

        source.AppendLine("}");
        Assert.Empty(Compile(("main.ts", source.ToString())));
    }

    private static (string File, int Line, int Column, int Code, string Message)[] Compile(
        params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-alias-aud0159",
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
                        ["target"] = "es2022",
                        ["module"] = "commonjs",
                        ["skipLibCheck"] = true,
                    },
                    ["files"] = files.Select(static file => file.Path).ToArray(),
                }));
            foreach (var (path, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, path), content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var normalizedDirectory = directory.Replace('\\', '/');
            return result.Diagnostics
                .OrderBy(diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(diagnostic => diagnostic.Span.Start)
                .ThenBy(diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var sourceFile = result.Files.First(candidate =>
                        string.Equals(candidate.Source.FilePath, diagnostic.FilePath, StringComparison.OrdinalIgnoreCase));
                    var position = sourceFile.Source.GetLinePosition(diagnostic.Span.Start);
                    return (
                        Path.GetRelativePath(directory, diagnostic.FilePath).Replace('\\', '/'),
                        position.Line + 1,
                        position.Character + 1,
                        diagnostic.Code,
                        diagnostic.Message.Replace(normalizedDirectory, "<DIR>", StringComparison.Ordinal));
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
