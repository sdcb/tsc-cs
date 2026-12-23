using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationProbeWaveTests
{
    [Fact]
    public void ClassInheritingValueAssertedAnyDoesNotReportTs2304()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "declaration": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", "const anyThing = class {} as any;\nexport class Foo extends anyThing {}\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            "declare const anyThing: any;\n" +
            "export declare class Foo extends anyThing {\n" +
            "}\n" +
            "export {};\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
    }

    [Fact]
    public void NestedArrowReturnTypeCanReferenceOuterTypeParameters()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "strict": true,
                "declaration": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts",
                "export type Brand<Base, Branding, ReservedName extends string = \"__type__\"> = Base & { [K in ReservedName]: Branding } & { __witness__: Base };\n" +
                "export type BoundedInteger<LowerBound extends number, UpperBound extends number> = Brand<number, \"BoundedInteger\">;\n" +
                "export const toBoundedInteger =\n" +
                "  <LowerBound extends number, UpperBound extends number>(bounds: {\n" +
                "    lowerBound: LowerBound;\n" +
                "    upperBound: UpperBound;\n" +
                "  }) =>\n" +
                "  (\n" +
                "    n: number\n" +
                "  ): BoundedInteger<LowerBound, UpperBound> =>\n" +
                "  // Implementation doesn't matter here\n" +
                "    ({} as any)\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ArrayBindingPatternDeclarationsUseTupleTypesAndCanonicalHoles()
    {
        const string source =
            "var [] = [1, \"hello\"];\n" +
            "var [x] = [1, \"hello\"];\n" +
            "var [x1, y1] = [1, \"hello\"];\n" +
            "var [, , z1] = [0, 1, 2];\n" +
            "var a = [1, \"hello\"];\n" +
            "var [x2] = a;\n" +
            "var [x3, y3, z3] = a;\n";

        Assert.Equal(
            "declare var [x]: [number, string];\n" +
            "declare var [x1, y1]: [number, string];\n" +
            "declare var [, , z1]: [number, number, number];\n" +
            "declare var a: (string | number)[];\n" +
            "declare var [x2]: (string | number)[];\n" +
            "declare var [x3, y3, z3]: (string | number)[];\n",
            EmitDeclaration(source));
    }

    [Fact]
    public void ConstLiteralsUseCanonicalQuotesAndReadonlyFieldsKeepInitializers()
    {
        const string source =
            "export const FOO = 'FOO';\n" +
            "export class Bar {\n" +
            "    readonly type = FOO;\n" +
            "}\n";

        Assert.Equal(
            "export declare const FOO = \"FOO\";\n" +
            "export declare class Bar {\n" +
            "    readonly type = \"FOO\";\n" +
            "}\n",
            EmitDeclaration(source));
    }

    [Fact]
    public void BindingPatternParametersDropDefaultsAndInferObjectShape()
    {
        const string source =
            "const k = ({x: z = 'y'}) => { }\n" +
            "\n" +
            "var a;\n" +
            "function f({} = a, [] = a, { p: {} = a} = a) {\n" +
            "}\n";

        Assert.Equal(
            "declare const k: ({ x: z }: {\n" +
            "    x?: string;\n" +
            "}) => void;\n" +
            "declare var a: any;\n" +
            "declare function f({}?: any, []?: any, { p: {} }?: any): void;\n",
            EmitDeclaration(source));
    }

    private static string EmitDeclaration(string text)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter().Emit(file);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-declaration-probe-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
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
