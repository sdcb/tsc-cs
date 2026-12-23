using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeclarationPortabilityWaveTests
{
    [Fact]
    public void DeclarationEmitReportsUnsafeNodeModulesTypeReferenceAndBlocksDeclaration()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "declaration": true
              },
              "files": ["index.ts", "node_modules/inner/index.d.ts", "node_modules/inner/other.d.ts"]
            }
            """,
            ("index.ts", "import { Thing } from \"inner/other\";\nexport const a = (await import(\"inner\")).x();\n"),
            ("node_modules/inner/index.d.ts", "export { x } from \"./other.js\";\n"),
            ("node_modules/inner/other.d.ts", "export interface Thing {}\nexport const x: () => Thing;\n"),
            ("package.json", "{\"type\":\"module\",\"exports\":\"./index.js\"}\n"),
            ("node_modules/inner/package.json", "{\"type\":\"module\",\"exports\":\"./index.js\"}\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var resolver = new ModuleResolver(loaded.Options);
        var index = Path.Combine(project.Directory, "index.ts");
        Assert.NotNull(resolver.Resolve(index, "inner"));
        Assert.NotNull(resolver.Resolve(Path.Combine(project.Directory, "node_modules", "inner", "index.d.ts"), "./other.js"));

        var result = Compiler.CompileProject(loaded);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == 2307);
        var portability = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == 2883);
        Assert.Equal("The inferred type of 'a' cannot be named without a reference to 'Thing' from './node_modules/inner/other.js'. This is likely not portable. A type annotation is necessary.", portability.Message);
        Assert.False(File.Exists(Path.Combine(project.Directory, "index.d.ts")));
        Assert.True(File.Exists(Path.Combine(project.Directory, "index.js")));
        Assert.True(result.EmitSkipped);
        Assert.Equal(CompilerExitCodes.DiagnosticsSuppressedOutput, CompilerExitCodes.FromResult(result, loaded.Options));
    }

    [Fact]
    public void DeclarationEmitUsesPortableShortestSpecifierForExternalFunctionReturn()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "declaration": true,
                "skipDefaultLibCheck": true
              },
              "files": ["r/entry.ts", "r/node_modules/foo/index.d.ts", "r/node_modules/foo/node_modules/nested/index.d.ts"]
            }
            """,
            ("r/entry.ts", "import { getSpecial } from \"foo\";\nexport const special = getSpecial();\n"),
            ("r/node_modules/foo/index.d.ts", "import { MySpecialType } from \"nested\";\nexport function getSpecial(): MySpecialType;\n"),
            ("r/node_modules/foo/node_modules/nested/index.d.ts", "export interface MySpecialType { val: string; }\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded);

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == 2883);
        Assert.Equal(
            "The inferred type of 'special' cannot be named without a reference to 'MySpecialType' from 'foo/node_modules/nested'. This is likely not portable. A type annotation is necessary.",
            diagnostic.Message);
        Assert.False(File.Exists(Path.Combine(project.Directory, "r", "entry.d.ts")));
        Assert.True(result.EmitSkipped);
    }

    [Fact]
    public void DeclarationEmitExpandsImportTypeAliasesForPortabilityChecks()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "nodenext",
                "strict": true,
                "declaration": true,
                "skipDefaultLibCheck": true
              },
              "files": [
                "src/index.ts",
                "node_modules/some-dep/package.json",
                "node_modules/some-dep/dist/index.d.ts",
                "node_modules/some-dep/dist/inner.d.ts"
              ]
            }
            """,
            ("src/index.ts", """
                import { SomeType } from "some-dep";
                export const foo = (thing: SomeType) => { return thing; };
                export const bar = (thing: SomeType) => { return thing.arg; };
                """),
            ("node_modules/some-dep/package.json", "{\"name\":\"some-dep\",\"exports\":{\".\":\"./dist/index.js\"}}\n"),
            ("node_modules/some-dep/dist/index.d.ts", "export type SomeType = import('./inner').SomeType;\n"),
            ("node_modules/some-dep/dist/inner.d.ts", "export declare type Other = { other: string };\nexport declare type SomeType = { arg: Other };\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded);

        Assert.Equal(
            [
                "The inferred type of 'bar' cannot be named without a reference to 'Other' from '../node_modules/some-dep/dist/inner'. This is likely not portable. A type annotation is necessary.",
                "The inferred type of 'foo' cannot be named without a reference to 'SomeType' from '../node_modules/some-dep/dist/inner'. This is likely not portable. A type annotation is necessary.",
            ],
            result.Diagnostics.Where(static diagnostic => diagnostic.Code == 2883).Select(static diagnostic => diagnostic.Message).Order().ToArray());
        Assert.False(File.Exists(Path.Combine(project.Directory, "src", "index.d.ts")));
        Assert.True(result.EmitSkipped);
    }

    [Fact]
    public void DeclarationEmitInfersObjectAssignedDefaultExportThroughExportEqualsNamespaceType()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "noErrorTruncation": true,
                "skipDefaultLibCheck": true,
                "target": "es6",
                "module": "commonjs",
                "declaration": true
              },
              "files": [
                "node_modules/styled-components/node_modules/hoist-non-react-statics/index.d.ts",
                "node_modules/styled-components/index.d.ts",
                "index.ts"
              ]
            }
            """,
            ("node_modules/styled-components/node_modules/hoist-non-react-statics/index.d.ts", """
                interface Statics {
                    "$$whatever": string;
                }
                declare namespace hoistNonReactStatics {
                    type NonReactStatics<T> = {[X in Exclude<keyof T, keyof Statics>]: T[X]}
                }
                export = hoistNonReactStatics;
                """),
            ("node_modules/styled-components/index.d.ts", """
                import * as hoistNonReactStatics from "hoist-non-react-statics";
                export interface DefaultTheme {}
                export type StyledComponent<TTag extends string, TTheme = DefaultTheme, TStyle = {}, TWhatever = never> =
                    string
                    & StyledComponentBase<TTag, TTheme, TStyle, TWhatever>
                    & hoistNonReactStatics.NonReactStatics<TTag>;
                export interface StyledComponentBase<TTag extends string, TTheme = DefaultTheme, TStyle = {}, TWhatever = never> {
                    tag: TTag;
                    theme: TTheme;
                    style: TStyle;
                    whatever: TWhatever;
                }
                export interface StyledInterface {
                    div: (a: TemplateStringsArray) => StyledComponent<"div">;
                }

                declare const styled: StyledInterface;
                export default styled;
                """),
            ("index.ts", """
                import styled from "styled-components";

                const A = styled.div``;
                const B = styled.div``;
                export const C = styled.div``;

                export default Object.assign(A, {
                    B,
                    C
                });
                """));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded);

        var portability = Assert.Single(result.Diagnostics);
        Assert.Equal(2883, portability.Code);
        Assert.Equal(
            "The inferred type of 'default' cannot be named without a reference to 'NonReactStatics' from 'styled-components/node_modules/hoist-non-react-statics'. This is likely not portable. A type annotation is necessary.",
            portability.Message);
        Assert.False(File.Exists(Path.Combine(project.Directory, "index.d.ts")));
        Assert.True(File.Exists(Path.Combine(project.Directory, "index.js")));
        Assert.True(result.EmitSkipped);
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
