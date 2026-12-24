using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV4DecoratorScopeWaveTests
{
    [Fact]
    public void ReportsUseBeforeDeclarationInClassAndMemberDecorators()
    {
        const string source = """
            declare const dec: any;
            @dec(() => C1) class C1 { }
            @dec(C2) class C2 { }
            @dec((() => C3)()) class C3 { }
            class C4 {
                @dec(() => C4) static method() {}
                @dec(C4) method() {}
                @dec((() => C4)()) get x() { return 1; }
            }
            @dec(K) class A { }
            class K { }
            """;

        var diagnostics = Compile(source);
        Assert.Collection(
            diagnostics,
            first => Assert.Equal(
                (3, 6, 2449, "Class 'C2' used before its declaration."),
                (first.Line, first.Column, first.Code, first.Message)),
            second => Assert.Equal(
                (4, 13, 2449, "Class 'C3' used before its declaration."),
                (second.Line, second.Column, second.Code, second.Message)),
            third => Assert.Equal(
                (7, 10, 2449, "Class 'C4' used before its declaration."),
                (third.Line, third.Column, third.Code, third.Message)),
            fourth => Assert.Equal(
                (8, 17, 2449, "Class 'C4' used before its declaration."),
                (fourth.Line, fourth.Column, fourth.Code, fourth.Message)),
            fifth => Assert.Equal(
                (10, 6, 2449, "Class 'K' used before its declaration."),
                (fifth.Line, fifth.Column, fifth.Code, fifth.Message)));
    }

    [Fact]
    public void AllowsSelfReferencesInLegacyDecorators()
    {
        const string source = """
            declare const dec: any;
            @dec(C) class C { }
            class D {
                @dec(D) method() {}
            }
            """;

        Assert.Empty(Compile(source, experimentalDecorators: true));
    }

    [Fact]
    public void SuggestsInstanceAndStaticMembersForMissingClassScopeNames()
    {
        const string source = """
            class C { private v; public p; static s; }
            class D extends C {
               public c() {
                  v = 1;
                  this.p = 1;
                  s = 1;
               }
            }
            """;

        var diagnostics = Compile(source);
        Assert.Collection(
            diagnostics,
            instance => Assert.Equal(
                (4, 7, 2663, "Cannot find name 'v'. Did you mean the instance member 'this.v'?"),
                (instance.Line, instance.Column, instance.Code, instance.Message)),
            @static => Assert.Equal(
                (6, 7, 2662, "Cannot find name 's'. Did you mean the static member 'D.s'?"),
                (@static.Line, @static.Column, @static.Code, @static.Message)));
    }

    [Fact]
    public void SuggestsOnlyStaticMembersFromStaticMethods()
    {
        const string source = """
            class C { private v; public p; static s; }
            class D extends C {
               static c() {
                  v = 1;
                  s = 1;
               }
            }
            """;

        var diagnostics = Compile(source);
        Assert.Collection(
            diagnostics,
            missing => Assert.Equal(
                (4, 7, 2304, "Cannot find name 'v'."),
                (missing.Line, missing.Column, missing.Code, missing.Message)),
            @static => Assert.Equal(
                (5, 7, 2662, "Cannot find name 's'. Did you mean the static member 'D.s'?"),
                (@static.Line, @static.Column, @static.Code, @static.Message)));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        bool experimentalDecorators = false)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["strict"] = false,
            ["noEmit"] = true,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
            ["types"] = Array.Empty<string>(),
        };
        if (experimentalDecorators)
        {
            compilerOptions["experimentalDecorators"] = true;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v4-decorator-scope", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);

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
