using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ExploratoryV9GrammarRegressionTests
{
    [Fact]
    public void TopLevelAwaitImportBindingReportsTs1262()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "es2022",
                "strict": false,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts", "other.ts"]
            }
            """,
            ("index.ts", "import await from \"./other\";\n"),
            ("other.ts", "export default 1;\n"));

        var result = Compile(project);

        Assert.Equal(
            [
                ("index.ts", 1, 8, 5, 1262, "Identifier expected. 'await' is a reserved word at the top-level of a module."),
            ],
            FormatDiagnostics(result, project.Directory));
    }

    [Fact]
    public void TopLevelAwaitDeclarationReportsTs1262ButParameterAwaitRemainsValid()
    {
        using var variableProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "esnext",
                "strict": false,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", "export {};\nconst await = 1;\n"));
        using var parameterProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "esnext",
                "strict": false,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", "export {};\nfunction f(await) {}\n"));

        Assert.Equal(
            [
                ("index.ts", 2, 7, 5, 1262, "Identifier expected. 'await' is a reserved word at the top-level of a module."),
            ],
            FormatDiagnostics(Compile(variableProject), variableProject.Directory));
        Assert.Empty(FormatDiagnostics(Compile(parameterProject), parameterProject.Directory));
    }

    [Fact]
    public void DuplicateTypeParametersReportTs2300AtEachRepeatedName()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["typesWithDuplicateTypeParameters.ts"]
            }
            """,
            ("typesWithDuplicateTypeParameters.ts",
                """
                class C<T, T> { }
                class C2<T, U, T> { }

                interface I<T, T> { }
                interface I2<T, U, T> { }

                function f<T, T>() { }
                function f2<T, U, T>() { }
                """));

        var duplicate = "Duplicate identifier 'T'.";
        Assert.Equal(
            [
                ("typesWithDuplicateTypeParameters.ts", 1, 12, 1, 2300, duplicate),
                ("typesWithDuplicateTypeParameters.ts", 2, 16, 1, 2300, duplicate),
                ("typesWithDuplicateTypeParameters.ts", 4, 16, 1, 2300, duplicate),
                ("typesWithDuplicateTypeParameters.ts", 5, 20, 1, 2300, duplicate),
                ("typesWithDuplicateTypeParameters.ts", 7, 15, 1, 2300, duplicate),
                ("typesWithDuplicateTypeParameters.ts", 8, 19, 1, 2300, duplicate),
            ],
            FormatDiagnostics(Compile(project), project.Directory));
    }

    [Fact]
    public void DecoratedConstructorReportsTs1206WithExperimentalDecorators()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "experimentalDecorators": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["decoratorOnClassConstructor1.ts"]
            }
            """,
            ("decoratorOnClassConstructor1.ts",
                """
                declare function dec<T>(target: any, propertyKey: string, descriptor: TypedPropertyDescriptor<T>): TypedPropertyDescriptor<T>;

                class C {
                    @dec constructor() {}
                }
                """));

        Assert.Equal(
            [
                ("decoratorOnClassConstructor1.ts", 4, 5, 4, 1206, "Decorators are not valid here."),
            ],
            FormatDiagnostics(Compile(project), project.Directory));
    }

    [Fact]
    public void ClassElementExportModifierReportsTs1031WithoutBreakingExportMemberName()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts",
                """
                class C {
                    export Foo() { }
                }
                class D { export() {} }
                """));

        Assert.Equal(
            [
                ("index.ts", 2, 5, 6, 1031, "'export' modifier cannot appear on class elements of this kind."),
            ],
            FormatDiagnostics(Compile(project), project.Directory));
    }

    [Fact]
    public void AmbientFunctionWithoutReturnTypeReportsTs7010InStrictMode()
    {
        using var strictProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["parserFunctionDeclaration1.d.ts"]
            }
            """,
            ("parserFunctionDeclaration1.d.ts", "declare function F();\n"));
        using var nonStrictProject = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "strict": false,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["parserFunctionDeclaration1.d.ts"]
            }
            """,
            ("parserFunctionDeclaration1.d.ts", "declare function F();\n"));

        Assert.Equal(
            [
                ("parserFunctionDeclaration1.d.ts", 1, 18, 1, 7010, "'F', which lacks return-type annotation, implicitly has an 'any' return type."),
            ],
            FormatDiagnostics(Compile(strictProject), strictProject.Directory));
        Assert.Empty(FormatDiagnostics(Compile(nonStrictProject), nonStrictProject.Directory));
    }

    [Theory]
    [InlineData("export async function foo() {}\n", 23, 3)]
    [InlineData("export class C { async foo() {} }\n", 24, 3)]
    [InlineData("export const foo = async () => {};\n", 20, 5)]
    public void MissingTslibAsyncFunctionReportsTs2354AtFunctionNameOrArrowToken(
        string source,
        int column,
        int spanLength)
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "es2015",
                "importHelpers": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["notmodule.cts"]
            }
            """,
            ("notmodule.cts", source));

        Assert.Equal(
            [
                ("notmodule.cts", 1, column, spanLength, 2354, "This syntax requires an imported helper but module 'tslib' cannot be found."),
            ],
            FormatDiagnostics(Compile(project), project.Directory));
    }

    [Fact]
    public void TypeOnlyEsmImportFromCjsReportsResolutionModeDiagnosticsAndSuppressesTs1479()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node18",
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["module.mts", "common.cts"]
            }
            """,
            ("module.mts", "export {};\n"),
            ("common.cts",
                """
                import type {} from "./module.mts";
                import type {} from "./module.mts" with { "resolution-mode": "import" };
                import type {} from "./module.mts" with { "resolution-mode": "require" };
                type _1 = typeof import("./module.mts");
                type _2 = typeof import("./module.mts", { with: { "resolution-mode": "import" } });
                type _3 = typeof import("./module.mts", { with: { "resolution-mode": "require" } });
                """));

        Assert.Equal(
            [
                ("common.cts", 1, 21, 14, 1541, "Type-only import of an ECMAScript module from a CommonJS module must have a 'resolution-mode' attribute."),
                ("common.cts", 4, 25, 14, 1542, "Type import of an ECMAScript module from a CommonJS module must have a 'resolution-mode' attribute."),
            ],
            FormatDiagnostics(Compile(project), project.Directory));
    }

    private static CompilationResult Compile(TemporaryProject project) =>
        Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

    private static (string File, int Line, int Column, int Length, int Code, string Message)[] FormatDiagnostics(
        CompilationResult result,
        string projectDirectory) =>
        result.Diagnostics
            .Select(diagnostic =>
            {
                var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (
                    Path.GetRelativePath(projectDirectory, diagnostic.FilePath).Replace('\\', '/'),
                    position.Line + 1,
                    position.Character + 1,
                    diagnostic.Span.Length,
                    diagnostic.Code,
                    diagnostic.Message);
            })
            .ToArray();

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (path, content) in files)
            {
                var fullPath = Path.Combine(directory, path);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}

