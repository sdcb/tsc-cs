using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ClassPrivateFieldDiagnosticsWaveTests
{
    [Fact]
    public void DistinguishesPrivateIdentifiersOutsideClassBodiesFromOrdinaryPropertyResolution()
    {
        const string source = """
            exports.#nope = 1;
            function A() { }
            A.prototype.#no = 2;

            class B {}
            B.#foo = 3;

            class C {
                #bar = 6;
                constructor () {
                    exports.#bar = 6;
                    this.#foo = 3;
                }
            }
            """;

        var diagnostics = CompileCheck(source, target: "es2015");

        Assert.Equal(
            [
                (1, 1, 2304),
                (1, 9, 18016),
                (3, 13, 18016),
                (6, 3, 2339),
                (11, 9, 2304),
                (12, 14, 2339),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            [
                "Private identifiers are not allowed outside class bodies.",
                "Private identifiers are not allowed outside class bodies.",
            ],
            diagnostics.Where(static diagnostic => diagnostic.Code == 18016).Select(static diagnostic => diagnostic.Message).ToArray());
        Assert.Equal(
            [
                "Property '#foo' does not exist on type 'typeof B'.",
                "Property '#foo' does not exist on type 'C'.",
            ],
            diagnostics.Where(static diagnostic => diagnostic.Code == 2339).Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [Fact]
    public void ReportsInstanceInitializersUsingParameterPropertiesBeforeInitialization()
    {
        const string source = """
            var x: "p" = "p";
            class A {
                a = this.y;
                b;
                public c;
                ["computed"] = 13;
                ;[x] = 14;
                m() { }
                constructor(public readonly y: number) { }
                z = this.y;
                declare notEmitted;
            }
            class B {
                public a;
            }
            class C extends B {
                declare public a;
                z = this.ka;
                constructor(public ka: number) {
                    super();
                }
                ki = this.ka;
            }
            """;

        var diagnostics = CompileCheck(source, target: "esnext", useDefineForClassFields: true);

        Assert.Equal(
            [
                (3, 14, 2729, "Property 'y' is used before its initialization."),
                (4, 5, 7008, "Member 'b' implicitly has an 'any' type."),
                (5, 12, 7008, "Member 'c' implicitly has an 'any' type."),
                (10, 14, 2729, "Property 'y' is used before its initialization."),
                (11, 13, 7008, "Member 'notEmitted' implicitly has an 'any' type."),
                (14, 12, 7008, "Member 'a' implicitly has an 'any' type."),
                (18, 14, 2729, "Property 'ka' is used before its initialization."),
                (22, 15, 2729, "Property 'ka' is used before its initialization."),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Message)).ToArray());
    }

    [Fact]
    public void AllowsInitializedOptionalDefiniteAndDeferredInstanceFieldReferences()
    {
        const string source = """
            class C {
                first = 1;
                fromFirst = this.first;
                optional?: number;
                fromOptional = this.optional;
                definite!: number;
                fromDefinite = this.definite;
                deferred = () => this.later;
                fromGetter = this.getter;
                fromMethod = this.method;
                later = 2;
                get getter() { return 1; }
                method() { }
            }
            """;

        var diagnostics = CompileCheck(source, target: "esnext", useDefineForClassFields: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsForwardReferenceToDefiniteAssignedInstanceField()
    {
        const string source = """
            class C {
                fromDefinite = this.definite;
                definite!: number;
            }
            """;

        var diagnostics = CompileCheck(source, target: "esnext", useDefineForClassFields: true);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 25, 2729), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'definite' is used before its initialization.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string target,
        bool? useDefineForClassFields = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = target,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (useDefineForClassFields is not null)
        {
            compilerOptions["useDefineForClassFields"] = useDefineForClassFields.Value;
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-class-private-diagnostics", Guid.NewGuid().ToString("N"));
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

